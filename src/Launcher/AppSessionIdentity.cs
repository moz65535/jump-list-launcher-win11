using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Launcher;

// Identity primitives independent of the Dev communication transport.
internal static class AppSessionIdentity
{
    internal static string Sid { get { using var identity = WindowsIdentity.GetCurrent(); return identity.User!.Value; } }
    internal static int Session { get { using var process = Process.GetCurrentProcess(); return process.SessionId; } }
    internal static SecurityIdentifier LogonSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        GetTokenInformation(identity.AccessToken, 28, IntPtr.Zero, 0, out var size);
        if (size <= 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetTokenInformation(identity.AccessToken, 28, buffer, size, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var groups = Marshal.PtrToStructure<TokenGroupsOne>(buffer);
            if (groups.Count != 1 || (groups.Group.Attributes & 0xc0000000) != 0xc0000000)
                throw new InvalidOperationException("The current logon SID is unavailable.");
            return new SecurityIdentifier(groups.Group.Sid);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct SidAndAttributes { public IntPtr Sid; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct TokenGroupsOne { public uint Count; public SidAndAttributes Group; }
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int type, IntPtr data, int length, out int needed);
}
