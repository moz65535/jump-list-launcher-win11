using Launcher.AvaloniaApp;
using System.Text.Json.Nodes;

internal static class DirectJumpListChecks
{
    internal static async Task Run(string root)
    {
        string path = Path.Combine(root, DirectJumpListStore.FileName);
        string legacy = Path.Combine(root, "settings.json");
        var store = new DirectJumpListStore(path);
        File.WriteAllText(legacy, "legacy fixture");

        var initial = Expect(store.Load(), DirectSettingsStatus.Missing);
        var blank = initial.Settings.JumpLists.Single();
        Require(initial.Revision is null && blank.Categories.IsEmpty && blank.Tasks.Items.IsEmpty &&
            !initial.Settings.AutoShellSync && !File.Exists(path), "empty initial state");
        try
        {
            initial.Settings.RemoveAfterShellEligibilityConfirmed(blank.Id);
            throw new Exception("last JumpList was removed");
        }
        catch (InvalidDataException) { }

        var exe = OwnedLink.Create("Same", @"C:\missing.exe") with
        {
            Arguments = "--flag value", WorkingDirectory = @"C:\missing", RunAsAdministrator = true,
            CustomIcon = new(@"C:\icons.dll", -12)
        };
        var folder = OwnedLink.Create("This PC", "") with { ShellParsingName = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}" };
        var app = OwnedLink.Create("App", "") with { AppsFolderAumid = "Vendor.App_123!App" };
        var separator = OwnedSeparator.Create();
        var category = OwnedCategory.Create("  Favorites  ") with { Items = [exe, exe.Duplicate()] };
        var list = (blank with { Categories = [category, OwnedCategory.Create("Empty")], Tasks = new([separator, folder, app, separator.Duplicate()]) })
            .RenameCategory(category.Id, "  FAVORITES ");
        var copy = list.Duplicate(" Other ");
        var settings = initial.Settings with { JumpLists = [list, copy], Theme = LauncherTheme.Dark, EmojiPalette = ["★"] };
        settings = settings.RenameJumpList(list.Id, "  jumplist 1  ");
        settings.Validate();
        Require(list.Categories[0].Name == "FAVORITES" && copy.Name == "Other" && settings.JumpLists[0].Id == list.Id &&
            copy.Id != list.Id && copy.Categories[0].Id != category.Id &&
            !copy.Categories[0].Items.Select(item => item.Id).Intersect(list.Categories[0].Items.Select(item => item.Id)).Any() &&
            !copy.Tasks.Items.Select(item => item.Id).Intersect(list.Tasks.Items.Select(item => item.Id)).Any(),
            "name normalization, copy and descendant IDs");
        Require(settings.RemoveAfterShellEligibilityConfirmed(copy.Id).JumpLists.Single().Id == list.Id, "eligible removal");

        void Reject(OwnedJumpList first, OwnedJumpList second) =>
            Require(store.Save(settings with { JumpLists = [first, second] }, null).Status == DirectSettingsStatus.Invalid,
                "invalid model accepted");

        Reject(list with { Name = " " }, copy);
        Reject(list, copy with { Name = list.Name.ToUpperInvariant() });
        Reject(list, copy with { Id = list.Id });
        Reject(list with { Categories = [category, OwnedCategory.Create("fAVorITES")] }, copy);
        Reject(list with { Categories = [category with { Items = [separator] }] }, copy);
        Reject(list with { Tasks = null! }, copy);
        Reject(list with { Categories = [null!] }, copy);
        Reject(list with { Tasks = new([exe]) }, copy with { Tasks = new([exe]) });
        Reject(list with { Tasks = new([folder with { Target = "also.exe" }]) }, copy);
        Reject(list with { Tasks = new([app with { RunAsAdministrator = true }]) }, copy);
        Reject(list with { Id = Guid.Empty }, copy);
        Require(!File.Exists(path), "validation wrote a settings file");

        var first = Expect(store.Save(initial.Settings, initial.Revision), DirectSettingsStatus.Saved);
        var saved = Expect(store.Save(settings, first.Revision), DirectSettingsStatus.Saved);
        var loaded = Expect(store.Load(), DirectSettingsStatus.Loaded);
        var loadedList = loaded.Settings.JumpLists[0];
        Require(saved.Revision == loaded.Revision && saved.Revision != first.Revision &&
            loaded.Settings.Theme == LauncherTheme.Dark && loaded.Settings.EmojiPalette!.Value.SequenceEqual(["★"]) &&
            loaded.Settings.JumpLists.Select(item => item.Id).SequenceEqual([list.Id, copy.Id]) &&
            loadedList.Categories.Select(item => item.Id).SequenceEqual(list.Categories.Select(item => item.Id)) &&
            loadedList.Categories[0].Items.SequenceEqual(list.Categories[0].Items) &&
            loadedList.Tasks.Items.SequenceEqual(list.Tasks.Items), "JSON round trip");

        var edited = exe with { Name = "Edited" };
        var movedList = loadedList with
        {
            Categories = loadedList.Categories.SetItem(0, loadedList.Categories[0] with { Items = [edited] })
        };
        var movedCopy = copy with { Tasks = copy.Tasks with { Items = copy.Tasks.Items.Insert(0, category.Items[1]) } };
        var edit = loaded.Settings with { JumpLists = [movedCopy, movedList] };
        edit.Validate();
        Require(edited.Id == exe.Id && movedCopy.Tasks.Items[0].Id == category.Items[1].Id &&
            loadedList.Categories[0].Items.Length == 2 && ((OwnedLink)loadedList.Categories[0].Items[0]).Name == "Same",
            "edit, move, order and snapshot independence");
        Require(store.Save(edit, first.Revision).Status == DirectSettingsStatus.Conflict, "stale revision");

        byte[] before = File.ReadAllBytes(path);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Require(store.Save(edit, loaded.Revision).Status == DirectSettingsStatus.IoFailure, "blocked replacement");
        Require(File.ReadAllBytes(path).SequenceEqual(before) &&
            !Directory.EnumerateFiles(root, "*.tmp").Any(), "failure preserved last good version");

        using var start = new Barrier(2);
        Task<DirectSettingsResult> Write(DirectJumpListSettings value) => Task.Run(() =>
        {
            if (!start.SignalAndWait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("second writer did not start");
            return new DirectJumpListStore(path).Save(value, loaded.Revision);
        });
        var writes = await Task.WhenAll(Write(edit), Write(edit with { AutoShellSync = true }));
        var winner = Expect(writes.Single(result => result.Status == DirectSettingsStatus.Saved), DirectSettingsStatus.Saved);
        Require(store.Load().Snapshot?.Revision == winner.Revision &&
            store.Save(edit, loaded.Revision).Status == DirectSettingsStatus.Conflict, "competing writers");

        var validJson = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        validJson["SchemaVersion"] = 99;
        VerifyUnreadable(validJson.ToJsonString(), DirectSettingsStatus.UnsupportedSchema);
        VerifyUnreadable("{", DirectSettingsStatus.Invalid);
        VerifyUnreadable("""{"SchemaVersion":1,"SchemaVersion":1}""", DirectSettingsStatus.Invalid);
        validJson["SchemaVersion"] = 1;
        validJson["Settings"]!["JumpLists"]![0]!.AsObject().Remove("Tasks");
        VerifyUnreadable(validJson.ToJsonString(), DirectSettingsStatus.Invalid);
        Require(File.ReadAllText(legacy) == "legacy fixture", "legacy data changed");
        Console.WriteLine("PASS: direct JumpList model, validation, round trip, revision, concurrent writers and preservation");

        void VerifyUnreadable(string json, DirectSettingsStatus status)
        {
            File.WriteAllText(path, json);
            Require(store.Load().Status == status && store.Save(edit, null).Status == status &&
                File.ReadAllText(path) == json, "unreadable document was ignored or overwritten");
        }
    }

    private static DirectSettingsSnapshot Expect(DirectSettingsResult result, DirectSettingsStatus status) =>
        result.Status == status && result.Snapshot is { } snapshot
            ? snapshot : throw new Exception($"Expected {status}; got {result.Status}", result.Error);

    private static void Require(bool condition, string scenario)
    {
        if (!condition) throw new Exception("Direct JumpList check failed: " + scenario);
    }
}
