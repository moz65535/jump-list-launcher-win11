using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;

namespace Launcher.AvaloniaApp;

internal static class GeneralShellSetup
{

    internal static bool MatchesAppId(string? observed) => string.Equals(observed, ShellProfile.AppId, StringComparison.Ordinal);

    internal static bool IsGeneralUser() => IsInteractiveUser();

    internal static bool IsInteractiveUser()
    {
        // Reject a thread impersonation token. Use the process token and its elevation state.
        using var impersonation = WindowsIdentity.GetCurrent(ifImpersonating: true);
        if (impersonation is not null) return false;
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        const int tokenElevation = 20;
        bool? elevated = GetTokenInformation(identity.AccessToken, tokenElevation, out int value, sizeof(int), out int size)
            && size == sizeof(int) ? value != 0 : null;
        return !string.IsNullOrWhiteSpace(identity.User?.Value) &&
            Environment.UserInteractive && process.SessionId > 0 && elevated == false;
    }

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass,
        out int value, int size, out int returned);

    internal static bool IsReadFailure(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException or Win32Exception;
}
