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
    }
}
