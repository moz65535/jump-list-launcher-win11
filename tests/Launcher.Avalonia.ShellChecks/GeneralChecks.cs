#if !LAUNCHER_GENERAL_SHELL_TEST
using Launcher.AvaloniaApp;
using ShellInterop.Core.JumpLists;
using System.Text.Json;

if (args is ["--registration-count-checks"])
{
    CheckRegistrationCounts();
    return;
}

if (args is ["--jump-list-slot-checks"])
{
    JumpListSlotChecks.Run();
    return;
}

if (args is ["--direct-shell-checks"])
{
    DirectShellChecks.Run();
    return;
}

if (args is ["--direct-jumplist-checks"])
{
    var isolated = Directory.CreateTempSubdirectory("jll-model01-check-");
    try { await DirectJumpListChecks.Run(isolated.FullName); }
    finally { isolated.Delete(recursive: true); }
    return;
}

if (args is ["--admin-item-checks"])
{
    AdminItemChecks.Run();
    return;
}

if (args is ["--apps-folder-checks"])
{
    var isolated = Directory.CreateTempSubdirectory("jll-apps-folder-check-");
    try
    {
        CheckAppsFolder(isolated.FullName);
        await ItemOrderChecks.Run(isolated.FullName);
        Console.WriteLine("PASS: General ItemOrderChecks");
        Console.WriteLine("PASS: AppsFolder identity, settings, cold item selection and link definition");
    }
    finally { isolated.Delete(recursive: true); }
    return;
}

if (args is ["--category-set-checks"])
{
    CategorySetChecks.Run();
    return;
}

if (args is ["--emoji-palette-checks"])
{
    EmojiPaletteChecks.Run();
    return;
}

if (args is ["--theme-settings-checks"])
{
    ThemeSettingsChecks.Run();
    return;
}

if (args is ["--cold-command-checks"])
{
    await ColdCommandChecks.Run();
    return;
}

var root = Directory.CreateTempSubdirectory("jll-general-check-");
try
{
    string settingsPath = Path.Combine(root.FullName, "data", "settings.json");
    string shellPath = Path.Combine(root.FullName, "data", "shell");
    string journal = Path.Combine(shellPath, "shell-operation.json");
    string history = Path.Combine(shellPath, "last-publication.json");
    string executable = Environment.ProcessPath!;
    string oldInstallPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", ShellProfile.SettingsDirectory, "app", "Launcher.Avalonia.exe");
    Require(!string.Equals(executable, oldInstallPath, StringComparison.OrdinalIgnoreCase), "validation must run outside the old install path");

    var store = new SettingsStore(settingsPath);
    var settings = store.Load();
    Require(settings.Groups.Count > 0 && !File.Exists(settingsPath), "clean settings load");
    store.Save(settings);
    Require(File.Exists(settingsPath) && !Directory.Exists(shellPath), "initial save required Shell markers");
    Require(ShellProfile.ParseCommand(["--aumid", "Fixture.Other"]) is null &&
        ShellProfile.ParseCommand(["--shell-vm"]) is null, "foreign command-line profile");

    var secondStore = new SettingsStore(settingsPath);
    var secondSettings = secondStore.Load();
    settings.Groups[0].Name = "first writer";
    secondSettings.Groups[0].Name = "second writer";
    using (var start = new Barrier(2))
    {
        Task<bool> Save(SettingsStore target, Settings value) => Task.Run(() =>
        {
            start.SignalAndWait();
            try { target.Save(value); return true; }
            catch (IOException) { return false; }
        });
        var saves = await Task.WhenAll(Save(store, settings), Save(secondStore, secondSettings));
        Require(saves.Count(success => success) == 1, "concurrent settings writes");
        var staleStore = saves[0] ? secondStore : store;
        var staleSettings = saves[0] ? secondSettings : settings;
        try { staleStore.Save(staleSettings); throw new Exception("stale settings were saved"); }
        catch (IOException) { }
        Require(store.Load().Groups[0].Name == (saves[0] ? "first writer" : "second writer"),
            "concurrent save corrupted data");
    }

    CheckKnownFolderNames(root.FullName);
    await CheckCustomIcons(root.FullName, executable);
    IcoCacheChecks.Run(root.FullName, executable);

    var item = store.LoadExisting().Groups[0].Items[0];
    Require(ShellProfile.ParseCommand(["--run-item", item.Id.ToString("N")]) == "run-item " + item.Id.ToString("N"),
        "cold command parse");
    // Program.Main starts the normal GUI for command "activate"; a cold "--activate" must map to it like no arguments.
    Require(ShellProfile.ParseCommand([]) == "activate" && ShellProfile.ParseCommand(["--activate"]) == "activate" &&
        ShellProfile.ParseCommand(["--next"]) == "next" && ShellProfile.ParseCommand(["--previous"]) == "previous" &&
        ShellProfile.ParseCommand(["--bogus"]) is null, "cold activate command parse");
    Item? launched = null;
    Require(RunItemService.TryRun(item.Id, store, value => launched = value) is null &&
        launched?.Id == item.Id, "cold run-item uses saved item");
    Require(RunItemService.TryRun(Guid.NewGuid(), store, _ => throw new Exception("unknown item launched")) is not null,
        "unknown item rejected");

    string pipe = Launcher.AvaloniaApp.Program.IpcName + ".check." + Guid.NewGuid().ToString("N");
    var received = new TaskCompletionSource<IpcCommand>(TaskCreationOptions.RunContinuationsAsynchronously);
    await using (var ipc = new AppIpc(pipe, action => action(), command => received.TrySetResult(command)))
    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
    {
        string command = "run-item " + item.Id.ToString("N");
        Require(await AppIpc.SendAsync(pipe, command, timeout.Token) &&
            await received.Task.WaitAsync(timeout.Token) == new IpcCommand("run-item", item.Id), "same-user IPC handoff");
    }

    Directory.CreateDirectory(shellPath);
    string marker = Path.Combine(shellPath, "deployment.json");
    File.WriteAllText(marker, "legacy Setup left this file");
    Require(store.Load().Groups.Count > 0, "legacy deployment marker blocked ordinary settings load");

    var publisher = new FakePublisher();
    int publisherCount = 0;
    bool permitted = true;
    string processAppId = ShellProfile.AppId;
    var session = new ShellSession(settingsPath,
        () => processAppId,
        () => { if (!permitted) throw new ShellRefusedException(ShellRefusal.OperationNotPermitted); },
        () => { publisherCount++; return publisher; });
    var definition = ShellUpdates.CreateDefinition(null, executable);
    session.CheckConditions();
    await Refused(() => session.DeleteAsync(true), ShellRefusal.DeleteNotConfirmed);
    ExpectRefused(() => session.PrepareDelete(), ShellRefusal.SuccessfulUpdateRequired);
    await Refused(() => session.ExecuteAsync(new("Fixture.Other", []), true), ShellRefusal.AppIdentityMismatch);
    permitted = false;
    await Refused(() => session.ExecuteAsync(definition, true), ShellRefusal.OperationNotPermitted);
    permitted = true;
    processAppId = "Fixture.Other";
    ExpectRefused(() => session.CheckConditions(), ShellRefusal.AppIdentityMismatch);
    await Refused(() => session.ExecuteAsync(definition, true), ShellRefusal.AppIdentityMismatch);
    processAppId = ShellProfile.AppId;
    Require(publisherCount == 0, "refused operation reached publisher");

    await Refused(() => session.ExecuteAsync(definition, true, "stale revision"), ShellRefusal.InvalidConfiguration);
    var active = session.ExecuteAsync(definition, true, store.Revision);
    Require(File.Exists(journal) && publisherCount == 1, "journal not created before publisher");
    await Refused(() => session.ExecuteAsync(definition, true), ShellRefusal.ExistingOperationPending);
    try { store.Save(store.Load()); throw new Exception("save accepted during Shell operation"); }
    catch (IOException) { }
    publisher.Complete();
    Require((await active).Succeeded && !File.Exists(journal) && File.Exists(history), "publication history");

    var confirmation = session.PrepareDelete();
    await Refused(() => session.DeleteAsync(false, confirmation), ShellRefusal.DeleteNotConfirmed);
    await Refused(() => session.DeleteAsync(true, confirmation with { PublicationId = Guid.NewGuid() }),
        ShellRefusal.DeleteNotConfirmed);
    publisher = new FakePublisher();
    var deleting = session.DeleteAsync(true, confirmation);
    publisher.Complete();
    Require((await deleting).Succeeded && publisher.DeletedAppId == ShellProfile.AppId && !File.Exists(history),
        "valid deletion without shortcut setup and with a legacy deployment marker");
    ExpectRefused(() => session.PrepareDelete(), ShellRefusal.SuccessfulUpdateRequired);

    File.WriteAllText(history, JsonSerializer.Serialize(new { UserSid = "someone-else", AppId = ShellProfile.AppId, Id = Guid.NewGuid() }));
    ExpectRefused(() => session.PrepareDelete(), ShellRefusal.SuccessfulUpdateRequired);
    string foreignHistory = File.ReadAllText(history);
    publisher = new FakePublisher();
    var pending = session.ExecuteAsync(definition, true);
    publisher.Complete(new()
    {
        Status = JumpListApplyStatus.RemovedDestinationsPending,
        ShellState = JumpListShellState.Unchanged
    });
    Require(ShellSession.IsPending(await pending) && !File.Exists(journal) &&
        File.ReadAllText(history) == foreignHistory, "known unchanged modified publication history");

    publisher = new FakePublisher();
    var failed = session.ExecuteAsync(definition, true);
    publisher.Complete(new() { Status = JumpListApplyStatus.UnknownState, ShellState = JumpListShellState.Unknown });
    Require(!(await failed).Succeeded && File.Exists(journal), "uncertain Shell operation cleared journal");
    Require(store.Load().Groups.Count > 0, "pending journal blocked settings load");
    await Refused(() => session.ExecuteAsync(definition, true), ShellRefusal.ExistingOperationPending);
    File.Delete(journal); // Isolated fixture only.
    Require(File.ReadAllText(marker) == "legacy Setup left this file" &&
        !File.Exists(Path.Combine(shellPath, "owner.json")) && !File.Exists(Path.Combine(shellPath, "operation.lock")),
        "legacy markers were modified or created");
    await CheckRecovery(settingsPath, journal, history, executable);
    Console.WriteLine("PASS: General settings, concurrent writers, IPC, cold run-item, Fake Shell safety and failure recovery");
}
finally
{
    var path = Path.GetFullPath(root.FullName);
    if (Path.GetDirectoryName(path) != Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) ||
        !Path.GetFileName(path).StartsWith("jll-general-check-", StringComparison.Ordinal))
        throw new InvalidOperationException("Test cleanup target is outside the expected temporary directory.");
    root.Delete(recursive: true);
}

static async Task CheckRecovery(string settingsPath, string journal, string history, string executable)
{
    var store = new SettingsStore(settingsPath);
    var edited = store.Load();
    var stale = new SettingsStore(settingsPath);
    var staleEdit = stale.Load();
    edited.Groups[0].Name = "keep this unsaved edit";
    string originalSettings = File.ReadAllText(settingsPath);

    var publisher = new FakePublisher();
    bool refuseBeforeDispatch = false;
    Func<IJumpListPublisher> factory = () => publisher;
    var session = new ShellSession(settingsPath, () =>
        refuseBeforeDispatch && File.Exists(journal) ? null : ShellProfile.AppId, () => { }, () => factory());
    var updates = new ShellUpdates(edited, store, _ => { }, () => session);
    var definition = ShellUpdates.CreateDefinition(null, executable);

    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var held = Task.Run(() => new GeneralShellState(settingsPath).WithUserMutex(() =>
    {
        entered.SetResult();
        release.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        return true;
    }));
    try
    {
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Require(!await updates.UpdateAsync(null), "Shell update ignored cross-session interlock");
        Require(store.SaveOrDefer(edited) is not null && File.ReadAllText(settingsPath) == originalSettings &&
            edited.Groups[0].Name == "keep this unsaved edit", "deferred save lost or wrote edits");
    }
    finally { release.TrySetResult(); await held; }

    using (File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
    {
        Require(store.SaveOrDefer(edited) is not null && File.ReadAllText(settingsPath) == originalSettings,
            "sharing conflict overwrote the saved settings");
    }
    Require(store.SaveOrDefer(edited) is null && store.LoadExisting().Groups[0].Name == edited.Groups[0].Name,
        "the same edit could not be saved after contention");
    try { stale.SaveOrDefer(staleEdit); throw new Exception("stale edit was saved or deferred"); }
    catch (IOException) { }
    Require(stale.LoadExisting().Groups[0].Name == edited.Groups[0].Name, "stale edit overwrote newer data");

    string originalHistory = File.ReadAllText(history);
    refuseBeforeDispatch = true;
    Require(!await updates.UpdateAsync(null) && !File.Exists(journal) && publisher.ApplyCount == 0 &&
        publisher.State == JumpListPublisherState.Stopped, "failed preflight left a journal or submitted work");
    refuseBeforeDispatch = false;

    factory = () => throw new IOException("fixture publisher construction failure");
    Require(!await updates.UpdateAsync(null) && !File.Exists(journal), "failed publisher construction left a journal");
    factory = () => publisher;

    var unchanged = new JumpListApplyResult
    {
        Status = JumpListApplyStatus.TaskCreationFailed, ShellState = JumpListShellState.Unchanged,
        Error = new(JumpListFailurePhase.CreateTask, null, "fixture pre-commit failure with successful abort")
    };
    publisher = new FakePublisher();
    publisher.Complete(unchanged);
    Require(!await updates.UpdateAsync(null) && !File.Exists(journal) && publisher.ApplyCount == 1 &&
        File.ReadAllText(history) == originalHistory, "confirmed unchanged failure affected journal or history");

    publisher = new FakePublisher();
    publisher.Complete();
    Require(await updates.UpdateAsync(null) && publisher.ApplyCount == 1 && !File.Exists(journal),
        "the same ShellUpdates did not recover");

    var confirmation = session.PrepareDelete();
    string publication = File.ReadAllText(history);
    publisher = new FakePublisher();
    publisher.Complete(new()
    {
        Status = JumpListApplyStatus.DeleteFailed, ShellState = JumpListShellState.Unchanged,
        Error = new(JumpListFailurePhase.CreateList, null, "fixture failure before DeleteList")
    });
    Require(!await updates.DeleteAsync(true, confirmation) && !File.Exists(journal) &&
        File.ReadAllText(history) == publication, "confirmed unmodified deletion failure affected journal or history");

    publisher = new FakePublisher();
    publisher.Complete(new() { Status = JumpListApplyStatus.UnknownState, ShellState = JumpListShellState.Unchanged });
    Require(!await updates.UpdateAsync(null) && File.Exists(journal) && !await updates.UpdateAsync(null),
        "Unchanged without an established phase bypassed the journal");
    File.Delete(journal); // Isolated fixture only.

    publisher = new FakePublisher { TimeoutShutdown = true };
    publisher.Complete(unchanged);
    await Refused(() => session.ExecuteAsync(definition, true), ShellRefusal.StateUnknown);
    Require(File.Exists(journal) && store.Load().Groups.Count > 0 && store.SaveOrDefer(edited) is not null,
        "unconfirmed shutdown did not protect the journal and settings");
}

static void CheckKnownFolderNames(string root)
{
    string desktop = Directory.CreateDirectory(Path.Combine(root, "redirected", "WorkSurface")).FullName;
    string downloads = Directory.CreateDirectory(Path.Combine(root, "redirected", "Incoming")).FullName;
    string subfolder = Directory.CreateDirectory(Path.Combine(downloads, "Child")).FullName;
    string other = Directory.CreateDirectory(Path.Combine(root, "Incoming")).FullName;
    string file = Path.Combine(root, "sample.txt");
    File.WriteAllText(file, "");

    string? KnownPath(Guid id) => id.ToString().ToUpperInvariant() switch
    {
        "B4BFCC3A-DB2C-424C-B029-7FE99A87C641" => desktop,
        "374DE290-123F-4565-9164-39C4925E467B" => downloads,
        _ => throw new Exception("Unexpected known folder ID")
    };

    Item Register(string path, Func<string, string?> readName) =>
        ItemRegistration.FromDroppedPath(path, null,
            value => ItemRegistration.ReadKnownFolderDisplayName(value, KnownPath, readName));

    string desktopDrop = desktop.Replace('\\', '/') + "/";
    var desktopItem = Register(desktopDrop, path => path == desktop ? "Desktop from Shell" : null);
    string downloadsDrop = downloads.ToUpperInvariant() + "\\";
    var downloadsItem = Register(downloadsDrop, path => path == downloads ? "Downloads from Shell" : null);
    Require(desktopItem.Name == "Desktop from Shell" && desktopItem.Target == desktopDrop &&
        downloadsItem.Name == "Downloads from Shell" && downloadsItem.Target == downloadsDrop,
        "known folder display names or original target paths were lost");

    foreach (string? unavailableName in new[] { null, "", " ", "invalid\nname" })
        Require(Register(downloads, _ => unavailableName).Name == "Incoming", "known folder name fallback");

    foreach (string path in new[] { subfolder, other, file })
    {
        var item = Register(path, _ => throw new Exception("Unrelated path reached Shell name lookup"));
        Require(item.Target == path && item.Name == Path.GetFileName(path), "ordinary target changed");
    }

    desktopItem.Name = "User-edited name";
    var group = new Group("Known folders") { Items = [desktopItem, downloadsItem] };
    var store = new SettingsStore(Path.Combine(root, "known-folders", "settings.json"));
    store.Save(new Settings { Groups = [group], SelectedGroupId = group.Id });
    var reloaded = store.LoadExisting().Groups.Single().Items;
    Require(reloaded[0].Id == desktopItem.Id && reloaded[0].Name == desktopItem.Name &&
        reloaded[0].Target == desktopDrop && reloaded[1].Id == downloadsItem.Id &&
        reloaded[1].Name == downloadsItem.Name && reloaded[1].Target == downloadsDrop,
        "known folder names, IDs or targets changed during reload");
}

static void CheckAppsFolder(string root)
{
    string[] ids = ["PackageFamily_123!App", "Microsoft.AutoGenerated.{2A2F336B-9560-421B-9BCA-EDEAB0381B23}",
        "Microsoft.Windows.Explorer", @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\cmd.exe"];
    string id = ids[0];
    void RejectDrop(string? sourceParsingName, string? sourceId, string? filePath, Func<string, bool> resolve)
    {
        try
        {
            _ = ItemRegistration.FromAppsFolderDrop("App", sourceParsingName, sourceId, filePath, resolve);
            throw new Exception("invalid AppsFolder drop accepted");
        }
        catch (ArgumentException) { }
    }

    bool MustNotResolve(string _) => throw new Exception("invalid source reached the resolver");
    RejectDrop(id, "", null, MustNotResolve);
    RejectDrop(null, id, null, MustNotResolve);
    RejectDrop(id, id, @"C:\sample.lnk", MustNotResolve);
    RejectDrop("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", id, null, MustNotResolve);
    RejectDrop(id, id, null, _ => false);
    RejectDrop(id, id, null, value => ShellFolder.MatchesAppIdentity(value, "Other", value));
    RejectDrop(id, id, null, value => ShellFolder.MatchesAppIdentity(value, value, "Other"));
    Require(!ShellFolder.TryResolveTarget(null, @"..\other.exe", out nint pidl) && pidl == 0,
        "invalid relative identifier reached Shell resolution");

    string file = Path.Combine(root, "sample.txt");
    File.WriteAllText(file, "");
    string shortcut = Path.Combine(root, "sample.lnk");
    File.WriteAllText(shortcut, "");
    var ordinary = ItemRegistration.FromDroppedPaths([file, root]);
    var linkItem = ItemRegistration.FromDroppedPath(shortcut, "Shortcut");
    Require(ordinary.Select(x => x.Target).SequenceEqual([file, root]) && ordinary.All(x => !x.IsShellItem) &&
        linkItem.Target == shortcut && !linkItem.IsShellItem &&
        ItemLauncher.CreateStartInfo(linkItem.Name, linkItem.Target, null, null).UseShellExecute,
        "ordinary file/folder/shortcut paths became Shell apps");
    var virtualFolder = new Item { Name = "This PC", ShellParsingName = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}" };
    var group = new Group("Apps") { Items = [.. ordinary, linkItem, virtualFolder] };
    var store = new SettingsStore(Path.Combine(root, "apps", "settings.json"));
    var settings = new Settings { Groups = [group], SelectedGroupId = group.Id };
    var apps = ids.Select(value => ItemRegistration.FromAppsFolderDrop("Localized name", value, value, null,
        requested => ShellFolder.MatchesAppIdentity(requested, value, value))).ToArray();
    Require(apps.All(item => item.Name == "Localized name"), "initial Shell display name was lost");
    apps[0].Name = "Edited display name";
    apps[0].CustomIcon = new ItemIcon(Path.Combine(root, "custom.dll"), 2);
    ItemRegistration.Append(group, apps, () => store.Save(settings));
    var reloaded = store.LoadExisting();
    Require(reloaded.SelectedGroupId == group.Id &&
        reloaded.Groups.Single().Items.Select(x => x.Id).SequenceEqual(group.Items.Select(x => x.Id)),
        "group/order/identity lost during reload");
    Require(RunItemService.Resolve(reloaded, virtualFolder.Id).ShellParsingName == virtualFolder.ShellParsingName,
        "virtual folder changed on reload");
    foreach (var (app, expectedId) in apps.Zip(ids))
    {
        Item? selected = null;
        Require(RunItemService.TryRun(app.Id, store, item => selected = item) is null &&
            selected is not null && selected.IsShellItem && selected.Name == app.Name && selected.Target == "" &&
            selected.ShellParsingName is null && selected.AppsFolderAumid == expectedId && selected.CustomIcon == app.CustomIcon,
            "saved app metadata was lost");
        string command = "--run-item " + app.Id.ToString("N");
        var definition = ShellUpdates.CreateDefinition(reloaded.Groups.Single(), Environment.ProcessPath!, reloaded);
        var link = definition.Tasks.Single(task => task?.Arguments == command);
        Require(link?.ApplicationPath == Environment.ProcessPath, "JumpList link did not dispatch via the launcher");
    }
}

static async Task CheckCustomIcons(string root, string executable)
{
    Require(!ShellIcons.HasVisiblePixels([0, 0, 0, 0, 255, 255, 255, 0]), "zero alpha must ignore RGB");
    Require(ShellIcons.HasVisiblePixels([0, 0, 0, 0, 0, 0, 0, 1]), "alpha 1 must remain visible");
    Require(ShellIcons.HasVisiblePixels([0, 0, 0, 0, 66, 66, 66, 66]), "faint premultiplied pixels must remain visible");
    string path = Path.Combine(root, "icons", "settings.json");
    var store = new SettingsStore(path);
    _ = store.Load();
    string target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
    string dll = Path.Combine(Environment.SystemDirectory, "shell32.dll");
    string ico = Path.Combine(AppContext.BaseDirectory, "icon-dev.ico");
    var item = new Item { Name = "Icon check", Target = target };
    var group = new Group("Icon group") { Items = [item] };
    var settings = new Settings { Groups = [group], SelectedGroupId = group.Id };
    store.Save(settings);
    Require(store.LoadExisting().Groups.Single().Items.Single().CustomIcon is null, "old settings use automatic icons");

    var automatic = ShellIcons.ReadPixels(target, null);
    Require(automatic is not null, "automatic Explorer icon");
    foreach (var selection in new[] { new ItemIcon(ico), new ItemIcon(target), new ItemIcon(dll, 1) })
    {
        var pixels = ShellIcons.ReadCustomPixels(selection);
        Require(pixels?.Length == ShellIcons.PixelSize * ShellIcons.PixelSize * 4 &&
            ShellIcons.ReadPixels(target, null, selection)?.SequenceEqual(pixels) == true, "custom icon pixels: " + selection);
        Require(ShellIcons.JumpListLocation(target, null, selection) == (selection.Path, selection.Index),
            "custom JumpList icon location: " + selection);
    }

    var stale = new SettingsStore(path);
    var staleSettings = stale.Load();
    var publisher = new FakePublisher();
    var session = new ShellSession(path, () => ShellProfile.AppId, () => { }, () => publisher);
    var updates = new ShellUpdates(settings, store, _ => { }, () => session);
    var automaticKey = updates.SyncKey(group);

    item.CustomIcon = new(dll, 1);
    store.Save(settings);
    Require(updates.SyncKey(group) != automaticKey, "icon edit did not change the Shell synchronization key");
    Require(new SettingsStore(path).Load().Groups.Single().Items.Single().CustomIcon == item.CustomIcon, "custom icon round trip");
    try { stale.Save(staleSettings); throw new Exception("stale write replaced the custom icon"); }
    catch (IOException) { }

    settings.CategorySets = [new() { Id = Guid.NewGuid(), Name = "Icon checks", GroupIds = [group.Id] }];
    settings.SelectedCategorySetId = settings.CategorySets[0].Id;
    foreach (var mode in Enum.GetValues<LauncherDisplayMode>())
    {
        settings.DisplayMode = mode;
        store.Save(settings);
        publisher = new FakePublisher();
        publisher.Complete();
        Require(await updates.UpdateAsync(group), "fake publication failed: " + mode);
        var published = publisher.LastDefinition!;
        string args = "--run-item " + item.Id.ToString("N");
        var baseline = ShellUpdates.CreateDefinition(group, executable, settings);
        if (mode == LauncherDisplayMode.MultipleCategories)
            baseline = ShellUpdates.ProjectSet(baseline, new() { BeginListSlots = 20, Phase = JumpListPlanPhase.Initial });
        Require(published.Tasks.Where(t => t?.Arguments != args).SequenceEqual(baseline.Tasks.Where(t => t?.Arguments != args)),
            "navigation links changed: " + mode);

        void CheckLink(JumpTaskDefinition link, JumpTaskDefinition original)
        {
            Require(link == (original with { IconResourcePath = dll, IconResourceIndex = 1 }),
                "custom icon affected link properties or was lost: " + mode);
        }

        if (mode == LauncherDisplayMode.Tasks)
            CheckLink(published.Tasks.Single(t => t?.Arguments == args)!, baseline.Tasks.Single(t => t?.Arguments == args)!);
        else
        {
            var category = published.Categories.Single()!;
            var original = baseline.Categories.Single()!;
            CheckLink(category.Destinations.Single().Link, original.Destinations.Single().Link);
            CheckLink(category.TasksFallback!.Single(entry => entry!.Key is not null)!.Task!,
                original.TasksFallback!.Single(entry => entry!.Key is not null)!.Task!);
        }
    }

    foreach (var invalid in new[] { new ItemIcon(Path.Combine(root, "missing.ico")), new ItemIcon(dll, int.MaxValue) })
    {
        item.CustomIcon = invalid;
        store.Save(settings);
        Require(store.LoadExisting().Groups.Single().Items.Single().CustomIcon == invalid, "invalid icon selection was lost");
        Require(ShellIcons.ReadCustomPixels(invalid) is null &&
            ShellIcons.ReadPixels(target, null, invalid)?.SequenceEqual(automatic!) == true &&
            ShellIcons.JumpListLocation(target, null, invalid) == ShellIcons.JumpListLocation(target, null), "invalid icon fallback");
    }

    item.CustomIcon = null;
    store.Save(settings);
    Require(new SettingsStore(path).Load().Groups.Single().Items.Single().CustomIcon is null &&
        !File.ReadAllText(path).Contains("\"CustomIcon\"", StringComparison.Ordinal), "reset to automatic did not persist");
    Console.WriteLine("PASS: custom ICO/EXE/DLL, fallback, revision, settings round trip and fake publication");
}

static void CheckRegistrationCounts()
{
    string executable = Environment.ProcessPath!;
    var group = new Group { Name = "Registered", Items = Items(101) };
    var other = new Group { Name = "Tracked only", Items = Items(1001) };
    var settings = new Settings { Groups = [group, other], RemovedDestinationTrackingEnabled = true };
    string[] keys = group.Items.Select(item => item.Id.ToString("N")).ToArray();

    var tasks = ShellUpdates.CreateDefinition(group, executable, settings);
    Require(tasks.Tasks.Count == keys.Length + 3 &&
        tasks.RemovedDestinationTracking!.MatchOnly.Count == keys.Length + other.Items.Count,
        "ordinary Tasks or MatchOnly lost items");

    settings.DisplayMode = LauncherDisplayMode.CustomCategory;
    var single = ShellUpdates.CreateDefinition(group, executable, settings).Categories.Single()!;
    Require(single.Destinations.Select(item => item.Key).SequenceEqual(keys) &&
        single.TasksFallback!.Select(entry => entry!.Key).SequenceEqual(keys),
        "single category or its fallback lost items");

    settings.DisplayMode = LauncherDisplayMode.MultipleCategories;
    settings.CategorySets = [new() { Id = Guid.NewGuid(), Name = "Registration", GroupIds = [group.Id] }];
    settings.SelectedCategorySetId = settings.CategorySets[0].Id;
    var candidates = ShellUpdates.CreateDefinition(group, executable, settings);
    foreach (var phase in new[] { JumpListPlanPhase.Initial, JumpListPlanPhase.PrivacyFallbackRetry })
    {
        var projected = ShellUpdates.ProjectSet(candidates, new()
        {
            BeginListSlots = 1, Phase = phase, ExcludedDestinationKeys = [keys[0]]
        });
        var category = projected.Categories.Single()!;
        Require(projected.Tasks.Count == 3 &&
            category.Destinations.Select(item => item.Key).SequenceEqual(keys.Skip(1)) &&
            category.TasksFallback![0]!.Task!.Arguments == "--no-op" &&
            category.TasksFallback!.Skip(1).Select(entry => entry!.Key).SequenceEqual(keys.Skip(1)),
            "slot count changed registration, fallback, or navigation");
    }
    Console.WriteLine("PASS: Launcher registration counts, keyed fallback and exclusions");

    static List<Item> Items(int count) => Enumerable.Range(0, count)
        .Select(index => new Item { Name = $"Item {index}", Target = "item.exe", Order = index }).ToList();
}

static void Require(bool condition, string scenario)
{
    if (!condition) throw new Exception(scenario);
}

static void ExpectRefused(Action execute, ShellRefusal reason) =>
    Refused(() => { execute(); return Task.CompletedTask; }, reason).GetAwaiter().GetResult();

static async Task Refused(Func<Task> execute, ShellRefusal reason)
{
    try { await execute(); }
    catch (ShellRefusedException ex) when (ex.Reason == reason) { return; }
    throw new Exception("Expected refusal: " + reason);
}

sealed class FakePublisher : IJumpListPublisher
{
    private readonly TaskCompletionSource<JumpListApplyResult> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public JumpListPublisherState State { get; private set; } = JumpListPublisherState.Running;
    internal string? DeletedAppId { get; private set; }
    internal int ApplyCount { get; private set; }
    internal JumpListDefinition? LastDefinition { get; private set; }
    internal bool TimeoutShutdown { get; init; }

    internal void Complete(JumpListApplyResult? outcome = null) =>
        result.SetResult(outcome ?? new() { Status = JumpListApplyStatus.Success, ShellState = JumpListShellState.Applied });

    public Task<JumpListApplyResult> ApplyPlannedAsync(JumpListDefinition candidates, JumpListPlanner planner,
        CancellationToken cancellationToken = default) =>
        ApplyAsync(planner(new()
        {
            BeginListSlots = 20,
            Phase = JumpListPlanPhase.Initial,
            ExcludedDestinationKeys = candidates.RemovedDestinationTracking?.ExcludedDestinationKeys.ToArray() ?? []
        })!, cancellationToken);

    public Task<JumpListApplyResult> ApplyAsync(JumpListDefinition definition, CancellationToken cancellationToken = default)
    {
        ApplyCount++;
        LastDefinition = definition;
        return result.Task;
    }
    public Task<JumpListApplyResult> DeleteListAsync(string? appUserModelId, CancellationToken cancellationToken = default)
    {
        DeletedAppId = appUserModelId;
        return result.Task;
    }

    public Task<JumpListShutdownResult> ShutdownAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (!TimeoutShutdown) State = JumpListPublisherState.Stopped;
        return Task.FromResult(new JumpListShutdownResult(!TimeoutShutdown, TimeoutShutdown, false, 0, TimeSpan.Zero));
    }

    public void Dispose() { }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

namespace Launcher.AvaloniaApp
{
    internal static class Program
    {
        internal const string IpcName = ShellProfile.IpcPrefix + ".IPC";
        internal static bool ShellMode => true;
        internal static bool IdentityOk => false;
    }
}
#else
using Launcher.AvaloniaApp;
using ShellInterop.Core.JumpLists;
using System.Text.Json;
using LauncherProgram = Launcher.AvaloniaApp.Program;

if (args is ["--admin-item-checks"])
{
    AdminItemChecks.Run();
    return;
}

#if LAUNCHER_GENERAL_SHELL_TEST
if (args is ["--probe-operation-lock", var stateDirectory])
{
    await GeneralShellTestChecks.ProbeOperationLock(stateDirectory);
    return;
}
#endif

var root = Directory.CreateTempSubdirectory("jll-general-check-");
try
{
    string settingsPath = Path.Combine(root.FullName, "settings.json");
    var store = new SettingsStore(settingsPath);
    const string input = """{"LauncherShellMode":"DevelopmentVm","ShellMode":true,"AUMID":"Fixture.Other"}""";
    File.WriteAllText(settingsPath, input);
    var settings = store.Load();
    Require(!ShellProfile.RequestsVmShell(["--shell-vm"]) &&
        ShellProfile.ParseCommand(["--shell-vm"]) is null &&
        ShellProfile.ParseCommand(["--aumid", "Fixture.Other"]) is null && !LauncherProgram.ShellMode &&
        GeneralShellSetup.MatchesAppId("Moz.JumpListLauncher.Avalonia.General") &&
        Path.GetFileName(Path.GetDirectoryName(SettingsStore.DefaultPath)) == "JumpListLauncher.Avalonia.General",
        "fixed build profile");
    foreach (var other in new[] { "", "Fixture.Other", "Moz.JumpListLauncher.Avalonia.App02", "JumpListLauncher.Win11", "JumpListLauncher.Win11.Dev" })
        Require(!GeneralShellSetup.MatchesAppId(other), "foreign or empty AUMID");

    string executable = Path.Combine(root.FullName, "launcher.exe");
    string link = Path.Combine(root.FullName, ShellProfile.ShortcutName);
    string otherExe = Path.Combine(root.FullName, "other.exe");
    File.WriteAllText(executable, "fake executable");
    File.WriteAllText(otherExe, "fake executable");
    File.WriteAllText(link, "fake shortcut metadata supplied separately");
    GeneralFileIdentity ReadFile(string path) => GeneralShellSetup.ReadIdentity(path, directory: false);
    GeneralFileIdentity ReadDirectory(string path) => GeneralShellSetup.ReadIdentity(path, directory: true);
    var image = ReadFile(executable);
    var setup = new GeneralShellSetup(ShellProfile.AppId, "fixture-sid", image, ReadFile(link), ReadDirectory(root.FullName));
    var validLink = (ShellProfile.AppId, executable, "", root.FullName);
    GeneralShellSetup.CheckShortcut(image, validLink, ReadFile, ReadDirectory);
    ExpectRefused(() => GeneralShellSetup.CheckShortcut(image, validLink,
        _ => image with { Volume = image.Volume ^ 1 }, ReadDirectory), ShellRefusal.ShortcutMismatch);
    foreach (var wrong in new[]
    {
        ("Fixture.Other", executable, "", root.FullName), (ShellProfile.AppId, otherExe, "", root.FullName),
        (ShellProfile.AppId, executable, "--next", root.FullName), (ShellProfile.AppId, executable, "", @"C:\"),
        (ShellProfile.AppId, "relative.exe", "", root.FullName), (ShellProfile.AppId, @"C:\%TEMP%\fake.exe", "", root.FullName),
        (ShellProfile.AppId, Path.Combine(root.FullName, "missing.exe"), "", root.FullName)
    })
        ExpectRefused(() => GeneralShellSetup.CheckShortcut(image, wrong, ReadFile, ReadDirectory), ShellRefusal.ShortcutMismatch);
    ExpectRefused(() => GeneralShellSetup.CheckShortcut(image, validLink, _ => throw new UnauthorizedAccessException(), ReadDirectory),
        ShellRefusal.ShortcutMismatch);

    string shellDir = Path.Combine(root.FullName, "shell");
    var history = new GeneralShellHistory(shellDir);
    var current = setup;
    ShellSession CreateSession(Func<GeneralShellSetup> inspect) =>
        new(settingsPath, inspect, () => { }, () => throw new Exception("Unexpected publisher"));
#if LAUNCHER_GENERAL_SHELL_TEST && !LAUNCHER_GENERAL_SHELL_TEST_DELETE
    const ShellRefusal noDelete = ShellRefusal.OperationNotPermitted;
#else
    const ShellRefusal noDelete = ShellRefusal.SuccessfulUpdateRequired;
#endif
    var session = CreateSession(() => current);
    var definition = new JumpListDefinition(ShellProfile.AppId, []);
    Directory.CreateDirectory(shellDir);
    string lockPath = Path.Combine(shellDir, "operation.lock");
    await ExpectRefusedAsync(() => session.ExecuteAsync(definition, true), ShellRefusal.StateUnknown);
    File.WriteAllBytes(lockPath, []);
    await ExpectRefusedAsync(() => session.ExecuteAsync(definition, true), ShellRefusal.SetupMismatch);
    var missingLink = CreateSession(() => throw new ShellRefusedException(ShellRefusal.ShortcutMissing));
    await ExpectRefusedAsync(() => missingLink.ExecuteAsync(definition, true), ShellRefusal.ShortcutMissing);
    GeneralLockBinding binding;
    using (var lease = new GeneralFileLease()) binding = lease.AcquireOperation(settingsPath);
    string ownerPath = Path.Combine(shellDir, "owner.json");
#if LAUNCHER_GENERAL_SHELL_TEST
    var owner = new GeneralShellOwner(1, setup, null);
#else
    var owner = new GeneralShellOwner(2, setup, null, binding);
#endif
    void WriteOwner(GeneralShellOwner value) => File.WriteAllText(ownerPath, JsonSerializer.Serialize(value));
    WriteOwner(owner);
    await ExpectRefusedAsync(() => session.DeleteAsync(true), noDelete);
    Require(!File.Exists(history.Journal), "blocked operation created journal");
    var operation = new GeneralShellOperation(Guid.NewGuid(), "apply", setup);
    var applied = new JumpListApplyResult { Status = JumpListApplyStatus.Success, ShellState = JumpListShellState.Applied };
    var stopped = new JumpListShutdownResult(true, false, false, 0, TimeSpan.Zero);
    void Record(GeneralShellOperation op, JumpListApplyResult result, JumpListShutdownResult shutdown, JumpListPublisherState state) =>
        history.RecordCompletion(op, current, result, shutdown, state, binding);
    void WriteJournal(GeneralShellOperation op) => File.WriteAllText(history.Journal, JsonSerializer.Serialize(op));
    WriteJournal(operation);
    var journalBefore = File.ReadAllText(history.Journal);
    foreach (var result in new[]
    {
        applied with { Status = JumpListApplyStatus.CommitFailed },
        applied with { ShellState = JumpListShellState.Unknown },
        new JumpListApplyResult { Status = JumpListApplyStatus.UnknownState }
    })
        ExpectRefused(() => Record(operation, result, stopped, JumpListPublisherState.Stopped), ShellRefusal.StateUnknown);
    ExpectRefused(() => Record(operation, applied, stopped with { TimedOut = true }, JumpListPublisherState.Stopped), ShellRefusal.StateUnknown);
    ExpectRefused(() => Record(operation, applied, stopped with { Completed = false }, JumpListPublisherState.Stopped), ShellRefusal.StateUnknown);
    ExpectRefused(() => Record(operation, applied, stopped, JumpListPublisherState.Running), ShellRefusal.StateUnknown);
    ExpectRefused(() => Record(operation with { Id = Guid.NewGuid() }, applied, stopped, JumpListPublisherState.Stopped), ShellRefusal.StateUnknown);
    Require(history.RequireOwner(setup, binding).SuccessfulUpdate is null, "invalid outcome recorded");
    await ExpectRefusedAsync(() => session.ExecuteAsync(definition, true), ShellRefusal.ExistingOperationPending);
    ExpectRefused(() => session.CheckConditions(), ShellRefusal.ExistingOperationPending);

    using (File.OpenRead(ownerPath))
    {
        try
        {
            Record(operation, applied, stopped, JumpListPublisherState.Stopped);
            throw new Exception("replacement succeeded with owner held without delete sharing");
        }
        catch (IOException) { }
    }
    Require(history.RequireOwner(setup, binding).SuccessfulUpdate is null && File.ReadAllText(history.Journal) == journalBefore,
        "failed history save changed owner or journal");
    Record(operation, applied, stopped, JumpListPublisherState.Stopped);
    Require(history.RequireOwner(setup, binding).SuccessfulUpdate == operation.Id, "success not recorded");
    ExpectRefused(() => session.CheckConditions(), ShellRefusal.ExistingOperationPending);
    Require(File.ReadAllText(history.Journal) == journalBefore, "pending journal changed");
    File.Delete(history.Journal); // The Fake coordinator resolves only its completed journal.
#if !LAUNCHER_GENERAL_SHELL_TEST || LAUNCHER_GENERAL_SHELL_TEST_DELETE
    session.CheckConditions(delete: true);
    foreach (var other in new[]
    {
        setup with { Executable = ReadFile(otherExe) },
        setup with { Executable = image with { ContentHash = "different revision" } },
        setup with { Shortcut = ReadFile(otherExe) },
        setup with { SettingsDirectory = ReadDirectory(shellDir) },
        setup with { UserSid = "other-sid" }
    })
    {
        current = other;
        ExpectRefused(() => session.CheckConditions(delete: true), ShellRefusal.SetupMismatch);
    }
    current = setup;
    WriteOwner(owner with { Setup = setup with { AppId = "Moz.JumpListLauncher.Avalonia.App02" }, SuccessfulUpdate = operation.Id });
    ExpectRefused(() => session.CheckConditions(delete: true), ShellRefusal.SetupMismatch);
    File.WriteAllText(ownerPath, "{");
    ExpectRefused(() => session.CheckConditions(delete: true), ShellRefusal.SetupMismatch);
    WriteOwner(owner with { SuccessfulUpdate = operation.Id });
    File.WriteAllText(settingsPath, "{");
    ExpectRefused(() => session.CheckConditions(delete: true), ShellRefusal.InvalidConfiguration);
    File.WriteAllText(settingsPath, input);

#endif

    var deletion = new GeneralShellOperation(Guid.NewGuid(), "delete", setup);
    WriteJournal(deletion);
    Record(deletion, applied, stopped, JumpListPublisherState.Stopped);
    File.Delete(history.Journal);
    await ExpectRefusedAsync(() => session.DeleteAsync(true), noDelete);
    var updates = new ShellUpdates(settings, store, _ => { }, () => session);
    var sync = new AutoShellSync(updates.UpdateAsync, () => { });
    Require(sync.State == AutoShellSync.SyncState.Off, "sync is not off at startup");
    await GeneralShellTestChecks.Run(settingsPath, setup, input, owner, binding);
}
finally
{
    var path = Path.GetFullPath(root.FullName);
    if (Path.GetDirectoryName(path) != Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) ||
        !Path.GetFileName(path).StartsWith("jll-general-check-", StringComparison.Ordinal))
        throw new InvalidOperationException("Test cleanup target is outside the expected temporary directory.");
    root.Delete(recursive: true);
}

static void Require(bool condition, string scenario)
{
    if (!condition) throw new Exception(scenario);
}

static void ExpectRefused(Action execute, ShellRefusal reason) =>
    ExpectRefusedAsync(() => { execute(); return Task.CompletedTask; }, reason).GetAwaiter().GetResult();

static async Task ExpectRefusedAsync(Func<Task> execute, ShellRefusal reason)
{
    try { await execute(); }
    catch (ShellRefusedException ex) when (ex.Reason == reason) { return; }
    throw new Exception("Expected refusal: " + reason);
}

namespace Launcher.AvaloniaApp
{
    internal static class Program
    {
        internal static bool ShellMode => false;
        internal static bool IdentityOk => false;
        internal static GeneralFileIdentity? LaunchImage => null;
    }
}
#endif
