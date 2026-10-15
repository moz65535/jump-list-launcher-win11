#pragma once
#include <cstdio>
#include <exception>
#include <functional>
#include <source_location>
#include <string>
#include <string_view>
#include <typeinfo>
#include <utility>
#include <vector>

namespace native_tests {
class Runner {
    struct Case {
        std::string id;
        std::function<bool()> body;
        std::string expectation;
        std::source_location source;
    };
    std::vector<Case> cases;
    FILE* output;
    bool outputFailed = false;

    static const char* file_name(const std::source_location& source) {
        const char* name = source.file_name();
        for (const char* p = name; *p; ++p) if (*p == '/' || *p == '\\') name = p + 1;
        return name;
    }
    template<class... Args>
    bool write(const char* format, Args... args) {
        if (std::fprintf(output, format, args...) < 0 || std::fflush(output) != 0) {
            outputFailed = true;
            std::fputs("Native test diagnostic output failed.\n", stderr);
            std::fflush(stderr);
            return false;
        }
        return true;
    }
public:
    explicit Runner(FILE* stream = stdout) : output(stream) {}

    template<class Body>
    void add(std::string_view id, Body body, std::string_view expectation,
             std::source_location source = std::source_location::current()) {
        cases.push_back({std::string(id), std::move(body), std::string(expectation), source});
    }

    int run() {
        if (cases.empty()) {
            write("[ERROR] Native test runner: no test cases registered\n");
            return 1;
        }
        int registrationFailures = 0;
        for (size_t i = 0; i < cases.size(); ++i) {
            if (cases[i].id.empty() || cases[i].id.find_first_of("\r\n\t ") != std::string::npos) {
                ++registrationFailures;
                write("[ERROR] invalid case ID source=%s:%u\n", file_name(cases[i].source), cases[i].source.line());
            }
            for (size_t j = 0; j < i; ++j) {
                if (cases[i].id == cases[j].id) {
                    ++registrationFailures;
                    write("[ERROR] duplicate ID=%s first=%s:%u conflicting=%s:%u\n", cases[i].id.c_str(),
                          file_name(cases[j].source), cases[j].source.line(), file_name(cases[i].source), cases[i].source.line());
                }
            }
        }
        if (registrationFailures != 0 || outputFailed) {
            write("JumpCommand.Tests: %zu cases, %d failures\n", size_t{0}, registrationFailures == 0 ? 1 : registrationFailures);
            return 1;
        }
        size_t executed = 0;
        int failures = 0;
        for (const auto& test : cases) {
            if (!write("[START] %s source=%s:%u\n", test.id.c_str(), file_name(test.source), test.source.line())) break;
            ++executed;
            bool passed = false;
            std::string detail;
            try {
                passed = test.body();
                if (!passed) detail = "assertion=false expected=true: " + test.expectation;
            }
            catch (const std::exception& exception) {
                detail = std::string("exception type=") + typeid(exception).name() + " message=" + exception.what();
            }
            catch (...) { detail = "exception type=unknown (non-std exception)"; }
            if (!passed) ++failures;
            if (!write("[%s] %s%s%s source=%s:%u\n", passed ? "PASS" : "FAIL", test.id.c_str(),
                       passed ? "" : " ", detail.c_str(), file_name(test.source), test.source.line())) break;
        }
        if (outputFailed && failures == 0) ++failures;
        if (!write("JumpCommand.Tests: %zu cases, %d failures\n", executed, failures)) return 1;
        return failures == 0 && !outputFailed ? 0 : 1;
    }
};
}
