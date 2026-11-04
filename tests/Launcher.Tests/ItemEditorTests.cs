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

    [Theory]
    [InlineData("日本語 アプリ.EXE", TargetType.Executable, "日本語 アプリ")]
    [InlineData("ゲーム リンク.LnK", TargetType.Shortcut, "ゲーム リンク")]
    [InlineData("サイト 案内.uRL", TargetType.InternetShortcut, "サイト 案内")]
    [InlineData("日本語 フォルダー.exe", TargetType.Folder, "日本語 フォルダー.exe")]
    public void SelectedTargetUsesMetadataAndNewCandidateKeepsIdentity(string name, TargetType type, string expectedName)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        if (type == TargetType.Folder) Directory.CreateDirectory(path);
        else File.WriteAllText(path, "not an executable, shortcut or URL; must never be interpreted");
        // Holding the file exclusively proves the classifier does not open the contents.
        using var held = type == TargetType.Folder ? null : new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var draft = ItemEditDraft.Create(M2Settings.SecondGroupId, 0);
        var original = draft.Value;
        Assert.True(draft.TrySelectTarget(path, out var error), error);
        Assert.Equal(original with { Name = expectedName, TargetType = type, Target = path }, draft.Value);
        Assert.Equal(ShortcutMode.Reference, draft.ShortcutMode);
        Assert.Null(draft.SourceShortcutPath);
        Assert.True(draft.TryAccept(out _), draft.ErrorSummary);
    }

    [Theory]
    [InlineData(".bat")]
    [InlineData(".cmd")]
    [InlineData(".ps1")]
    [InlineData(".txt")]
    [InlineData(".dll")]
    public void UnsupportedAndMultipleSelectionsRejectEverythingWithoutChangingInput(string extension)
    {
        Directory.CreateDirectory(directory);
        var rejected = Path.Combine(directory, "未対応" + extension);
        File.WriteAllText(rejected, "keep");
        var allowed = Path.Combine(directory, "allowed.exe");
        File.WriteAllText(allowed, "keep");
        var draft = new ItemEditDraft(Item()) { Name = "編集中の入力", ResourceIndexText = "invalid" };
        var before = draft.Value;
        Assert.False(draft.TrySelectTarget(rejected, out var error));
        Assert.Contains("未対応", error);
        Assert.False(ItemTargetSelection.TryCreate([allowed, rejected], out var selection, out error));
        Assert.Null(selection);
        Assert.Contains("複数", error);
        Assert.Equal(before, draft.Value);
        Assert.Equal("invalid", draft.ResourceIndexText);
        Assert.True(File.Exists(rejected));
        Assert.True(File.Exists(allowed));
    }

    [Theory]
    [InlineData("relative.exe")]
    [InlineData("https://example.com/app.exe")]
    [InlineData("shell:Downloads")]
    [InlineData("C:\\bad\u0000name.exe")]
    [InlineData("C:\\bad\\*.exe")]
    [InlineData("C:\\bad\\app.exe:stream")]
    public void MalformedOrNonFilesystemPathsAreRejected(string path)
    {
        Assert.False(ItemTargetSelection.TryCreate([path], out var selection, out var error));
        Assert.Null(selection);
        Assert.NotEmpty(error);
    }

    [Fact]
    public void BrowseCancellationMissingTargetAndManualTypingPreserveExistingOptions()
    {
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, "新しい リンク.lnk");
        File.WriteAllText(target, "not a shortcut");
        var original = Item() with { Arguments = "--keep", WorkingDirectory = @"C:\keep", WindowState = LaunchWindowState.Maximized,
            RunAsAdministrator = true, SourceShortcutPath = @"C:\keep.lnk", ShortcutMode = ShortcutMode.Import };
        var draft = new ItemEditDraft(original) { ResourceIndexText = "invalid" };
        var notifications = 0;
        draft.Changed += (_, _) => notifications++;
        Assert.False(draft.TrySelectTarget(null, out var error)); // Dialog Cancel result.
        Assert.Empty(error);
        Assert.False(draft.TrySelectTarget(Path.Combine(directory, "missing.exe"), out error));
        Assert.NotEmpty(error);
        Assert.Equal(0, notifications);
        Assert.Same(original, draft.Value);
        Assert.Equal("invalid", draft.ResourceIndexText);
        Assert.True(draft.TrySelectTarget(target, out error), error);
        Assert.Equal(original with { Target = target, TargetType = TargetType.Shortcut }, draft.Value);
        Assert.Equal("invalid", draft.ResourceIndexText);
        Assert.False(draft.TryAccept(out _)); // Options are preserved, even when the new type cannot use them.
        draft.ResourceIndexText = "-7";
        draft.ClearUnusedOptions();
        Assert.True(draft.TryAccept(out _), draft.ErrorSummary);
        draft.Target = "https://example.com/typing";
        Assert.Equal(original.Name, draft.Name);
        Assert.Equal(TargetType.Shortcut, draft.TargetType); // No inference while typing.
    }

    [Fact]
    public void SelectedCandidateSharesReorderSaveCancelAndJumpTaskProjection()
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "新規 リンク.lnk");
        File.WriteAllText(path, "not a shortcut");
        var live = new GroupController(ReorderSettings());
        var before = live.Settings;
        var editor = new GroupEditor(live);
        editor.Rename(M2Settings.FirstGroupId, "変更済みグループ");
        Assert.True(editor.MoveItem(Ordered(before)[0].Id, 1));
        var reordered = Ordered(editor.Draft.Settings).Select(i => i.Id).ToArray();
        var candidate = ItemEditDraft.Create(M2Settings.FirstGroupId, 0); // Browsed group differs from active group.
        Assert.True(candidate.TrySelectTarget(path, out var error), error);
        candidate.Name = "入力し直した名前";
        candidate.RunAsAdministrator = true;
        Assert.True(candidate.TryAccept(out var added), candidate.ErrorSummary);
        editor.AddItem(added);
        Assert.Equal(3, editor.Draft.FindItem(added.Id).Order);
        Assert.Equal(reordered, Ordered(editor.Draft.Settings).Take(3).Select(i => i.Id));
        Assert.Equal(before.Items.Where(i => i.GroupId == M2Settings.SecondGroupId),
            editor.Draft.Settings.Items.Where(i => i.GroupId == M2Settings.SecondGroupId));
        Assert.Same(before, live.Settings);
        Assert.False(File.Exists(Store.FilePath));
        var applies = 0;
        var service = new JumpListService(live, Tasks(), Store, _ => applies++, _ => { });
        Assert.True(editor.Save(service).Saved);
        Assert.Equal(1, applies);
        var saved = Store.Load().Settings!;
        Assert.Equal(M2Settings.SecondGroupId, saved.ActiveGroupId);
        Assert.Equal(path, saved.Items.Single(i => i.Id == added.Id).Target);
        var tasks = Tasks().Create(saved, M2Settings.FirstGroupId);
        var task = Assert.Single(tasks, t => t.Title == candidate.Name);
        Assert.Contains(added.Id.ToString(AppIdentity.IsDev ? "N" : "D"), task.Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Tasks().Create(before, M2Settings.FirstGroupId).TakeLast(2).Select(t => t.Arguments), tasks.TakeLast(2).Select(t => t.Arguments));
        var discarded = ItemEditDraft.Create(M2Settings.FirstGroupId, 0);
        Assert.True(discarded.TrySelectTarget(path, out _));
        Assert.True(discarded.TryAccept(out var next));
        editor.AddItem(next);
        editor.Cancel();
        Assert.Equal(Json(saved), Json(editor.Draft.Settings));
        Assert.DoesNotContain(editor.Draft.Settings.Items, i => i.Id == next.Id);
        Assert.Equal(1, applies);
    }

    [Fact]
    public void NewCandidateRejectsInvalidPendingInputAndPreservesAcceptedEdits()
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "追加.exe");
        File.WriteAllText(path, "not executable");
        Assert.True(ItemTargetSelection.TryCreate([path], out var selection, out _));
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            MainWindow? window = null;
            try
            {
                var live = new GroupController();
                var before = live.Settings;
                var applies = 0;
                window = new(live, new(live, Tasks(), Store, _ => applies++, _ => { }));
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                object? Field(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
                object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
                var editor = (GroupEditor)Field("editor")!;
                var pending = (ItemEditDraft)Field("itemDraft")!;
                pending.Name = "";
                var unchanged = editor.Draft.Settings;
                Assert.False((bool)Call("BeginAddItem", selection)!);
                Assert.Same(pending, Field("itemDraft"));
                Assert.Same(unchanged, editor.Draft.Settings);
                pending.Name = "保持した編集";
                editor.Rename(live.ActiveGroupId, "保持したグループ名");
                Assert.True(editor.MoveItem(before.Items[0].Id, 1));
                // Refresh the existing buffer after reordering, exactly as the reorder UI does.
                Call("SetItemDraft", new ItemEditDraft(editor.Draft.FindItem(pending.Value.Id)) { Name = pending.Name });
                Assert.True((bool)Call("BeginAddItem", selection)!);
                var candidate = (ItemEditDraft)Field("itemDraft")!;
                Assert.True(candidate.IsNew);
                Assert.Equal(path, candidate.Target);
                Assert.Equal(live.ActiveGroupId, candidate.Value.GroupId);
                Assert.DoesNotContain(editor.Draft.Settings.Items, i => i.Id == candidate.Value.Id);
                Assert.Equal("保持した編集", editor.Draft.FindItem(pending.Value.Id).Name);
                Assert.Equal(1, editor.Draft.FindItem(pending.Value.Id).Order);
                Assert.Equal("保持したグループ名", editor.Draft.Settings.Groups.Single(g => g.Id == live.ActiveGroupId).Name);
                Assert.Same(before, live.Settings);
                Assert.Equal(0, applies);
                Assert.False(File.Exists(Store.FilePath));
            }
            catch (Exception exception) { failure = exception; }
            finally { window?.Close(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "In-memory WPF candidate test timed out.");
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    // Routed WPF events below are synthetic and the windows are never shown.
    // They verify UI state ownership without using the operational app or Shell.
    private sealed class ItemUi : IDisposable
    {
        private const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        public GroupController Live { get; }
        public MainWindow Window { get; }
        public GroupEditor Editor => (GroupEditor)Field("editor")!;
        public ItemEditDraft? Buffer => (ItemEditDraft?)Field("itemDraft");
        public System.Windows.Controls.ListBox List => Control<System.Windows.Controls.ListBox>("ItemList");
        public OverviewItemRow[] Rows => List.Items.Cast<OverviewItemRow>().ToArray();
        public readonly UiStore Store = new();
        public bool FailShell;
        public int Applies;
        public ItemUi(bool empty)
        {
            var settings = M2Settings.Create();
            Live = new(empty ? settings with { Items = [] } : settings);
            Window = new(Live, new(Live, Tasks(), Store, _ => { Applies++; if (FailShell) throw new IOException("fake Shell failure"); }, _ => { }));
        }
        private object? Field(string name) => typeof(MainWindow).GetField(name, Flags)!.GetValue(Window);
        public T Control<T>(string name) => (T)Window.FindName(name);
        public object? Call(string name, params object?[] arguments) => typeof(MainWindow).GetMethod(name, Flags)!.Invoke(Window, arguments);
        public void Click(string name) => Control<System.Windows.Controls.Button>(name).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        public void Cancel() => Call("Cancel_Click", null, new System.Windows.RoutedEventArgs());
        public void Revert() => Call("RevertItem_Click", null, EventArgs.Empty);
        public void Apply() => Call("ApplyItem_Click", null, EventArgs.Empty);
        public System.Windows.DragEventArgs Drag(System.Windows.UIElement target, bool drop, params string[] paths)
        {
            var args = (System.Windows.DragEventArgs)Activator.CreateInstance(typeof(System.Windows.DragEventArgs), Flags,
                null, [new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, paths), System.Windows.DragDropKeyStates.LeftMouseButton,
                    System.Windows.DragDropEffects.Copy, target, new System.Windows.Point()], null)!;
            args.RoutedEvent = drop ? System.Windows.DragDrop.PreviewDropEvent : System.Windows.DragDrop.PreviewDragOverEvent;
            target.RaiseEvent(args);
            return args;
        }
        public void Dispose() => Window.Close();
    }
    private sealed class UiStore : ISettingsStore
    {
        public bool Fail;
        public LauncherSettings? Saved;
        public SettingsLoadResult Load() => new(SettingsLoadStatus.Missing, null, []);
        public SettingsSaveResult Save(LauncherSettings settings)
        {
            if (Fail) return new(false, [new("$", "Injected", "private fake save failure")]);
            Saved = settings;
            return new(true, []);
        }
    }
    private static void WithItemUi(Action<ItemUi> test, bool empty = false)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { using var ui = new ItemUi(empty); test(ui); }
            catch (Exception exception) { failure = exception; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "In-memory item UI test timed out.");
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void ButtonAndListDropsUseOneHandlerAndCandidateNameUpdatesWithoutRebuilding()
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "候補.exe");
        var unsupported = Path.Combine(directory, "拒否.txt");
        File.WriteAllText(path, "not executable");
        File.WriteAllText(unsupported, "not supported");
        WithItemUi(ui =>
        {
            var add = ui.Control<System.Windows.Controls.Button>("AddItemButton");
            Assert.True(add.AllowDrop);
            Assert.True(ui.Control<System.Windows.Controls.Grid>("ItemsDropArea").AllowDrop);
            Assert.False(ui.Control<System.Windows.Controls.Button>("DeleteItemButton").AllowDrop);
            var clicks = 0;
            add.Click += (_, _) => clicks++;
            foreach (var target in new System.Windows.UIElement[] { add, ui.List })
            {
                var before = ui.Editor.Draft.Settings;
                Assert.Equal(System.Windows.DragDropEffects.Copy, ui.Drag(target, false, path).Effects);
                var drop = ui.Drag(target, true, path);
                Assert.True(drop.Handled);
                Assert.Equal(System.Windows.DragDropEffects.Copy, drop.Effects);
                var candidate = ui.Buffer!;
                var row = ui.Rows[0];
                Assert.True(candidate.IsNew);
                Assert.Equal(candidate.Value.Id, ui.List.SelectedValue);
                Assert.Equal(candidate.Value.Id, row.Id);
                Assert.Equal("新規・編集中", row.EditState);
                Assert.Equal(path, candidate.Target);
                Assert.Equal("候補", row.Name);
                Assert.Same(before, ui.Editor.Draft.Settings); // No duplicate handler acceptance or eager registration.
                var source = ui.List.ItemsSource;
                var context = ui.Control<ItemEditorControl>("ItemEditor").DataContext;
                var notifications = 0;
                row.PropertyChanged += (_, _) => notifications++;
                candidate.Name = "ゲームランチャー";
                Assert.Equal("ゲームランチャー", row.Name);
                Assert.Same(row, ui.List.SelectedItem);
                Assert.Same(source, ui.List.ItemsSource);
                Assert.Same(context, ui.Control<ItemEditorControl>("ItemEditor").DataContext);
                Assert.True(notifications > 0);
                Assert.False(ui.Control<System.Windows.Controls.Button>("MoveItemUpButton").IsEnabled);
                Assert.False(ui.Control<System.Windows.Controls.Button>("MoveItemDownButton").IsEnabled);
                foreach (var paths in new[] { new[] { path, path }, new[] { unsupported } })
                {
                    Assert.Equal(System.Windows.DragDropEffects.None, ui.Drag(target, false, paths).Effects);
                    Assert.Equal(System.Windows.DragDropEffects.None, ui.Drag(target, true, paths).Effects);
                    Assert.Same(candidate, ui.Buffer);
                    Assert.Same(before, ui.Editor.Draft.Settings);
                }
                ui.Cancel();
            }
            Assert.Equal(0, clicks); // Drop never invokes the ordinary Click path.
            ui.Click("AddItemButton");
            Assert.Equal(1, clicks);
            Assert.Equal("", ui.Buffer!.Name);
            Assert.Equal("新規アイテム（名前未入力）", ui.Rows[0].Name);
            Assert.Equal(ui.Buffer.Value.Id, ui.List.SelectedValue);
            Assert.Equal(0, ui.Applies);
        });
    }

    [Fact]
    public void CandidateSelectionApplyReorderAndCancelsKeepDistinctUnsavedRows()
    {
        WithItemUi(ui =>
        {
            var live = ui.Live.Settings;
            var existing = live.Items[0].Id;
            var other = live.Items.Where(i => i.GroupId != live.ActiveGroupId).ToArray();
            ui.Editor.Rename(live.ActiveGroupId, "保持するグループ変更");
            ui.Click("AddItemButton");
            var first = ui.Buffer!;
            var firstId = first.Value.Id;
            ui.List.SelectedValue = existing; // Blank candidate is invalid: restore its selected row and buffer.
            Assert.Same(first, ui.Buffer);
            Assert.Equal(firstId, ui.List.SelectedValue);
            Assert.Equal("新規・編集中", ui.Rows[0].EditState);
            Assert.DoesNotContain(ui.Editor.Draft.Settings.Items, i => i.Id == firstId);
            first.Name = "1件目"; first.Target = @"C:\safe\first.exe";
            ui.List.SelectedValue = existing;
            Assert.Equal(existing, ui.Buffer!.Value.Id);
            Assert.Equal("新規・未保存", Assert.Single(ui.Rows, r => r.Id == firstId).EditState);
            ui.Click("AddItemButton");
            var second = ui.Buffer!;
            var secondId = second.Value.Id;
            Assert.NotEqual(firstId, secondId);
            Assert.Equal("新規・未保存", Assert.Single(ui.Rows, r => r.Id == firstId).EditState);
            Assert.Equal("新規・編集中", ui.Rows[0].EditState);
            second.Name = "2件目"; second.Target = @"C:\safe\second.exe";
            ui.Apply();
            Assert.Equal(secondId, ui.List.SelectedValue);
            Assert.Equal(2, ui.Rows.Count(r => r.EditState == "新規・未保存"));
            Assert.Equal(ui.Rows.Length, ui.Rows.Select(r => r.Id).Distinct().Count());
            Assert.DoesNotContain(ui.Rows, r => r.EditState == "新規・編集中");
            Assert.True(ui.Control<System.Windows.Controls.Button>("MoveItemUpButton").IsEnabled);
            ui.Call("MoveItem", -1);
            Assert.Equal(secondId, ui.List.SelectedValue);
            Assert.Equal(2, ui.Rows.Count(r => r.EditState == "新規・未保存"));
            ui.Click("AddItemButton");
            var discarded = ui.Buffer!.Value.Id;
            ui.Revert();
            Assert.DoesNotContain(ui.Rows, r => r.Id == discarded);
            Assert.Equal(2, ui.Rows.Count(r => r.EditState == "新規・未保存"));
            Assert.Equal("保持するグループ変更", ui.Editor.Draft.Settings.Groups.Single(g => g.Id == live.ActiveGroupId).Name);
            Assert.Equal(other, ui.Editor.Draft.Settings.Items.Where(i => i.GroupId != live.ActiveGroupId));
            Assert.Same(live, ui.Live.Settings);
            Assert.Equal(live.ActiveGroupId, ui.Editor.Draft.ActiveGroupId);
            ui.Cancel();
            Assert.DoesNotContain(ui.Rows, r => r.IsNewItem);
            Assert.DoesNotContain(ui.Editor.Draft.Settings.Items, i => i.Id == firstId || i.Id == secondId);
            Assert.Equal(Json(live), Json(ui.Editor.Draft.Settings));
            Assert.Equal(0, ui.Applies);
        });
    }

    [Fact]
    public void EmptyGroupCandidateSurvivesFailedSaveAndSavedShellFailureClearsNewLabel()
    {
        WithItemUi(ui =>
        {
            Assert.Empty(ui.Rows);
            ui.Click("AddItemButton");
            Assert.Single(ui.Rows);
            Assert.Equal(ui.Buffer!.Value.Id, ui.List.SelectedValue);
            ui.Revert();
            Assert.Empty(ui.Rows);
            Assert.Null(ui.Buffer);
            ui.Click("AddItemButton");
            var id = ui.Buffer!.Value.Id;
            ui.Buffer.Name = "保存候補"; ui.Buffer.Target = @"C:\safe\candidate.exe";
            ui.Store.Fail = true;
            Assert.False((bool)ui.Call("SaveDraft")!);
            Assert.Equal("新規・未保存", Assert.Single(ui.Rows).EditState);
            Assert.Equal(id, ui.List.SelectedValue);
            Assert.Equal("保存候補", ui.Buffer!.Name);
            Assert.Empty(ui.Live.Settings.Items);
            Assert.Null(ui.Store.Saved);
            Assert.Equal(0, ui.Applies);
            ui.Store.Fail = false;
            ui.FailShell = true;
            Assert.True((bool)ui.Call("SaveDraft")!);
            var row = Assert.Single(ui.Rows);
            Assert.Equal(id, row.Id);
            Assert.Equal(id, ui.List.SelectedValue);
            Assert.Equal("", row.EditState);
            Assert.False(row.IsNewItem);
            Assert.Equal(id, Assert.Single(ui.Store.Saved!.Items).Id);
            Assert.Equal(1, ui.Applies);
            Assert.Contains("保存済み", ui.Control<System.Windows.Controls.TextBlock>("StatusText").Text);
            ui.Click("AddItemButton");
            ui.Cancel();
            Assert.Equal(id, Assert.Single(ui.Rows).Id);
            Assert.DoesNotContain(ui.Rows, r => r.IsNewItem);
        }, empty: true);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
