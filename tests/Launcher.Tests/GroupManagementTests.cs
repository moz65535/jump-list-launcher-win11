using System.Windows.Shell;

namespace Launcher.Tests;

public sealed class GroupManagementTests
{
    private static GroupController Controller(int count)
    {
        var initial = M2Settings.Create();
        var groups = Enumerable.Range(0, count).Select(i => new LauncherGroup { Id = Guid.NewGuid(), Name = "同名", Order = i }).ToArray();
        return new(initial with { Groups = groups, Items = [], ActiveGroupId = groups[0].Id });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    public void BothDirectionsCycleThroughArbitraryGroupCounts(int count)
    {
        var controller = Controller(count);
        var ids = controller.OrderedGroups.Select(g => g.Id).ToArray();
        for (var i = 1; i <= count * 3; i++) Assert.Equal(ids[i % count], controller.SelectNextGroup());
        for (var i = 1; i <= count * 3; i++) Assert.Equal(ids[(count - i % count) % count], controller.SelectPreviousGroup());
    }

    [Fact]
    public void DisabledGroupsAreSkippedAndCannotBeSelected()
    {
        var controller = Controller(3);
        var ids = controller.OrderedGroups.Select(g => g.Id).ToArray();
        controller.SetGroupEnabled(ids[1], false);
        Assert.Equal(ids[2], controller.SelectNextGroup());
        Assert.Equal(ids[0], controller.SelectPreviousGroup());
        Assert.Throws<InvalidOperationException>(() => controller.SelectGroup(ids[1]));
        controller.SetGroupEnabled(ids[0], false);
        Assert.Equal(ids[2], controller.ActiveGroupId);
        Assert.Equal(ids[2], controller.SelectNextGroup());
        Assert.Throws<InvalidOperationException>(() => controller.SetGroupEnabled(ids[2], false));
        controller.SetGroupEnabled(ids[1], true);
        Assert.Equal(ids[1], controller.SelectNextGroup());
    }

    [Fact]
    public void AddRenameAndReorderKeepIdsAndItemMembership()
    {
        var controller = new GroupController();
        var before = controller.FindItem(M2Settings.ItemIds[0]);
        controller.RenameGroup(before.GroupId, "新名称");
        var third = controller.AddGroup("新名称"); // Same names remain distinguishable.
        controller.ReorderGroups([third, M2Settings.SecondGroupId, M2Settings.FirstGroupId]);
        Assert.Equal(before, controller.FindItem(before.Id));
        Assert.Equal(new[] { 0, 1, 2 }, controller.OrderedGroups.Select(g => g.Order));
        Assert.Equal(M2Settings.FirstGroupId, controller.ActiveGroupId);
        Assert.Equal(third, controller.SelectNextGroup());
    }

    [Fact]
    public void EqualOrderUsesGuidAsDeterministicTieBreakerWithoutNormalizingOnRead()
    {
        var initial = M2Settings.Create();
        initial = initial with { Groups = initial.Groups.Reverse().Select(g => g with { Order = 12 }).ToArray() };
        var controller = new GroupController(initial);
        Assert.Equal(initial.Groups.OrderBy(g => g.Id).Select(g => g.Id), controller.OrderedGroups.Select(g => g.Id));
        Assert.All(controller.Settings.Groups, g => Assert.Equal(12, g.Order));
    }

    [Fact]
    public void RemoveRequiresDestinationAndNeverDeletesItemsImplicitly()
    {
        var controller = new GroupController();
        var before = controller.Settings;
        Assert.Throws<InvalidOperationException>(() => controller.RemoveGroup(M2Settings.FirstGroupId));
        Assert.Same(before, controller.Settings);
        Assert.Throws<ArgumentException>(() => controller.RemoveGroup(M2Settings.FirstGroupId, M2Settings.FirstGroupId));
        Assert.Throws<ArgumentException>(() => controller.RemoveGroup(M2Settings.FirstGroupId, Guid.NewGuid()));
        controller.RemoveGroup(M2Settings.FirstGroupId, M2Settings.SecondGroupId);
        Assert.Equal(4, controller.Settings.Items.Count);
        Assert.All(controller.Settings.Items, i => Assert.Equal(M2Settings.SecondGroupId, i.GroupId));
        Assert.Equal(new[] { 0, 1, 2, 3 }, controller.Settings.Items.Select(i => i.Order));
        Assert.Equal(M2Settings.SecondGroupId, controller.ActiveGroupId);
        Assert.Throws<InvalidOperationException>(() => controller.RemoveGroup(M2Settings.SecondGroupId));
    }

    [Fact]
    public void EmptyGroupDeletionAndLastEnabledDeletionGuards()
    {
        var controller = Controller(3);
        var ids = controller.OrderedGroups.Select(g => g.Id).ToArray();
        controller.RemoveGroup(ids[1]);
        controller.SetGroupEnabled(ids[2], false);
        Assert.Throws<InvalidOperationException>(() => controller.RemoveGroup(ids[0]));
        controller.RemoveGroup(ids[2]);
        Assert.Single(controller.Settings.Groups);
        Assert.Throws<InvalidOperationException>(() => controller.SetGroupEnabled(ids[0], false));
    }

    [Fact]
    public void MoveAndReorderItemsPreserveIdentitiesAndNormalizeOnlyAffectedGroups()
    {
        var controller = new GroupController();
        var id = M2Settings.ItemIds[0];
        controller.MoveItemToGroup(id, M2Settings.SecondGroupId);
        Assert.Equal(M2Settings.SecondGroupId, controller.FindItem(id).GroupId);
        Assert.Equal(0, controller.FindItem(M2Settings.ItemIds[1]).Order);
        controller.ReorderItems(M2Settings.SecondGroupId, [id, M2Settings.ItemIds[3], M2Settings.ItemIds[2]]);
        Assert.Equal(0, controller.FindItem(id).Order);
        Assert.Equal(1, controller.FindItem(M2Settings.ItemIds[3]).Order);
        Assert.Equal(2, controller.FindItem(M2Settings.ItemIds[2]).Order);
        Assert.Equal(4, controller.Settings.Items.Count);
        Assert.Throws<ArgumentException>(() => controller.FindItem(Guid.NewGuid()));
    }

    [Fact]
    public void InvalidOperationsAreAtomicAndConstructorRejectsInvalidSnapshots()
    {
        var controller = new GroupController();
        var original = controller.Settings;
        Assert.Throws<ArgumentException>(() => controller.AddGroup(" "));
        Assert.Throws<ArgumentException>(() => controller.RenameGroup(M2Settings.FirstGroupId, ""));
        Assert.Throws<ArgumentException>(() => controller.ReorderGroups([M2Settings.FirstGroupId, M2Settings.FirstGroupId]));
        Assert.Throws<ArgumentException>(() => controller.ReorderItems(M2Settings.FirstGroupId, [M2Settings.ItemIds[0]]));
        Assert.Throws<ArgumentException>(() => controller.MoveItemToGroup(M2Settings.ItemIds[0], Guid.NewGuid()));
        Assert.Same(original, controller.Settings);
        Assert.Throws<ArgumentException>(() => new GroupController(original with { ActiveGroupId = Guid.NewGuid() }));
    }

    [Fact]
    public void InputCollectionMutationCannotInvalidateController()
    {
        var settings = M2Settings.Create();
        var groups = settings.Groups.ToArray();
        var items = settings.Items.ToArray();
        var controller = new GroupController(settings with { Groups = groups, Items = items });
        groups[0] = groups[0] with { Enabled = false };
        items[0] = items[0] with { GroupId = Guid.NewGuid() };
        Assert.Empty(SettingsValidation.Validate(controller.Settings));
        Assert.Throws<NotSupportedException>(() => ((IList<LauncherGroup>)controller.Settings.Groups).Clear());
    }

    [Fact]
    public void SettingsBridgeAppliesSavesAndRestoresWithThirdGroupAndMovedSample()
    {
        var directory = Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", Guid.NewGuid().ToString("N"));
        try
        {
            var controller = new GroupController();
            var third = controller.AddGroup("追加");
            controller.MoveItemToGroup(M2Settings.ItemIds[0], third);
            var store = new JsonSettingsStore(directory, _ => { });
            var adapter = new M2JumpTasksAdapter(new SampleJumpTasks(IpcIntegrationTests.Helper));
            var applied = new List<IReadOnlyList<JumpTask>>();
            var service = new JumpListService(controller, adapter, store, applied.Add, _ => { });
            service.Initialize();
            Assert.Equal("エクスプローラー", applied[0][0].Title);
            Assert.Equal(1, service.ChangeGroup(GroupCommand.Next));
            Assert.Equal(2, service.ChangeGroup(GroupCommand.Next));
            Assert.Equal("メモ帳", applied[^1][0].Title);
            Assert.Equal(third, store.Load().Settings!.ActiveGroupId);
            Assert.Equal(third, new GroupController(store.Load().Settings!).ActiveGroupId);
            Assert.False(File.Exists(Path.Combine(directory, "state.json")));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void SampleBridgeKeepsM2TasksAndRoutesChangedExecutionOptions()
    {
        var settings = M2Settings.Create();
        var adapter = new M2JumpTasksAdapter(new SampleJumpTasks(IpcIntegrationTests.Helper));
        Assert.Equal(new[] { "メモ帳", "エクスプローラー", "前のグループ", "次のグループ" },
            adapter.Create(settings, M2Settings.FirstGroupId).Select(t => t.Title));
        settings = settings with { Items = settings.Items.Select(i => i.Id == M2Settings.ItemIds[0]
            ? i with { Name = "名前変更" } : i).ToArray() };
        Assert.Equal("名前変更", adapter.Create(settings, M2Settings.FirstGroupId)[0].Title);
        settings = settings with { Items = settings.Items.Select(i => i with { RunAsAdministrator = true }).ToArray() };
        var routed = adapter.Create(settings, M2Settings.FirstGroupId);
        Assert.Equal(4, routed.Count);
        Assert.Equal("--run-item " + M2Settings.ItemIds[0].ToString(AppIdentity.IsDev ? "N" : "D"), routed[0].Arguments);
        Assert.Equal(IpcIntegrationTests.Helper, routed[0].ApplicationPath);
    }

    [Fact]
    public void SettingsSaveFailureRetainsAcceptedShellAndRuntimeStateWithoutOverwritingBadData()
    {
        var directory = Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var controller = new GroupController();
            var store = new JsonSettingsStore(directory, _ => { });
            File.WriteAllText(store.FilePath, "broken");
            var service = new JumpListService(controller, new M2JumpTasksAdapter(new SampleJumpTasks(IpcIntegrationTests.Helper)),
                store, _ => { }, _ => { });
            Assert.Equal(1, service.ChangeGroup(GroupCommand.Next));
            Assert.Equal(M2Settings.SecondGroupId, controller.ActiveGroupId);
            Assert.True(service.ShellStateKnown);
            Assert.Equal("broken", File.ReadAllText(store.FilePath));
            Assert.False(File.Exists(Path.Combine(directory, "state.json")));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void SettingsBridgeDoesNotSaveWhenApplyFails()
    {
        var directory = Path.Combine(IpcIntegrationTests.Root, "artifacts", "test-data", Guid.NewGuid().ToString("N"));
        try
        {
            var controller = new GroupController();
            var store = new JsonSettingsStore(directory, _ => { });
            Assert.True(store.Save(controller.Settings).Success);
            var before = File.ReadAllBytes(store.FilePath);
            var count = 0;
            var service = new JumpListService(controller, new M2JumpTasksAdapter(new SampleJumpTasks(IpcIntegrationTests.Helper)), store,
                _ => { if (++count == 1) throw new InvalidOperationException("Reject"); }, _ => { });
            Assert.Throws<InvalidOperationException>(() => service.ChangeGroup(GroupCommand.Next));
            Assert.Equal(M2Settings.FirstGroupId, controller.ActiveGroupId);
            Assert.Equal(before, File.ReadAllBytes(store.FilePath));
            Assert.Equal(2, count);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }
}
