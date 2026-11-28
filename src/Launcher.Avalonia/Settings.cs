#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST && !LAUNCHER_DEPLOYMENT_TOOL
using System.Security.Cryptography;
#endif
using System.Text.Json;
using System.Text.Json.Serialization;
namespace Launcher.AvaloniaApp;

[JsonConverter(typeof(JsonStringEnumConverter<LauncherDisplayMode>))]
public enum LauncherDisplayMode { Tasks, CustomCategory, MultipleCategories }

[JsonConverter(typeof(JsonStringEnumConverter<JumpListItemVisibility>))]
public enum JumpListItemVisibility { Visible, Excluded, RestorePending }

[JsonConverter(typeof(LauncherThemeConverter))]
public enum LauncherTheme { System, Light, Dark }

internal sealed class LauncherThemeConverter : JsonConverter<LauncherTheme>
{
    public override LauncherTheme Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            reader.Skip();
            return LauncherTheme.System;
        }

        return reader.GetString() switch
        {
            nameof(LauncherTheme.Light) => LauncherTheme.Light,
            nameof(LauncherTheme.Dark) => LauncherTheme.Dark,
            _ => LauncherTheme.System
        };
    }

    public override void Write(Utf8JsonWriter writer, LauncherTheme value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

public sealed record ItemIcon(string Path, int Index = 0);

public sealed class Item
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Kind { get; set; } = "Task";
    public string Name { get; set; } = "";
    public string Target { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ShellParsingName { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AppsFolderAumid { get; set; }
    internal bool IsShellItem => ShellParsingName is not null || AppsFolderAumid is not null;
    public string Arguments { get; set; } = "";
    public string WorkingDirectory { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RunAsAdministrator { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ItemIcon? CustomIcon { get; set; }
    public int Order { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JumpListItemVisibility JumpListVisibility { get; set; }
    public override string ToString() => Kind == "Separator" ? "──────── 区切り線 ────────" : JumpListVisibility switch
    {
        JumpListItemVisibility.Excluded => Name + "（JumpListから除外）",
        JumpListItemVisibility.RestorePending => Name + "（JumpListへの再表示保留）",
        _ => Name
    };
}

public sealed class Group
{
    public Group() { }
    internal Group(string name) { Name = CategoryDisplayName = name; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string CategoryDisplayName { get; set; } = "";
    public int Order { get; set; }
    public List<Item> Items { get; set; } = [];
    public override string ToString() => Name;
}

public sealed class CategorySet
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public List<Guid> GroupIds { get; set; } = [];
    public override string ToString() => Name;
}

internal static class LauncherNames
{
    internal static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;

    internal static string NextAvailable(string baseName, IEnumerable<string> names)
    {
        var used = names.Select(name => name.Trim()).ToHashSet(Comparer);
        var candidate = baseName;
        for (int number = 2; used.Contains(candidate); number++)
            candidate = FormattableString.Invariant($"{baseName} ({number})");
        return candidate;
    }

    internal static bool Conflicts(string candidate, IEnumerable<string> otherNames, string? currentName = null)
    {
        candidate = candidate.Trim();
        // Allow re-confirming an unchanged legacy name while other conflicts are repaired.
        return candidate != currentName?.Trim() && otherNames.Any(name => Comparer.Equals(candidate, name.Trim()));
    }
}

internal sealed class CategorySetDraft
{
    internal List<CategorySet> Sets { get; }
    internal Guid? SelectedId { get; set; }
    internal IReadOnlyDictionary<Guid, HashSet<Guid>> OriginalMembership { get; }

    internal CategorySetDraft(Settings settings)
    {
        OriginalMembership = settings.CategorySets.ToDictionary(set => set.Id, set => set.GroupIds.ToHashSet());
        Sets = settings.CategorySets.Select(set => new CategorySet
        {
            Id = set.Id, Name = set.Name, GroupIds = [.. set.GroupIds]
        }).ToList();
        SelectedId = Sets.Any(set => set.Id == settings.SelectedCategorySetId)
            ? settings.SelectedCategorySetId : Sets.FirstOrDefault()?.Id;
    }

    internal void Remove(CategorySet set)
    {
        Sets.Remove(set);
        if (SelectedId == set.Id) SelectedId = Sets.FirstOrDefault()?.Id;
    }

    // The persisted selection is a preference. Shell publication may later track
    // its last successful set independently, alongside the existing apply result.
    internal bool TrySave(Settings settings, Func<bool> save)
    {
        var previousSets = settings.CategorySets;
        var previousSelection = settings.SelectedCategorySetId;
        bool saved = false;
        settings.CategorySets = Sets;
        settings.SelectedCategorySetId = SelectedId;
        try
        {
            saved = save();
            return saved;
        }
        finally
        {
            if (!saved)
            {
                settings.CategorySets = previousSets;
                settings.SelectedCategorySetId = previousSelection;
            }
        }
    }
}

public sealed class Settings
{
    private LauncherDisplayMode displayMode;
    private bool trackRemovals;
    public List<Group> Groups { get; set; } = [];
    public Guid? SelectedGroupId { get; set; }
    public List<CategorySet> CategorySets { get; set; } = [];
    public Guid? SelectedCategorySetId { get; set; }
    public LauncherTheme Theme { get; set; }

    // null = not stored (use the defaults); an empty list is an intentional empty palette.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? EmojiPalette { get; set; }

    [JsonIgnore]
    internal IReadOnlyList<string> EffectiveEmojiPalette => EmojiPalette ?? [.. AvaloniaApp.EmojiPalette.Defaults];

    [JsonIgnore]
    internal CategorySet? SelectedCategorySet =>
        CategorySets.FirstOrDefault(set => set.Id == SelectedCategorySetId) ?? CategorySets.FirstOrDefault();

    internal Guid? GetAdjacentCategorySetId(int direction)
    {
        var sets = CategorySets;
        if (sets.Count == 0) return null;
        int index = sets.FindIndex(set => set.Id == SelectedCategorySetId);
        if (index == -1) return sets[0].Id;
        int next = direction < 0
            ? (index == 0 ? sets.Count - 1 : index - 1)
            : (index == sets.Count - 1 ? 0 : index + 1);
        return sets[next].Id;
    }

    internal void NormalizeCategorySets()
    {
        if (CategorySets is null ||
            CategorySets.Any(set => set is null || set.Id == Guid.Empty ||
                string.IsNullOrWhiteSpace(set.Name) || set.GroupIds is null) ||
            CategorySets.Select(set => set.Id).Distinct().Count() != CategorySets.Count)
            throw new InvalidDataException("セット設定の構造が不正です。");

        var knownGroupIds = Groups.Select(group => group.Id).ToHashSet();
        foreach (var set in CategorySets)
        {
            var seen = new HashSet<Guid>();
            set.GroupIds.RemoveAll(id => !knownGroupIds.Contains(id) || !seen.Add(id));
        }
        SelectedCategorySetId = SelectedCategorySet?.Id;
    }

    public LauncherDisplayMode DisplayMode
    {
        get => displayMode;
        set
        {
            displayMode = value;
            if (value != LauncherDisplayMode.Tasks) trackRemovals = true;
        }
    }
    public bool RemovedDestinationTrackingEnabled
    {
        get => trackRemovals;
        set => trackRemovals |= value;
    }

    internal bool TryChangeDisplayMode(LauncherDisplayMode mode, Func<bool> save)
    {
        var previousMode = displayMode;
        bool previousTracking = trackRemovals;
        bool saved = false;
        DisplayMode = mode;
        try
        {
            saved = save();
            return saved;
        }
        finally
        {
            if (!saved)
            {
                displayMode = previousMode;
                trackRemovals = previousTracking;
            }
        }
    }

    internal void SaveTheme(LauncherTheme theme, Action save)
    {
        var previous = Theme;
        Theme = theme;
        bool saved = false;
        try
        {
            save();
            saved = true;
        }
        finally
        {
            if (!saved) Theme = previous;
        }
    }
}
internal sealed class SettingsStore(string path)
{
    internal string DirectoryPath => Path.GetDirectoryName(Path.GetFullPath(path))!;

    internal static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ShellProfile.SettingsDirectory, "settings.json");
#if LAUNCHER_GENERAL
    private string? loadedRevision;
    internal string Revision => loadedRevision ?? "";
#if !LAUNCHER_GENERAL_SHELL_TEST && !LAUNCHER_DEPLOYMENT_TOOL
    internal Settings LoadForShell()
    {
        var (settings, revision) = ReadSnapshot();
        RequireRevision(revision, Revision);
        return settings;
    }

    internal void RequireRevision(string revision) => RequireRevision(ReadSnapshot().Revision, revision);

    private (Settings Settings, string Revision) ReadSnapshot()
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("設定ファイルが再解析ポイントです。");

        // A reader sees one complete version even when another session replaces the file.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        string revision = Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length))));
        buffer.Position = 0;
        using var reader = new StreamReader(buffer);
        return (Parse(reader.ReadToEnd()), revision);
    }
#else
    internal Settings LoadForShell()
    {
        using var lease = new GeneralFileLease();
        var observed = lease.Hold(path);
        RequireRevision(observed.ContentHash!, Revision);
        return LoadExisting();
    }

    internal void RequireRevision(string revision) =>
        RequireRevision(GeneralShellSetup.ReadIdentity(path, directory: false).ContentHash!, revision);
#endif
    private static void RequireRevision(string observed, string revision)
    {
        if (observed != revision)
            throw new IOException("設定が別のセッションで変更されました。アプリを開き直してください。");
    }
#endif
    internal Settings LoadExisting()
    {
#if LAUNCHER_GENERAL
#if !LAUNCHER_GENERAL_SHELL_TEST && !LAUNCHER_DEPLOYMENT_TOOL
        return ReadSnapshot().Settings;
#else
        return Parse(File.ReadAllText(path));
#endif
#else
        if (!File.Exists(path)) throw new FileNotFoundException("保存済み設定が見つかりません。", path);
        return Load();
#endif
    }
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
#if LAUNCHER_GENERAL
        AllowDuplicateProperties = false,
#endif
    };
    internal Settings Load()
    {
#if LAUNCHER_GENERAL
#if !LAUNCHER_GENERAL_SHELL_TEST && !LAUNCHER_DEPLOYMENT_TOOL
        try
        {
            var (settings, revision) = ReadSnapshot();
            loadedRevision = revision;
            return settings;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            loadedRevision = null;
            return Initial();
        }
#else
        try
        {
            using var lease = new GeneralFileLease();
            var identity = lease.Hold(path);
            var result = LoadExisting();
            loadedRevision = identity.ContentHash;
            return result;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            loadedRevision = null;
            return Initial();
        }
        catch (System.ComponentModel.Win32Exception ex) { throw new IOException("設定ファイルを照合できません。", ex); }
#endif
#else
        if (!File.Exists(path)) return Initial();
        return Parse(File.ReadAllText(path));
#endif
    }
    private static Settings Parse(string json)
    {
        var result = JsonSerializer.Deserialize<Settings>(json, Options) ?? throw new InvalidDataException("設定が空です。");
        if (!Enum.IsDefined(result.DisplayMode) || result.Groups is null ||
            result.Groups.Any(g => g is null || g.Id == Guid.Empty || string.IsNullOrWhiteSpace(g.Name) || g.Items is null ||
            g.Items.Any(i => i is null || i.Id == Guid.Empty || !Enum.IsDefined(i.JumpListVisibility) || (i.Kind != "Task" && i.Kind != "Separator") ||
                (i.ShellParsingName is not null && (i.Kind != "Task" || !ShellFolder.IsSupported(i.ShellParsingName) ||
                    i.Target != "" || i.Arguments != "" || i.WorkingDirectory != "")) ||
                (i.AppsFolderAumid is not null && (i.Kind != "Task" || !ShellFolder.IsValidAppId(i.AppsFolderAumid) ||
                    i.ShellParsingName is not null || i.Target != "" || i.Arguments != "" || i.WorkingDirectory != "" ||
                    i.RunAsAdministrator)) ||
                (i.Kind == "Task" && (string.IsNullOrWhiteSpace(i.Name) || i.Arguments is null || i.WorkingDirectory is null ||
                    (!i.IsShellItem && string.IsNullOrWhiteSpace(i.Target))))) ||
            g.Items.Select(i => i.Id).Distinct().Count() != g.Items.Count) ||
            result.Groups.Select(g => g.Id).Distinct().Count() != result.Groups.Count)
            throw new InvalidDataException("設定の構造が不正です。");
        if (result.EmojiPalette?.Any(entry => string.IsNullOrWhiteSpace(entry) || entry.Any(char.IsWhiteSpace)) == true)
            throw new InvalidDataException("絵文字・記号パレットの構造が不正です。");
        result.NormalizeCategorySets();
        foreach (var group in result.Groups)
        {
            if (string.IsNullOrWhiteSpace(group.CategoryDisplayName)) group.CategoryDisplayName = group.Name;
        }
        if (result.Groups.SelectMany(g => g.Items).Any(i => i.JumpListVisibility != JumpListItemVisibility.Visible))
            result.RemovedDestinationTrackingEnabled = true;
        return result;
    }
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST && !LAUNCHER_DEPLOYMENT_TOOL
    // Keep the caller's edits in memory when the interlock or a sharing conflict prevents saving.
    internal string? SaveOrDefer(Settings settings)
    {
        const int sharingViolation = unchecked((int)0x80070020);
        try
        {
            Save(settings);
            return null;
        }
        catch (IOException ex) when (ex.InnerException is ShellRefusedException
            { Reason: ShellRefusal.ExistingOperationPending } || ex.HResult == sharingViolation)
        {
            return ex.Message;
        }
    }
#endif

    internal void Save(Settings settings)
    {
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST && !LAUNCHER_DEPLOYMENT_TOOL
        var state = new GeneralShellState(path);
        try
        {
            state.WithUserMutex(() =>
            {
                state.RequireNoPendingOperation();
                SaveCore(settings);
                return true;
            });
        }
        catch (ShellRefusedException ex) { throw new IOException(ex.Message, ex); }
#else
        SaveCore(settings);
#endif
    }

    private void SaveCore(Settings settings)
    {
        string directory = Path.GetDirectoryName(path)!;
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST && !LAUNCHER_DEPLOYMENT_TOOL
        Directory.CreateDirectory(directory);
        string? observed;
        try { observed = ReadSnapshot().Revision; }
        catch (FileNotFoundException) { observed = null; }
        RequireRevision(observed ?? "", Revision);
#elif LAUNCHER_DEPLOYMENT_TOOL
        using var lease = new GeneralFileLease();
        try { lease.AcquireOperation(path); GeneralFileLease.RequireNoDeployment(path); }
        catch (ShellRefusedException ex) { throw new IOException(ex.Message, ex); }
        string journal = Path.Combine(GeneralFileLease.StateDirectory(path), "shell-operation.json");
        try
        {
            File.GetAttributes(journal);
            throw new IOException("未完了の Shell 操作があるため、設定の保存を停止しました。");
        }
        catch (FileNotFoundException) { }
        string? observed;
        try { observed = lease.Hold(path).ContentHash; }
        catch (FileNotFoundException) { observed = null; }
        catch (System.ComponentModel.Win32Exception ex) { throw new IOException("設定ファイルを照合できません。", ex); }
        RequireRevision(observed ?? "", Revision);
#else
        Directory.CreateDirectory(directory);
#endif
        string temp = Path.Combine(directory, ".settings-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(stream, settings, Options);
                stream.Flush(true);
            }
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST && !LAUNCHER_DEPLOYMENT_TOOL
            string revision = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(temp)));
            if (observed is not null) File.Replace(temp, path, null); else File.Move(temp, path);
            loadedRevision = revision;
#elif LAUNCHER_DEPLOYMENT_TOOL
            string revision = GeneralShellSetup.ReadIdentity(temp, directory: false).ContentHash!;
            lease.Release(path);
            if (observed is not null) File.Replace(temp, path, null); else File.Move(temp, path);
            loadedRevision = revision;
#elif LAUNCHER_GENERAL
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
#else
            if (File.Exists(path)) ReplaceSavedSettings(temp); else File.Move(temp, path);
#endif
        }
        finally { if (created && File.Exists(temp)) File.Delete(temp); }
    }

#if !LAUNCHER_GENERAL
    private void ReplaceSavedSettings(string temp)
    {
        const int sharingViolation = unchecked((int)0x80070020);
        const int unableToRemoveReplaced = unchecked((int)0x80070497);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Replace(temp, path, null);
                return;
            }
            // Both paths retain their names for these errors, so retry the same replacement.
            catch (IOException ex) when (attempt < 2 && ex.HResult is sharingViolation or unableToRemoveReplaced)
            {
                Thread.Sleep(40 * (attempt + 1));
            }
        }
    }
#endif

#if LAUNCHER_DEPLOYMENT_TOOL
    internal static void CreateInitial(string path)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, Initial(), Options);
        stream.Flush(true);
    }
#endif
    private static Settings Initial() => new() { Groups = [
        new("Group A") { Order = 0, Items = [new() { Name = "Notepad", Target = "notepad.exe" }] },
        new("Group B") { Order = 1, Items = [new() { Name = "Calculator", Target = "calc.exe" }] }
    ] };
}
