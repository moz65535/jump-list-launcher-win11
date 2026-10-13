using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Launcher;

public static class IpcClientIdentity
{
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        out int information, int size, out int required);

    public static bool Matches(string sid, int session, string expectedSid, int expectedSession) =>
        sid == expectedSid && session == expectedSession;

    public static void Verify(NamedPipeServerStream pipe, string expectedSid, int expectedSession)
    {
        var valid = false;
        // Uses the token of the last pipe writer; no PID lookup or PID reuse window.
        pipe.RunAsClient(() =>
        {
            using var identity = WindowsIdentity.GetCurrent(true)
                ?? throw new UnauthorizedAccessException("Client identification token unavailable.");
            if (!GetTokenInformation(identity.AccessToken, 12, out var session, sizeof(int), out _))
                throw new Win32Exception(Marshal.GetLastWin32Error()); // TokenSessionId
            valid = Matches(identity.User!.Value, session, expectedSid, expectedSession);
        });
        if (!valid) throw new UnauthorizedAccessException("Client user or session mismatch.");
    }
}
