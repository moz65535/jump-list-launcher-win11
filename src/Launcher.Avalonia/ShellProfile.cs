namespace Launcher.AvaloniaApp;

internal static class ShellProfile
{
#if LAUNCHER_GENERAL_SHELL_TEST_DELETE && !LAUNCHER_GENERAL_SHELL_TEST
#error Delete validation is only available in GeneralShellTest.
#endif
#if (LAUNCHER_DEVELOPMENT_VM && LAUNCHER_GENERAL) || (LAUNCHER_DEVELOPMENT_VM && LAUNCHER_SHELL_DISABLED) || (LAUNCHER_GENERAL && LAUNCHER_SHELL_DISABLED) || (LAUNCHER_GENERAL_SHELL_TEST && !LAUNCHER_GENERAL)
#error Conflicting Launcher Shell build modes.
#endif

#if LAUNCHER_DEVELOPMENT_VM
    internal const string AppId = "Moz.JumpListLauncher.Avalonia.App02";
    internal const string IpcPrefix = AppId;
    internal const string SettingsDirectory = "JumpListLauncher.Avalonia.Dev";
    internal static string ModeName => "Development VM";
    internal static bool RequestsVmShell(string[] args) => args is ["--shell-vm"];
#elif LAUNCHER_GENERAL
    internal const string AppId = "Moz.JumpListLauncher.Avalonia.General";
    internal const string IpcPrefix = AppId;
    internal const string ShortcutName = "JumpList Launcher Avalonia.lnk";
    internal const string SettingsDirectory = "JumpListLauncher.Avalonia.General";
#if LAUNCHER_GENERAL_SHELL_TEST
#if LAUNCHER_GENERAL_SHELL_TEST_DELETE
    internal static string ModeName => "GeneralShellTest（隔離・削除検証専用）";
#else
    internal static string ModeName => "GeneralShellTest（隔離試験専用）";
#endif
#else
    internal static string ModeName => "General Distribution";
#endif
    internal static bool RequestsVmShell(string[] args) => false;
#elif LAUNCHER_SHELL_DISABLED
    internal const string? AppId = null;
    internal const string IpcPrefix = "Moz.JumpListLauncher.Avalonia.Preview";
    internal const string SettingsDirectory = "JumpListLauncher.Avalonia.Dev";
    internal static string ModeName => "通常ビルド（Shell操作無効）";
    internal static bool RequestsVmShell(string[] args) => false;
#else
#error Missing Launcher Shell build mode.
#endif

    internal static string DirectScope(string profile, string sid)
    {
        string identity = "direct-v1|" + IpcPrefix + "|" + profile + "|" + sid;
        byte[] digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity));
        return Convert.ToHexString(digest)[..32].ToLowerInvariant();
    }

    internal static string? ParseCommand(string[] args) => args switch
    {
        [] or ["--activate"] => "activate",
        ["--next"] => "next",
        ["--previous"] => "previous",
        ["--run-item", var value] when Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty => "run-item " + id.ToString("N"),
        _ => null
    };
}
