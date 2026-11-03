using System.IO;
using System.Windows.Shell;

namespace Launcher;

public static class M2Settings
{
    // Stable identities are solely for the four M2 samples. New registrations use new GUIDs.
    public static readonly Guid FirstGroupId = new("cc47e407-19c7-40a7-a599-4cf7c66a4400");
    public static readonly Guid SecondGroupId = new("cc47e407-19c7-40a7-a599-4cf7c66a4401");
    internal static readonly Guid[] ItemIds = [
        new("cd47e407-19c7-40a7-a599-4cf7c66a4400"), new("cd47e407-19c7-40a7-a599-4cf7c66a4401"),
        new("cd47e407-19c7-40a7-a599-4cf7c66a4402"), new("cd47e407-19c7-40a7-a599-4cf7c66a4403")];

    public static LauncherSettings Create(int group = 0)
    {
        if (group is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(group));
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string[] names = ["メモ帳", "エクスプローラー", "PowerShell", "コマンドプロンプト"];
        string[] paths = [Path.Combine(system, "notepad.exe"), Path.Combine(windows, "explorer.exe"),
            Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe"), Path.Combine(system, "cmd.exe")];
        return new()
        {
            SchemaVersion = LauncherSettings.CurrentSchemaVersion,
            Groups = [new() { Id = FirstGroupId, Name = "グループ0", Order = 0 },
                      new() { Id = SecondGroupId, Name = "グループ1", Order = 1 }],
            Items = names.Select((name, i) => new LauncherItem
            {
                Id = ItemIds[i], GroupId = i < 2 ? FirstGroupId : SecondGroupId, Order = i % 2,
                Name = name, TargetType = TargetType.Executable, Target = paths[i],
                Description = "アプリを直接起動します", WorkingDirectory = Path.GetDirectoryName(paths[i]),
                Icon = new() { Mode = IconMode.Resource, Path = paths[i] }
            }).ToArray(),
            ActiveGroupId = group == 0 ? FirstGroupId : SecondGroupId,
            AppSettings = new()
        };
    }
}

// Preserve unchanged M2 direct tasks; other items use the channel RunItem GUID transport.
public sealed class M2JumpTasksAdapter
{
    private readonly IReadOnlyDictionary<Guid, JumpTask> samples;
    private readonly string commandHelper;
    private readonly string commandTarget;
    private readonly IReadOnlyList<JumpTask> navigation;
    public M2JumpTasksAdapter(SampleJumpTasks tasks)
    {
        commandHelper = tasks.CommandHelperPath;
        commandTarget = tasks.CommandTargetPath;
        var first = tasks.Create(0);
        var second = tasks.Create(1);
        samples = new Dictionary<Guid, JumpTask>
        {
            [M2Settings.ItemIds[0]] = first[0], [M2Settings.ItemIds[1]] = first[1],
            [M2Settings.ItemIds[2]] = second[0], [M2Settings.ItemIds[3]] = second[1]
        };
        navigation = first.Skip(2).ToArray();
    }

    public IReadOnlyList<JumpTask> Create(LauncherSettings settings, Guid groupId)
    {
        var tasks = settings.Items.Where(i => i.GroupId == groupId && i.Enabled &&
                settings.Groups.Any(g => g.Id == groupId && g.Enabled))
            .OrderBy(i => i.Order).ThenBy(i => i.Id).Select(CreateItemTask).ToList();
        tasks.AddRange(navigation);
        return tasks;
    }

    private JumpTask CreateItemTask(LauncherItem item)
    {
        var direct = samples.TryGetValue(item.Id, out var sample) && item.TargetType == TargetType.Executable &&
            string.Equals(item.Target, sample.ApplicationPath, StringComparison.OrdinalIgnoreCase) &&
            item.Arguments == "" && !item.RunAsAdministrator && item.WindowState == LaunchWindowState.Normal &&
            item.ShortcutMode == ShortcutMode.Reference && string.IsNullOrEmpty(item.SourceShortcutPath) &&
            string.Equals(item.WorkingDirectory, sample.WorkingDirectory, StringComparison.OrdinalIgnoreCase);
        var icon = item.Icon.Mode == IconMode.Auto
            ? (item.TargetType is TargetType.Executable or TargetType.Shortcut ? item.Target : commandHelper)
            : item.Icon.Path;
        return new JumpTask
        {
            Title = item.Name, Description = item.Description,
            ApplicationPath = direct ? sample!.ApplicationPath : commandTarget,
            Arguments = direct ? sample!.Arguments : "--run-item " + item.Id.ToString(AppIdentity.IsDev ? "N" : "D"),
            WorkingDirectory = direct ? sample!.WorkingDirectory : Path.GetDirectoryName(commandTarget),
            IconResourcePath = icon, IconResourceIndex = item.Icon.ResourceIndex
        };
    }
}
