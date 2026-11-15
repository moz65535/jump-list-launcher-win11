namespace Launcher.AvaloniaApp;

internal static class ItemRegistration
{
    internal static Item[] FromDroppedPaths(IEnumerable<string?> paths)
    {
        return paths.Select(path =>
        {
            if (path is null || !Path.IsPathFullyQualified(path))
                throw new ArgumentException("ファイルまたはフォルダーのパスを取得できません。");
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            if (string.IsNullOrWhiteSpace(name)) name = path;
            ItemLauncher.CreateStartInfo(name, path, null, null);
            return new Item { Name = name, Target = path };
        }).ToArray();
    }

    internal static void Append(Group group, Item[] additions, Action save)
    {
        if (additions.Length == 0) return;
        int order = group.Items.Count == 0 ? -1 : group.Items.Max(item => item.Order);
        // Check the final position before modifying the group.
        if (order > int.MaxValue - additions.Length)
            throw new ArgumentException("並び順の上限に達したため追加できません。");
        foreach (var item in additions)
            item.Order = ++order;

        int originalCount = group.Items.Count;
        group.Items.AddRange(additions);
        try { save(); }
        catch
        {
            group.Items.RemoveRange(originalCount, additions.Length);
            throw;
        }
    }
}
