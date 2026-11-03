using System.IO;

namespace Launcher;

public enum DevLinkMode { Masm, Direct }

public sealed class DevTaskTargets
{
    public const string SelectorVariable = "JLL_DEV_JUMPLIST_TRANSPORT";
    public DevLinkMode Mode { get; }
    public string? LauncherImage { get; }
    private DevTaskTargets(DevLinkMode mode, string? image) { Mode = mode; LauncherImage = image; }
    public static DevLinkMode ParseMode(string? value) => value switch
    {
        null or "Masm" => DevLinkMode.Masm,
        "LauncherDirect" => DevLinkMode.Direct,
        _ => throw new ArgumentException("Invalid Dev transport selector.", nameof(value))
    };
    // Only recognized overrides take precedence over the saved Dev setting.
    public static DevLinkMode ResolveMode(string? processOverride, string? saved) =>
        (processOverride is "Masm" or "LauncherDirect" ? processOverride : saved) == "LauncherDirect"
            ? DevLinkMode.Direct : DevLinkMode.Masm;

    public static string SettingValue(DevLinkMode mode) => mode switch
    {
        DevLinkMode.Masm => "Masm",
        DevLinkMode.Direct => "LauncherDirect",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static DevTaskTargets Create(DevLinkMode mode, string? image)
    {
        if (mode == DevLinkMode.Masm) return new(mode, null);
        if (mode != DevLinkMode.Direct || string.IsNullOrEmpty(image) || !Path.IsPathFullyQualified(image) ||
            image.StartsWith("\\\\", StringComparison.Ordinal) || !string.Equals(Path.GetExtension(image), ".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Direct mode requires the local running apphost image.", nameof(image));
        var path = Path.GetFullPath(image);
        // Metadata only, after the owner is running. Never resolve aliases to another target.
        for (var part = new FileInfo(path) as FileSystemInfo; part is not null;
             part = part is FileInfo f ? f.Directory : ((DirectoryInfo)part).Parent)
            if (part.Exists && (part.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Direct mode does not support reparse image paths.", nameof(image));
        return new(mode, path);
    }
}

public sealed class DevTransportSettingConverter : System.Text.Json.Serialization.JsonConverter<string>
{
    public override string? Read(ref System.Text.Json.Utf8JsonReader reader, Type type,
        System.Text.Json.JsonSerializerOptions options)
    {
        if (reader.TokenType == System.Text.Json.JsonTokenType.String) return reader.GetString();
        reader.Skip();
        return null;
    }

    public override void Write(System.Text.Json.Utf8JsonWriter writer, string value,
        System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value);
}
