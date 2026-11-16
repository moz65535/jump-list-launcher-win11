namespace Launcher.AvaloniaApp;

internal static class ItemOrder
{
    internal static bool CanMove(Group? group, Item? item, int delta)
    {
        if (group is null || item is null || delta is not (-1 or 1)) return false;
        var ordered = group.Items.OrderBy(i => i.Order).ToList();
        int index = ordered.IndexOf(item);
        return index >= 0 && index + delta >= 0 && index + delta < ordered.Count;
    }

    // Normalize only the selected group, preserving stable order even if old values
    // contain duplicates or gaps. Restore every value if persistence fails.
    internal static bool Move(Group? group, Item? item, int delta, Action save)
    {
        if (!CanMove(group, item, delta)) return false;
        var ordered = group!.Items.OrderBy(i => i.Order).ToList();
        var original = ordered.Select(i => (Item: i, i.Order)).ToArray();
        int index = ordered.IndexOf(item!);
        (ordered[index], ordered[index + delta]) = (ordered[index + delta], ordered[index]);
        try
        {
            for (int i = 0; i < ordered.Count; i++) ordered[i].Order = i;
            save();
            return true;
        }
        catch
        {
            foreach (var entry in original) entry.Item.Order = entry.Order;
            throw;
        }
    }
    // Insert/remove and normalize as one persistence operation; restore on save failure.
    internal static Item InsertSeparator(Group group, Item? after, Action save)
    {
        var ordered = group.Items.OrderBy(i => i.Order).ToList();
        var original = ordered.Select(i => (Item: i, i.Order)).ToArray();
        int position = after is null ? ordered.Count : ordered.IndexOf(after) + 1;
        if (position == 0) position = ordered.Count;
        var separator = new Item { Kind = "Separator" };
        ordered.Insert(position, separator);
        group.Items.Add(separator);
        try { for (int i = 0; i < ordered.Count; i++) ordered[i].Order = i; save(); return separator; }
        catch { group.Items.Remove(separator); foreach (var e in original) e.Item.Order = e.Order; throw; }
    }

    internal static bool Remove(Group group, IReadOnlySet<Guid> itemIds, Action save)
    {
        if (itemIds.Count == 0 || group.Items.Count(item => itemIds.Contains(item.Id)) != itemIds.Count)
            return false;

        var original = group.Items.Select(item => (Item: item, item.Order)).ToArray();
        var remaining = group.Items.Where(item => !itemIds.Contains(item.Id)).OrderBy(item => item.Order).ToArray();
        try
        {
            group.Items.RemoveAll(item => itemIds.Contains(item.Id));
            for (int i = 0; i < remaining.Length; i++) remaining[i].Order = i;
            save();
            return true;
        }
        catch
        {
            group.Items.Clear();
            foreach (var entry in original)
            {
                entry.Item.Order = entry.Order;
                group.Items.Add(entry.Item);
            }
            throw;
        }
    }
}
