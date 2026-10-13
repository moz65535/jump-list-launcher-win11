#include "../../src/JumpCommand/CommandLine.h"
#include "../../src/JumpCommand/IpcV2Client.h"
#include "../../src/JumpCommand/Json.h"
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
    size_t additional = 0;
    auto check = [&](bool condition, const char* label) { ++additional; if (!condition) { ++failures; std::fprintf(stderr, "Failed: %s\n", label); } };
    using namespace jump_command;
    check(canonical_guid(L"cc47e407-19c7-40a7-a599-4cf7c66a4400"), "canonical GUID");
    check(!canonical_guid(L"00000000-0000-0000-0000-000000000000"), "empty GUID");
    check(!canonical_guid(L"C:\\bad.exe"), "path is not GUID");
    check(!canonical_guid(L"{cc47e407-19c7-40a7-a599-4cf7c66a4400}"), "braced GUID rejected");
    const auto endpoint = v2_names(L"S-1-5-21-1", 12);
    check(endpoint.pipe == L"\\\\.\\pipe\\JumpListLauncher.S-1-5-21-1.12.v2", "v2 name");
    check(endpoint.instance != endpoint.gate, "separate mutex responsibilities");
    check(frame_length(frame_header(65536)) == 65536, "64KiB frame");
    check(frame_header(258)[8] == 1 && frame_header(258)[9] == 2, "big endian");
    for (const auto index : { 0, 4, 5 }) {
        auto header = frame_header(10); header[index] = 99;
        bool rejected = false; try { (void)frame_length(header); } catch (...) { rejected = true; }
        check(rejected, "invalid frame header");
    }
    bool over = false; try { (void)frame_header(65537); } catch (...) { over = true; } check(over, "oversize rejected");
    const auto json = JsonParser("{\"type\":\"hello\",\"n\":2,\"a\":[null,true,false],\"text\":\"\\u65e5\\u672c\"}").parse();
    check(json.at("type").string() == "hello", "JSON string");
    check(json.at("a").array.size() == 3, "JSON array");
    check(json.at("text").string() == "日本", "unicode escapes");
    const std::string badJson[] = { "{bad", "[]", "{\"a\":1,\"a\":2}", "{\"a\":1,\"\\u0061\":2}", "{\"a\":01}", "{\"a\":true,}", "{\"a\":\"\\ud800\"}", std::string("{\"a\":\"") + static_cast<char>(0xff) + "\"}", std::string(20, '[') + "0" + std::string(20, ']') };
    for (const auto& text : badJson) { bool rejected = false; try { (void)JsonParser(text).parse(); } catch (...) { rejected = true; } check(rejected, "bad JSON rejected"); }
    std::string boundary = "{}";
    for (int level = 1; level < 16; ++level) boundary = "{\"x\":" + boundary + "}";
    bool depth16 = true; try { (void)JsonParser(boundary).parse(); } catch (...) { depth16 = false; } check(depth16, "depth 16 accepted");
    bool depth17 = false; try { (void)JsonParser("{\"x\":" + boundary + "}").parse(); } catch (...) { depth17 = true; } check(depth17, "depth 17 rejected even for empty container");
    const wchar_t* runArgs[] = { L"JumpCommand.exe", L"--run-item", L"cc47e407-19c7-40a7-a599-4cf7c66a4400" };
    check(parse(3, runArgs) == Command::RunItem, "RunItem argument");
    std::printf("JumpCommand.Tests: %zu cases, %d failures\n",
                sizeof(cases) / sizeof(cases[0]) + additional, failures);
    return failures == 0 ? 0 : 1;
}
