#pragma once
#include <string_view>

namespace jump_command {
enum class Command { Help, Version, Next, Previous, RunItem, Invalid };
inline Command parse(int count, const wchar_t* const* args) noexcept {
    if (count == 1) return Command::Help;
    if (count == 3 && std::wstring_view(args[1]) == L"--run-item") return Command::RunItem;
    if (count != 2) return Command::Invalid;
    const std::wstring_view option(args[1]);
    if (option == L"--help" || option == L"-h") return Command::Help;
    if (option == L"--version") return Command::Version;
    if (option == L"--next") return Command::Next;
    if (option == L"--prev") return Command::Previous;
    return Command::Invalid;
}
}
