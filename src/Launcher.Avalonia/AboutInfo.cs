using Avalonia.Media;

namespace Launcher.AvaloniaApp;

internal sealed record AboutInfo(string ProductName, string Version, string Platform,
    string Copyright, IImage Icon, Uri Repository, string License);
