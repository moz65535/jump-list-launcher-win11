namespace Launcher;

public sealed record SettingsError(string Path, string Code, string Message);

public static class SettingsValidation
{
    public const int MaximumBytes = 4 * 1024 * 1024;
    public const int MaximumGroups = 1000;
    public const int MaximumItems = 10000;
    public const int MaximumTextLength = 32768;

    public static IReadOnlyList<SettingsError> Validate(LauncherSettings settings)
    {
        var errors = new List<SettingsError>();
        void Error(string path, string message) => errors.Add(new(path, "InvalidData", message));
        void Text(string path, string? value, bool required = false)
        {
            if (required && string.IsNullOrWhiteSpace(value)) Error(path, "A nonblank value is required.");
            if (value?.Length > MaximumTextLength) Error(path, "Text exceeds the size limit.");
        }
        void Known<T>(string path, T value) where T : struct, Enum
        { if (!Enum.IsDefined(value)) Error(path, "Unknown enum value."); }
        if (settings.SchemaVersion != LauncherSettings.CurrentSchemaVersion)
            errors.Add(new("$.schemaVersion", "UnsupportedVersion", "Only schema version 1 is supported."));
        if (settings.Groups is null) Error("$.groups", "Groups cannot be null.");
        if (settings.Items is null) Error("$.items", "Items cannot be null.");
        var groups = settings.Groups ?? [];
        var items = settings.Items ?? [];
        if (groups.Count is 0 or > MaximumGroups) Error("$.groups", "Group count is outside the supported range.");
        if (items.Count > MaximumItems) Error("$.items", "Item count exceeds the limit.");
        var groupIds = new HashSet<Guid>();
        for (var i = 0; i < groups.Count; i++)
        {
            var path = $"$.groups[{i}]";
            var group = groups[i];
            if (group is null) { Error(path, "Group cannot be null."); continue; }
            if (group.Id == Guid.Empty || !groupIds.Add(group.Id)) Error(path + ".id", "Empty or duplicate group ID.");
            Text(path + ".name", group.Name, true);
            if (group.Order < 0) Error(path + ".order", "Order must be nonnegative.");
        }
        if (settings.ActiveGroupId == Guid.Empty || !groups.Any(g => g is not null && g.Id == settings.ActiveGroupId && g.Enabled))
            Error("$.activeGroupId", "Active group must exist and be enabled.");
        var itemIds = new HashSet<Guid>();
        for (var i = 0; i < items.Count; i++)
        {
            var path = $"$.items[{i}]";
            var item = items[i];
            if (item is null) { Error(path, "Item cannot be null."); continue; }
            if (item.Id == Guid.Empty || !itemIds.Add(item.Id)) Error(path + ".id", "Empty or duplicate item ID.");
            if (!groupIds.Contains(item.GroupId)) Error(path + ".groupId", "Referenced group does not exist.");
            if (item.Order < 0) Error(path + ".order", "Order must be nonnegative.");
            Text(path + ".name", item.Name, true);
            Text(path + ".target", item.Target, true);
            Text(path + ".arguments", item.Arguments);
            if (item.Arguments is null) Error(path + ".arguments", "Use an empty string for no arguments, not null.");
            Text(path + ".description", item.Description);
            Text(path + ".workingDirectory", item.WorkingDirectory);
            Text(path + ".sourceShortcutPath", item.SourceShortcutPath);
            Known(path + ".targetType", item.TargetType);
            Known(path + ".windowState", item.WindowState);
            Known(path + ".shortcutMode", item.ShortcutMode);
            if (item.Icon is null) Error(path + ".icon", "Icon cannot be null.");
            else
            {
                Known(path + ".icon.mode", item.Icon.Mode);
                Text(path + ".icon.path", item.Icon.Path, item.Icon.Mode is IconMode.File or IconMode.Resource);
                // Negative resource indexes are valid Win32 resource identifiers.
            }
        }
        if (settings.AppSettings is null) Error("$.appSettings", "App settings cannot be null.");
        else
        {
            Known("$.appSettings.closeBehavior", settings.AppSettings.CloseBehavior);
            Known("$.appSettings.logLevel", settings.AppSettings.LogLevel);
        }
        return errors.AsReadOnly();
    }

    public static void EnsureValid(LauncherSettings settings)
    {
        var errors = Validate(settings);
        if (errors.Count != 0) throw new ArgumentException(string.Join("; ", errors.Select(e => $"{e.Path}: {e.Message}")), nameof(settings));
    }
}
