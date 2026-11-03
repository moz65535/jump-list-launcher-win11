namespace Launcher;

public enum TargetType { Executable, Shortcut, InternetShortcut, Uri, Folder, KnownFolder, ShellItem }
public enum LaunchWindowState { Normal, Minimized, Maximized }
public enum ShortcutMode { Reference, Import }
public enum IconMode { Auto, File, Resource }
public enum CloseBehavior { Exit, Minimize }
public enum LogLevel { Error, Information, Debug }

public sealed record IconSettings
{
    public IconMode Mode { get; init; } = IconMode.Auto;
    public string? Path { get; init; }
    public int ResourceIndex { get; init; }
}

public sealed record LauncherItem
{
    public required Guid Id { get; init; }
    public required Guid GroupId { get; init; }
    public required int Order { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public bool Enabled { get; init; } = true;
    public required TargetType TargetType { get; init; }
    public required string Target { get; init; }
    public string Arguments { get; init; } = "";
    public string? WorkingDirectory { get; init; }
    public bool RunAsAdministrator { get; init; }
    public LaunchWindowState WindowState { get; init; } = LaunchWindowState.Normal;
    public IconSettings Icon { get; init; } = new();
    // Provisional default; import/reference resolution belongs to M3-C.
    public ShortcutMode ShortcutMode { get; init; } = ShortcutMode.Reference;
    public string? SourceShortcutPath { get; init; }
}

public sealed record LauncherGroup
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required int Order { get; init; }
    public bool Enabled { get; init; } = true;
}

public sealed record AppSettings
{
#if JLL_DEV_NAV_ASM
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    [System.Text.Json.Serialization.JsonConverter(typeof(DevTransportSettingConverter))]
    public string? DevJumpListTransport { get; init; }
#endif
    public bool StartAtSignIn { get; init; }
    public bool StartMinimized { get; init; }
    public CloseBehavior CloseBehavior { get; init; } = CloseBehavior.Exit;
    public bool ShowGroupName { get; init; } = true;
    public bool ShowNavigationTasks { get; init; } = true;
    public bool WrapGroupNavigation { get; init; } = true;
    public bool LoggingEnabled { get; init; } = true;
    public LogLevel LogLevel { get; init; } = LogLevel.Information;
}

public sealed record LauncherSettings
{
    public const int CurrentSchemaVersion = 1;
    public required int SchemaVersion { get; init; }
    public required IReadOnlyList<LauncherGroup> Groups { get; init; }
    public required IReadOnlyList<LauncherItem> Items { get; init; }
    public required Guid ActiveGroupId { get; init; }
    public required AppSettings AppSettings { get; init; }
}
