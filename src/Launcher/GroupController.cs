namespace Launcher;

public sealed class GroupController
{
    public LauncherSettings Settings { get; private set; }
    public Guid ActiveGroupId => Settings.ActiveGroupId;
    public IReadOnlyList<LauncherGroup> OrderedGroups => Settings.Groups.OrderBy(g => g.Order).ThenBy(g => g.Id).ToArray();
    // The integer API is a positional bridge for M2 UI/logs, never a persisted identity.
    public int CurrentGroup => OrderedGroups.ToList().FindIndex(g => g.Id == ActiveGroupId);

    public GroupController(int initialGroup = 0) : this(M2Settings.Create(initialGroup)) { }
    public GroupController(LauncherSettings settings)
    {
        SettingsValidation.EnsureValid(settings);
        Settings = Snapshot(settings);
    }

    private static LauncherSettings Snapshot(LauncherSettings settings) => settings with
    {
        Groups = Array.AsReadOnly(settings.Groups.ToArray()),
        Items = Array.AsReadOnly(settings.Items.ToArray())
    };

    private void Commit(LauncherSettings settings)
    {
        SettingsValidation.EnsureValid(settings);
        Settings = Snapshot(settings);
    }

    // Used only after the UI candidate has been validated and persisted successfully.
    internal void ReplaceSavedSettings(LauncherSettings settings) => Commit(settings);

    private LauncherGroup Group(Guid id) => Settings.Groups.SingleOrDefault(g => g.Id == id)
        ?? throw new ArgumentException("Group does not exist.", nameof(id));
    public LauncherItem FindItem(Guid id) => Settings.Items.SingleOrDefault(i => i.Id == id)
        ?? throw new ArgumentException("Item does not exist.", nameof(id));

    public Guid AddGroup(string name)
    {
        var group = new LauncherGroup { Id = Guid.NewGuid(), Name = name, Order = Settings.Groups.Count };
        Commit(Settings with { Groups = OrderedGroups.Append(group).Select((g, i) => g with { Order = i }).ToArray() });
        return group.Id;
    }

    public void RenameGroup(Guid id, string name)
    {
        Group(id);
        Commit(Settings with { Groups = Settings.Groups.Select(g => g.Id == id ? g with { Name = name } : g).ToArray() });
    }

    private static void RequirePermutation(IEnumerable<Guid> expected, IReadOnlyList<Guid> ids)
    {
        if (ids.Count != ids.Distinct().Count() || !expected.ToHashSet().SetEquals(ids))
            throw new ArgumentException("The order must contain every relevant ID exactly once.", nameof(ids));
    }

    public void ReorderGroups(IReadOnlyList<Guid> ids)
    {
        RequirePermutation(Settings.Groups.Select(g => g.Id), ids);
        var byId = Settings.Groups.ToDictionary(g => g.Id);
        Commit(Settings with { Groups = ids.Select((id, order) => byId[id] with { Order = order }).ToArray() });
    }

    public void SetGroupEnabled(Guid id, bool enabled)
    {
        var group = Group(id);
        if (!enabled && group.Enabled && Settings.Groups.Count(g => g.Enabled) == 1)
            throw new InvalidOperationException("Cannot disable the last enabled group.");
        var groups = Settings.Groups.Select(g => g.Id == id ? g with { Enabled = enabled } : g).ToArray();
        var active = !enabled && id == ActiveGroupId
            ? groups.Where(g => g.Enabled).OrderBy(g => g.Order).ThenBy(g => g.Id).First().Id : ActiveGroupId;
        Commit(Settings with { Groups = groups, ActiveGroupId = active });
    }

    public void RemoveGroup(Guid id, Guid? moveItemsTo = null)
    {
        Group(id);
        if (Settings.Groups.Count == 1) throw new InvalidOperationException("Cannot delete the last group.");
        if (moveItemsTo is Guid destination)
        {
            Group(destination);
            if (destination == id) throw new ArgumentException("Destination must be another group.", nameof(moveItemsTo));
        }
        var owned = Settings.Items.Where(i => i.GroupId == id).OrderBy(i => i.Order).ThenBy(i => i.Id).ToArray();
        if (owned.Length != 0 && moveItemsTo is null)
            throw new InvalidOperationException("An explicit item destination is required.");
        var groups = OrderedGroups.Where(g => g.Id != id).Select((g, i) => g with { Order = i }).ToArray();
        if (!groups.Any(g => g.Enabled)) throw new InvalidOperationException("Cannot delete the last enabled group.");
        var items = Settings.Items.Where(i => i.GroupId != id).ToArray();
        if (moveItemsTo is Guid target)
        {
            var reordered = items.Where(i => i.GroupId == target).OrderBy(i => i.Order).ThenBy(i => i.Id)
                .Concat(owned.Select(i => i with { GroupId = target })).Select((i, order) => i with { Order = order });
            items = items.Where(i => i.GroupId != target).Concat(reordered).ToArray();
        }
        Commit(Settings with { Groups = groups, Items = items,
            ActiveGroupId = id == ActiveGroupId ? groups.First(g => g.Enabled).Id : ActiveGroupId });
    }

    public void SelectGroup(Guid id)
    {
        if (!Group(id).Enabled) throw new InvalidOperationException("Cannot select a disabled group.");
        Commit(Settings with { ActiveGroupId = id });
    }
    public Guid NextGroupId(GroupCommand command)
    {
        var enabled = OrderedGroups.Where(g => g.Enabled).ToArray();
        var current = Array.FindIndex(enabled, g => g.Id == ActiveGroupId);
        var offset = command switch
        {
            GroupCommand.Next => 1,
            GroupCommand.Previous => -1,
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        };
        return enabled[(current + offset + enabled.Length) % enabled.Length].Id;
    }
    public Guid SelectNextGroup() { SelectGroup(NextGroupId(GroupCommand.Next)); return ActiveGroupId; }
    public Guid SelectPreviousGroup() { SelectGroup(NextGroupId(GroupCommand.Previous)); return ActiveGroupId; }
    public void SetGroup(int group)
    {
        var ordered = OrderedGroups;
        if (group < 0 || group >= ordered.Count) throw new ArgumentOutOfRangeException(nameof(group));
        SelectGroup(ordered[group].Id);
    }
    public int NextGroup(GroupCommand command) => OrderedGroups.ToList().FindIndex(g => g.Id == NextGroupId(command));
    public int ChangeGroup(GroupCommand command) { SetGroup(NextGroup(command)); return CurrentGroup; }

    public void AddItem(LauncherItem item)
    {
        Group(item.GroupId);
        if (item.Id == Guid.Empty || Settings.Items.Any(i => i.Id == item.Id))
            throw new ArgumentException("Item ID must be unique and nonempty.", nameof(item));
        var order = Settings.Items.Where(i => i.GroupId == item.GroupId).Select(i => i.Order).DefaultIfEmpty(-1).Max();
        Commit(Settings with { Items = Settings.Items.Append(item with { Order = checked(order + 1) }).ToArray() });
    }

    public void UpdateItem(LauncherItem item)
    {
        var original = FindItem(item.Id);
        if (item.GroupId != original.GroupId || item.Order != original.Order)
            throw new ArgumentException("Editing cannot change item group or order.", nameof(item));
        Commit(Settings with { Items = Settings.Items.Select(i => i.Id == item.Id ? item : i).ToArray() });
    }

    public void RemoveItem(Guid id)
    {
        FindItem(id);
        Commit(Settings with { Items = Settings.Items.Where(i => i.Id != id).ToArray() });
    }

    public void MoveItemToGroup(Guid itemId, Guid groupId)
    {
        var item = FindItem(itemId);
        Group(groupId);
        if (item.GroupId == groupId) return;
        var destination = Settings.Items.Where(i => i.GroupId == groupId).OrderBy(i => i.Order).ThenBy(i => i.Id)
            .Append(item with { GroupId = groupId }).Select((i, order) => i with { Order = order });
        var source = Settings.Items.Where(i => i.GroupId == item.GroupId && i.Id != itemId).OrderBy(i => i.Order)
            .ThenBy(i => i.Id).Select((i, order) => i with { Order = order });
        Commit(Settings with { Items = Settings.Items.Where(i => i.GroupId != item.GroupId && i.GroupId != groupId)
            .Concat(source).Concat(destination).ToArray() });
    }

    public void ReorderItems(Guid groupId, IReadOnlyList<Guid> ids)
    {
        Group(groupId);
        var items = Settings.Items.Where(i => i.GroupId == groupId).ToDictionary(i => i.Id);
        RequirePermutation(items.Keys, ids);
        Commit(Settings with { Items = Settings.Items.Where(i => i.GroupId != groupId)
            .Concat(ids.Select((id, order) => items[id] with { Order = order })).ToArray() });
    }
}
