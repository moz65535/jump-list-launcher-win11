#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <string>
#include "CommandLine.h"
#include "IpcClient.h"
#include "IpcV2Client.h"

namespace {
void output(DWORD stream, const std::string& text) {
    const auto handle = GetStdHandle(stream);
    if (handle && handle != INVALID_HANDLE_VALUE) {
        DWORD written = 0;
        // Only write to an inherited redirected handle. Never allocate/attach a console.
        WriteFile(handle, text.data(), static_cast<DWORD>(text.size()), &written, nullptr);
    }
}
}
int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    LARGE_INTEGER started{};
    QueryPerformanceCounter(&started);
    int argc = 0;
    auto argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (!argv) return static_cast<int>(jump_command::ExitCode::InvalidArguments);
    const bool legacy = argc == 3 && std::wstring_view(argv[1]) == L"--ipc-v1";
    const wchar_t* legacyArgs[] = { argv[0], legacy ? argv[2] : L"" };
    const auto command = jump_command::parse(legacy ? 2 : argc, legacy ? legacyArgs : argv);
    const auto item = command == jump_command::Command::RunItem ? std::wstring(argv[2]) : std::wstring();
    LocalFree(argv);
    using jump_command::Command;
    if (command == Command::Invalid) {
        output(STD_ERROR_HANDLE, "Unknown arguments. Use --help.\n");
        return static_cast<int>(jump_command::ExitCode::InvalidArguments);
    }
    if (command == Command::Version) {
        output(STD_OUTPUT_HANDLE, "JumpCommand 0.1.0\n");
        return 0;
    }
    if (command == Command::Help) {
        output(STD_OUTPUT_HANDLE, "JumpCommand for Windows 11 (process "
            + std::to_string(GetCurrentProcessId()) + ")\n"
            "Usage: JumpCommand.exe [--help | -h | --version | --next | --prev | --run-item GUID]\n");
        return 0;
    }
    try {
        if (legacy) {
            if (command != Command::Next && command != Command::Previous) return static_cast<int>(jump_command::ExitCode::InvalidArguments);
            return static_cast<int>(jump_command::send_command(command, jump_command::pipe_name(), started.QuadPart));
        }
        return static_cast<int>(jump_command::send_preferred(command, item));
    }
    catch (...) {
        // Short-lived native helper: any initialization failure is an observable exit code.
        return static_cast<int>(jump_command::ExitCode::CommunicationError);
    }
}
