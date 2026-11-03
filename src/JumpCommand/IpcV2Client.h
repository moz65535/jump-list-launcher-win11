#pragma once
#include "IpcClient.h"
#include <array>
#include <vector>
#include <string_view>
#include <stdexcept>

namespace jump_command {
struct V2Timeouts {
    static constexpr unsigned connect = 1000, hello = 1000, header = 1000,
        payload = 2000, response = 2000, startup = 5000, poll = 100;
};
struct V2Names { std::wstring pipe, instance, gate; };
inline V2Names v2_names(const std::wstring& sid, unsigned session) {
    const auto scope = channel_prefix() + L"." + sid + L"." + std::to_wstring(session);
    return { L"\\\\.\\pipe\\" + scope + L".v2", L"Local\\" + scope + L".instance", L"Local\\" + scope + L".startup" };
}
inline bool canonical_guid(std::wstring_view value) {
    if (value.size() != 36) return false;
    bool nonzero = false;
    for (size_t i = 0; i < value.size(); ++i) {
        const auto c = value[i];
        if (i == 8 || i == 13 || i == 18 || i == 23) { if (c != L'-') return false; }
        else { if (!((c >= L'0' && c <= L'9') || (c >= L'a' && c <= L'f') || (c >= L'A' && c <= L'F'))) return false; if (c != L'0') nonzero = true; }
    }
    return nonzero;
}
inline std::array<unsigned char, 10> frame_header(unsigned length) {
    if (length == 0 || length > 65536) throw std::runtime_error("PayloadTooLarge");
    return { 'J', 'L', 'P', '2', 2, 0, static_cast<unsigned char>(length >> 24), static_cast<unsigned char>(length >> 16), static_cast<unsigned char>(length >> 8), static_cast<unsigned char>(length) };
}
inline unsigned frame_length(const std::array<unsigned char, 10>& header) {
    if (header[0] != 'J' || header[1] != 'L' || header[2] != 'P' || header[3] != '2' || header[4] != 2 || header[5] != 0) throw std::runtime_error("InvalidFrame");
    const auto size = (static_cast<unsigned>(header[6]) << 24) | (static_cast<unsigned>(header[7]) << 16) | (static_cast<unsigned>(header[8]) << 8) | header[9];
    if (size == 0 || size > 65536) throw std::runtime_error("PayloadTooLarge");
    return size;
}
ExitCode send_preferred(Command command, const std::wstring& itemId = {});
}
