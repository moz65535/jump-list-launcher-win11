using System.Diagnostics;
using System.Windows.Shell;

namespace Launcher;

public sealed class JumpListService
{
    private readonly GroupController groups;
    private readonly Func<int, IReadOnlyList<JumpTask>> create;
    private readonly Func<int, SettingsSaveResult> save;
    private readonly Action<IReadOnlyList<JumpTask>> apply;
    private readonly Action<string> log;
    // Retain the M2 test seam; production startup uses only the settings-store overload.
    public JumpListService(GroupController groups, SampleJumpTasks tasks, GroupStateStore store,
        Action<IReadOnlyList<JumpTask>> apply, Action<string> log)
        : this(groups, tasks.Create, group => store.Save(group)
            ? new(true, []) : new(false, [new("$.activeGroupId", "LegacySaveFailed", "Legacy state save failed; see state log for details.")]), apply, log) { }

    public JumpListService(GroupController groups, M2JumpTasksAdapter tasks, ISettingsStore store,
        Action<IReadOnlyList<JumpTask>> apply, Action<string> log)
        : this(groups, group => tasks.Create(groups.Settings, groups.OrderedGroups[group].Id),
            _ => store.Save(groups.Settings), apply, log) { }

    private JumpListService(GroupController groups, Func<int, IReadOnlyList<JumpTask>> create,
        Func<int, SettingsSaveResult> save, Action<IReadOnlyList<JumpTask>> apply, Action<string> log)
    {
        this.groups = groups;
        this.create = create;
        this.save = save;
        this.apply = apply;
        this.log = log;
    }
    private bool updating;
    public bool ShellStateKnown { get; private set; }
    // The latest persistence attempt, independent of whether the displayed group changed.
    public SettingsSaveResult? LastSaveResult { get; private set; }

    public void Initialize()
    {
        apply(create(groups.CurrentGroup));
        ShellStateKnown = true;
        log($"JumpList initialized: group {groups.CurrentGroup}");
    }

    public int ChangeGroup(GroupCommand command, CancellationToken cancellation = default)
    {
        if (updating) throw new InvalidOperationException("A JumpList update is already running.");
        var oldGroup = groups.CurrentGroup;
        var oldGroupId = groups.ActiveGroupId;
        var nextGroup = groups.NextGroup(command);
        updating = true;
        var elapsed = Stopwatch.StartNew();
        try
        {
            try
            {
                cancellation.ThrowIfCancellationRequested();
                apply(create(nextGroup));
                cancellation.ThrowIfCancellationRequested();
                groups.SetGroup(nextGroup);
                ShellStateKnown = true;
            }
            catch (Exception exception)
            {
                log($"JumpList update failed; keeping group {oldGroup}: {exception}");
                try
                {
                    groups.SelectGroup(oldGroupId);
                    apply(create(groups.CurrentGroup));
                    ShellStateKnown = true;
                    log($"JumpList previous group restored: {oldGroup}");
                }
                catch (Exception restore)
                {
                    ShellStateKnown = false;
                    log($"JumpList restore failed; Shell state UNKNOWN: {restore}");
                }
                throw;
            }

            // Shell and controller have committed. Persistence must never roll them back.
            try { LastSaveResult = save(nextGroup); }
            catch (Exception exception)
            {
                LastSaveResult = new(false, [new("$", "SaveException", exception.ToString())]);
            }
            if (!LastSaveResult.Success)
                log($"Settings save failed; keeping committed group {nextGroup}: " +
                    string.Join("; ", LastSaveResult.Errors.Select(error => $"{error.Path} [{error.Code}]: {error.Message}")));
            log($"JumpList committed: group {nextGroup}, elapsed_ms={elapsed.Elapsed.TotalMilliseconds:F3}");
            return nextGroup;
        }
        finally { updating = false; }
    }
}
