using System.Collections.Immutable;
using ShellInterop.Core.JumpLists;

namespace Launcher.AvaloniaApp;

internal readonly record struct DirectEditNode(Guid ListId, Guid? CategoryId = null, bool Tasks = false)
{
    internal bool IsRoot => CategoryId is null && !Tasks;

    internal OwnedJumpList? List(DirectJumpListSettings settings)
    {
        var id = ListId;
        return settings.JumpLists.FirstOrDefault(list => list.Id == id);
    }

    internal OwnedCategory? Category(OwnedJumpList? list)
    {
        var id = CategoryId;
        return list?.Categories.FirstOrDefault(category => category.Id == id);
    }

    internal ImmutableArray<OwnedEntry> Entries(OwnedJumpList? list) =>
        Tasks ? list?.Tasks.Items ?? default : Category(list)?.Items ?? default;

    internal DirectJumpListSettings SetEntries(DirectJumpListSettings settings, ImmutableArray<OwnedEntry> entries)
    {
        var list = List(settings) ?? throw new InvalidDataException("移動先の JumpList がありません。");
        var category = Category(list);
        var updated = Tasks ? list with { Tasks = new(entries) } :
            category is not null ? list with { Categories = list.Categories.Replace(category, category with { Items = entries }) } :
            throw new InvalidDataException("項目の配置先がありません。");
        return settings with { JumpLists = settings.JumpLists.Replace(list, updated) };
    }
}

internal sealed record DirectEditTransfer(DirectEditNode Source, object Value)
{
    internal static DirectEditTransfer? Capture(DirectJumpListSettings settings, DirectEditNode node, Guid? entryId)
    {
        var list = node.List(settings);
        object? value = entryId is { } id && !node.Entries(list).IsDefault
            ? node.Entries(list).FirstOrDefault(entry => entry.Id == id)
            : entryId is not null ? null : node.IsRoot ? list : node.Category(list);
        return value is null ? null : new(node, value);
    }

    internal object? Resolve(DirectJumpListSettings settings) =>
        Capture(settings, Source, (Value as OwnedEntry)?.Id)?.Value;

    internal int Count(DirectJumpListSettings settings, DirectEditNode target)
    {
        var list = target.List(settings);
        if (list is null) return -1;
        if (Value is OwnedEntry)
        {
            var entries = target.Entries(list);
            return entries.IsDefault ? -1 : entries.Length;
        }
        if (!target.IsRoot) return -1;
        return Value is OwnedCategory ? list.Categories.Length : settings.JumpLists.Length;
    }

    internal bool CanApply(DirectJumpListSettings settings, DirectEditNode target, int index, bool copy)
    {
        if (index < 0 || index > Count(settings, target)) return false;
        var value = copy ? Value : Resolve(settings);
        return value switch
        {
            OwnedSeparator => target.Tasks,
            OwnedEntry or OwnedJumpList => true,
            OwnedCategory category => copy || Source.ListId == target.ListId ||
                !target.List(settings)!.Categories.Any(other => LauncherNames.Comparer.Equals(other.Name, category.Name)),
            _ => false
        };
    }

    internal DirectJumpListSettings Apply(DirectJumpListSettings settings, DirectEditNode target,
        int index, bool copy, out DirectEditNode selection, out Guid? entryId)
    {
        selection = target;
        entryId = null;
        if (!CanApply(settings, target, index, copy))
            throw new InvalidDataException("対象または配置先が無効です。同名カテゴリへの移動はできません。");

        var list = target.List(settings)!;
        var value = copy ? Value : Resolve(settings);
        switch (value)
        {
            case OwnedJumpList original:
                var profile = copy ? original.Duplicate(Unique(original.Name, settings.JumpLists.Select(p => p.Name))) : original;
                selection = new(profile.Id);
                var profiles = Insert(settings.JumpLists, index, profile, copy ? -1 : settings.JumpLists.IndexOf(original));
                return profiles == settings.JumpLists ? settings : settings with { JumpLists = profiles };

            case OwnedCategory original:
                var category = copy ? original.Duplicate(Unique(original.Name, list.Categories.Select(c => c.Name),
                    JumpListValidator.MaxCategoryNameLength)) : original;
                selection = new(list.Id, category.Id);
                var categories = Insert(list.Categories, index, category,
                    !copy && Source.ListId == list.Id ? list.Categories.IndexOf(original) : -1);
                if (categories == list.Categories) return settings;
                if (!copy && Source.ListId != list.Id)
                {
                    var origin = Source.List(settings)!;
                    settings = settings with
                    {
                        JumpLists = settings.JumpLists.Replace(origin, origin with { Categories = origin.Categories.Remove(original) })
                    };
                }
                return settings with { JumpLists = settings.JumpLists.Replace(list, list with { Categories = categories }) };

            case OwnedEntry original:
                var entry = copy ? original.Duplicate() : original;
                entryId = entry.Id;
                var entries = target.Entries(list);
                var updated = Insert(entries, index, entry, !copy && Source == target ? entries.IndexOf(original) : -1);
                if (entries == updated) return settings;
                if (!copy && Source != target)
                    settings = Source.SetEntries(settings, Source.Entries(Source.List(settings)).Remove(original));
                return target.SetEntries(settings, updated);

            default:
                throw new InvalidDataException("移動元がありません。");
        }
    }

    private static ImmutableArray<T> Insert<T>(ImmutableArray<T> items, int index, T value, int origin)
    {
        if (origin < 0) return items.Insert(index, value);
        if (index == origin || index == origin + 1) return items;
        return items.RemoveAt(origin).Insert(origin < index ? index - 1 : index, value);
    }

    private static string Unique(string name, IEnumerable<string> names, int maximum = int.MaxValue)
    {
        var used = new HashSet<string>(names, LauncherNames.Comparer);
        string candidate = name;
        for (int i = 2; used.Contains(candidate); i++)
        {
            string suffix = $" ({i})";
            int length = Math.Min(name.Length, maximum - suffix.Length);
            if (length < name.Length && char.IsHighSurrogate(name[length - 1])) length--;
            candidate = name[..length].TrimEnd() + suffix;
        }
        return candidate;
    }
}
