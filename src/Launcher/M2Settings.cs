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

// Compatibility bridge only: do not interpret new target kinds or execution options here.
public sealed class M2JumpTasksAdapter
{
    private readonly IReadOnlyDictionary<Guid, JumpTask> samples;
    private readonly IReadOnlyList<JumpTask> navigation;
    public M2JumpTasksAdapter(SampleJumpTasks tasks)
    {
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
        var tasks = settings.Items.Where(i => i.GroupId == groupId && i.Enabled && samples.ContainsKey(i.Id))
            .Where(i => i.TargetType == TargetType.Executable &&
                string.Equals(i.Target, samples[i.Id].ApplicationPath, StringComparison.OrdinalIgnoreCase) &&
                i.Arguments == "" && !i.RunAsAdministrator && i.WindowState == LaunchWindowState.Normal &&
                string.Equals(i.WorkingDirectory, samples[i.Id].WorkingDirectory, StringComparison.OrdinalIgnoreCase))
            .OrderBy(i => i.Order).ThenBy(i => i.Id).Select(i => new JumpTask
            {
                Title = i.Name, Description = i.Description, ApplicationPath = samples[i.Id].ApplicationPath,
                Arguments = samples[i.Id].Arguments, WorkingDirectory = samples[i.Id].WorkingDirectory,
                IconResourcePath = samples[i.Id].IconResourcePath, IconResourceIndex = samples[i.Id].IconResourceIndex
            }).ToList();
        tasks.AddRange(navigation);
        return tasks;
    }
}
