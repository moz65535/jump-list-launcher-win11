using System.Text.Json;

namespace Launcher.Tests;

public sealed class ItemEditorTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "JumpListLauncher-ItemEditorTests", Guid.NewGuid().ToString("N"));
    private JsonSettingsStore Store => new(directory, _ => { });
    private static M2JumpTasksAdapter Tasks() => new(new SampleJumpTasks(IpcIntegrationTests.Helper));
    private static string Json(LauncherSettings s) => JsonSerializer.Serialize(s);
    public static TheoryData<TargetType, string> Targets => new()
    {
        { TargetType.Executable, @"C:\not-installed\app.exe" },
        { TargetType.Shortcut, @"C:\not-installed\app.lnk" },
        { TargetType.InternetShortcut, @"C:\not-installed\app.url" },
        { TargetType.Uri, "custom-scheme:example" },
        { TargetType.Folder, @"C:\not-created\folder" },
        { TargetType.KnownFolder, "{374DE290-123F-4565-9164-39C4925E467B}" },
        { TargetType.ShellItem, "shell:Downloads" }
    };
    private static LauncherItem Item(TargetType type = TargetType.Executable, string target = @"C:\missing\app.exe") => new()
    {
        Id = Guid.NewGuid(), GroupId = M2Settings.FirstGroupId, Order = 45, Name = "既存項目", TargetType = type, Target = target,
        Description = "保持する説明", Icon = new() { Mode = IconMode.Resource, Path = @"C:\icons.dll", ResourceIndex = -7 }
    };

    [Theory, MemberData(nameof(Targets))]
    public void AllSevenTypesCanBeAddedEditedSavedAndReloadedWithoutTargetExistence(TargetType type, string target)
    {
        var live = new GroupController();
        var original = live.Settings.Items.ToArray();
        var editor = new GroupEditor(live);
        var field = ItemEditDraft.Create(live.ActiveGroupId, 0);
        field.Name = "長い日本語のアイテム名・追加";
        field.TargetType = type;
        field.Target = target;
        field.Description = "詳細保持";
        field.IconMode = IconMode.Resource;
        field.IconPath = @"C:\icons.dll";
        field.ResourceIndexText = "-8";
        if (type == TargetType.Executable)
        {
            field.Arguments = "--example \"日本語\"";
            field.WorkingDirectory = @"C:\not-created";
            field.WindowState = LaunchWindowState.Maximized;
            field.RunAsAdministrator = true;
        }
        if (type == TargetType.Shortcut) field.SourceShortcutPath = target;
        Assert.True(field.TryAccept(out var added), field.ErrorSummary);
        editor.AddItem(added);
        var accepted = editor.Draft.FindItem(added.Id);
        Assert.Equal(2, accepted.Order);
        Assert.Equal(live.ActiveGroupId, accepted.GroupId);
        Assert.DoesNotContain(original, i => i.Id == added.Id);
        var edit = new ItemEditDraft(accepted) { Name = "変更後", Target = target, Enabled = false };
        Assert.True(edit.TryAccept(out var edited), edit.ErrorSummary);
        editor.UpdateItem(edited);
        Assert.Equal(accepted with { Name = "変更後", Enabled = false }, editor.Draft.FindItem(added.Id));
        Assert.Equal(original, live.Settings.Items);
        var applies = 0;
        var service = new JumpListService(live, Tasks(), Store, _ =>
        {
            applies++;
            Assert.Equal(Json(live.Settings), Json(Store.Load().Settings!));
        }, _ => { });
        Assert.True(editor.Save(service).Saved);
        Assert.Equal(1, applies);
        Assert.False(editor.HasChanges);
        var restarted = new GroupController(Store.Load().Settings!);
        Assert.Equal(Json(live.Settings), Json(restarted.Settings));
        Assert.Equal(edited, restarted.FindItem(added.Id));
        Assert.All(original, i => Assert.Equal(i, restarted.FindItem(i.Id)));
        Assert.Equal(M2Settings.FirstGroupId, restarted.ActiveGroupId);
        editor.DeleteItem(added.Id);
        Assert.True(editor.Save(service).Saved);
        Assert.DoesNotContain(Store.Load().Settings!.Items, i => i.Id == added.Id);
    }

    [Fact]
    public void MixedItemAndGroupChangesCancelWithoutPersistenceOrPublication()
    {
        var live = new GroupController();
        var before = Json(live.Settings);
        var editor = new GroupEditor(live);
        var group = editor.Add("追加先");
        var draft = ItemEditDraft.Create(group, 0);
        draft.Name = "追加"; draft.Target = @"C:\new.exe";
        Assert.True(draft.TryAccept(out var item));
        editor.AddItem(item);
        var first = editor.Draft.Settings.Items[0];
        editor.UpdateItem(first with { Name = "変更", Target = @"C:\changed.exe", Enabled = false });
        editor.DeleteItem(editor.Draft.Settings.Items[1].Id);
        editor.Rename(M2Settings.FirstGroupId, "グループ変更");
        Assert.True(editor.HasChanges);
        Assert.Equal(before, Json(live.Settings));
        editor.Cancel();
        Assert.False(editor.HasChanges);
        Assert.Equal(before, Json(editor.Draft.Settings));
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void FreshIdsMembershipTailOrderAndUnchangedItemsAreProtected()
    {
        var original = Item();
        var live = new GroupController(M2Settings.Create() with { Items = [original] });
        var editor = new GroupEditor(live);
        var ids = new HashSet<Guid>();
        for (var i = 0; i < 20; i++)
        {
            var draft = ItemEditDraft.Create(live.ActiveGroupId, 0);
            draft.Name = "同名"; draft.Target = @"C:\missing.exe";
            Assert.True(draft.TryAccept(out var item));
            Assert.True(ids.Add(item.Id));
            editor.AddItem(item);
            Assert.Equal(46 + i, editor.Draft.FindItem(item.Id).Order);
        }
        Assert.Equal(original, editor.Draft.FindItem(original.Id));
        var before = Json(editor.Draft.Settings);
        Assert.Throws<ArgumentException>(() => editor.AddItem(original));
        Assert.Throws<ArgumentException>(() => editor.AddItem(original with { Id = Guid.NewGuid(), GroupId = Guid.NewGuid() }));
        Assert.Throws<ArgumentException>(() => editor.UpdateItem(original with { Order = 0 }));
        Assert.Throws<ArgumentException>(() => editor.UpdateItem(original with { GroupId = M2Settings.SecondGroupId }));
        Assert.Equal(before, Json(editor.Draft.Settings));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedSaveKeepsMixedDraftAndLastGoodBytesForRetry(bool throws)
    {
        var live = new GroupController();
        Assert.True(Store.Save(live.Settings).Success);
        var before = File.ReadAllBytes(Store.FilePath);
        var editor = new GroupEditor(live);
        var original = live.Settings.Items[0];
        editor.UpdateItem(original with { Name = "保持する入力", Enabled = false });
        editor.DeleteItem(live.Settings.Items[1].Id);
        editor.Add("新グループ");
        var expected = Json(editor.Draft.Settings);
        var applies = 0;
        var failing = new FailingStore(throws);
        var service = new JumpListService(live, Tasks(), failing, _ => applies++, _ => { });
        Assert.False(editor.Save(service).Saved);
        Assert.Equal(0, applies);
        Assert.Equal(expected, Json(editor.Draft.Settings));
        Assert.Equal(original, live.FindItem(original.Id));
        Assert.Equal(before, File.ReadAllBytes(Store.FilePath));
        service = new(live, Tasks(), Store, _ => applies++, _ => { });
        Assert.True(editor.Save(service).Saved);
        Assert.Equal(expected, Json(Store.Load().Settings!));
    }
    private sealed class FailingStore(bool throws) : ISettingsStore
    {
        public SettingsLoadResult Load() => new(SettingsLoadStatus.Missing, null, []);
        public SettingsSaveResult Save(LauncherSettings settings) => throws ? throw new IOException("disk full")
            : new(false, [new("$", "IoError", "disk full")]);
    }

    [Theory, MemberData(nameof(Targets))]
    public void TypeChangesDoNotSilentlyClearExistingFields(TargetType type, string target)
    {
        var original = Item() with { Arguments = "--keep", WorkingDirectory = @"C:\keep", WindowState = LaunchWindowState.Minimized,
            RunAsAdministrator = true, SourceShortcutPath = @"C:\keep.lnk" };
        var draft = new ItemEditDraft(original) { TargetType = type, Target = target };
        Assert.Equal(original.Arguments, draft.Arguments);
        Assert.Equal(original.WorkingDirectory, draft.WorkingDirectory);
        Assert.Equal(original.Icon, draft.Value.Icon);
        Assert.Equal(original.SourceShortcutPath, draft.SourceShortcutPath);
        Assert.False(draft.TryAccept(out _));
        draft.ClearUnusedOptions();
        Assert.True(draft.TryAccept(out _), draft.ErrorSummary);
        Assert.Equal(original.Icon, draft.Value.Icon);
        Assert.Equal(original.Id, draft.Value.Id);
        Assert.Equal(original.Order, draft.Value.Order);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankNameAndTargetErrorsAreFieldSpecific(string value)
    {
        var draft = new ItemEditDraft(Item()) { Name = value, Target = value };
        Assert.False(draft.TryAccept(out _));
        Assert.NotEmpty(draft.NameError);
        Assert.NotEmpty(draft.TargetError);
        Assert.True(draft.HasChanges);
    }

    [Theory]
    [InlineData(TargetType.Executable, "relative.exe")]
    [InlineData(TargetType.Executable, @"C:\wrong.txt")]
    [InlineData(TargetType.Shortcut, @"C:\wrong.exe")]
    [InlineData(TargetType.InternetShortcut, @"C:\wrong.lnk")]
    [InlineData(TargetType.Uri, "https://example.com/white space")]
    [InlineData(TargetType.KnownFolder, "00000000-0000-0000-0000-000000000000")]
    [InlineData(TargetType.KnownFolder, "not-a-guid")]
    [InlineData(TargetType.ShellItem, "Downloads")]
    public void InvalidSyntaxStaysInFieldBuffer(TargetType type, string value)
    {
        var draft = new ItemEditDraft(Item(type, value));
        Assert.False(draft.TryAccept(out _));
        Assert.NotEmpty(draft.TargetError);
        Assert.Equal(value, draft.Target);
    }

    [Fact]
    public void LimitsEnumsIconAndCommandOptionsUseExistingRules()
    {
        var draft = new ItemEditDraft(Item()) { Name = new string('名', SettingsValidation.MaximumTextLength) };
        Assert.True(draft.TryAccept(out _));
        draft.Name += "超";
        Assert.False(draft.TryAccept(out _));
        draft.Name = "修正";
        draft.TargetType = (TargetType)999;
        Assert.False(draft.TryAccept(out _));
        draft.TargetType = TargetType.Executable;
        draft.WorkingDirectory = "relative";
        Assert.False(draft.TryAccept(out _));
        Assert.NotEmpty(draft.WorkingDirectoryError);
        draft.WorkingDirectory = null;
        draft.Arguments = "\0";
        Assert.False(draft.TryAccept(out _));
        draft.Arguments = "";
        draft.ResourceIndexText = "bad";
        Assert.False(draft.TryAccept(out _));
        Assert.Equal(-7, draft.Value.Icon.ResourceIndex);
        draft.ResourceIndexText = "-19";
        Assert.True(draft.TryAccept(out var accepted));
        Assert.Equal(-19, accepted.Icon.ResourceIndex);
        draft.IconPath = " ";
        Assert.False(draft.TryAccept(out _));
        Assert.NotEmpty(draft.IconPathError);
    }

    [Fact]
    public void ImportIsReportedAndRetainedUntilExplicitlyChanged()
    {
        var original = Item(TargetType.Shortcut, @"C:\keep.lnk") with { ShortcutMode = ShortcutMode.Import };
        var draft = new ItemEditDraft(original) { Name = "変更" };
        Assert.False(draft.TryAccept(out _));
        Assert.Equal(ShortcutMode.Import, draft.Value.ShortcutMode);
        Assert.Contains("Import", draft.ErrorSummary);
        Assert.Equal(original, new ItemEditDraft(original).Value);
    }

    [Fact]
    public void ItemChangesPreserveLatestActiveAndGroupsCanOnlyBeDeletedWhenEmpty()
    {
        var live = new GroupController();
        var editor = new GroupEditor(live);
        foreach (var item in live.Settings.Items.Where(i => i.GroupId == M2Settings.FirstGroupId)) editor.DeleteItem(item.Id);
        Assert.Null(editor.DeleteBlockReason(M2Settings.FirstGroupId));
        editor.Rename(M2Settings.FirstGroupId, "空にしたグループ");
        live.SelectNextGroup();
        editor.Synchronize();
        var service = new JumpListService(live, Tasks(), Store, _ => { }, _ => { });
        Assert.True(editor.Save(service).Saved);
        Assert.Equal(M2Settings.SecondGroupId, live.ActiveGroupId);
        Assert.Equal(M2Settings.SecondGroupId, Store.Load().Settings!.ActiveGroupId);
    }

    [Theory, MemberData(nameof(Targets))]
    public void JumpListProjectionUsesExistingHelperWithGuidAndIconOnly(TargetType type, string target)
    {
        var item = Item(type, target) with { Name = "表示名", Description = "説明" };
        var settings = M2Settings.Create() with { Items = [item] };
        var tasks = Tasks().Create(settings, item.GroupId);
        Assert.Equal(3, tasks.Count);
        Assert.Equal(IpcIntegrationTests.Helper, tasks[0].ApplicationPath);
        Assert.Equal("--run-item " + item.Id.ToString(AppIdentity.IsDev ? "N" : "D"), tasks[0].Arguments);
        Assert.Equal(item.Name, tasks[0].Title);
        Assert.Equal(item.Icon.Path, tasks[0].IconResourcePath);
        Assert.Equal(-7, tasks[0].IconResourceIndex);
        Assert.Equal(2, Tasks().Create(settings with { Items = [item with { Enabled = false }] }, item.GroupId).Count);
        Assert.Equal(2, Tasks().Create(settings with { Groups = settings.Groups.Select(g => g with { Enabled = false }).ToArray() }, item.GroupId).Count);
    }

    private static LauncherSettings ReorderSettings()
    {
        var settings = M2Settings.Create(1);
        return settings with { Items = settings.Items.Where(i => i.GroupId == M2Settings.SecondGroupId).Concat(new[]
        {
            Item() with { Name = "A", Order = 9, Arguments = "--keep", WorkingDirectory = @"C:\keep", RunAsAdministrator = true, WindowState = LaunchWindowState.Maximized },
            Item(TargetType.Shortcut, @"C:\keep.lnk") with { Name = "B", Order = 9, SourceShortcutPath = @"C:\keep.lnk", ShortcutMode = ShortcutMode.Import, Enabled = false },
            Item(TargetType.Uri, "custom-scheme:keep") with { Name = "C", Order = 500 }
        }).ToArray() };
    }

    private static LauncherItem[] Ordered(LauncherSettings settings) => settings.Items
        .Where(i => i.GroupId == M2Settings.FirstGroupId).OrderBy(i => i.Order).ThenBy(i => i.Id).ToArray();

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void MoveAdjacentItemUsesDisplayOrderPreservesFieldsAndCanBeCancelled(int offset)
    {
        var live = new GroupController(ReorderSettings());
        var original = live.Settings;
        var editor = new GroupEditor(live);
        var expected = Ordered(original).Select(i => i.Id).ToArray();
        var index = offset == 1 ? 0 : expected.Length - 1;
        var selected = expected[index];
        (expected[index], expected[index + offset]) = (expected[index + offset], expected[index]);
        Assert.True(editor.CanMoveItem(selected, offset));
        Assert.True(editor.MoveItem(selected, offset));
        Assert.Equal(expected, Ordered(editor.Draft.Settings).Select(i => i.Id));
        Assert.Equal(new[] { 0, 1, 2 }, Ordered(editor.Draft.Settings).Select(i => i.Order));
        Assert.Equal(expected, SettingsOverview.Create(editor.Draft, M2Settings.FirstGroupId).Items.Select(i => i.Id));
        foreach (var item in original.Items)
        {
            var changed = editor.Draft.FindItem(item.Id);
            Assert.Equal(item with { Order = changed.Order }, changed); // Every non-order field, including GUID and icon.
        }
        Assert.Equal(original.Items.Where(i => i.GroupId == M2Settings.SecondGroupId),
            editor.Draft.Settings.Items.Where(i => i.GroupId == M2Settings.SecondGroupId));
        Assert.Equal(original.ActiveGroupId, editor.Draft.ActiveGroupId);
        Assert.Equal(original.Groups, editor.Draft.Settings.Groups);
        Assert.Equal(original.AppSettings, editor.Draft.Settings.AppSettings);
        Assert.Same(original, live.Settings);
        Assert.True(editor.HasChanges);
        Assert.False(File.Exists(Store.FilePath));
        editor.Cancel();
        Assert.False(editor.HasChanges);
        Assert.Equal(Json(original), Json(editor.Draft.Settings));
    }

    [Fact]
    public void MoveBoundariesEmptySingleAndMissingSelectionAreNoOps()
    {
        foreach (var count in new[] { 0, 1, 3 })
        {
            var settings = ReorderSettings();
            settings = settings with { Items = settings.Items.Where(i => i.GroupId != M2Settings.FirstGroupId)
                .Concat(Ordered(settings).Take(count)).ToArray() };
            var editor = new GroupEditor(new(settings));
            var before = editor.Draft.Settings;
            var items = Ordered(before);
            var first = items.FirstOrDefault()?.Id ?? Guid.Empty;
            var last = items.LastOrDefault()?.Id ?? Guid.Empty;
            Assert.False(editor.CanMoveItem(null, 1));
            Assert.False(editor.CanMoveItem(first, -1));
            Assert.False(editor.CanMoveItem(last, 1));
            Assert.False(editor.MoveItem(first, -1));
            Assert.False(editor.MoveItem(last, 1));
            Assert.False(editor.MoveItem(Guid.Empty, 1));
            Assert.False(editor.MoveItem(first, 0));
            Assert.False(editor.MoveItem(first, int.MaxValue));
            Assert.Same(before, editor.Draft.Settings);
            Assert.False(editor.HasChanges);
        }
    }

    [Fact]
    public void ReorderedItemsRoundTripAndJumpTasksOnlyChangeTheirOrder()
    {
        var settings = ReorderSettings();
        var live = new GroupController(settings with { Items = settings.Items.Select(i => i with { Enabled = true }).ToArray() });
        var editor = new GroupEditor(live);
        var adapter = Tasks();
        var before = adapter.Create(live.Settings, M2Settings.FirstGroupId);
        var first = Ordered(live.Settings)[0].Id;
        Assert.True(editor.MoveItem(first, 1));
        var expected = Ordered(editor.Draft.Settings).Select(i => i.Id).ToArray();
        var applies = 0;
        Assert.True(editor.Save(new(live, adapter, Store, _ => applies++, _ => { })).Saved);
        Assert.Equal(1, applies);
        var restarted = new GroupController(Store.Load().Settings!);
        Assert.Equal(expected, Ordered(restarted.Settings).Select(i => i.Id));
        Assert.Equal(M2Settings.SecondGroupId, restarted.ActiveGroupId);
        var tasks = adapter.Create(restarted.Settings, M2Settings.FirstGroupId);
        Assert.Equal(Ordered(restarted.Settings).Where(i => i.Enabled).Select(i => i.Name), tasks.SkipLast(2).Select(t => t.Title));
        // Includes RunItem GUID arguments, navigation commands, targets and icon metadata.
        foreach (var task in before)
        {
            var after = tasks.Single(t => t.Title == task.Title);
            Assert.Equal((task.Arguments, task.ApplicationPath, task.WorkingDirectory, task.Description, task.IconResourcePath, task.IconResourceIndex),
                (after.Arguments, after.ApplicationPath, after.WorkingDirectory, after.Description, after.IconResourcePath, after.IconResourceIndex));
        }
        Assert.Equal(before.TakeLast(2).Select(t => t.Title), tasks.TakeLast(2).Select(t => t.Title));
        Assert.False(editor.HasChanges);
    }

    [Fact]
    public void FailedReorderSaveRetainsDraftAndRetrySeparatesShellFailure()
    {
        var live = new GroupController(ReorderSettings());
        Assert.True(Store.Save(live.Settings).Success);
        var bytes = File.ReadAllBytes(Store.FilePath);
        var original = live.Settings;
        var editor = new GroupEditor(live);
        Assert.True(editor.MoveItem(Ordered(original)[0].Id, 1));
        var draft = Json(editor.Draft.Settings);
        var applies = 0;
        var failed = editor.Save(new(live, Tasks(), new FailingStore(false), _ => applies++, _ => { }));
        Assert.False(failed.Saved);
        Assert.True(editor.HasChanges);
        Assert.Equal(draft, Json(editor.Draft.Settings));
        Assert.Same(original, live.Settings);
        Assert.Equal(bytes, File.ReadAllBytes(Store.FilePath));
        Assert.Equal(0, applies);
        var retry = editor.Save(new(live, Tasks(), Store, _ => throw new IOException("fake Shell failure"), _ => { }));
        Assert.True(retry.Saved);
        Assert.False(retry.ShellUpdated);
        Assert.Equal("ShellUpdateFailed", Assert.Single(retry.Errors).Code);
        Assert.Equal(draft, Json(Store.Load().Settings!));
        Assert.False(editor.HasChanges);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
