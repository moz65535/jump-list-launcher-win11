namespace Launcher;

// Display-only snapshots: no store, launch, IPC or Shell dependencies.
public sealed record OverviewGroupRow(Guid Id, string Name, bool Enabled, bool IsActive)
{
    public string PublicationText => Enabled ? "有効" : "無効";
    public string IdentityText => $"ID: {Id}";
    public string StateText => $"{(Enabled ? "有効" : "無効")} / {(IsActive ? "アクティブ" : "非アクティブ")}";
    public string Label => $"{Name} ({Id})";
}

public sealed record OverviewItemRow(Guid Id, string Name, string TargetTypeText,
    string ShortcutModeText, string EnabledText, string AdministratorText);

public sealed record SettingsOverview(Guid SelectedGroupId, string ActiveGroupText, string BrowsedGroupText,
    IReadOnlyList<OverviewGroupRow> Groups, IReadOnlyList<OverviewItemRow> Items)
{
    public string EmptyText => Items.Count == 0 ? "アイテムなし" : "";

    public static SettingsOverview Create(GroupController controller, Guid? selectedGroupId = null)
    {
        var groups = controller.OrderedGroups.Select(group => new OverviewGroupRow(
            group.Id, group.Name, group.Enabled, group.Id == controller.ActiveGroupId)).ToArray();
        var selected = groups.SingleOrDefault(group => group.Id == selectedGroupId)
            ?? groups.Single(group => group.Id == controller.ActiveGroupId);
        var active = groups.Single(group => group.IsActive);
        var items = controller.Settings.Items.Where(item => item.GroupId == selected.Id)
            .OrderBy(item => item.Order).ThenBy(item => item.Id)
            .Select(item => new OverviewItemRow(item.Id, item.Name, item.TargetType.ToString(),
                item.TargetType != TargetType.Shortcut ? "—"
                    : item.ShortcutMode == ShortcutMode.Import ? "Import（未対応）" : "Reference",
                $"JumpList公開: {(item.Enabled ? "有効" : "無効")}",
                $"管理者実行: {(item.RunAsAdministrator ? "有効" : "無効")}"))
            .ToArray();
        return new(selected.Id, $"現在のアクティブグループ: {active.Label}",
            $"閲覧中グループ: {selected.Label}", Array.AsReadOnly(groups), Array.AsReadOnly(items));
    }
}
