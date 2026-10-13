#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <string>
#include "CommandLine.h"
#include "IpcClient.h"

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
    const auto command = jump_command::parse(argc, argv);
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
            "Usage: JumpCommand.exe [--help | -h | --version | --next | --prev]\n");
        return 0;
    }
    try {
        return static_cast<int>(jump_command::send_command(command, jump_command::pipe_name(), started.QuadPart));
    }
    catch (...) {
        // Short-lived native helper: any initialization failure is an observable exit code.
        return static_cast<int>(jump_command::ExitCode::CommunicationError);
    }
}
