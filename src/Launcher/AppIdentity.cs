using System.Runtime.InteropServices;

namespace Launcher;

public static class AppIdentity
{
    // Stable across versions. A pinned shortcut must use this exact ID.
    public const string Id = "JumpListLauncher.Win11";

    public static void SetCurrentProcess(Action<string> log)
    {
        var result = SetCurrentProcessExplicitAppUserModelID(Id);
        log($"AppUserModelID={Id} HRESULT=0x{result:X8}");
        Marshal.ThrowExceptionForHR(result);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}
