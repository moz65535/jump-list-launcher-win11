using Launcher.AvaloniaApp;

internal static class ItemOrderChecks
{
    internal static async Task Run(string root)
    {
        var one = new Item { Name = "one", Target = "one.exe", Arguments = "--one", Order = 4 };
        var two = new Item { Name = "two", Target = "two.exe", Arguments = "--two", Order = 4 };
        var three = new Item { Name = "three", Target = "three.exe", Arguments = "--three", Order = 9 };
        var other = new Group { Name = "other", Items = [new Item { Name = "other item", Target = "x.exe", Order = 7 }] };
        var group = new Group { Name = "selected", Items = [one, two, three] };
        var settings = new Settings { Groups = [group, other], SelectedGroupId = group.Id };
        var store = new SettingsStore(Path.Combine(root, "order", "settings.json"));
        int saves = 0, applies = 0;
        void Save() { saves++; store.Save(settings); }
        var sync = new AutoShellSync(_ => { applies++; return Task.FromResult(true); }, () => { });
        if (ItemOrder.CanMove(null, null, 1) || ItemOrder.CanMove(new Group(), one, 1) || ItemOrder.CanMove(group, null, 1) || ItemOrder.CanMove(group, one, -1) || ItemOrder.CanMove(group, three, 1) ||
            ItemOrder.CanMove(new Group { Items = [one] }, one, 1) || ItemOrder.Move(group, one, -1, Save) || saves != 0)
            throw new Exception("item boundaries");
        if (!ItemOrder.Move(group, two, -1, Save)) throw new Exception("move up");
        sync.SelectionChanged(group);
        var loaded = store.LoadExisting();
        if (!loaded.Groups[0].Items.OrderBy(i => i.Order).Select(i => i.Id).SequenceEqual(new[] { two.Id, one.Id, three.Id }) ||
            loaded.Groups[1].Items[0].Order != 7 || loaded.Groups[0].Items.Single(i => i.Id == two.Id).Arguments != "--two" ||
            loaded.Groups[0].Items.Single(i => i.Id == two.Id).Target != "two.exe" || applies != 0)
            throw new Exception("persistence, isolation or OFF sync");
        var definition = ShellUpdates.CreateDefinition(loaded.Groups[0], Environment.ProcessPath!);
        if (!definition.Tasks!.Select(t => t!.Title).SequenceEqual(new[] { "Previous - selected", "next", "activate", "two", "one", "three" }))
            throw new Exception("JumpList order");
        if (!ItemOrder.Move(group, two, 1, Save) || group.Items.OrderBy(i => i.Order).First() != one) throw new Exception("move down/selection identity");
        var before = group.Items.Select(i => i.Order).ToArray();
        try { ItemOrder.Move(group, three, -1, () => throw new IOException("test")); throw new Exception("save failure not reported"); }
        catch (IOException) { }
        if (!group.Items.Select(i => i.Order).SequenceEqual(before)) throw new Exception("save failure rollback");
        two.Name = "edited"; group.Items.Remove(one); Save();
        loaded = store.LoadExisting();
        if (loaded.Groups[0].Items.Count != 2 || loaded.Groups[0].Items.Single(i => i.Id == two.Id).Name != "edited" || loaded.Groups[0].Items.Any(i => i.Id == one.Id))
            throw new Exception("edit/delete after reorder");
        sync.Start(true, group);
        sync.SelectionChanged(group);
        if (!ItemOrder.Move(group, three, -1, Save)) throw new Exception("second move");
        sync.SelectionChanged(group);
        if (applies != 2) throw new Exception("ON reorder sync");
        await sync.StopAndWaitAsync();
        CheckNonAdjacentMoves(root);
        CheckBatchRemoval(root);
    }

    private static void CheckNonAdjacentMoves(string root)
    {
        var first = new Item { Name = "first", Target = "first.exe", Order = 4 };
        var separator = new Item { Kind = "Separator", Order = 4 };
        var last = new Item { Name = "last", Target = "last.exe", Order = 9 };
        var group = new Group("Reorder") { Items = [first, separator, last] };
        var settings = new Settings { Groups = [group], SelectedGroupId = group.Id };
        var store = new SettingsStore(Path.Combine(root, "drag-order", "settings.json"));
        int saves = 0;
        void Save() { saves++; store.Save(settings); }

        if (ItemOrder.Move(group, first, 0, Save) || ItemOrder.Move(group, last, int.MaxValue, Save) || saves != 0)
            throw new Exception("no-op or out-of-range move persisted");
        if (!ItemOrder.Move(group, first, 2, Save) || saves != 1 ||
            !store.LoadExisting().Groups[0].Items.OrderBy(item => item.Order).Select(item => item.Id)
                .SequenceEqual([separator.Id, last.Id, first.Id]))
            throw new Exception("first-to-last move or persisted identity");
        if (!ItemOrder.Move(group, first, -2, Save) || saves != 2 ||
            !store.LoadExisting().Groups[0].Items.OrderBy(item => item.Order).Select(item => item.Id)
                .SequenceEqual([first.Id, separator.Id, last.Id]))
            throw new Exception("last-to-first move or persisted identity");
    }

    private static void CheckBatchRemoval(string root)
    {
        var first = new Item { Name = "same", Target = "first.exe", Order = 12 };
        var survivor = new Item { Name = "same", Target = "different.exe", Order = 8 };
        var separator = new Item { Kind = "Separator", Order = 8 };
        var last = new Item { Name = "last", Target = "last.exe", Order = 4 };
        var group = new Group("Batch") { Items = [first, survivor, separator, last] };
        var other = new Group("Other")
        {
            Items = [new Item { Id = first.Id, Name = "same", Target = "other.exe", Order = 19 }]
        };
        var settings = new Settings { Groups = [group, other], SelectedGroupId = group.Id };
        string path = Path.Combine(root, "batch-delete", "settings.json");
        var store = new SettingsStore(path);
        store.Save(settings);

        var before = group.Items.Select(item => (item, item.Order)).ToArray();
        byte[] saved = File.ReadAllBytes(path);
        var selectedIds = new HashSet<Guid> { first.Id, separator.Id };
        int saves = 0;
        void Save()
        {
            saves++;
            store.Save(settings);
        }

        if (ItemOrder.Remove(group, new HashSet<Guid>(), Save) ||
            ItemOrder.Remove(group, new HashSet<Guid> { first.Id, Guid.NewGuid() }, Save) || saves != 0 ||
            !group.Items.Select(item => (item, item.Order)).SequenceEqual(before))
            throw new Exception("empty or stale selection changed the group");

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            try
            {
                ItemOrder.Remove(group, selectedIds, Save);
                throw new Exception("batch deletion succeeded while the settings file was locked");
            }
            catch (IOException) { }
        }
        if (saves != 1 || !group.Items.Select(item => (item, item.Order)).SequenceEqual(before) ||
            !File.ReadAllBytes(path).SequenceEqual(saved))
            throw new Exception("failed batch deletion did not restore every item and order");

        saves = 0;
        if (!ItemOrder.Remove(group, selectedIds, Save) || saves != 1)
            throw new Exception("batch deletion was not saved once");
        var loaded = store.LoadExisting();
        if (loaded.SelectedGroupId != group.Id ||
            !loaded.Groups[0].Items.OrderBy(item => item.Order).Select(item => (item.Id, item.Order))
                .SequenceEqual([(last.Id, 0), (survivor.Id, 1)]) ||
            loaded.Groups[1].Items.Single() is not { Name: "same", Target: "other.exe", Order: 19 } otherItem ||
            otherItem.Id != first.Id)
            throw new Exception("batch removed the wrong items or changed another group");
        Console.WriteLine("PASS: batch deletion by ID, stale selection, one save, locked-file rollback and group isolation");
    }
}
