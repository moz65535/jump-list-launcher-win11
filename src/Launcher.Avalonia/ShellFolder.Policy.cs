namespace Launcher.AvaloniaApp;

internal static partial class ShellFolder
{
    // Restrict persistence and execution to the supported namespace roots. No subpaths, verbs or arguments.
    private static readonly HashSet<Guid> Roots =
    [
        new("20D04FE0-3AEA-1069-A2D8-08002B30309D"), // This PC
        new("645FF040-5081-101B-9F08-00AA002F954E"), // Recycle Bin
        new("26EE0668-A00A-44D7-9371-BEB064C98683"), // Control Panel
        new("21EC2020-3AEA-1069-A2DD-08002B30309D"), // All Control Panel Items
        new("F02C1A0D-BE21-4350-88B0-7367FC96EF3C"), // Network
        new("031E4825-7B94-4DC3-B131-E946B44C8DD5"), // Libraries
        new("F874310E-B6B7-47DC-BC84-B9E6B38F5903"), // Home
        new("679F85CB-0220-4080-B29B-5540CC05AAB6"), // Quick Access (Explorer version dependent)
        new("E88865EA-0E1C-4E20-9AA6-EDCD0212C87C"), // Gallery
    ];

    // AUMIDs are opaque, including known-folder GUIDs followed by a relative path.
    // Reject input that can change the scope of the AppsFolder parsing request.
    internal static bool IsValidAppId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.AsSpan().Trim().Length == id.Length &&
        !id.Any(char.IsControl) && id.IndexOfAny([':', '/', '"', '<', '>', '|', '*', '?']) < 0 &&
        id.Split('\\').All(part => !string.IsNullOrWhiteSpace(part) && part is not "." and not "..");

    // AppsFolder exposes the AUMID as the desktop-absolute parsing name in the
    // supported namespace. This lets launch verify both values from the saved ID.
    internal static bool MatchesAppIdentity(string? expected, string? parsingName, string? appId) =>
        IsValidAppId(expected) && string.Equals(expected, parsingName, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(expected, appId, StringComparison.OrdinalIgnoreCase);

    internal static bool IsSupported(string? parsingName) =>
        parsingName is { Length: 40 } && parsingName.StartsWith("::", StringComparison.Ordinal) &&
        Guid.TryParseExact(parsingName.AsSpan(2), "B", out var id) && Roots.Contains(id);
}
