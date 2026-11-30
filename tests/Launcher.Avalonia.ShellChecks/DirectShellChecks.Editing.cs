using Launcher.AvaloniaApp;

internal static partial class DirectShellChecks
{
    private static void CheckEditing(string root, string scope, string executable, string appId)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "drop-fixture")).FullName;
        string shortcut = Path.Combine(folder, "fixture.lnk");
        File.WriteAllBytes(shortcut, []);
        var registered = ItemRegistration.FromDroppedPaths([executable, folder, shortcut])
            .Select(OwnedLink.FromRegistration).ToArray();
        Require(registered.Select(item => item.Target).SequenceEqual([executable, folder, shortcut]),
            "external path order and registration preserved");
        Require(registered.All(item => item.HasValidLaunchAttributes()), "external path registrations valid");
        try
        {
            ItemRegistration.FromDroppedPaths([executable, "relative"]);
            Require(false, "invalid file batch rejected");
        }
        catch (ArgumentException) { }
        const string app = "Fixture.App_abcd!App";
        var virtualLink = OwnedLink.FromRegistration(ItemRegistration.FromAppsFolderDrop("Localized app",
            app, app, null, value => value == app));
        var virtualFolder = OwnedLink.FromRegistration(new Item
        {
            Name = "Shell folder", ShellParsingName = "::{645FF040-5081-101B-9F08-00AA002F954E}"
        });
        Require(virtualLink.AppsFolderAumid == app && virtualLink.HasValidLaunchAttributes() &&
            virtualFolder.ShellParsingName is not null && virtualFolder.HasValidLaunchAttributes(),
            "synthetic virtual targets retained");

        var task = registered[0] with
        {
            Arguments = "fixture", WorkingDirectory = folder, RunAsAdministrator = true,
            CustomIcon = new(shortcut, 3)
        };
        var other = registered[1];
        var separator = OwnedSeparator.Create();
        var cat = OwnedCategory.Create("Tools") with { Items = [other] };
        var first = OwnedJumpList.Create("First") with { Tasks = new([task]), Categories = [cat] };
        var second = OwnedJumpList.Create("Second") with { Tasks = new([separator]), Categories = [OwnedCategory.Create("tools")] };
        var third = OwnedJumpList.Create("Third") with { Tasks = new([virtualLink, virtualFolder]) };
        var initial = new DirectJumpListSettings([first, second, third], AutoShellSync: true);
        var firstTasks = new DirectEditNode(first.Id, Tasks: true);
        var firstCategory = new DirectEditNode(first.Id, cat.Id);
        var secondTasks = new DirectEditNode(second.Id, Tasks: true);
        var thirdTasks = new DirectEditNode(third.Id, Tasks: true);

        var cut = DirectEditTransfer.Capture(initial, firstTasks, task.Id)!;
        Require(firstTasks.Entries(firstTasks.List(initial)).Single().Id == task.Id, "capture leaves source in place");
        var amended = cut.Apply(initial, firstCategory, 1, true, out _, out var copyId);
        var copied = (OwnedLink)firstCategory.Entries(firstCategory.List(amended))[1];
        Require(copyId != task.Id && copied == task with { Id = copyId!.Value }, "copy preserves attributes with fresh ID");
        var repeated = cut.Apply(amended, firstCategory, 2, true, out _, out var repeatedId);
        Require(repeatedId != copyId && repeatedId != task.Id && firstCategory.Entries(firstCategory.List(repeated)).Length == 3,
            "repeat pastes allow identical names and targets");
        Require(ReferenceEquals(initial, cut.Apply(initial, firstTasks, 1, false, out _, out _)), "same-position drop is a no-op");
        var catCut = DirectEditTransfer.Capture(initial, firstCategory, null)!;
        Require(!catCut.CanApply(initial, new(second.Id), 0, false), "case-insensitive category collision rejected");
        Require(DirectEditTransfer.Capture(initial, firstTasks, null) is null, "fixed Tasks cannot be transferred");
        var divider = DirectEditTransfer.Capture(initial, secondTasks, separator.Id)!;
        Require(!divider.CanApply(initial, firstCategory, 0, false), "separator placement rejected");
        var catCopy = catCut.Apply(initial, new(second.Id), 1, true, out var copiedCat, out _);
        Require(copiedCat.Category(catCopy.JumpLists[1]) is { Name: "Tools (2)" } clone && clone.Id != cat.Id &&
            clone.Items.Single().Id != other.Id, "category copy resolves name and renews descendants");
        var listCopy = DirectEditTransfer.Capture(initial, new(first.Id), null)!
            .Apply(initial, new(first.Id), 1, true, out var copiedList, out _);
        Require(copiedList.List(listCopy) is { Name: "First (2)" } profile && profile.Id != first.Id &&
            profile.Categories[0].Id != cat.Id && profile.Categories[0].Items[0].Id != other.Id &&
            profile.Tasks.Items[0].Id != task.Id, "JumpList deep duplication");
        listCopy.Validate();

        var store = new DirectJumpListStore(Path.Combine(root, "edit-settings.json"));
        var saved = store.Save(initial, null).Snapshot!;
        int calls = 0;
        bool failUnknown = false;
        var service = new DirectShellService(store, Path.Combine(root, "edit-state.json"), appId, executable, scope,
            (plan, _, _) =>
            {
                calls++;
                return failUnknown ? new(DirectShellOutcome.Unknown) :
                    new(DirectShellOutcome.Normal, DirectShellProjection.Describe(plan.Normal));
            }, action => action());
        Require(service.Apply(first.Id) == DirectShellOutcome.Normal, "fake initial publication");

        void Save(DirectJumpListSettings next, int expected, string label)
        {
            int before = calls;
            var result = store.Save(next, saved.Revision);
            Require(result.Status == DirectSettingsStatus.Saved, label + " saved");
            service.AfterSave(saved, result);
            service.AfterSave(saved, result);
            Require(calls - before == expected, label + " count");
            Console.WriteLine($"PASS: EDIT01 {label} expected={expected} observed={calls - before}");
            saved = result.Snapshot!;
        }

        var moved = cut.Apply(initial, firstCategory, 1, false, out _, out var movedId);
        Require(movedId == task.Id && firstTasks.Entries(firstTasks.List(moved)).IsEmpty &&
            !cut.CanApply(moved, secondTasks, 0, false), "move is atomic and stale source is rejected");
        Require(store.Load().Snapshot!.Revision == saved.Revision &&
            firstTasks.Entries(firstTasks.List(saved.Settings)).Single().Id == task.Id, "draft cancellation preserves saved source");
        Save(moved, 1, "active Tasks to active category");
        var activeItem = DirectEditTransfer.Capture(moved, firstCategory, task.Id)!;
        Save(activeItem.Apply(moved, secondTasks, 0, false, out _, out _), 1, "move out of active");
        var external = DirectEditTransfer.Capture(saved.Settings, secondTasks, task.Id)!;
        Save(external.Apply(saved.Settings, firstTasks, 0, false, out _, out _), 1, "move into active");
        Save(divider.Apply(saved.Settings, thirdTasks, 0, false, out _, out _), 0, "inactive transfer");
        Save(cut.Apply(saved.Settings, firstTasks, 1, true, out _, out _), 1, "copy into active");
        var active = DirectEditTransfer.Capture(saved.Settings, firstTasks, task.Id)!;
        Save(active.Apply(saved.Settings, firstTasks, 2, false, out _, out _), 1, "reorder active Tasks");
        var list = DirectEditTransfer.Capture(saved.Settings, new(first.Id), null)!;
        Save(list.Apply(saved.Settings, new(second.Id), 2, false, out _, out _), 0, "reorder JumpLists");
        Save(firstTasks.SetEntries(saved.Settings, firstTasks.Entries(firstTasks.List(saved.Settings))
            .Add(OwnedSeparator.Create())), 0, "normalized trailing separator");
        var conflictDraft = active.Apply(saved.Settings, secondTasks, 0, false, out _, out _);
        int beforeConflict = calls;
        var conflict = store.Save(conflictDraft, "stale revision");
        service.AfterSave(saved, conflict);
        Require(conflict.Status == DirectSettingsStatus.Conflict && calls == beforeConflict &&
            store.Load().Snapshot!.Revision == saved.Revision &&
            firstTasks.Entries(firstTasks.List(store.Load().Snapshot!.Settings)).Any(entry => entry.Id == task.Id),
            "conflict preserves saved origin and suppresses publication");
        Console.WriteLine($"PASS: EDIT01 revision conflict expected=0 observed={calls - beforeConflict}");

        failUnknown = true;
        Require(service.Apply(first.Id) == DirectShellOutcome.Unknown, "fake unknown state");
        Save(conflictDraft, 0, "recovery pending");
        failUnknown = false;
        Require(service.Apply(first.Id, recover: true) == DirectShellOutcome.Normal, "fake recovery");
        Save(saved.Settings with { AutoShellSync = false }, 0, "turn synchronization off");
        var returnItem = DirectEditTransfer.Capture(saved.Settings, secondTasks, task.Id)!;
        Save(returnItem.Apply(saved.Settings, firstTasks, 0, false, out _, out _), 0, "synchronization off");
        Save(saved.Settings with { AutoShellSync = true }, 0, "enable synchronization without a projection change");
        Save(saved.Settings with { AutoShellSync = false }, 0, "disable synchronization again");
        Save(cut.Apply(saved.Settings with { AutoShellSync = true }, firstTasks, 0, true, out _, out _),
            1, "enable synchronization with an active edit");
        var final = store.Load().Snapshot!.Settings;
        Require(thirdTasks.Entries(thirdTasks.List(final)).OfType<OwnedLink>().SequenceEqual([virtualLink, virtualFolder]),
            "persisted virtual attributes");
    }
}
