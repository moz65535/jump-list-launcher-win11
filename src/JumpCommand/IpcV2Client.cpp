#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <sddl.h>
#include <filesystem>
#include <fstream>
#include <memory>
#include <algorithm>
#include "Json.h"
#include "IpcV2Client.h"

namespace jump_command {
namespace {
class Handle {
    HANDLE handle;
public:
    explicit Handle(HANDLE value) : handle(value) { }
    ~Handle() { if (handle && handle != INVALID_HANDLE_VALUE) CloseHandle(handle); }
    HANDLE get() const { return handle; }
    Handle(const Handle&) = delete;
    Handle& operator=(const Handle&) = delete;
};
std::wstring env(const wchar_t* name) {
    const auto size = GetEnvironmentVariableW(name, nullptr, 0);
    if (!size) return {};
    std::wstring value(size, L'\0');
    if (!GetEnvironmentVariableW(name, value.data(), size)) return {};
    value.resize(size - 1); return value;
}
void log(const std::string& text) {
    try {
        auto directory = env(L"JUMPLIST_LAUNCHER_DATA_DIRECTORY");
        if (directory.empty()) directory = env(L"LOCALAPPDATA") + L"\\JumpListLauncher";
        const auto logs = std::filesystem::path(directory) / L"logs";
        if (!logs.is_absolute()) throw std::runtime_error("Invalid log directory");
        std::filesystem::create_directories(logs);
        std::ofstream stream(logs / (L"native-" + std::to_wstring(GetCurrentProcessId()) + L".log"), std::ios::app);
        stream << text << '\n';
    } catch (...) { OutputDebugStringW(L"JumpCommand v2 log unavailable\n"); }
}
std::string guid() {
    GUID value{};
    if (FAILED(CoCreateGuid(&value))) throw std::runtime_error("Request ID creation failed");
    wchar_t text[40]{}; if (!StringFromGUID2(value, text, 40)) throw std::runtime_error("GUID formatting failed");
    std::string result; for (size_t i = 1; i <= 36; ++i) result += static_cast<char>(text[i]);
    return result;
}
V2Names names() {
    const auto legacy = pipe_name();
    const std::wstring prefix = L"\\\\.\\pipe\\JumpListLauncher.v1.";
    const auto boundary = legacy.rfind(L".session-");
    return v2_names(legacy.substr(prefix.size(), boundary - prefix.size()), static_cast<unsigned>(std::stoul(legacy.substr(boundary + 9))));
}
HANDLE connect(const std::wstring& path, DWORD& error, unsigned timeout = V2Timeouts::connect) {
    const auto deadline = GetTickCount64() + timeout;
    bool busy = false;
    while (true) {
        const auto pipe = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
            FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, nullptr);
        if (pipe != INVALID_HANDLE_VALUE) { error = 0; return pipe; }
        error = GetLastError();
        if (error != ERROR_PIPE_BUSY) { if (busy && error == ERROR_FILE_NOT_FOUND) error = ERROR_PIPE_BUSY; return INVALID_HANDLE_VALUE; }
        busy = true;
        const auto now = GetTickCount64();
        if (now >= deadline) { error = ERROR_SEM_TIMEOUT; return INVALID_HANDLE_VALUE; }
        if (!WaitNamedPipeW(path.c_str(), static_cast<DWORD>(deadline - now))) {
            error = GetLastError(); return INVALID_HANDLE_VALUE;
        }
    }
}
struct Operation {
    OVERLAPPED overlapped{};
    std::vector<unsigned char> buffer;
    Handle event{ CreateEventW(nullptr, TRUE, FALSE, nullptr) };
    explicit Operation(size_t size) : buffer(size) { overlapped.hEvent = event.get(); }
};
class TransferFailure : public std::runtime_error {
public:
    DWORD code;
    explicit TransferFailure(DWORD value) : std::runtime_error("Frame transfer failed win32=" + std::to_string(value)), code(value) { }
};
class TransferTimeout : public std::runtime_error {
public:
    TransferTimeout() : std::runtime_error("Timeout") { }
};
void transfer(HANDLE pipe, bool writing, unsigned char* data, size_t size, ULONGLONG deadline) {
    size_t offset = 0;
    while (offset < size) {
        auto operation = std::make_unique<Operation>(size - offset);
        if (!operation->event.get()) throw std::runtime_error("I/O event creation failed");
        if (writing) std::copy_n(data + offset, size - offset, operation->buffer.data());
        const auto count = static_cast<DWORD>(operation->buffer.size());
        const auto immediate = writing ? WriteFile(pipe, operation->buffer.data(), count, nullptr, &operation->overlapped)
            : ReadFile(pipe, operation->buffer.data(), count, nullptr, &operation->overlapped);
        if (!immediate && GetLastError() != ERROR_IO_PENDING) throw TransferFailure(GetLastError());
        DWORD transferred = 0;
        const auto now = GetTickCount64();
        const auto remaining = now < deadline ? static_cast<DWORD>(deadline - now) : 0;
        if (!GetOverlappedResultEx(pipe, &operation->overlapped, &transferred, remaining, FALSE)) {
            const auto error = GetLastError();
            CancelIoEx(pipe, &operation->overlapped);
            DWORD ignored = 0;
            if (!GetOverlappedResultEx(pipe, &operation->overlapped, &ignored, 1000, FALSE) &&
                (GetLastError() == WAIT_TIMEOUT || GetLastError() == ERROR_TIMEOUT)) (void)operation.release();
            if (error == WAIT_TIMEOUT || error == ERROR_TIMEOUT) throw TransferTimeout();
            throw TransferFailure(error);
        }
        if (!transferred) throw std::runtime_error("Incomplete frame");
        if (!writing) std::copy_n(operation->buffer.data(), transferred, data + offset);
        offset += transferred;
    }
}
void write(HANDLE pipe, const std::string& json, ULONGLONG deadline) {
    const auto header = frame_header(static_cast<unsigned>(json.size()));
    std::vector<unsigned char> bytes(header.begin(), header.end()); bytes.insert(bytes.end(), json.begin(), json.end());
    transfer(pipe, true, bytes.data(), bytes.size(), deadline);
}
Json read(HANDLE pipe, ULONGLONG deadline) {
    std::array<unsigned char, 10> header{};
    transfer(pipe, false, header.data(), header.size(), (std::min)(deadline, GetTickCount64() + V2Timeouts::header));
    const auto length = frame_length(header);
    std::vector<unsigned char> bytes(length);
    transfer(pipe, false, bytes.data(), bytes.size(), (std::min)(deadline, GetTickCount64() + V2Timeouts::payload));
    return JsonParser(std::string_view(reinterpret_cast<const char*>(bytes.data()), bytes.size())).parse();
}
void version(const Json& value) {
    value.exact({ "major", "minor" });
    if (value.at("major").kind != Json::Kind::Number || value.at("minor").kind != Json::Kind::Number ||
        value.at("major").text != "2" || value.at("minor").text != "0") throw std::runtime_error("UnsupportedVersion");
}
bool same_id(std::string value, std::string expected) {
    auto lower = [](unsigned char c) { return static_cast<char>(c >= 'A' && c <= 'F' ? c + 32 : c); };
    std::transform(value.begin(), value.end(), value.begin(), lower); std::transform(expected.begin(), expected.end(), expected.begin(), lower);
    return value == expected;
}
struct Outcome { ExitCode code; bool notReady = false; };
Outcome exchange(HANDLE pipe, Command command, const std::wstring& item, const std::string& requestId, bool& businessSent) {
    if (!pipe_owner_is_current_user(pipe)) throw std::runtime_error("AccessDenied");
    ULONG serverPid = 0; DWORD serverSession = 0, ownSession = 0;
    if (!GetNamedPipeServerProcessId(pipe, &serverPid) || !ProcessIdToSessionId(serverPid, &serverSession) ||
        !ProcessIdToSessionId(GetCurrentProcessId(), &ownSession) || serverSession != ownSession) throw std::runtime_error("AccessDenied");
    const auto helloId = guid();
    const auto helloDeadline = GetTickCount64() + V2Timeouts::hello;
    write(pipe, "{\"type\":\"hello\",\"requestId\":\"" + helloId + "\",\"supportedVersions\":[{\"major\":2,\"minor\":0}],\"client\":\"JumpCommand\"}", helloDeadline);
    const auto hello = read(pipe, helloDeadline);
    if (hello.at("type").string() != "helloResponse" || !same_id(hello.at("requestId").string(), helloId)) throw std::runtime_error("HelloMismatch");
    version(hello.at("selectedVersion")); (void)hello.at("server").string();
    if (hello.object.contains("ready")) {
        const auto& ready = hello.at("ready");
        if (ready.kind != Json::Kind::Boolean) throw std::runtime_error("Invalid readiness metadata");
        if (ready.text == "false") return { ExitCode::Rejected, true };
    }
    const auto commandName = command == Command::Next ? "NextGroup" : command == Command::Previous ? "PreviousGroup" : "RunItem";
    std::string payload = "{}";
    if (command == Command::RunItem) { std::string id; for (const auto c : item) id += static_cast<char>(c); payload = "{\"itemId\":\"" + id + "\"}"; }
    const auto responseDeadline = GetTickCount64() + V2Timeouts::response;
    // From this write onward, uncertainty must not trigger another send or process launch.
    businessSent = true;
    write(pipe, "{\"type\":\"request\",\"requestId\":\"" + requestId + "\",\"command\":\"" + commandName + "\",\"protocol\":{\"major\":2,\"minor\":0},\"payload\":" + payload + "}", responseDeadline);
    const auto response = read(pipe, responseDeadline);
    response.exact({ "type", "requestId", "protocol", "status", "error" });
    if (response.at("type").string() != "response" || !same_id(response.at("requestId").string(), requestId)) throw std::runtime_error("RequestIdMismatch");
    version(response.at("protocol"));
    const auto status = response.at("status").string();
    if (status == "accepted") {
        if (response.at("error").kind != Json::Kind::Null) throw std::runtime_error("Invalid response");
        log("v2 request=" + requestId + " command=" + commandName + " accepted"); return { ExitCode::Success };
    }
    if (status != "rejected" && status != "failed") throw std::runtime_error("Invalid status");
    const auto& error = response.at("error"); error.exact({ "code", "message" });
    const auto code = error.at("code").string(); (void)error.at("message").string();
    const std::string_view knownCodes[] = { "InvalidFrame", "PayloadTooLarge", "InvalidJson", "ProtocolViolation", "UnsupportedVersion", "UnsupportedCommand", "InvalidRequestId", "InvalidItemId", "ItemNotFound", "ItemDisabled", "AccessDenied", "NotReady", "Busy", "InternalError", "Timeout", "LaunchRejected", "TargetNotFound", "UacCancelled", "LaunchFailed" };
    const auto known = std::find(std::begin(knownCodes), std::end(knownCodes), code) != std::end(knownCodes);
    log("v2 request=" + requestId + " command=" + commandName + " code=" + (known ? code : "UnknownErrorCode"));
    return { code == "Timeout" ? ExitCode::Timeout : status == "rejected" ? ExitCode::Rejected : ExitCode::CommunicationError,
        status == "rejected" && code == "NotReady" };
}
std::vector<BYTE> token_information(HANDLE token, TOKEN_INFORMATION_CLASS type) {
    DWORD size = 0; GetTokenInformation(token, type, nullptr, 0, &size);
    if (!size) throw std::runtime_error("Token query failed");
    std::vector<BYTE> data(size); if (!GetTokenInformation(token, type, data.data(), size, &size)) throw std::runtime_error("Token query failed"); return data;
}
HANDLE gate(const std::wstring& name) {
    HANDLE rawToken = nullptr; if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &rawToken)) throw std::runtime_error("AccessDenied");
    Handle token(rawToken); const auto data = token_information(token.get(), TokenLogonSid);
    const auto* groups = reinterpret_cast<const TOKEN_GROUPS*>(data.data());
    if (groups->GroupCount != 1 || (groups->Groups[0].Attributes & SE_GROUP_LOGON_ID) != SE_GROUP_LOGON_ID) throw std::runtime_error("Logon SID unavailable");
    LPWSTR sid = nullptr;
    if (!ConvertSidToStringSidW(groups->Groups[0].Sid, &sid)) throw std::runtime_error("Token SID query failed");
    const auto sddl = L"D:P(A;;GA;;;" + std::wstring(sid) + L")"; LocalFree(sid);
    PSECURITY_DESCRIPTOR descriptor = nullptr;
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl.c_str(), SDDL_REVISION_1, &descriptor, nullptr)) throw std::runtime_error("Gate security failed");
    SECURITY_ATTRIBUTES attributes{ sizeof(SECURITY_ATTRIBUTES), descriptor, FALSE };
    const auto result = CreateMutexW(&attributes, FALSE, name.c_str()); LocalFree(descriptor);
    if (!result || !pipe_owner_is_current_user(result)) { if (result) CloseHandle(result); throw std::runtime_error("AccessDenied"); }
    return result;
}
bool running(const std::wstring& name) {
    Handle instance(OpenMutexW(SYNCHRONIZE | MUTEX_MODIFY_STATE, FALSE, name.c_str()));
    if (!instance.get()) { if (GetLastError() == ERROR_FILE_NOT_FOUND) return false; throw std::runtime_error("AccessDenied"); }
    const auto result = WaitForSingleObject(instance.get(), 0);
    if (result == WAIT_TIMEOUT) return true;
    if (result == WAIT_OBJECT_0 || result == WAIT_ABANDONED) { ReleaseMutex(instance.get()); return false; }
    throw std::runtime_error("Instance query failed");
}
HANDLE start_launcher() {
    HANDLE rawToken = nullptr; if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &rawToken)) throw std::runtime_error("AccessDenied");
    Handle token(rawToken); const auto elevated = token_information(token.get(), TokenElevation);
    if (reinterpret_cast<const TOKEN_ELEVATION*>(elevated.data())->TokenIsElevated) throw std::runtime_error("AccessDenied: elevated recovery is not supported");
    std::wstring module(32768, L'\0'); const auto length = GetModuleFileNameW(nullptr, module.data(), static_cast<DWORD>(module.size()));
    if (!length || length >= module.size()) throw std::runtime_error("Module path unavailable"); module.resize(length);
    const auto target = std::filesystem::path(module).parent_path() / L"Launcher.exe";
    if (!std::filesystem::is_regular_file(target)) { log("LauncherMissing"); return nullptr; }
    auto line = L"\"" + target.wstring() + L"\" --background";
    STARTUPINFOW startup{}; startup.cb = sizeof(startup);
    PROCESS_INFORMATION process{};
    if (!CreateProcessW(target.c_str(), line.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr,
        target.parent_path().c_str(), &startup, &process)) { log("LauncherStartFailed win32=" + std::to_string(GetLastError())); return nullptr; }
    CloseHandle(process.hThread); log("LauncherStarted pid=" + std::to_string(process.dwProcessId)); return process.hProcess;
}
HANDLE recover(const V2Names& endpoint, DWORD& error) {
    Handle startupGate(gate(endpoint.gate));
    const auto wait = WaitForSingleObject(startupGate.get(), V2Timeouts::startup);
    if (wait != WAIT_OBJECT_0 && wait != WAIT_ABANDONED) { error = ERROR_SEM_TIMEOUT; return INVALID_HANDLE_VALUE; }
    struct Release { HANDLE handle; ~Release() { ReleaseMutex(handle); } } release{ startupGate.get() };
    auto pipe = connect(endpoint.pipe, error);
    if (pipe != INVALID_HANDLE_VALUE || error != ERROR_FILE_NOT_FOUND) return pipe;
    // The gate serializes only helpers; WPF never takes it, avoiding lock-order cycles.
    const auto alreadyRunning = running(endpoint.instance);
    Handle process(alreadyRunning ? nullptr : start_launcher());
    if (!alreadyRunning && !process.get()) { error = ERROR_FILE_NOT_FOUND; return INVALID_HANDLE_VALUE; }
    const auto deadline = GetTickCount64() + V2Timeouts::startup;
    while (GetTickCount64() < deadline) {
        pipe = connect(endpoint.pipe, error, V2Timeouts::poll);
        if (pipe != INVALID_HANDLE_VALUE) return pipe;
        if (error != ERROR_FILE_NOT_FOUND && error != ERROR_SEM_TIMEOUT && error != ERROR_PIPE_BUSY) return INVALID_HANDLE_VALUE;
        if (process.get() && WaitForSingleObject(process.get(), 0) == WAIT_OBJECT_0) { error = ERROR_FILE_NOT_FOUND; return INVALID_HANDLE_VALUE; }
        Sleep(V2Timeouts::poll);
    }
    log("NotReady: startup deadline expired"); error = ERROR_SEM_TIMEOUT; return INVALID_HANDLE_VALUE;
}
}
ExitCode send_preferred(Command command, const std::wstring& itemId) {
    if (command == Command::RunItem && !canonical_guid(itemId)) return ExitCode::InvalidArguments;
    const auto id = guid();
    try {
        const auto endpoint = names(); DWORD error = 0;
        auto raw = connect(endpoint.pipe, error);
        if (raw == INVALID_HANDLE_VALUE && error == ERROR_FILE_NOT_FOUND) {
            if (command != Command::RunItem) {
                const auto legacy = pipe_name();
                const auto available = WaitNamedPipeW(legacy.c_str(), 1);
                const auto legacyError = available ? ERROR_SUCCESS : GetLastError();
                if (available || legacyError == ERROR_SEM_TIMEOUT || legacyError == ERROR_PIPE_BUSY)
                    return send_command(command, legacy);
                if (legacyError != ERROR_FILE_NOT_FOUND) { log("v1 availability check denied; no recovery"); return ExitCode::CommunicationError; }
            }
            raw = recover(endpoint, error);
        }
        if (raw == INVALID_HANDLE_VALUE) { log("v2 connection win32=" + std::to_string(error)); return error == ERROR_FILE_NOT_FOUND ? ExitCode::ServerUnavailable : error == ERROR_SEM_TIMEOUT || error == ERROR_PIPE_BUSY ? ExitCode::Timeout : ExitCode::CommunicationError; }
        // Recovery has its own deadline; start Ready waiting once, after the first connection.
        const auto readinessDeadline = GetTickCount64() + V2Timeouts::startup;
        unsigned preparationRetries = 0, businessRetries = 0;
        while (true) {
            Outcome result;
            bool businessSent = false;
            try { Handle pipe(raw); result = exchange(pipe.get(), command, itemId, id, businessSent); }
            catch (const TransferFailure& failure) {
                if (businessSent || preparationRetries == 2 || (failure.code != ERROR_BROKEN_PIPE && failure.code != ERROR_NO_DATA && failure.code != ERROR_PIPE_NOT_CONNECTED)) throw;
                log("v2 request=" + id + " preparation connection closed; bounded reconnect");
                Sleep(preparationRetries++ == 0 ? 100 : 500);
                raw = connect(endpoint.pipe, error);
                if (raw == INVALID_HANDLE_VALUE && error == ERROR_FILE_NOT_FOUND) raw = recover(endpoint, error);
                if (raw == INVALID_HANDLE_VALUE) return ExitCode::CommunicationError;
                continue;
            }
            if (!result.notReady) return result.code;
            if (GetTickCount64() >= readinessDeadline) { log("NotReady: readiness deadline expired"); return ExitCode::Timeout; }
            if (businessSent) { if (businessRetries == 2) return result.code; Sleep(businessRetries++ == 0 ? 100 : 500); }
            else Sleep(V2Timeouts::poll); // Hello-only polling, not a business request replay.
            raw = connect(endpoint.pipe, error);
            if (raw == INVALID_HANDLE_VALUE) return ExitCode::CommunicationError;
        }
    } catch (const TransferTimeout& error) {
        log("v2 request=" + id + " code=Timeout: " + error.what() + "; no resend or fallback");
        return ExitCode::Timeout;
    } catch (const std::exception& error) {
        log("v2 request=" + id + " error=" + error.what() + "; no resend or fallback");
        return ExitCode::CommunicationError;
    }
}
}
