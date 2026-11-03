namespace Launcher;

// UI-only draft. All mutations use the existing controller rules; no persistence on edit.
public sealed class GroupEditor
{
    private readonly GroupController live;
    private LauncherSettings baseline;
    public GroupController Draft { get; private set; }
    public bool HasChanges => !Draft.Settings.Groups.SequenceEqual(baseline.Groups) || !Draft.Settings.Items.SequenceEqual(baseline.Items) || Draft.Settings.AppSettings != baseline.AppSettings;

    public GroupEditor(GroupController live)
    {
        this.live = live;
        baseline = live.Settings;
        Draft = new(baseline);
    }

#if JLL_DEV_NAV_ASM
    public void SetDevTransport(DevLinkMode mode) => Draft.ReplaceSavedSettings(Draft.Settings with
    {
        AppSettings = Draft.Settings.AppSettings with { DevJumpListTransport = DevTaskTargets.SettingValue(mode) }
    });
#endif

    public Guid Add(string name) => Draft.AddGroup(name);
    public void Rename(Guid id, string name) => Draft.RenameGroup(id, name);
    public void AddItem(LauncherItem item) => Draft.AddItem(item);
    public void UpdateItem(LauncherItem item) => Draft.UpdateItem(item);
    public void DeleteItem(Guid id) => Draft.RemoveItem(id);

    private LauncherItem[] OrderedItems(Guid groupId) => Draft.Settings.Items.Where(i => i.GroupId == groupId)
        .OrderBy(i => i.Order).ThenBy(i => i.Id).ToArray();

    public bool CanMoveItem(Guid? itemId, int offset)
    {
        if (offset is not (-1 or 1)) return false;
        var item = Draft.Settings.Items.SingleOrDefault(i => i.Id == itemId);
        if (item is null) return false;
        var ordered = OrderedItems(item.GroupId);
        var index = Array.FindIndex(ordered, i => i.Id == item.Id);
        return index + offset >= 0 && index + offset < ordered.Length;
    }

    public bool MoveItem(Guid itemId, int offset)
    {
        if (!CanMoveItem(itemId, offset)) return false;
        var item = Draft.FindItem(itemId);
        var ids = OrderedItems(item.GroupId).Select(i => i.Id).ToArray();
        var index = Array.IndexOf(ids, itemId);
        (ids[index], ids[index + offset]) = (ids[index + offset], ids[index]);
        Draft.ReorderItems(item.GroupId, ids);
        return true;
    }

    public string? DeleteBlockReason(Guid id)
    {
        var group = Draft.Settings.Groups.Single(g => g.Id == id);
        var count = Draft.Settings.Items.Count(item => item.GroupId == id);
        if (count != 0) return $"このグループには {count} 個のアイテムがあります。アイテムを保護するため削除できません。グループ間移動は今回のUIでは未対応です。";
        if (Draft.Settings.Groups.Count == 1) return "最後のグループは削除できません。";
        if (group.Enabled && Draft.Settings.Groups.Count(g => g.Enabled) == 1)
            return "最後の有効なグループは削除できません。";
        return null;
    }

    public void Delete(Guid id)
    {
        var reason = DeleteBlockReason(id);
        if (reason is not null) throw new InvalidOperationException(reason);
        Draft.RemoveGroup(id);
    }

    public void Cancel()
    {
        baseline = live.Settings;
        Draft = new(baseline);
    }

    public void Synchronize()
    {
        // NEXT/PREV may change the live active group while a draft is being edited.
        if (!HasChanges) Cancel();
    }

    public GroupEditSaveResult Save(JumpListService service)
    {
        var current = live.Settings;
        if (!HasChanges) return new(true, service.ShellStateKnown, []);
        if (baseline.SchemaVersion != current.SchemaVersion || baseline.AppSettings != current.AppSettings ||
            !baseline.Groups.SequenceEqual(current.Groups) || !baseline.Items.SequenceEqual(current.Items))
            return new(false, service.ShellStateKnown,
                [new("$", "EditConflict", "設定が編集開始後に変更されました。変更を控えてからキャンセルし、最新の設定で編集し直してください。")]);

        // Browsing never changes ActiveGroupId. Keep the latest IPC selection if it survives deletion.
        var active = Draft.Settings.Groups.Any(g => g.Id == current.ActiveGroupId && g.Enabled)
            ? current.ActiveGroupId : Draft.ActiveGroupId;
        var candidate = Draft.Settings with { ActiveGroupId = active };
        var result = service.SaveEdits(candidate, current);
        if (result.Saved) Cancel();
        return result;
    }
}

public sealed record GroupEditSaveResult(bool Saved, bool ShellUpdated, IReadOnlyList<SettingsError> Errors);
