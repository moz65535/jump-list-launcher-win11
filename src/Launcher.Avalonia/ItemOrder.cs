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

    internal static void Remove(Group group, Item item, Action save)
    {
        int originalIndex = group.Items.IndexOf(item);
        if (originalIndex < 0) throw new InvalidOperationException("Item is not in the group.");
        var original = group.Items.Select(i => (Item: i, i.Order)).ToArray();
        group.Items.RemoveAt(originalIndex);
        try
        {
            var ordered = group.Items.OrderBy(i => i.Order).ToArray();
            for (int i = 0; i < ordered.Length; i++) ordered[i].Order = i;
            save();
        }
        catch { group.Items.Insert(originalIndex, item); foreach (var e in original) e.Item.Order = e.Order; throw; }
    }
}
