using System.Windows.Shell;

namespace Launcher.Tests;

[Collection("IPC")]
public sealed class JumpListPersistenceTests
{
    private sealed class FakeStore(Func<LauncherSettings, SettingsSaveResult> save) : ISettingsStore
    {
        public int Attempts { get; private set; }
        public int Successes { get; private set; }
        public LauncherSettings? Saved { get; private set; }
        public SettingsLoadResult Load() => new(SettingsLoadStatus.Missing, null, []);
        public SettingsSaveResult Save(LauncherSettings settings)
        {
            Attempts++;
            var result = save(settings);
            if (result.Success) { Successes++; Saved = settings; }
            return result;
        }
    }

    private static M2JumpTasksAdapter Tasks() => new(new SampleJumpTasks(IpcIntegrationTests.Helper));

    [Fact]
    public void SaveSuccessKeepsShellControllerAndPersistedSelectionConsistent()
    {
        var groups = new GroupController();
        var applied = new List<string>();
        var store = new FakeStore(settings =>
        {
            Assert.Equal(M2Settings.SecondGroupId, settings.ActiveGroupId);
            Assert.Equal("PowerShell", applied.Single());
            return new(true, []);
        });
        var service = new JumpListService(groups, Tasks(), store, tasks => applied.Add(tasks[0].Title), _ => { });
        Assert.Equal(1, service.ChangeGroup(GroupCommand.Next));
        Assert.Equal(M2Settings.SecondGroupId, groups.ActiveGroupId);
        Assert.Equal(groups.ActiveGroupId, store.Saved!.ActiveGroupId);
        Assert.Equal(1, store.Attempts);
        Assert.Equal(1, store.Successes);
        Assert.True(service.LastSaveResult!.Success);
        Assert.True(service.ShellStateKnown);
    }

    [Fact]
    public void ApplyFailureRestoresOldShellAndControllerWithoutCallingSave()
    {
        var groups = new GroupController();
        var applied = new List<string>();
        var store = new FakeStore(_ => throw new InvalidOperationException("Save must not run"));
        var service = new JumpListService(groups, Tasks(), store, tasks =>
        {
            applied.Add(tasks[0].Title);
            if (applied.Count == 1) throw new InvalidOperationException("Apply rejected");
        }, _ => { });
        Assert.Throws<InvalidOperationException>(() => service.ChangeGroup(GroupCommand.Next));
        Assert.Equal(new[] { "PowerShell", "メモ帳" }, applied);
        Assert.Equal(M2Settings.FirstGroupId, groups.ActiveGroupId);
        Assert.Equal(0, store.Attempts);
        Assert.Equal(0, store.Successes);
        Assert.Null(service.LastSaveResult);
        Assert.True(service.ShellStateKnown);
    }

    [Fact]
    public void SaveFailureResultKeepsNewShellAndControllerAndRecordsStructuredCause()
    {
        var groups = new GroupController();
        var applied = new List<string>();
        var logs = new List<string>();
        var failure = new SettingsSaveResult(false, [new("$.activeGroupId", "IoError", "disk unavailable")]);
        // FakeStore intentionally does not log: the service must retain/log the failure itself.
        var store = new FakeStore(_ => failure);
        var service = new JumpListService(groups, Tasks(), store, tasks => applied.Add(tasks[0].Title), logs.Add);
        Assert.Equal(1, service.ChangeGroup(GroupCommand.Next));
        Assert.Equal(new[] { "PowerShell" }, applied);
        Assert.Equal(M2Settings.SecondGroupId, groups.ActiveGroupId);
        Assert.Equal(1, store.Attempts);
        Assert.Equal(0, store.Successes);
        Assert.Same(failure, service.LastSaveResult);
        Assert.True(service.ShellStateKnown);
        Assert.Contains(logs, message => message.Contains("IoError") && message.Contains("disk unavailable"));
        Assert.DoesNotContain(logs, message => message.Contains("previous group restored"));
    }

    [Fact]
    public void SaveExceptionDoesNotRollbackOrFailAcceptedGroupChange()
    {
        var groups = new GroupController();
        var applied = new List<string>();
        var logs = new List<string>();
        var exception = new InvalidOperationException("injected persistence exception");
        var store = new FakeStore(_ => throw exception);
        var service = new JumpListService(groups, Tasks(), store, tasks => applied.Add(tasks[0].Title), logs.Add);
        Assert.Equal(1, service.ChangeGroup(GroupCommand.Next));
        Assert.Equal(new[] { "PowerShell" }, applied);
        Assert.Equal(M2Settings.SecondGroupId, groups.ActiveGroupId);
        Assert.Equal(1, store.Attempts);
        Assert.Equal(0, store.Successes);
        Assert.True(service.ShellStateKnown);
        Assert.False(service.LastSaveResult!.Success);
        Assert.Equal("SaveException", service.LastSaveResult.Errors.Single().Code);
        Assert.Contains(exception.ToString(), service.LastSaveResult.Errors.Single().Message);
        Assert.Contains(logs, message => message.Contains("Settings save failed") && message.Contains(exception.ToString()));
        Assert.DoesNotContain(logs, message => message.Contains("JumpList update failed") || message.Contains("previous group restored"));
    }

    [Fact]
    public void NextAndPreviousAfterSaveExceptionKeepThreeGroupOrderAndRecoverSaving()
    {
        var groups = new GroupController();
        var third = groups.AddGroup("追加");
        groups.MoveItemToGroup(M2Settings.ItemIds[0], third);
        var order = groups.OrderedGroups.Select(g => g.Id).ToArray();
        var applied = new List<string>();
        var attempts = 0;
        var store = new FakeStore(_ => ++attempts == 1
            ? throw new InvalidOperationException("first save fails") : new(true, []));
        var service = new JumpListService(groups, Tasks(), store, tasks => applied.Add(tasks[0].Title), _ => { });
        Assert.Equal(1, service.ChangeGroup(GroupCommand.Next));
        Assert.False(service.LastSaveResult!.Success);
        Assert.Equal("PowerShell", applied[^1]);
        Assert.Equal(M2Settings.SecondGroupId, groups.ActiveGroupId);
        Assert.Equal(2, service.ChangeGroup(GroupCommand.Next));
        Assert.Equal("メモ帳", applied[^1]);
        Assert.Equal(third, groups.ActiveGroupId);
        Assert.Equal(1, service.ChangeGroup(GroupCommand.Previous));
        Assert.Equal("PowerShell", applied[^1]);
        Assert.Equal(M2Settings.SecondGroupId, groups.ActiveGroupId);
        Assert.Equal(0, service.ChangeGroup(GroupCommand.Previous));
        Assert.Equal("エクスプローラー", applied[^1]);
        Assert.Equal(M2Settings.FirstGroupId, groups.ActiveGroupId);
        Assert.Equal(order, groups.OrderedGroups.Select(g => g.Id));
        Assert.Equal(4, applied.Count);
        Assert.Equal(4, store.Attempts);
        Assert.Equal(3, store.Successes);
        Assert.True(service.LastSaveResult!.Success);
        Assert.Equal(groups.ActiveGroupId, store.Saved!.ActiveGroupId);
    }

    [Fact]
    public void ControllerCommitFailureRestoresBothSidesAndDoesNotSave()
    {
        var groups = new GroupController();
        var third = groups.AddGroup("追加");
        var applied = new List<string>();
        var store = new FakeStore(_ => new(true, []));
        var service = new JumpListService(groups, Tasks(), store, tasks =>
        {
            applied.Add(tasks[0].Title);
            if (applied.Count == 1)
            {
                // Use the real controller transition to make the pending selection invalid.
                groups.SelectGroup(third);
                groups.SetGroupEnabled(M2Settings.SecondGroupId, false);
            }
        }, _ => { });
        Assert.Throws<InvalidOperationException>(() => service.ChangeGroup(GroupCommand.Next));
        Assert.Equal(new[] { "PowerShell", "メモ帳" }, applied);
        Assert.Equal(M2Settings.FirstGroupId, groups.ActiveGroupId);
        Assert.Equal(0, store.Attempts);
        Assert.True(service.ShellStateKnown);
    }

    [Fact]
    public async Task SaveExceptionStillReturnsExistingIpcSuccessResponseForNextAndPrevious()
    {
        var groups = new GroupController();
        var applied = new List<string>();
        var store = new FakeStore(_ => throw new InvalidOperationException("IPC save injection"));
        var service = new JumpListService(groups, Tasks(), store, tasks => applied.Add(tasks[0].Title), _ => { });
        await using var server = new CommandPipeServer((command, token) =>
        {
            service.ChangeGroup(command, token);
            return Task.CompletedTask;
        }, _ => { });
        Assert.Equal(0, await IpcIntegrationTests.InvokeHelper("--next"));
        Assert.Equal(M2Settings.SecondGroupId, groups.ActiveGroupId);
        Assert.Equal("PowerShell", applied.Single());
        Assert.Equal(0, await IpcIntegrationTests.InvokeHelper("--prev"));
        Assert.Equal(M2Settings.FirstGroupId, groups.ActiveGroupId);
        Assert.Equal(new[] { "PowerShell", "メモ帳" }, applied);
        Assert.Equal(2, store.Attempts);
        Assert.True(service.ShellStateKnown);
    }
}
