#pragma once
#include <string>
#include <cstdint>
#include "CommandLine.h"
#include "ChannelIdentity.h"

namespace jump_command {
enum class ExitCode : int {
    Success = 0, InvalidArguments = 2, ServerUnavailable = 3,
    Timeout = 4, Rejected = 5, CommunicationError = 6
};
std::wstring pipe_name();
bool pipe_owner_is_current_user(void* handle);
ExitCode send_command(Command command, const std::wstring& path, std::int64_t started_ticks = 0);
}
