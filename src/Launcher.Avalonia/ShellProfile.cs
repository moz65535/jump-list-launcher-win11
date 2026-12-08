namespace Launcher.AvaloniaApp;

internal static class ShellProfile
{

    internal const string AppId = "Moz.JumpListLauncher.Avalonia.General";
    internal const string IpcPrefix = AppId;
    internal const string ShortcutName = "JumpList Launcher Avalonia.lnk";
    internal const string SettingsDirectory = "JumpListLauncher.Avalonia.General";
    internal static string ModeName => "General Distribution";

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
