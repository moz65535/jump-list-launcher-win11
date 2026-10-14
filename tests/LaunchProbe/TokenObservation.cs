using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Launcher.Tests")]

namespace LaunchProbe;

internal sealed record TokenQueryError(string kind, string operation, int? win32Error, int? hResult, string? exceptionType);
internal sealed record TokenObservation(bool TokenElevationSucceeded, bool? IsElevated, TokenQueryError? TokenElevationError,
    bool AdministratorEnabledSucceeded, bool? IsAdministratorEnabled, TokenQueryError? AdministratorEnabledError);

internal static class TokenObserver
{
    internal static TokenObservation Read(Func<SafeAccessTokenHandle>? open = null,
        Func<SafeAccessTokenHandle, uint>? elevation = null,
        Func<SafeAccessTokenHandle, bool>? administrator = null)
    {
        try
        {
            using var token = (open ?? OpenSelfToken)();
            if (token is null || token.IsInvalid) throw new Win32Exception(6); // ERROR_INVALID_HANDLE
            var elevated = ReadValue(() => (elevation ?? ReadElevation)(token) != 0, "GetTokenInformation(TokenElevation)");
            var admin = ReadValue(() => (administrator ?? ReadAdministratorEnabled)(token), "GetTokenInformation(TokenGroups)");
            return new(elevated.Error is null, elevated.Value, elevated.Error, admin.Error is null, admin.Value, admin.Error);
        }
        catch (Exception error)
        {
            var detail = Error(error, "OpenProcessToken");
            return new(false, null, detail, false, null, detail);
        }
    }

    private static (bool? Value, TokenQueryError? Error) ReadValue(Func<bool> read, string operation)
    {
        try { return (read(), null); }
        catch (Exception error) { return (null, Error(error, operation)); }
    }

    private static TokenQueryError Error(Exception error, string operation) => error is Win32Exception native
        ? new("win32", operation, native.NativeErrorCode, null, null)
        : new("managed", operation, null, error.HResult, error.GetType().FullName);

    internal static SafeAccessTokenHandle OpenSelfToken()
    {
        // A pseudo-handle to this process only, never an arbitrary PID or thread token.
        if (OpenProcessToken(GetCurrentProcess(), 0x8, out var token)) return token; // TOKEN_QUERY
        var error = Marshal.GetLastPInvokeError();
        token?.Dispose();
        throw new Win32Exception(error);
    }

    private static uint ReadElevation(SafeAccessTokenHandle token)
    {
        if (!GetElevation(token, 20, out var elevated, sizeof(uint), out var length))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        if (length != sizeof(uint)) throw new InvalidDataException("Unexpected TOKEN_ELEVATION size.");
        return elevated;
    }

    private static bool ReadAdministratorEnabled(SafeAccessTokenHandle token)
    {
        var success = GetGroups(token, 2, IntPtr.Zero, 0, out var size);
        var error = Marshal.GetLastPInvokeError();
        if (!success && error != 122) throw new Win32Exception(error); // ERROR_INSUFFICIENT_BUFFER
        var offset = Marshal.OffsetOf<TokenGroupsHeader>(nameof(TokenGroupsHeader.First)).ToInt32();
        if (size < offset) throw new InvalidDataException("Unexpected TOKEN_GROUPS size.");
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetGroups(token, 2, buffer, size, out var length))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            var count = unchecked((uint)Marshal.ReadInt32(buffer));
            var entrySize = Marshal.SizeOf<SidAndAttributes>();
            if (length > size || length < offset || (long)offset + (long)count * entrySize > length)
                throw new InvalidDataException("Unexpected TOKEN_GROUPS layout.");
            var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            for (var index = 0u; index < count; index++)
            {
                var entry = Marshal.PtrToStructure<SidAndAttributes>(IntPtr.Add(buffer, checked(offset + (int)index * entrySize)));
                if (new SecurityIdentifier(entry.Sid).Equals(adminSid))
                    return (entry.Attributes & 0x4) != 0 && (entry.Attributes & 0x10) == 0; // ENABLED, not USE_FOR_DENY_ONLY
            }
            return false; // SID absent is a successful negative result, not a query failure.
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes { internal IntPtr Sid; internal uint Attributes; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TokenGroupsHeader { internal uint Count; internal SidAndAttributes First; }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", EntryPoint = "GetTokenInformation", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetElevation(SafeAccessTokenHandle token, int kind, out uint value, int size, out int length);
    [DllImport("advapi32.dll", EntryPoint = "GetTokenInformation", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGroups(SafeAccessTokenHandle token, int kind, IntPtr value, int size, out int length);
}
