using System.ComponentModel;

namespace Launcher;

// Display-only snapshots: no store, launch, IPC or Shell dependencies.
public sealed record OverviewGroupRow(Guid Id, string Name, bool Enabled, bool IsActive)
{
    public string PublicationText => Enabled ? "有効" : "無効";
    public string IdentityText => $"ID: {Id}";
    public string StateText => $"{(Enabled ? "有効" : "無効")} / {(IsActive ? "アクティブ" : "非アクティブ")}";
    public string Label => $"{Name} ({Id})";
}

public sealed class OverviewItemRow(Guid Id, string Name, string TargetTypeText,
    string ShortcutModeText, string EnabledText, string AdministratorText) : INotifyPropertyChanged
{
    public Guid Id { get; } = Id;
    public string Name { get; private set; } = Name;
    public string TargetTypeText { get; private set; } = TargetTypeText;
    public string ShortcutModeText { get; private set; } = ShortcutModeText;
    public string EnabledText { get; private set; } = EnabledText;
    public string AdministratorText { get; private set; } = AdministratorText;
    public string EditState { get; init; } = "";
    public bool IsNewItem => EditState.Length != 0;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal static OverviewItemRow Create(LauncherItem item, string state = "") => new(item.Id,
        state == "新規・編集中" && string.IsNullOrWhiteSpace(item.Name) ? "新規アイテム（名前未入力）" : item.Name,
        item.TargetType.ToString(), item.TargetType != TargetType.Shortcut ? "—"
            : item.ShortcutMode == ShortcutMode.Import ? "Import（未対応）" : "Reference",
        $"JumpList公開: {(item.Enabled ? "有効" : "無効")}",
        $"管理者実行: {(item.RunAsAdministrator ? "有効" : "無効")}") { EditState = state };

    // Update this display row in place; never rebuild the list while typing.
    public void UpdateCandidate(ItemEditDraft candidate)
    {
        if (candidate.Value.Id != Id || EditState != "新規・編集中") return;
        var row = Create(candidate.Value, EditState);
        Name = row.Name; TargetTypeText = row.TargetTypeText; ShortcutModeText = row.ShortcutModeText;
        EnabledText = row.EnabledText; AdministratorText = row.AdministratorText;
        PropertyChanged?.Invoke(this, new(null));
    }
}

public sealed record SettingsOverview(Guid SelectedGroupId, string ActiveGroupText, string BrowsedGroupText,
    IReadOnlyList<OverviewGroupRow> Groups, IReadOnlyList<OverviewItemRow> Items)
{
    public string EmptyText => Items.Count == 0 ? "アイテムなし" : "";

    public static SettingsOverview Create(GroupController controller, Guid? selectedGroupId = null,
        ItemEditDraft? candidate = null, IReadOnlySet<Guid>? savedItemIds = null)
    {
        var groups = controller.OrderedGroups.Select(group => new OverviewGroupRow(
            group.Id, group.Name, group.Enabled, group.Id == controller.ActiveGroupId)).ToArray();
        var selected = groups.SingleOrDefault(group => group.Id == selectedGroupId)
            ?? groups.Single(group => group.Id == controller.ActiveGroupId);
        var active = groups.Single(group => group.IsActive);
        var items = controller.Settings.Items.Where(item => item.GroupId == selected.Id)
            .OrderBy(item => item.Order).ThenBy(item => item.Id)
            .Select(item => OverviewItemRow.Create(item,
                savedItemIds is not null && !savedItemIds.Contains(item.Id) ? "新規・未保存" : ""))
            .ToArray();
        if (candidate?.IsNew == true && candidate.Value.GroupId == selected.Id && !items.Any(i => i.Id == candidate.Value.Id))
            items = [OverviewItemRow.Create(candidate.Value, "新規・編集中"), .. items];
        return new(selected.Id, $"現在のアクティブグループ: {active.Label}",
            $"閲覧中グループ: {selected.Label}", Array.AsReadOnly(groups), Array.AsReadOnly(items));
    }
}
