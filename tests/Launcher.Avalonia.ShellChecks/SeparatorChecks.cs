using Launcher.AvaloniaApp;
using ShellInterop.Core.JumpLists;

internal static class SeparatorChecks
{
    internal static async Task Run(string root)
    {
        string folder = Path.Combine(root, "separator"); Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "settings.json");
        var groupId = Guid.NewGuid(); var firstId = Guid.NewGuid(); var secondId = Guid.NewGuid();
        string legacy = $$"""{"Groups":[{"Id":"{{groupId}}","Name":"old","Order":0,"Items":[{"Id":"{{firstId}}","Name":"one","Target":"one.exe","Arguments":"--one","WorkingDirectory":"","Order":4},{"Id":"{{secondId}}","Name":"two","Target":"two.exe","Arguments":"--two","WorkingDirectory":"","Order":9}]}],"SelectedGroupId":"{{groupId}}"}""";
        File.WriteAllText(path, legacy);
        var store = new SettingsStore(path); var settings = store.LoadExisting();
        if (File.ReadAllText(path) != legacy || settings.DisplayMode != LauncherDisplayMode.Tasks || settings.RemovedDestinationTrackingEnabled ||
            settings.Groups[0].CategoryDisplayName != "old" || settings.Groups[0].Items.Any(i => i.Kind != "Task" || i.JumpListVisibility != JumpListItemVisibility.Visible))
            throw new Exception("legacy load or rewrite");
        var group = settings.Groups[0]; var one = group.Items[0]; var two = group.Items[1];
        var separator = ItemOrder.InsertSeparator(group, one, () => store.Save(settings));
        if (separator.Kind != "Separator" || separator.Id == Guid.Empty || separator.Target != "" || !group.Items.OrderBy(i => i.Order).Select(i => i.Id).SequenceEqual(new[] { one.Id, separator.Id, two.Id })) throw new Exception("insert order");
        var reloaded = store.LoadExisting(); var reentries = reloaded.Groups[0].Items.OrderBy(i => i.Order).ToArray();
        if (!reentries.Select(i => i.Kind).SequenceEqual(new[] { "Task", "Separator", "Task" }) || reentries[0].Target != "one.exe" || reentries[2].Arguments != "--two" || reentries[1].Id != separator.Id) throw new Exception("round trip");
        var def = ShellUpdates.CreateDefinition(group, Environment.ProcessPath!);
        if (!def.Entries.Select(e => e!.IsSeparator).SequenceEqual(new[] { false, false, false, false, true, false }) || def.Tasks[0]!.Title != "Previous - old" || def.Tasks[1]!.Arguments != "--next" || def.Tasks[2]!.Arguments != "--activate" || def.Tasks[3]!.Arguments != "--run-item " + one.Id.ToString("N") || def.Tasks[4]!.Arguments != "--run-item " + two.Id.ToString("N")) throw new Exception("entry conversion");
        if (!ItemOrder.Move(group, separator, -1, () => store.Save(settings)) || group.Items.OrderBy(i => i.Order).First() != separator) throw new Exception("move separator up");
        if (!ItemOrder.Move(group, separator, 1, () => store.Save(settings))) throw new Exception("move separator down");
        var adjacent = ItemOrder.InsertSeparator(group, separator, () => store.Save(settings));
        if (!group.Items.OrderBy(i => i.Order).Select(i => i.Kind).SequenceEqual(new[] { "Task", "Separator", "Separator", "Task" })) throw new Exception("adjacent");
        try { ItemOrder.Remove(group, new HashSet<Guid> { separator.Id }, () => throw new IOException("test")); throw new Exception("remove failure ignored"); } catch (IOException) { }
        if (!group.Items.Contains(separator) || group.Items.OrderBy(i => i.Order).ElementAt(1) != separator) throw new Exception("remove rollback");
        var before = group.Items.Select(i => (i.Id, i.Order)).ToArray();
        try { ItemOrder.InsertSeparator(group, one, () => throw new IOException("test")); throw new Exception("insert failure ignored"); } catch (IOException) { }
        if (!group.Items.Select(i => (i.Id, i.Order)).SequenceEqual(before)) throw new Exception("insert rollback");
        if (!ItemOrder.Remove(group, new HashSet<Guid> { separator.Id }, () => store.Save(settings)))
            throw new Exception("single separator was not deleted");
        if (store.LoadExisting().Groups[0].Items.Any(i => i.Id == separator.Id) || group.Items.OrderBy(i => i.Order).Select(i => i.Order).Where((v, i) => v != i).Any()) throw new Exception("delete persistence");
        try { RunItemService.Resolve(settings, adjacent.Id); throw new Exception("separator executable"); } catch (InvalidDataException) { }
        try { ItemLauncher.Start(adjacent); throw new Exception("separator launched"); } catch (InvalidOperationException) { }
        File.WriteAllText(path, legacy.Replace("\"Name\":\"one\"", "\"Kind\":\"mystery\",\"Name\":\"one\""));
        try { store.LoadExisting(); throw new Exception("unknown kind accepted"); } catch (InvalidDataException) { }
        var only = new Group { Name = "only", Items = [new Item { Kind = "Separator" }, new Item { Kind = "Separator" }] };
        var onlyDef = ShellUpdates.CreateDefinition(only, Environment.ProcessPath!);
        if (onlyDef.Entries.Count != 5 || !onlyDef.Entries[3]!.IsSeparator || !onlyDef.Entries[4]!.IsSeparator) throw new Exception("separator only");
        var many = new Group { Name = "many", Items = Enumerable.Range(0, 97).Select(i => new Item { Name = "x", Target = "x.exe", Order = i*2 }).ToList() };
        many.Items.AddRange(Enumerable.Range(0, 97).Select(i => new Item { Kind = "Separator", Order = i*2+1 }));
        var manyDef = ShellUpdates.CreateDefinition(many, Environment.ProcessPath!);
        if (manyDef.Tasks.Count != 100 || manyDef.Entries.Count != 197) throw new Exception("separator count affected limit");
        int calls = 0; var sync = new AutoShellSync(_ => { calls++; return Task.FromResult(true); }, () => {});
        sync.SelectionChanged(group); if (calls != 0) throw new Exception("off applied");
        sync.Start(true, group); var added = ItemOrder.InsertSeparator(group, null, () => {}); sync.SelectionChanged(group);
        if (calls != 2) throw new Exception("on change not applied");
        await sync.StopAndWaitAsync();
        // Use the actual app synchronization and session path with a fake publisher.
        string shellDir = Path.Combine(folder, "shell"); Directory.CreateDirectory(shellDir);
        File.WriteAllText(Path.Combine(shellDir, "owner.txt"), ShellProfile.AppId + "|" + Environment.ProcessPath);
        int gates = 0; var pubs = new List<FakePublisher>(); bool fail = false;
        var updates = new ShellUpdates(settings, store, _ => {}, () => new ShellSession(shellDir,
            () => { if (!VmGate.Armed) throw new InvalidOperationException(); gates++; },
            () => { var pub = new FakePublisher { Unknown = fail }; pubs.Add(pub); return pub; }, () => {}));
        Launcher.AvaloniaApp.Program.ShellMode = true;
        if (!updates.CheckConditions()) throw new Exception("separator gate check");
        var throughGate = new AutoShellSync(updates.UpdateAsync, () => {});
        throughGate.SelectionChanged(group); if (pubs.Count != 0 || gates != 0) throw new Exception("off wrote shell");
        throughGate.Start(true, group);
        if (pubs.Count != 1 || gates != 1 || pubs[0].LastDefinition?.Entries.Any(e => e!.IsSeparator) != true || File.Exists(Path.Combine(shellDir,"shell-operation.json"))) throw new Exception("separator start path");
        fail = true;
        ItemOrder.InsertSeparator(group, null, () => {}); throughGate.SelectionChanged(group);
        if (pubs.Count != 2 || throughGate.State != AutoShellSync.SyncState.Blocked || !File.Exists(Path.Combine(shellDir,"shell-operation.json"))) throw new Exception("separator failure state");
        throughGate.SelectionChanged(group); if (pubs.Count != 2) throw new Exception("separator failure retried");
        await throughGate.StopAndWaitAsync();
    }
}
