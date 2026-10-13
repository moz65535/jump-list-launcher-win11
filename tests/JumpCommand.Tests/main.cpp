#include "../../src/JumpCommand/CommandLine.h"
#include <cstdio>

int main() {
    using jump_command::Command;
    struct Case { const wchar_t* option; int count; Command expected; };
    const Case cases[] = {
        { L"", 1, Command::Help },
        { L"--help", 2, Command::Help },
        { L"-h", 2, Command::Help },
        { L"--version", 2, Command::Version },
        { L"--unknown", 2, Command::Invalid },
        { L"", 2, Command::Invalid },
        { L"--version", 3, Command::Invalid },
        { L"--next", 2, Command::Next },
        { L"--prev", 2, Command::Previous },
        { L"--NEXT", 2, Command::Invalid },
        { L"--prev", 3, Command::Invalid },
    };
    int failures = 0;
    for (const auto& item : cases) {
        const wchar_t* args[] = { L"JumpCommand.exe", item.option, L"extra" };
        if (jump_command::parse(item.count, args) != item.expected) {
            std::fprintf(stderr, "Failed case with argc=%d\n", item.count);
            ++failures;
        }
    }
    std::printf("JumpCommand.Tests: %zu cases, %d failures\n",
                sizeof(cases) / sizeof(cases[0]), failures);
    return failures == 0 ? 0 : 1;
}
