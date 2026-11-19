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

    internal static bool IsSupported(string? parsingName) =>
        parsingName is { Length: 40 } && parsingName.StartsWith("::", StringComparison.Ordinal) &&
        Guid.TryParseExact(parsingName.AsSpan(2), "B", out var id) && Roots.Contains(id);
}
