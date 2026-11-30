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
    private readonly ISettingsStore? settingsStore;
    // Retain the M2 test seam; production startup uses only the settings-store overload.
    public JumpListService(GroupController groups, SampleJumpTasks tasks, GroupStateStore store,
        Action<IReadOnlyList<JumpTask>> apply, Action<string> log)
        : this(groups, tasks.Create, group => store.Save(group)
            ? new(true, []) : new(false, [new("$.activeGroupId", "LegacySaveFailed", "Legacy state save failed; see state log for details.")]), apply, log) { }

    public JumpListService(GroupController groups, M2JumpTasksAdapter tasks, ISettingsStore store,
        Action<IReadOnlyList<JumpTask>> apply, Action<string> log)
        : this(groups, group => tasks.Create(groups.Settings, groups.OrderedGroups[group].Id),
            _ => store.Save(groups.Settings), apply, log) { settingsStore = store; }

#if JLL_DEV_NAV_ASM
    public JumpListService(GroupController groups, Func<LauncherSettings, M2JumpTasksAdapter> tasks,
        ISettingsStore store, Action<IReadOnlyList<JumpTask>> apply, Action<string> log)
        : this(groups, group => tasks(groups.Settings).Create(groups.Settings, groups.OrderedGroups[group].Id),
            _ => store.Save(groups.Settings), apply, log) { settingsStore = store; }
#endif

    private JumpListService(GroupController groups, Func<int, IReadOnlyList<JumpTask>> create,
        Func<int, SettingsSaveResult> save, Action<IReadOnlyList<JumpTask>> apply, Action<string> log)
    {
        this.groups = groups;
        this.create = create;
        this.save = save;
        this.apply = apply;
        this.log = log;
    }
    internal bool ShellPublicationEnabled { get; init; } = true;
    private bool updating;
    public bool ShellStateKnown { get; private set; }
    // The latest persistence attempt, independent of whether the displayed group changed.
    public SettingsSaveResult? LastSaveResult { get; private set; }

    public void Initialize()
    {
        apply(create(groups.CurrentGroup));
        ShellStateKnown = true;
        string stage = ShellPublicationEnabled ? "JumpList initialized" : "JumpList Shell initialization skipped";
        log($"{stage}: group {groups.CurrentGroup}");
    }

    // Separate from NEXT/PREV: failed UI persistence must not commit the draft or touch Shell.
    public GroupEditSaveResult SaveGroupEdits(LauncherSettings candidate, LauncherSettings expected)
        => SaveEditsCore(candidate, expected, groupsOnly: true);

    public GroupEditSaveResult SaveEdits(LauncherSettings candidate, LauncherSettings expected)
        => SaveEditsCore(candidate, expected, groupsOnly: false);

    private GroupEditSaveResult SaveEditsCore(LauncherSettings candidate, LauncherSettings expected, bool groupsOnly)
    {
        GroupEditSaveResult Fail(string code, string message) =>
            new(false, ShellStateKnown, [new("$", code, message)]);
        if (updating) return Fail("Busy", "JumpListの更新中です。更新後に再試行してください。");
        if (settingsStore is null) return Fail("StoreUnavailable", "設定保存先が接続されていません。");
        if (!ReferenceEquals(groups.Settings, expected))
            return Fail("EditConflict", "保存直前に設定が変更されました。再試行してください。");
        var errors = SettingsValidation.Validate(candidate);
        if (errors.Count != 0) return new(false, ShellStateKnown, errors);
        var allowedAppSettings = expected.AppSettings;
#if JLL_DEV_NAV_ASM
        if (!groupsOnly) allowedAppSettings = allowedAppSettings with
            { DevJumpListTransport = candidate.AppSettings.DevJumpListTransport };
#endif
        if (candidate.SchemaVersion != expected.SchemaVersion || candidate.AppSettings != allowedAppSettings ||
            (groupsOnly && !candidate.Items.SequenceEqual(expected.Items)))
            return Fail("GroupEditsOnly", "この保存操作ではアイテムまたはアプリ設定は変更できません。");
        // Copy caller-owned collections before any write; validation has no side effects.
        candidate = new GroupController(candidate).Settings;
        updating = true;
        try
        {
            try { LastSaveResult = settingsStore.Save(candidate); }
            catch (Exception exception)
            {
                LastSaveResult = new(false, [new("$", "SaveException", exception.Message)]);
            }
            if (!LastSaveResult.Success) return new(false, ShellStateKnown, LastSaveResult.Errors);

            groups.ReplaceSavedSettings(candidate);
            // Disk is committed. A Shell failure must be reported separately, never undo the saved data.
            try
            {
                apply(create(groups.CurrentGroup));
                ShellStateKnown = true;
                return new(true, true, []);
            }
            catch (Exception exception)
            {
                ShellStateKnown = false;
                return new(true, false, [new("$", "ShellUpdateFailed", exception.Message)]);
            }
        }
        finally { updating = false; }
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
                    string restoreStage = ShellPublicationEnabled ? "JumpList previous group restored" : "JumpList Shell restore skipped";
                    log($"{restoreStage}: {oldGroup}");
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
            string stage = ShellPublicationEnabled ? "JumpList committed" : "JumpList Shell Apply skipped";
            log($"{stage}: group {nextGroup}, elapsed_ms={elapsed.Elapsed.TotalMilliseconds:F3}");
            return nextGroup;
        }
        finally { updating = false; }
    }
}
