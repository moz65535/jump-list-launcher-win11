using System.Text.Json;
using System.Text.Json.Serialization;
namespace Launcher.AvaloniaApp;

[JsonConverter(typeof(JsonStringEnumConverter<LauncherDisplayMode>))]
public enum LauncherDisplayMode { Tasks, CustomCategory, MultipleCategories }

[JsonConverter(typeof(JsonStringEnumConverter<JumpListItemVisibility>))]
public enum JumpListItemVisibility { Visible, Excluded, RestorePending }

public sealed class Item
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Kind { get; set; } = "Task";
    public string Name { get; set; } = "";
    public string Target { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string WorkingDirectory { get; set; } = "";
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

public sealed class Settings
{
    private LauncherDisplayMode displayMode;
    private bool trackRemovals;
    public List<Group> Groups { get; set; } = [];
    public Guid? SelectedGroupId { get; set; }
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
}
internal sealed class SettingsStore(string path)
{
    internal static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JumpListLauncher.Avalonia.Dev", "settings.json");
    internal Settings LoadExisting()
    {
        if (!File.Exists(path)) throw new FileNotFoundException("保存済み設定が見つかりません。", path);
        return Load();
    }
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    internal Settings Load()
    {
        if (!File.Exists(path)) return Initial();
        var result = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Options) ?? throw new InvalidDataException("設定が空です。");
        if (!Enum.IsDefined(result.DisplayMode) || result.Groups is null ||
            result.Groups.Any(g => g is null || g.Id == Guid.Empty || string.IsNullOrWhiteSpace(g.Name) || g.Items is null ||
            g.Items.Any(i => i is null || i.Id == Guid.Empty || !Enum.IsDefined(i.JumpListVisibility) || (i.Kind != "Task" && i.Kind != "Separator") ||
                (i.Kind == "Task" && (string.IsNullOrWhiteSpace(i.Name) || string.IsNullOrWhiteSpace(i.Target) || i.Arguments is null || i.WorkingDirectory is null))) ||
            g.Items.Select(i => i.Id).Distinct().Count() != g.Items.Count) ||
            result.Groups.Select(g => g.Id).Distinct().Count() != result.Groups.Count)
            throw new InvalidDataException("設定の構造が不正です。");
        foreach (var group in result.Groups)
        {
            if (string.IsNullOrWhiteSpace(group.CategoryDisplayName)) group.CategoryDisplayName = group.Name;
        }
        if (result.Groups.SelectMany(g => g.Items).Any(i => i.JumpListVisibility != JumpListItemVisibility.Visible))
            result.RemovedDestinationTrackingEnabled = true;
        return result;
    }
    internal void Save(Settings settings)
    {
        string directory = Path.GetDirectoryName(path)!; Directory.CreateDirectory(directory);
        string temp = Path.Combine(directory, ".settings-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { JsonSerializer.Serialize(stream, settings, Options); stream.Flush(true); }
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    private static Settings Initial() => new() { Groups = [
        new("Group A") { Order = 0, Items = [new() { Name = "Notepad", Target = "notepad.exe" }] },
        new("Group B") { Order = 1, Items = [new() { Name = "Calculator", Target = "calc.exe" }] }
    ] };
}
