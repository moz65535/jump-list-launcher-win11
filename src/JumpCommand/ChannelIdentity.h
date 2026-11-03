#pragma once
#include <windows.h>
#include <filesystem>
#include <string>
#include <stdexcept>
#include <algorithm>
#include <cwctype>
#include "ChannelIdentity.g.h"

namespace jump_command {
inline std::wstring channel_env(const wchar_t* key) {
    const auto size = GetEnvironmentVariableW(key, nullptr, 0);
    if (!size) return {};
    std::wstring text(size, L'\0');
    if (!GetEnvironmentVariableW(key, text.data(), size)) throw std::runtime_error("Environment read failed");
    text.resize(size - 1); return text;
}
inline std::wstring channel_test_scope() {
    auto value = channel_env(L"JUMPLIST_LAUNCHER_TEST_SCOPE");
    if (value.empty()) return {};
    if (value.size() != 32 || !std::all_of(value.begin(), value.end(), [](wchar_t c) {
        return (c >= L'0' && c <= L'9') || (c >= L'a' && c <= L'f') || (c >= L'A' && c <= L'F');
    })) throw std::runtime_error("Invalid test scope");
    std::transform(value.begin(), value.end(), value.begin(), [](wchar_t c) { return static_cast<wchar_t>(std::towlower(c)); });
    return value;
}
inline std::wstring channel_prefix() {
    const auto scope = channel_test_scope();
    return std::wstring(JLL_PREFIX) + (scope.empty() ? L"" : L".test-" + scope);
}
inline std::filesystem::path channel_data_directory() {
    const auto scope = channel_test_scope();
    if (!scope.empty()) {
        wchar_t temporary[MAX_PATH + 1]{};
        const auto length = GetTempPathW(MAX_PATH + 1, temporary);
        if (!length || length > MAX_PATH) throw std::runtime_error("Temp path unavailable");
        return std::filesystem::path(temporary) / L"JumpListLauncher-Channels" / scope / JLL_CHANNEL;
    }
    const auto local = channel_env(L"LOCALAPPDATA");
    if (local.empty()) throw std::runtime_error("LOCALAPPDATA unavailable");
    const auto value = channel_env(JLL_OVERRIDE);
    const bool dev = std::wstring(JLL_CHANNEL) == L"Dev";
    auto target = value.empty() ? std::filesystem::path(local) / JLL_PREFIX : std::filesystem::path(value);
    if (!target.is_absolute()) throw std::runtime_error("Data override must be absolute");
    if (dev && !value.empty()) target /= L"Dev";
    const auto other = (std::filesystem::path(local) / (dev ? L"JumpListLauncher" : L"JumpListLauncher.Dev")).lexically_normal();
    for (auto current = target.lexically_normal(); !current.empty(); ) {
        if (_wcsicmp(current.c_str(), other.c_str()) == 0) throw std::runtime_error("Cross-channel override denied");
        const auto attributes = GetFileAttributesW(current.c_str());
        if (attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_REPARSE_POINT)) throw std::runtime_error("Reparse point denied");
        const auto parent = current.parent_path(); if (parent == current) break; current = parent;
    }
    return target;
}
}
