#pragma once
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <map>
#include <vector>
#include <string>
#include <string_view>
#include <stdexcept>

namespace jump_command {
struct Json {
    enum class Kind { Object, Array, String, Number, Boolean, Null } kind = Kind::Null;
    std::string text;
    std::map<std::string, Json> object;
    std::vector<Json> array;
    const Json& at(const std::string& key) const {
        if (kind != Kind::Object || !object.contains(key)) throw std::runtime_error("Missing JSON field");
        return object.at(key);
    }
    std::string string() const { if (kind != Kind::String) throw std::runtime_error("JSON string required"); return text; }
    void exact(std::initializer_list<std::string> keys) const {
        if (kind != Kind::Object || object.size() != keys.size()) throw std::runtime_error("Unexpected JSON fields");
        for (const auto& key : keys) (void)at(key);
    }
};
class JsonParser {
    std::string_view input;
    size_t position = 0;
    [[noreturn]] static void bad() { throw std::runtime_error("Invalid JSON"); }
    void whitespace() { while (position < input.size() && (input[position] == ' ' || input[position] == '\r' || input[position] == '\n' || input[position] == '\t')) ++position; }
    bool take(char c) { if (position < input.size() && input[position] == c) { ++position; return true; } return false; }
    static int hex(char c) { if (c >= '0' && c <= '9') return c - '0'; if (c >= 'a' && c <= 'f') return c - 'a' + 10; if (c >= 'A' && c <= 'F') return c - 'A' + 10; bad(); }
    unsigned code() { unsigned value = 0; for (int i = 0; i < 4; ++i) { if (position >= input.size()) bad(); value = value * 16 + hex(input[position++]); } return value; }
    static void utf8(std::string& value, unsigned c) {
        if (c < 0x80) value += static_cast<char>(c);
        else if (c < 0x800) { value += static_cast<char>(0xc0 | (c >> 6)); value += static_cast<char>(0x80 | (c & 63)); }
        else if (c < 0x10000) { value += static_cast<char>(0xe0 | (c >> 12)); value += static_cast<char>(0x80 | ((c >> 6) & 63)); value += static_cast<char>(0x80 | (c & 63)); }
        else { value += static_cast<char>(0xf0 | (c >> 18)); value += static_cast<char>(0x80 | ((c >> 12) & 63)); value += static_cast<char>(0x80 | ((c >> 6) & 63)); value += static_cast<char>(0x80 | (c & 63)); }
    }
    std::string string() {
        if (!take('"')) bad();
        std::string value;
        while (position < input.size()) {
            const auto c = static_cast<unsigned char>(input[position++]);
            if (c == '"') return value;
            if (c < 32) bad();
            if (c != '\\') { value += static_cast<char>(c); continue; }
            if (position >= input.size()) bad();
            switch (input[position++]) {
            case '"': value += '"'; break; case '\\': value += '\\'; break; case '/': value += '/'; break;
            case 'b': value += '\b'; break; case 'f': value += '\f'; break; case 'n': value += '\n'; break;
            case 'r': value += '\r'; break; case 't': value += '\t'; break;
            case 'u': {
                auto cp = code();
                if (cp >= 0xd800 && cp <= 0xdbff) {
                    if (!take('\\') || !take('u')) bad();
                    const auto low = code(); if (low < 0xdc00 || low > 0xdfff) bad();
                    cp = 0x10000 + ((cp - 0xd800) << 10) + low - 0xdc00;
                } else if (cp >= 0xdc00 && cp <= 0xdfff) bad();
                utf8(value, cp); break;
            }
            default: bad();
            }
        }
        bad();
    }
    bool digit() const { return position < input.size() && input[position] >= '0' && input[position] <= '9'; }
    Json value(int depth) {
        if (depth > 16) bad();
        whitespace();
        Json result;
        if (take('{')) {
            if (depth >= 16) bad();
            result.kind = Json::Kind::Object; whitespace(); if (take('}')) return result;
            do {
                whitespace(); auto key = string(); whitespace(); if (!take(':')) bad();
                auto child = value(depth + 1); if (!result.object.emplace(key, std::move(child)).second) bad();
                whitespace(); if (take('}')) return result;
            } while (take(','));
            bad();
        }
        if (take('[')) {
            if (depth >= 16) bad();
            result.kind = Json::Kind::Array; whitespace(); if (take(']')) return result;
            do { result.array.push_back(value(depth + 1)); whitespace(); if (take(']')) return result; } while (take(','));
            bad();
        }
        if (position < input.size() && input[position] == '"') { result.kind = Json::Kind::String; result.text = string(); return result; }
        for (const auto literal : { std::string_view("true"), std::string_view("false"), std::string_view("null") }) {
            if (input.substr(position, literal.size()) == literal) { position += literal.size(); result.kind = literal == "null" ? Json::Kind::Null : Json::Kind::Boolean; result.text = literal; return result; }
        }
        result.kind = Json::Kind::Number;
        const auto begin = position; (void)take('-');
        if (!take('0')) { if (!digit() || input[position] == '0') bad(); while (digit()) ++position; }
        if (take('.')) { if (!digit()) bad(); while (digit()) ++position; }
        if (take('e') || take('E')) { if (!take('+')) (void)take('-'); if (!digit()) bad(); while (digit()) ++position; }
        result.text = input.substr(begin, position - begin); return result;
    }
public:
    explicit JsonParser(std::string_view text) : input(text) { }
    Json parse() {
        if (input.empty() || input.size() > 65536 || !MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, input.data(), static_cast<int>(input.size()), nullptr, 0)) bad();
        auto result = value(0); whitespace(); if (position != input.size() || result.kind != Json::Kind::Object) bad(); return result;
    }
};
}
