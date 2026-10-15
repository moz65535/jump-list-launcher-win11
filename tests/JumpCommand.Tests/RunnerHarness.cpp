#include "NativeTestRunner.h"
#include <fstream>
#include <iterator>
#include <share.h>
#include <stdexcept>

int main(int argc, char** argv) {
    if (argc != 3) return 2;
    const std::string mode = argv[1];
    FILE* output = _fsopen(argv[2], "wb", _SH_DENYNO);
    if (!output) return 2;
    if (mode == "write-failure") {
        std::fclose(output);
        output = _fsopen(argv[2], "rb", _SH_DENYNO);
        if (!output) return 2;
    }
    char buffer[4096];
    if (std::setvbuf(output, buffer, _IOFBF, sizeof(buffer)) != 0) { std::fclose(output); return 2; }
    native_tests::Runner runner(output);
    if (mode == "write-failure") {
        runner.add("Harness.OutputFailure", [] { std::fputs("[BODY] must not execute\n", stderr); return true; }, "output must be writable before body");
    }
    else if (mode == "empty") {
        // Leave the runner empty and propagate its actual result to the process.
    }
    else if (mode == "start-visible") {
        runner.add("Harness.Visible", [output, path = std::string(argv[2])] {
            std::ifstream stream(path, std::ios::binary);
            const std::string text((std::istreambuf_iterator<char>(stream)), std::istreambuf_iterator<char>());
            const bool visible = text.find("[START] Harness.Visible") != std::string::npos;
            std::fputs("[BODY] Harness.Visible\n", output);
            return visible;
        }, "START is visible from a separate reader before body execution");
    }
    else if (mode == "fail") {
        runner.add("Harness.FalseAssertion", [] { return false; }, "mock condition must be true");
    }
    else if (mode == "exception" || mode == "unknown-exception") {
        runner.add("Harness.Throws", [mode]() -> bool {
            if (mode == "exception") throw std::runtime_error("mock exception");
            throw 7;
        }, "mock unexpected exception");
        runner.add("Harness.AfterException", [] { return true; }, "later case still executes");
    }
    else if (mode == "duplicate") {
        runner.add("Harness.Duplicate", [output] { std::fputs("[BODY] first\n", output); return true; }, "first registration");
        runner.add("Harness.Duplicate", [output] { std::fputs("[BODY] second\n", output); return true; }, "conflicting registration");
    }
    else if (mode == "order-a" || mode == "order-b") {
        const char* first = mode == "order-a" ? "Harness.Alpha" : "Harness.Beta";
        const char* second = mode == "order-a" ? "Harness.Beta" : "Harness.Alpha";
        runner.add(first, [] { return true; }, "first in this order");
        runner.add(second, [] { return true; }, "second in this order");
    }
    else { std::fclose(output); return 2; }
    const int result = runner.run();
    if (std::fclose(output) != 0) return 1;
    return result;
}
