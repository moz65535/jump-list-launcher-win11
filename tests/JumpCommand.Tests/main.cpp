#include "../../src/JumpCommand/CommandLine.h"
#include "../../src/JumpCommand/IpcV2Client.h"
#include "../../src/JumpCommand/Json.h"
#include "NativeTestRunner.h"

int main() {
    using jump_command::Command;
    native_tests::Runner runner;
    struct Case { const char* id; const wchar_t* option; int count; Command expected; std::source_location source; };
    const Case cases[] = {
        { "CommandLine.NoArgumentsHelp", L"", 1, Command::Help, std::source_location::current() },
        { "CommandLine.LongHelp", L"--help", 2, Command::Help, std::source_location::current() },
        { "CommandLine.ShortHelp", L"-h", 2, Command::Help, std::source_location::current() },
        { "CommandLine.Version", L"--version", 2, Command::Version, std::source_location::current() },
        { "CommandLine.UnknownOptionRejected", L"--unknown", 2, Command::Invalid, std::source_location::current() },
        { "CommandLine.EmptyOptionRejected", L"", 2, Command::Invalid, std::source_location::current() },
        { "CommandLine.VersionExtraArgumentRejected", L"--version", 3, Command::Invalid, std::source_location::current() },
        { "CommandLine.Next", L"--next", 2, Command::Next, std::source_location::current() },
        { "CommandLine.Previous", L"--prev", 2, Command::Previous, std::source_location::current() },
        { "CommandLine.UppercaseNextRejected", L"--NEXT", 2, Command::Invalid, std::source_location::current() },
        { "CommandLine.PreviousExtraArgumentRejected", L"--prev", 3, Command::Invalid, std::source_location::current() },
    };
    for (const auto item : cases) {
        runner.add(item.id, [item] {
            const wchar_t* args[] = { L"JumpCommand.exe", item.option, L"extra" };
            return jump_command::parse(item.count, args) == item.expected;
        }, "parse(argc, args) equals the case's expected Command", item.source);
    }
    using namespace jump_command;
    runner.add("Guid.CanonicalAccepted", [] { return canonical_guid(L"cc47e407-19c7-40a7-a599-4cf7c66a4400"); }, "canonical GUID accepted");
    runner.add("Guid.EmptyRejected", [] { return !canonical_guid(L"00000000-0000-0000-0000-000000000000"); }, "zero GUID rejected");
    runner.add("Guid.PathRejected", [] { return !canonical_guid(L"C:\\bad.exe"); }, "path rejected as GUID");
    runner.add("Guid.BracedRejected", [] { return !canonical_guid(L"{cc47e407-19c7-40a7-a599-4cf7c66a4400}"); }, "braced GUID rejected");
    runner.add("IpcV2.PipeName", [] { return v2_names(L"S-1-5-21-1", 12).pipe == L"\\\\.\\pipe\\" + channel_prefix() + L".S-1-5-21-1.12.v2"; }, "pipe name equals fixed test scope");
    runner.add("IpcV2.DistinctMutexNames", [] { const auto endpoint = v2_names(L"S-1-5-21-1", 12); return endpoint.instance != endpoint.gate; }, "instance and startup mutex names differ");
    runner.add("IpcV2.Frame64KiBRoundTrip", [] { return frame_length(frame_header(65536)) == 65536; }, "64KiB length round trip");
    runner.add("IpcV2.BigEndianLength", [] { return frame_header(258)[8] == 1 && frame_header(258)[9] == 2; }, "length 258 encoded as big endian 1,2");
    struct HeaderCase { const char* id; int index; std::source_location source; };
    const HeaderCase headerCases[] = {
        { "IpcV2.InvalidMagicRejected", 0, std::source_location::current() },
        { "IpcV2.InvalidVersionRejected", 4, std::source_location::current() },
        { "IpcV2.InvalidReservedByteRejected", 5, std::source_location::current() },
    };
    for (const auto item : headerCases) {
        runner.add(item.id, [item] {
            auto header = frame_header(10); header[item.index] = 99;
            bool rejected = false; try { (void)frame_length(header); } catch (...) { rejected = true; }
            return rejected;
        }, "invalid frame header rejected", item.source);
    }
    runner.add("IpcV2.OversizeRejected", [] {
        bool over = false; try { (void)frame_header(65537); } catch (...) { over = true; }
        return over;
    }, "65537-byte payload rejected");
    const auto parseSample = [] { return JsonParser("{\"type\":\"hello\",\"n\":2,\"a\":[null,true,false],\"text\":\"\\u65e5\\u672c\"}").parse(); };
    runner.add("Json.StringField", [parseSample] { return parseSample().at("type").string() == "hello"; }, "type field equals hello");
    runner.add("Json.ArrayElements", [parseSample] { return parseSample().at("a").array.size() == 3; }, "array has three elements");
    runner.add("Json.UnicodeEscapes", [parseSample] { return parseSample().at("text").string() == "日本"; }, "unicode escapes decode correctly");
    struct JsonCase { const char* id; std::string text; std::source_location source; };
    const JsonCase badJson[] = {
        { "Json.MalformedObjectRejected", "{bad", std::source_location::current() },
        { "Json.RootArrayRejected", "[]", std::source_location::current() },
        { "Json.DuplicateKeyRejected", "{\"a\":1,\"a\":2}", std::source_location::current() },
        { "Json.EscapedDuplicateKeyRejected", "{\"a\":1,\"\\u0061\":2}", std::source_location::current() },
        { "Json.LeadingZeroRejected", "{\"a\":01}", std::source_location::current() },
        { "Json.TrailingCommaRejected", "{\"a\":true,}", std::source_location::current() },
        { "Json.UnpairedSurrogateRejected", "{\"a\":\"\\ud800\"}", std::source_location::current() },
        { "Json.InvalidUtf8Rejected", std::string("{\"a\":\"") + static_cast<char>(0xff) + "\"}", std::source_location::current() },
        { "Json.ExcessiveArrayDepthRejected", std::string(20, '[') + "0" + std::string(20, ']'), std::source_location::current() },
    };
    for (const auto& item : badJson) {
        runner.add(item.id, [text = item.text] {
            bool rejected = false; try { (void)JsonParser(text).parse(); } catch (...) { rejected = true; }
            return rejected;
        }, "bad JSON rejected", item.source);
    }
    const auto makeBoundary = [] {
        std::string boundary = "{}";
        for (int level = 1; level < 16; ++level) boundary = "{\"x\":" + boundary + "}";
        return boundary;
    };
    runner.add("Json.Depth16Accepted", [makeBoundary] {
        bool accepted = true; try { (void)JsonParser(makeBoundary()).parse(); } catch (...) { accepted = false; }
        return accepted;
    }, "depth 16 accepted");
    runner.add("Json.Depth17EmptyContainerRejected", [makeBoundary] {
        bool rejected = false; try { (void)JsonParser("{\"x\":" + makeBoundary() + "}").parse(); } catch (...) { rejected = true; }
        return rejected;
    }, "depth 17 rejected even for empty container");
    runner.add("CommandLine.RunItem", [] {
        const wchar_t* args[] = { L"JumpCommand.exe", L"--run-item", L"cc47e407-19c7-40a7-a599-4cf7c66a4400" };
        return parse(3, args) == Command::RunItem;
    }, "RunItem argument parsed");
    return runner.run();
}
