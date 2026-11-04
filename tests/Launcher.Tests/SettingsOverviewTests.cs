using System.Text.Json;

namespace Launcher.Tests;

public sealed class SettingsOverviewTests
{
    private static Guid Id(int value) => Guid.Parse($"00000000-0000-0000-0000-{value:D12}");

    private static GroupController Controller()
    {
        var groups = new[]
        {
            new LauncherGroup { Id = Id(3), Name = "空", Order = 9 },
            new LauncherGroup { Id = Id(2), Name = "同名", Order = 0, Enabled = false },
            new LauncherGroup { Id = Id(1), Name = "同名", Order = 0 }
        };
        var items = new[]
        {
            Item(13, 1, 1), Item(12, 1, 0) with { Enabled = false }, Item(11, 1, 0), Item(21, 2, 0)
        };
        return new(M2Settings.Create() with { Groups = groups, Items = items, ActiveGroupId = Id(1) });
    }

    private static LauncherItem Item(int id, int group, int order) => new()
    {
        Id = Id(id), GroupId = Id(group), Order = order, Name = "項目",
        TargetType = TargetType.Executable, Target = @"Z:\does-not-exist\private.exe"
    };

    [Fact]
    public void InitialBrowseIsActiveGroup()
    {
        var groups = Controller();
        var view = SettingsOverview.Create(groups);
        Assert.Equal(groups.ActiveGroupId, view.SelectedGroupId);
        Assert.Contains("現在のアクティブグループ:", view.ActiveGroupText);
        Assert.Contains("閲覧中グループ:", view.BrowsedGroupText);
    }

    [Fact]
    public void SameNamesHaveDistinctGuidIdentityAndLabels()
    {
        var groups = Controller();
        var view = SettingsOverview.Create(groups, Id(2));
        var sameNames = view.Groups.Where(g => g.Name == "同名").ToArray();
        Assert.Equal(2, sameNames.Length);
        Assert.NotEqual(sameNames[0].Id, sameNames[1].Id);
        Assert.NotEqual(sameNames[0].IdentityText, sameNames[1].IdentityText);
        Assert.NotEqual(sameNames[0].Label, sameNames[1].Label);
        Assert.Equal(Id(2), view.SelectedGroupId);
        Assert.Contains(Id(1).ToString(), view.ActiveGroupText);
        Assert.Contains(Id(2).ToString(), view.BrowsedGroupText);
    }

    [Fact]
    public void GroupsFollowControllerOrderIncludingGuidTieBreaker()
    {
        var groups = Controller();
        var view = SettingsOverview.Create(groups);
        Assert.Equal(groups.OrderedGroups.Select(g => g.Id), view.Groups.Select(g => g.Id));
        Assert.Equal(new[] { Id(1), Id(2), Id(3) }, view.Groups.Select(g => g.Id));
    }

    [Fact]
    public void ItemsUseOrderThenGuidWithoutNormalizingSettings()
    {
        var groups = Controller();
        var before = groups.Settings;
        var view = SettingsOverview.Create(groups);
        Assert.Equal(new[] { Id(11), Id(12), Id(13) }, view.Items.Select(i => i.Id));
        Assert.Same(before, groups.Settings);
        Assert.Equal(new[] { 1, 0, 0, 0 }, groups.Settings.Items.Select(i => i.Order));
    }

    [Fact]
    public void DisabledGroupRemainsVisibleAndBrowsable()
    {
        var view = SettingsOverview.Create(Controller(), Id(2));
        var row = view.Groups.Single(g => g.Id == Id(2));
        Assert.False(row.Enabled);
        Assert.Contains("無効", row.StateText);
        Assert.Equal(Id(2), view.SelectedGroupId);
        Assert.Equal(Id(21), Assert.Single(view.Items).Id);
    }

    [Fact]
    public void DisabledItemIsVisibleWithPublicationLabel()
    {
        var view = SettingsOverview.Create(Controller());
        Assert.Equal("JumpList公開: 無効", view.Items.Single(i => i.Id == Id(12)).EnabledText);
        Assert.Equal("JumpList公開: 有効", view.Items.Single(i => i.Id == Id(11)).EnabledText);
    }

    [Fact]
    public void EmptyGroupHasExplicitMessage()
    {
        var view = SettingsOverview.Create(Controller(), Id(3));
        Assert.Empty(view.Items);
        Assert.Equal("アイテムなし", view.EmptyText);
    }

    [Fact]
    public void ZeroItemsAcrossAllGroupsHasExplicitMessage()
    {
        var settings = Controller().Settings with { Items = [] };
        var view = SettingsOverview.Create(new(settings));
        Assert.Empty(view.Items);
        Assert.Equal("アイテムなし", view.EmptyText);
    }

    [Fact]
    public void ItemsAreFilteredBySelectedGuid()
    {
        var view = SettingsOverview.Create(Controller(), Id(2));
        Assert.Equal(Id(21), Assert.Single(view.Items).Id);
        Assert.Equal("", view.EmptyText);
    }

    [Theory]
    [InlineData(TargetType.Executable)]
    [InlineData(TargetType.Shortcut)]
    [InlineData(TargetType.InternetShortcut)]
    [InlineData(TargetType.Uri)]
    [InlineData(TargetType.Folder)]
    [InlineData(TargetType.KnownFolder)]
    [InlineData(TargetType.ShellItem)]
    public void AllTargetTypesAreDisplayedWithoutResolvingTargets(TargetType type)
    {
        var settings = Controller().Settings with { Items = [Item(11, 1, 0) with { TargetType = type }] };
        var row = Assert.Single(SettingsOverview.Create(new(settings)).Items);
        Assert.Equal(type.ToString(), row.TargetTypeText);
        Assert.DoesNotContain("private.exe", JsonSerializer.Serialize(row));
    }

    [Theory]
    [InlineData(ShortcutMode.Reference, "Reference")]
    [InlineData(ShortcutMode.Import, "Import（未対応）")]
    public void ShortcutModeIsDisplayedWithoutConversion(ShortcutMode mode, string expected)
    {
        var settings = Controller().Settings with
        {
            Items = [Item(11, 1, 0) with { TargetType = TargetType.Shortcut, ShortcutMode = mode }]
        };
        var groups = new GroupController(settings);
        Assert.Equal(expected, Assert.Single(SettingsOverview.Create(groups).Items).ShortcutModeText);
        Assert.Equal(mode, Assert.Single(groups.Settings.Items).ShortcutMode);
    }

    [Fact]
    public void NonShortcutDoesNotDisplayShortcutMode()
    {
        Assert.All(SettingsOverview.Create(Controller()).Items, row => Assert.Equal("—", row.ShortcutModeText));
    }

    [Theory]
    [InlineData(false, "管理者実行: 無効")]
    [InlineData(true, "管理者実行: 有効")]
    public void AdministratorStateIsDisplayed(bool elevated, string expected)
    {
        var settings = Controller().Settings with { Items = [Item(11, 1, 0) with { RunAsAdministrator = elevated }] };
        Assert.Equal(expected, Assert.Single(SettingsOverview.Create(new(settings)).Items).AdministratorText);
    }

    [Fact]
    public void PublicationStateIsIndependentOfWindowState()
    {
        var settings = Controller().Settings with
        {
            Items = [Item(11, 1, 0) with { WindowState = LaunchWindowState.Minimized, Enabled = false }]
        };
        Assert.Equal("JumpList公開: 無効", Assert.Single(SettingsOverview.Create(new(settings)).Items).EnabledText);
    }

    [Fact]
    public void BrowseAndRebuildKeepSettingsAndActiveStateUnchanged()
    {
        var groups = Controller();
        var original = groups.Settings;
        var serialized = JsonSerializer.Serialize(original);
        foreach (var id in new[] { Id(2), Id(3), Id(1), Id(2) })
        {
            var view = SettingsOverview.Create(groups, id);
            Assert.Equal(id, view.SelectedGroupId);
            Assert.Equal(Id(1), groups.ActiveGroupId);
            Assert.Same(original, groups.Settings);
            Assert.Equal(serialized, JsonSerializer.Serialize(groups.Settings));
        }
    }

    [Fact]
    public void GuidSelectionSurvivesReorderAndRename()
    {
        var groups = Controller();
        var selected = SettingsOverview.Create(groups, Id(2)).SelectedGroupId;
        groups.ReorderGroups([Id(3), Id(2), Id(1)]);
        groups.RenameGroup(Id(2), "変更後");
        var view = SettingsOverview.Create(groups, selected);
        Assert.Equal(Id(2), view.SelectedGroupId);
        Assert.Contains("変更後", view.BrowsedGroupText);
        Assert.Equal(new[] { Id(3), Id(2), Id(1) }, view.Groups.Select(g => g.Id));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ActiveChangeKeepsEveryExistingBrowseSelection(int selectedId)
    {
        var groups = Controller();
        var selected = SettingsOverview.Create(groups, Id(selectedId)).SelectedGroupId;
        groups.SelectNextGroup(); // Simulate a committed active change, not a browse action.
        var view = SettingsOverview.Create(groups, selected);
        Assert.Equal(selected, view.SelectedGroupId);
        Assert.Equal(Id(3), view.Groups.Single(g => g.IsActive).Id);
        Assert.Contains(Id(3).ToString(), view.ActiveGroupText);
    }

    [Fact]
    public void RemovedBrowseGroupFallsBackToLatestActive()
    {
        var groups = Controller();
        var selected = SettingsOverview.Create(groups, Id(2)).SelectedGroupId;
        groups.RemoveGroup(Id(2), Id(1));
        groups.SelectNextGroup();
        var view = SettingsOverview.Create(groups, selected);
        Assert.Equal(groups.ActiveGroupId, view.SelectedGroupId);
        Assert.Equal(Id(3), view.SelectedGroupId);
    }

    [Fact]
    public void CandidateOverlayIsGroupScopedDeduplicatedAndNeverChangesSettings()
    {
        var controller = Controller();
        var before = controller.Settings;
        var saved = before.Items.Select(i => i.Id).ToHashSet();
        var candidate = ItemEditDraft.Create(Id(1), 0);
        var view = SettingsOverview.Create(controller, Id(1), candidate, saved);
        Assert.Equal(candidate.Value.Id, view.Items[0].Id);
        Assert.Equal("新規アイテム（名前未入力）", view.Items[0].Name);
        Assert.Equal("新規・編集中", view.Items[0].EditState);
        Assert.DoesNotContain(SettingsOverview.Create(controller, Id(2), candidate, saved).Items, r => r.Id == candidate.Value.Id);
        Assert.Same(before, controller.Settings);
        candidate.Name = "追加候補"; candidate.Target = @"C:\not-installed\candidate.exe";
        Assert.True(candidate.TryAccept(out var item));
        controller.AddItem(item);
        view = SettingsOverview.Create(controller, Id(1), candidate, saved);
        Assert.Equal("新規・未保存", Assert.Single(view.Items, r => r.Id == item.Id).EditState);
        Assert.Equal(view.Items.Count, view.Items.Select(i => i.Id).Distinct().Count());
        saved.Add(item.Id); // Simulate successful persistence, even if the subsequent Shell update fails.
        Assert.Equal("", Assert.Single(SettingsOverview.Create(controller, Id(1), null, saved).Items, r => r.Id == item.Id).EditState);
        Assert.Equal(before.ActiveGroupId, controller.ActiveGroupId);
    }

    private sealed class MemoryStore : ISettingsStore
    {
        public int Saves { get; private set; }
        public bool Fail { get; init; }
        public SettingsLoadResult Load() => throw new InvalidOperationException("Load must not run");
        public SettingsSaveResult Save(LauncherSettings settings)
        {
            Saves++;
            return Fail ? new(false, [new("$", "Injected", "save failed")]) : new(true, []);
        }
    }

    private static JumpListService Service(GroupController groups, MemoryStore store,
        Action<System.Collections.Generic.IReadOnlyList<System.Windows.Shell.JumpTask>> apply) =>
        new(groups, new M2JumpTasksAdapter(new SampleJumpTasks(Path.Combine(AppContext.BaseDirectory, "JumpCommand.exe"))),
            store, apply, _ => { });

    [Fact]
    public void BrowseDoesNotSaveApplyOrInitializeService()
    {
        var groups = Controller();
        var store = new MemoryStore();
        var applied = 0;
        var service = Service(groups, store, _ => applied++);
        var settings = groups.Settings;
        var first = SettingsOverview.Create(groups);
        var second = SettingsOverview.Create(groups, Id(2));
        var third = SettingsOverview.Create(groups, Id(3));
        Assert.Equal(Id(1), first.SelectedGroupId);
        Assert.Equal(Id(2), second.SelectedGroupId);
        Assert.Equal(Id(3), third.SelectedGroupId);
        Assert.Same(settings, groups.Settings);
        Assert.Equal(0, store.Saves);
        Assert.Equal(0, applied);
        Assert.Null(service.LastSaveResult);
        Assert.False(service.ShellStateKnown);
        // Projection has no launch/IPC dependency; targets are deliberately nonexistent.
    }

    [Theory]
    [InlineData(GroupCommand.Next)]
    [InlineData(GroupCommand.Previous)]
    public void SuccessfulNavigationRefreshesActiveAndKeepsBrowse(GroupCommand command)
    {
        var groups = new GroupController();
        var selected = groups.ActiveGroupId;
        var store = new MemoryStore();
        var applied = 0;
        var service = Service(groups, store, _ => applied++);
        Assert.Equal(1, service.ChangeGroup(command));
        var view = SettingsOverview.Create(groups, selected);
        Assert.Equal(selected, view.SelectedGroupId);
        Assert.Equal(M2Settings.SecondGroupId, view.Groups.Single(g => g.IsActive).Id);
        Assert.Contains(M2Settings.SecondGroupId.ToString(), view.ActiveGroupText);
        Assert.Equal(1, applied);
        Assert.Equal(1, store.Saves);
    }

    [Theory]
    [InlineData(GroupCommand.Next, false)]
    [InlineData(GroupCommand.Previous, false)]
    [InlineData(GroupCommand.Next, true)]
    [InlineData(GroupCommand.Previous, true)]
    public void FailedApplyNeverDisplaysCandidateAndKeepsBrowse(GroupCommand command, bool failRestore)
    {
        var groups = new GroupController();
        var selected = M2Settings.SecondGroupId;
        var store = new MemoryStore();
        var applied = 0;
        var service = Service(groups, store, _ =>
        {
            if (++applied == 1 || failRestore) throw new InvalidOperationException("injected Apply failure");
        });
        Assert.Throws<InvalidOperationException>(() => service.ChangeGroup(command));
        var view = SettingsOverview.Create(groups, selected);
        Assert.Equal(selected, view.SelectedGroupId);
        Assert.Equal(M2Settings.FirstGroupId, view.Groups.Single(g => g.IsActive).Id);
        Assert.Contains(M2Settings.FirstGroupId.ToString(), view.ActiveGroupText);
        Assert.Equal(0, store.Saves);
        Assert.Equal(2, applied);
        Assert.Equal(!failRestore, service.ShellStateKnown);
    }

    [Fact]
    public void SaveFailureStillDisplaysCommittedActiveWithIndependentBrowse()
    {
        var groups = new GroupController();
        var selected = groups.ActiveGroupId;
        var store = new MemoryStore { Fail = true };
        var service = Service(groups, store, _ => { });
        service.ChangeGroup(GroupCommand.Next);
        var view = SettingsOverview.Create(groups, selected);
        Assert.Equal(selected, view.SelectedGroupId);
        Assert.Equal(M2Settings.SecondGroupId, view.Groups.Single(g => g.IsActive).Id);
        Assert.False(service.LastSaveResult!.Success);
    }
}
