#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <sddl.h>
#include <aclapi.h>
#include <array>
#include <memory>
#include <vector>
#include <stdexcept>
#include <algorithm>
#include <filesystem>
#include <sstream>
#include "IpcClient.h"

namespace jump_command {
namespace {
constexpr DWORD timeout_ms = 1000;
class Handle {
    HANDLE value_;
public:
    explicit Handle(HANDLE value) : value_(value) {}
    ~Handle() { if (value_ && value_ != INVALID_HANDLE_VALUE) CloseHandle(value_); }
    Handle(const Handle&) = delete;
    Handle& operator=(const Handle&) = delete;
    HANDLE get() const { return value_; }
};
std::wstring environment(const wchar_t* name) {
    const auto size = GetEnvironmentVariableW(name, nullptr, 0);
    if (size == 0) return {};
    std::wstring value(size, L'\0');
    if (!GetEnvironmentVariableW(name, value.data(), size)) return {};
    value.resize(size - 1);
    return value;
}
struct Timing {
    LARGE_INTEGER start{}, frequency{};
    double ready = -1, sent = -1;
    explicit Timing(std::int64_t started) {
        QueryPerformanceFrequency(&frequency);
        QueryPerformanceCounter(&start);
        if (started != 0) start.QuadPart = started;
    }
    double elapsed() const {
        LARGE_INTEGER now{};
        QueryPerformanceCounter(&now);
        return static_cast<double>(now.QuadPart - start.QuadPart) * 1000.0
            / static_cast<double>(frequency.QuadPart);
    }
    ~Timing() {
        try {
            auto directory = environment(L"JUMPLIST_LAUNCHER_DATA_DIRECTORY");
            if (directory.empty()) {
                directory = environment(L"LOCALAPPDATA");
                if (directory.empty()) throw std::runtime_error("LOCALAPPDATA unavailable");
                directory += L"\\JumpListLauncher";
            }
            const auto logs = std::filesystem::path(directory) / L"logs";
            if (!logs.is_absolute()) throw std::runtime_error("Non-absolute log directory");
            std::filesystem::create_directories(logs);
            const auto file = logs / (L"native-" + std::to_wstring(GetCurrentProcessId()) + L".log");
            Handle handle(CreateFileW(file.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ, nullptr,
                                      OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr));
            if (handle.get() == INVALID_HANDLE_VALUE) throw std::runtime_error("Timing log open");
            std::ostringstream line;
            line << "wWinMain_to_send_ms=" << ready << " write_complete_ms=" << sent
                 << " total_ms=" << elapsed() << "\n";
            const auto text = line.str();
            DWORD written = 0;
            if (!WriteFile(handle.get(), text.data(), static_cast<DWORD>(text.size()), &written, nullptr))
                throw std::runtime_error("Timing log write");
        }
        catch (...) { OutputDebugStringW(L"JumpCommand timing log failed\n"); }
    }
};
struct LocalMemory {
    void* value = nullptr;
    ~LocalMemory() { if (value) LocalFree(value); }
};
std::vector<BYTE> user_token() {
    HANDLE raw = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &raw))
        throw std::runtime_error("OpenProcessToken");
    Handle token(raw);
    DWORD size = 0;
    GetTokenInformation(token.get(), TokenUser, nullptr, 0, &size);
    if (size == 0) throw std::runtime_error("TokenUser size");
    std::vector<BYTE> data(size);
    if (!GetTokenInformation(token.get(), TokenUser, data.data(), size, &size))
        throw std::runtime_error("TokenUser");
    return data;
}
bool owner_is_current_user(HANDLE pipe) {
    PSID owner = nullptr;
    LocalMemory descriptor;
    const auto result = GetSecurityInfo(pipe, SE_KERNEL_OBJECT, OWNER_SECURITY_INFORMATION,
        &owner, nullptr, nullptr, nullptr,
        reinterpret_cast<PSECURITY_DESCRIPTOR*>(&descriptor.value));
    if (result != ERROR_SUCCESS) return false;
    const auto token = user_token();
    return EqualSid(owner, reinterpret_cast<const TOKEN_USER*>(token.data())->User.Sid) != FALSE;
}
struct Operation {
    OVERLAPPED overlapped{};
    std::array<char, 9> buffer{};
    Handle event{ CreateEventW(nullptr, TRUE, FALSE, nullptr) };
    Operation() { overlapped.hEvent = event.get(); }
};
ExitCode transfer(HANDLE pipe, bool writing, const char* request,
                  std::array<char, 9>& response, DWORD& transferred) {
    auto operation = std::make_unique<Operation>();
    if (!operation->event.get()) return ExitCode::CommunicationError;
    if (writing) std::copy_n(request, 8, operation->buffer.data());
    BOOL completed = writing
        ? WriteFile(pipe, operation->buffer.data(), 8, nullptr, &operation->overlapped)
        : ReadFile(pipe, operation->buffer.data(), 9, nullptr, &operation->overlapped);
    if (!completed && GetLastError() != ERROR_IO_PENDING)
        return ExitCode::CommunicationError;
    if (!GetOverlappedResultEx(pipe, &operation->overlapped, &transferred, timeout_ms, FALSE)) {
        const auto error = GetLastError();
        if (error != WAIT_TIMEOUT && error != ERROR_TIMEOUT) return ExitCode::CommunicationError;
        CancelIoEx(pipe, &operation->overlapped);
        DWORD ignored = 0;
        if (!GetOverlappedResultEx(pipe, &operation->overlapped, &ignored, timeout_ms, FALSE)) {
            const auto cancel_error = GetLastError();
            if (cancel_error == WAIT_TIMEOUT || cancel_error == ERROR_TIMEOUT) {
                // A defective driver must not cause an unbounded wait or free pending I/O memory.
                // Keep this tiny operation alive until this short-lived process exits.
                (void)operation.release();
            }
        }
        return ExitCode::Timeout;
    }
    response = operation->buffer;
    return ExitCode::Success;
}
}
std::wstring pipe_name() {
    const auto data = user_token();
    LocalMemory sid;
    if (!ConvertSidToStringSidW(reinterpret_cast<const TOKEN_USER*>(data.data())->User.Sid,
                               reinterpret_cast<LPWSTR*>(&sid.value)))
        throw std::runtime_error("ConvertSidToStringSid");
    DWORD session = 0;
    if (!ProcessIdToSessionId(GetCurrentProcessId(), &session))
        throw std::runtime_error("ProcessIdToSessionId");
    return L"\\\\.\\pipe\\JumpListLauncher.v1." + std::wstring(static_cast<wchar_t*>(sid.value))
        + L".session-" + std::to_wstring(session);
}
bool pipe_owner_is_current_user(void* handle) { return owner_is_current_user(handle); }
ExitCode send_command(Command command, const std::wstring& path, std::int64_t started_ticks) {
    Timing timing(started_ticks);
    const char* request = command == Command::Next ? "JLC1NEXT"
        : command == Command::Previous ? "JLC1PREV" : nullptr;
    if (!request) return ExitCode::InvalidArguments;
    const auto deadline = GetTickCount64() + timeout_ms;
    HANDLE raw = INVALID_HANDLE_VALUE;
    while (raw == INVALID_HANDLE_VALUE) {
        raw = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
                          FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, nullptr);
        if (raw != INVALID_HANDLE_VALUE) break;
        const auto error = GetLastError();
        if (error == ERROR_FILE_NOT_FOUND) return ExitCode::ServerUnavailable;
        if (error != ERROR_PIPE_BUSY) return ExitCode::CommunicationError;
        const auto now = GetTickCount64();
        if (now >= deadline) return ExitCode::Timeout;
        const auto remaining = static_cast<DWORD>(deadline - now);
        if (!WaitNamedPipeW(path.c_str(), remaining)) {
            const auto wait_error = GetLastError();
            if (wait_error == ERROR_SEM_TIMEOUT) return ExitCode::Timeout;
            if (wait_error == ERROR_FILE_NOT_FOUND) return ExitCode::ServerUnavailable;
            return ExitCode::CommunicationError;
        }
    }
    Handle pipe(raw);
    if (!owner_is_current_user(pipe.get())) return ExitCode::CommunicationError;
    DWORD mode = PIPE_READMODE_MESSAGE;
    if (!SetNamedPipeHandleState(pipe.get(), &mode, nullptr, nullptr))
        return ExitCode::CommunicationError;
    std::array<char, 9> response{};
    DWORD transferred = 0;
    timing.ready = timing.elapsed();
    auto result = transfer(pipe.get(), true, request, response, transferred);
    if (result != ExitCode::Success) return result;
    if (transferred != 8) return ExitCode::CommunicationError;
    timing.sent = timing.elapsed();
    result = transfer(pipe.get(), false, nullptr, response, transferred);
    if (result != ExitCode::Success) return result;
    if (transferred != 8) return ExitCode::CommunicationError;
    const std::string_view reply(response.data(), 8);
    if (reply == "JLC1OKAY") return ExitCode::Success;
    if (reply == "JLC1NOPE") return ExitCode::Rejected;
    return ExitCode::CommunicationError;
}
}
