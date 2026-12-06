namespace Launcher.AvaloniaApp;

internal static class ShellProfile
{
#if LAUNCHER_GENERAL && LAUNCHER_SHELL_DISABLED
#error Conflicting Launcher Shell build modes.
#endif

#if LAUNCHER_GENERAL
    internal const string AppId = "Moz.JumpListLauncher.Avalonia.General";
    internal const string IpcPrefix = AppId;
    internal const string ShortcutName = "JumpList Launcher Avalonia.lnk";
    internal const string SettingsDirectory = "JumpListLauncher.Avalonia.General";
    internal static string ModeName => "General Distribution";
#elif LAUNCHER_SHELL_DISABLED
    internal const string? AppId = null;
    internal const string IpcPrefix = "Moz.JumpListLauncher.Avalonia.Preview";
    internal const string SettingsDirectory = "JumpListLauncher.Avalonia.Dev";
    internal static string ModeName => "通常ビルド（Shell操作無効）";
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
