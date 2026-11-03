using System.Text.Json;
using System.Windows.Shell;

namespace Launcher.Tests;

public sealed class GroupEditorTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "JumpListLauncher-GroupEditorTests", Guid.NewGuid().ToString("N"));
    private JsonSettingsStore Store => new(directory, _ => { });
    private static M2JumpTasksAdapter Tasks() => new(new SampleJumpTasks(IpcIntegrationTests.Helper));
    private static string Json(LauncherSettings settings) => JsonSerializer.Serialize(settings);
    private static GroupController EmptyGroups(int count = 2)
    {
        var s = M2Settings.Create();
        var groups = Enumerable.Range(0, count).Select(i => new LauncherGroup { Id = Guid.NewGuid(), Name = "同名", Order = i }).ToArray();
        return new(s with { Groups = groups, ActiveGroupId = groups[0].Id, Items = [] });
    }
    private sealed class MemoryStore : ISettingsStore
    {
        public int Saves;
        public LauncherSettings? Saved;
        public Func<LauncherSettings, SettingsSaveResult> OnSave = _ => new(true, []);
        public SettingsLoadResult Load() => new(SettingsLoadStatus.Missing, null, []);
        public SettingsSaveResult Save(LauncherSettings settings)
        {
            Saves++;
            var result = OnSave(settings);
            if (result.Success) Saved = settings;
            return result;
        }
    }

    [Fact]
    public void DraftAddRenameDeleteCancelNeverMutateLiveStoreOrShell()
    {
        var live = new GroupController();
        var editor = new GroupEditor(live);
        var original = live.Settings;
        var before = Json(original);
        var store = new MemoryStore();
        var applies = 0;
        var service = new JumpListService(live, Tasks(), store, _ => applies++, _ => { });
        var added = editor.Add("新グループ");
        editor.Rename(M2Settings.FirstGroupId, "名前変更");
        editor.Delete(added);
        Assert.True(editor.HasChanges);
        Assert.Same(original, live.Settings);
        Assert.Equal(before, Json(live.Settings));
        Assert.Equal(0, store.Saves);
        Assert.Equal(0, applies);
        editor.Cancel();
        Assert.False(editor.HasChanges);
        Assert.Equal(before, Json(editor.Draft.Settings));
        Assert.Equal(0, store.Saves);
        Assert.Equal(0, applies);
        Assert.True(editor.Save(service).Saved); // No-op must not write either.
        Assert.Equal(0, store.Saves);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t\r\n")]
    public void InvalidNamesAreRejectedAtomically(string name)
    {
        var live = new GroupController();
        var editor = new GroupEditor(live);
        var before = editor.Draft.Settings;
        Assert.Throws<ArgumentException>(() => editor.Add(name));
        Assert.Throws<ArgumentException>(() => editor.Rename(M2Settings.FirstGroupId, name));
        Assert.Same(before, editor.Draft.Settings);
        Assert.False(editor.HasChanges);
    }

    [Fact]
    public void MaximumNameDuplicateAndWhitespaceRulesComeFromExistingValidation()
    {
        var live = new GroupController();
        var editor = new GroupEditor(live);
        var maximum = new string('名', SettingsValidation.MaximumTextLength);
        editor.Rename(M2Settings.FirstGroupId, maximum);
        var duplicate = editor.Add(maximum);
        Assert.NotEqual(M2Settings.FirstGroupId, duplicate);
        var before = editor.Draft.Settings;
        Assert.Throws<ArgumentException>(() => editor.Add(maximum + "名"));
        Assert.Throws<ArgumentException>(() => editor.Rename(duplicate, maximum + "名"));
        Assert.Same(before, editor.Draft.Settings);
        editor.Rename(duplicate, " 前後空白 ");
        Assert.Equal(" 前後空白 ", editor.Draft.Settings.Groups.Single(g => g.Id == duplicate).Name);
    }

    [Fact]
    public void RenamePreservesGuidsMembershipOrderAndAllItemFields()
    {
        var settings = M2Settings.Create();
        settings = settings with { Groups = settings.Groups.Select(g => g with { Order = 27 }).ToArray() };
        var live = new GroupController(settings);
        var editor = new GroupEditor(live);
        editor.Rename(M2Settings.FirstGroupId, "変更");
        Assert.Equal(live.Settings.Items, editor.Draft.Settings.Items);
        Assert.Equal(live.Settings.Groups.Select(g => (g.Id, g.Order, g.Enabled)),
            editor.Draft.Settings.Groups.Select(g => (g.Id, g.Order, g.Enabled)));
        editor.Rename(M2Settings.FirstGroupId, settings.Groups[0].Name);
        Assert.False(editor.HasChanges);
    }

    [Fact]
    public void GroupsWithItemsAreBlockedWithoutMovingOrDeletingItems()
    {
        var live = new GroupController();
        var editor = new GroupEditor(live);
        var before = Json(editor.Draft.Settings);
        Assert.Contains("2 個", editor.DeleteBlockReason(M2Settings.FirstGroupId));
        Assert.Throws<InvalidOperationException>(() => editor.Delete(M2Settings.FirstGroupId));
        Assert.Equal(before, Json(editor.Draft.Settings));
        Assert.False(editor.HasChanges);
    }

    [Fact]
    public void EmptyActiveGroupDeletionChoosesEnabledFallbackAndCancelRestoresIt()
    {
        var live = EmptyGroups(3);
        var editor = new GroupEditor(live);
        var originalActive = live.ActiveGroupId;
        editor.Delete(originalActive);
        Assert.NotEqual(originalActive, editor.Draft.ActiveGroupId);
        Assert.Contains(editor.Draft.Settings.Groups, g => g.Id == editor.Draft.ActiveGroupId && g.Enabled);
        Assert.Equal(originalActive, live.ActiveGroupId);
        editor.Cancel();
        Assert.Equal(originalActive, editor.Draft.ActiveGroupId);
        Assert.Equal(3, editor.Draft.Settings.Groups.Count);
    }

    [Fact]
    public void LastGroupAndLastEnabledGuardsDoNotInventAnInvalidEmptyModel()
    {
        var live = EmptyGroups();
        live.SetGroupEnabled(live.OrderedGroups[1].Id, false);
        var editor = new GroupEditor(live);
        Assert.Contains("最後の有効", editor.DeleteBlockReason(live.ActiveGroupId));
        Assert.Throws<InvalidOperationException>(() => editor.Delete(live.ActiveGroupId));
        editor.Delete(live.OrderedGroups[1].Id);
        Assert.Contains("最後のグループ", editor.DeleteBlockReason(live.ActiveGroupId));
        Assert.Throws<InvalidOperationException>(() => editor.Delete(live.ActiveGroupId));
    }

    [Fact]
    public void SaveUsesExistingAtomicStoreAndReloadPreservesItemsGuidsAndBackup()
    {
        var live = new GroupController();
        Assert.True(Store.Save(live.Settings).Success);
        var originalBytes = File.ReadAllBytes(Store.FilePath);
        var items = live.Settings.Items.ToArray();
        var editor = new GroupEditor(live);
        var added = editor.Add("保存して再起動");
        editor.Rename(M2Settings.SecondGroupId, "変更後");
        var applies = 0;
        var service = new JumpListService(live, Tasks(), Store, _ =>
        {
            applies++;
            Assert.Equal(Json(live.Settings), Json(Store.Load().Settings!)); // Persistence precedes publication.
        }, _ => { });
        var result = editor.Save(service);
        Assert.True(result.Saved);
        Assert.True(result.ShellUpdated);
        Assert.False(editor.HasChanges);
        Assert.Equal(1, applies);
        Assert.Equal(originalBytes, File.ReadAllBytes(Store.BackupPath));
        var restarted = new GroupController(Store.Load().Settings!);
        Assert.Contains(restarted.Settings.Groups, g => g.Id == added && g.Name == "保存して再起動");
        Assert.Equal(items, restarted.Settings.Items);
        Assert.Equal(M2Settings.FirstGroupId, restarted.ActiveGroupId);
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public void DeleteSaveAndReloadKeepAValidActiveAndAllItems()
    {
        var live = EmptyGroups(3);
        var editor = new GroupEditor(live);
        var deleted = live.ActiveGroupId;
        editor.Delete(deleted);
        var service = new JumpListService(live, Tasks(), Store, _ => { }, _ => { });
        Assert.True(editor.Save(service).Saved);
        var loaded = Store.Load().Settings!;
        Assert.DoesNotContain(loaded.Groups, g => g.Id == deleted);
        Assert.Contains(loaded.Groups, g => g.Id == loaded.ActiveGroupId && g.Enabled);
        Assert.Empty(SettingsValidation.Validate(loaded));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveFailureOrExceptionKeepsDraftLiveAndShellForRetry(bool throws)
    {
        var live = new GroupController();
        var editor = new GroupEditor(live);
        var original = live.Settings;
        var id = editor.Add("失敗しても残す");
        var applies = 0;
        var store = new MemoryStore { OnSave = _ => throws ? throw new IOException("disk") : new(false, [new("$", "IoError", "disk")]) };
        var service = new JumpListService(live, Tasks(), store, _ => applies++, _ => { });
        service.Initialize();
        Assert.False(editor.Save(service).Saved);
        Assert.Same(original, live.Settings);
        Assert.Contains(editor.Draft.Settings.Groups, g => g.Id == id);
        Assert.True(editor.HasChanges);
        Assert.Equal(1, applies); // Only initialization, not the failed save.
        Assert.True(service.ShellStateKnown);
        store.OnSave = _ => new(true, []);
        Assert.True(editor.Save(service).Saved);
        Assert.False(editor.HasChanges);
        Assert.Contains(live.Settings.Groups, g => g.Id == id);
        Assert.Equal(2, applies);
    }

    [Fact]
    public void RealLockedFileSaveFailureRetainsLastGoodBytesAndDraft()
    {
        var live = new GroupController();
        Assert.True(Store.Save(live.Settings).Success);
        var before = File.ReadAllBytes(Store.FilePath);
        var editor = new GroupEditor(live);
        editor.Rename(M2Settings.FirstGroupId, "保存失敗");
        var applies = 0;
        var service = new JumpListService(live, Tasks(), Store, _ => applies++, _ => { });
        using (var held = new FileStream(Store.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.False(editor.Save(service).Saved);
        Assert.True(editor.HasChanges);
        Assert.Equal(before, File.ReadAllBytes(Store.FilePath));
        Assert.Equal(0, applies);
        Assert.True(editor.Save(service).Saved);
    }

    [Fact]
    public void CorruptSettingsCannotBeOverwrittenFromAnExistingDraft()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Store.FilePath, "broken");
        var live = new GroupController();
        var editor = new GroupEditor(live);
        editor.Add("追加");
        var applies = 0;
        var service = new JumpListService(live, Tasks(), Store, _ => applies++, _ => { });
        Assert.False(editor.Save(service).Saved);
        Assert.Equal("broken", File.ReadAllText(Store.FilePath));
        Assert.True(editor.HasChanges);
        Assert.Equal(0, applies);
    }

    [Fact]
    public void ShellFailureAfterSuccessfulPersistenceIsReportedAsSavedButUnknown()
    {
        var live = new GroupController();
        var store = new MemoryStore();
        var editor = new GroupEditor(live);
        var id = editor.Add("保存済み");
        var service = new JumpListService(live, Tasks(), store, _ => throw new InvalidOperationException("Shell failed"), _ => { });
        var result = editor.Save(service);
        Assert.True(result.Saved);
        Assert.False(result.ShellUpdated);
        Assert.Equal("ShellUpdateFailed", result.Errors.Single().Code);
        Assert.False(service.ShellStateKnown);
        Assert.False(editor.HasChanges);
        Assert.Contains(live.Settings.Groups, g => g.Id == id);
        Assert.Equal(Json(live.Settings), Json(store.Saved!));
    }

    [Fact]
    public void IpcActiveChangeIsMergedWithoutDiscardingDraftOrChangingBrowse()
    {
        var live = new GroupController();
        var editor = new GroupEditor(live);
        editor.Rename(M2Settings.FirstGroupId, "変更中");
        live.SelectNextGroup();
        editor.Synchronize();
        Assert.True(editor.HasChanges);
        Assert.Equal("変更中", editor.Draft.Settings.Groups[0].Name);
        var store = new MemoryStore();
        var service = new JumpListService(live, Tasks(), store, _ => { }, _ => { });
        Assert.True(editor.Save(service).Saved);
        Assert.Equal(M2Settings.SecondGroupId, live.ActiveGroupId);
        Assert.Equal(live.ActiveGroupId, store.Saved!.ActiveGroupId);
    }

    [Fact]
    public void DeletingLatestIpcActiveGroupUsesValidDraftFallback()
    {
        var live = EmptyGroups(3);
        var editor = new GroupEditor(live);
        var removed = live.OrderedGroups[1].Id;
        editor.Delete(removed);
        live.SelectGroup(removed);
        var store = new MemoryStore();
        var service = new JumpListService(live, Tasks(), store, _ => { }, _ => { });
        Assert.True(editor.Save(service).Saved);
        Assert.NotEqual(removed, live.ActiveGroupId);
        Assert.Empty(SettingsValidation.Validate(live.Settings));
    }

    [Fact]
    public void OtherLiveChangesBlockStaleSaveAndCancelUsesLatestState()
    {
        var live = new GroupController();
        var editor = new GroupEditor(live);
        editor.Add("下書き");
        var external = live.AddGroup("外部変更");
        var store = new MemoryStore();
        var service = new JumpListService(live, Tasks(), store, _ => throw new Exception("Must not apply"), _ => { });
        var result = editor.Save(service);
        Assert.False(result.Saved);
        Assert.Equal("EditConflict", result.Errors.Single().Code);
        Assert.Equal(0, store.Saves);
        Assert.True(editor.HasChanges);
        editor.Cancel();
        Assert.Contains(editor.Draft.Settings.Groups, g => g.Id == external);
        Assert.False(editor.HasChanges);
    }

    [Fact]
    public void InvalidOrItemChangingCandidateNeverWritesOrPublishes()
    {
        var live = new GroupController();
        var store = new MemoryStore();
        var service = new JumpListService(live, Tasks(), store, _ => throw new Exception("Must not apply"), _ => { });
        var expected = live.Settings;
        Assert.False(service.SaveGroupEdits(expected with { Groups = [] }, expected).Saved);
        Assert.False(service.SaveGroupEdits(expected with { Items = [] }, expected).Saved);
        Assert.False(service.SaveGroupEdits(expected with { ActiveGroupId = Guid.Empty }, expected).Saved);
        live.SelectNextGroup();
        Assert.False(service.SaveGroupEdits(expected, expected).Saved);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public void SaveRejectsReentrantNavigationWhilePublishingThePersistedSnapshot()
    {
        var live = new GroupController();
        var editor = new GroupEditor(live);
        editor.Add("追加");
        JumpListService? service = null;
        service = new(live, Tasks(), new MemoryStore(), _ =>
            Assert.Throws<InvalidOperationException>(() => service!.ChangeGroup(GroupCommand.Next)), _ => { });
        Assert.True(editor.Save(service).Saved);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
