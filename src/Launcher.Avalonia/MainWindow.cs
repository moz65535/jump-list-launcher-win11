using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using ShellInterop.Core.JumpLists;
namespace Launcher.AvaloniaApp;
public sealed class MainWindow : Window
{
    private readonly SettingsStore store = new(SettingsStore.DefaultPath);
    private readonly ListBox groups = new() { MaxHeight = 150 }; private readonly ListBox items = new() { MaxHeight = 150 };
    private readonly TextBlock current = new(); private readonly TextBlock error = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Settings settings; private bool canSave = true, refreshing;
    private readonly TextBlock shellStatus = new() { Text = "Shell 操作: 未実行", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock gateStatus = new() { Text = "安全条件: 未確認" };
    private readonly ShellUpdates shell;
    private readonly ComboBox displayMode = new() { ItemsSource = new[] { "Tasks", "単一カテゴリ", "複数カテゴリ" } };
    private readonly TextBlock categoryName = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private Action refreshShellControls = null!;
    private AutoShellSync sync = null!;
    private Button moveItemUp = null!, moveItemDown = null!, editItem = null!, runItem = null!;
    private readonly AppIpc ipc; private bool closed, closing, deleting;
    public MainWindow()
    {
        Title = "JumpList Launcher Avalonia"; Width = 720; Height = 650;
        try { settings = store.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException) { settings = new(); canSave = false; error.Text = "設定を読み込めません。編集・保存は停止しています: " + ex.Message; }
        shell = new ShellUpdates(settings, store, text => shellStatus.Text = text, canUseSettings: () => canSave);
        var previous = Button("Previous", () => Move(-1)); var next = Button("Next", () => Move(1));
        var addGroup = Button("追加", async () => await AddGroup()); var renameGroup = Button("名前変更", async () => await RenameGroup()); var deleteGroup = Button("削除", async () => await DeleteGroup());
        var addItem = Button("追加", async () => await AddItem()); editItem = Button("編集", async () => await EditItem()); var addSeparator = Button("区切り線を追加", AddSeparator); var deleteItem = Button("削除", async () => await DeleteItem());
        runItem = Button("実行", RunItem);
        moveItemUp = Button("上へ", () => MoveItem(-1)); moveItemDown = Button("下へ", () => MoveItem(1));
        items.SelectionChanged += (_, _) => RefreshItemMoveButtons();
        var checkShell = new Button { Content = "安全条件を確認", IsEnabled = Program.ShellMode };
        var updateShell = new Button { Content = "JumpListを更新", IsEnabled = false };
        var deleteShell = new Button { Content = "JumpListを削除", IsEnabled = false };
        var startSync = new Button { Content = "自動同期を開始", IsEnabled = false };
        var stopSync = new Button { Content = "自動同期を停止", IsEnabled = false };
        var syncStatus = new TextBlock();
        var effectiveMode = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var editCategory = Button("カテゴリ名を編集", async () => await EditCategoryName());
        var copyCategory = Button("グループ名からコピー", () =>
        {
            if (groups.SelectedItem is Group group) SetCategoryName(group, group.Name);
        });
        var restoreItem = new Button { Content = "JumpListに再表示", IsEnabled = false };
        displayMode.SelectedIndex = (int)settings.DisplayMode;
        displayMode.SelectionChanged += (_, _) =>
        {
            if (displayMode.SelectedIndex < 0) return;
            var previousMode = settings.DisplayMode;
            var requested = (LauncherDisplayMode)displayMode.SelectedIndex;
            if (requested == previousMode) return;
            if (CanEdit())
            {
                settings.DisplayMode = requested;
                if (Save()) { sync.SelectionChanged(groups.SelectedItem as Group); return; }
                settings.DisplayMode = previousMode;
            }
            displayMode.SelectedIndex = (int)previousMode;
        };
        var modeStatus = new TextBlock { Text = Program.ShellMode ? "起動モード: VM Shell検証" : "起動モード: 通常（Shell操作無効）" };
        bool wasBusy = false;
        void RefreshShellButtons()
        {
            bool idle = !shell.IsBusy && !sync.Busy && !deleting;
            bool refreshItems = wasBusy && idle;
            wasBusy = !idle;
            bool editable = canSave && idle && !closing;
            bool enabled = Program.ShellMode && idle && !closing && shell.GateState == ShellUpdates.GateResult.Pass;
            displayMode.IsEnabled = editable;
            var group = groups.SelectedItem as Group;
            categoryName.Text = "カテゴリ名: " + (group?.CategoryDisplayName ?? "—");
            editCategory.IsEnabled = editable && group is not null;
            copyCategory.IsEnabled = editCategory.IsEnabled;
            restoreItem.IsEnabled = enabled && canSave && items.SelectedItem is Item { Kind: "Task" } item &&
                item.JumpListVisibility != JumpListItemVisibility.Visible;
            effectiveMode.Text = "実効表示方式（最後の Shell 更新）: " + EffectiveDisplayText();
            if (refreshItems) RefreshItems(items.SelectedItem as Item);
            checkShell.IsEnabled = Program.ShellMode && idle;
            updateShell.IsEnabled = enabled && canSave;
            deleteShell.IsEnabled = enabled;
            startSync.IsEnabled = updateShell.IsEnabled && sync.State is AutoShellSync.SyncState.Off or AutoShellSync.SyncState.Blocked;
            stopSync.IsEnabled = sync.State is AutoShellSync.SyncState.Starting or AutoShellSync.SyncState.On;
            gateStatus.Text = shell.GateState switch { ShellUpdates.GateResult.Pass => "安全条件: PASS（操作直前に再確認）", ShellUpdates.GateResult.Blocked => "安全条件: BLOCKED", _ => "安全条件: 未確認" };
            syncStatus.Text = "自動同期: " + sync.State.ToString().ToUpperInvariant();
        }
        refreshShellControls = RefreshShellButtons;
        sync = new AutoShellSync(shell.UpdateAsync, RefreshShellButtons, shell.SyncKey,
            () => shell.FallbackReason == JumpListFallbackReason.PrivacyAccessDenied);
        items.SelectionChanged += (_, _) => RefreshShellButtons();
        RefreshShellButtons();
        restoreItem.Click += async (_, _) =>
        {
            if (!restoreItem.IsEnabled || groups.SelectedItem is not Group group || items.SelectedItem is not Item item) return;
            await sync.ManualUpdateAsync(group, () => shell.RestoreItemAsync(group, item.Id));
        };
        checkShell.Click += (_, _) => { if (!shell.CheckConditions() && sync.State != AutoShellSync.SyncState.Off) sync.GateBlocked(); RefreshShellButtons(); };
        startSync.Click += (_, _) => sync.Start(Program.ShellMode && shell.GateState == ShellUpdates.GateResult.Pass && !shell.IsBusy, groups.SelectedItem as Group);
        stopSync.Click += (_, _) => sync.Stop();
        updateShell.Click += async (_, _) =>
        {
            var operation = sync.ManualUpdateAsync(groups.SelectedItem as Group); RefreshShellButtons();
            await operation; RefreshShellButtons();
        };
        deleteShell.Click += async (_, _) =>
        {
            if (!Program.ShellMode || shell.IsBusy || shell.GateState != ShellUpdates.GateResult.Pass) return;
            bool confirmed = await EditDialog.Confirm(this, "対象: " + ShellUpdates.AppId + "\n現在のカスタム JumpList を削除します。アプリ設定や登録アイテムは削除しません。再登録には改めて Shell 更新が必要です。続けますか？");
            if (!confirmed) return;
            deleting = true; RefreshShellButtons();
            try { await sync.StopAndWaitAsync(); await shell.DeleteAsync(true); }
            finally { deleting = false; RefreshShellButtons(); }
        };
        groups.SelectionChanged += (_, _) => { if (!refreshing) SelectionChanged(); };
        Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(20), Spacing = 8, Children = {
            current, new TextBlock { Text = "グループ" }, groups, Row(addGroup, renameGroup, deleteGroup),
            categoryName, Row(editCategory, copyCategory),
            new TextBlock { Text = "アイテム" }, items, Row(addItem, addSeparator, editItem, deleteItem, runItem, moveItemUp, moveItemDown), restoreItem,
            Row(previous, next), modeStatus, Row(new TextBlock { Text = "JumpList の表示方式", VerticalAlignment = VerticalAlignment.Center }, displayMode),
            Row(checkShell, updateShell, deleteShell), Row(startSync, stopSync), syncStatus, gateStatus, effectiveMode, shellStatus, error } } };
        RefreshGroups(settings.Groups.FirstOrDefault(g => g.Id == settings.SelectedGroupId) ?? settings.Groups.OrderBy(g => g.Order).FirstOrDefault());
        SelectionChanged(persist: false);
        ipc = new AppIpc(Program.Pipe, action => Dispatcher.UIThread.Post(action), command =>
        {
            if (command.Verb == "run-item" && command.ItemId is Guid id) { error.Text = RunItemService.TryRun(id, store) ?? ""; }
            else if (command.Verb == "next") Move(1);
            else if (command.Verb == "previous") Move(-1);
            else if (command.Verb == "activate") { if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Show(); Activate(); }
        });
        Closing += async (_, e) => { if (closed) return; e.Cancel = true; if (closing || deleting || (shell.IsBusy && !sync.Busy)) return; closing = true; await sync.StopAndWaitAsync(); await ipc.DisposeAsync(); closed = true; Close(); };
    }
    private static Button Button(string label, Action action) { var b = new Button { Content = label }; b.Click += (_, _) => action(); return b; }
    private static StackPanel Row(params Control[] controls) { var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }; foreach (var control in controls) row.Children.Add(control); return row; }
    private string EffectiveDisplayText()
    {
        if (shell.LastApplyResult?.ShellState == JumpListShellState.Unknown) return "不明";
        if (shell.CategoryDeferredForSeparators && shell.EffectiveDisplayMode == JumpListDisplayMode.TasksOnly)
            return "Tasks（表示対象に区切り線があるため）";
        return shell.EffectiveDisplayMode switch
        {
            JumpListDisplayMode.TasksOnly when shell.MultipleCategoriesEmpty => "固定 Tasks（表示するカテゴリ項目がありません）",
            JumpListDisplayMode.TasksOnly => "Tasks",
            JumpListDisplayMode.CategoryAndTasks => shell.LastCategoryCount > 1 ? "複数カテゴリと Tasks" : "単一カテゴリと Tasks",
            JumpListDisplayMode.CategoryEmpty => "Tasks（表示するカテゴリ項目がありません）",
            JumpListDisplayMode.TasksFallback => "Tasks（Windows のプライバシー設定によりカテゴリ登録が拒否されました）",
            JumpListDisplayMode.CategorySkipped => "固定 Tasks（カテゴリ登録が拒否されました。表示できる代替項目がありません）",
            _ => "未確認"
        };
    }
    private bool CanEdit()
    {
        if (!canSave) error.Text = "設定の読み込みまたは保存に失敗したため、編集は停止しています。";
        else if (sync.Busy || shell.IsBusy || deleting || closing) error.Text = "Shell 操作が完了してから編集してください。";
        else return true;
        return false;
    }
    private bool Save()
    {
        if (!canSave) return false;
        try { store.Save(settings); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            canSave = false;
            error.Text = "設定を保存できません。編集・保存を停止しました: " + ex.Message;
            refreshShellControls();
            return false;
        }
    }
    private async Task EditCategoryName()
    {
        if (!CanEdit() || groups.SelectedItem is not Group group) return;
        var dialog = new EditDialog("カテゴリ名を変更", group.CategoryDisplayName);
        if (await dialog.ShowDialog<bool>(this)) SetCategoryName(group, dialog.NameValue);
    }
    private void SetCategoryName(Group group, string name)
    {
        if (!CanEdit() || !settings.Groups.Contains(group) || name == group.CategoryDisplayName) return;
        if (string.IsNullOrWhiteSpace(name) || name.Length > JumpListValidator.MaxCategoryNameLength || name.Any(char.IsControl))
        {
            error.Text = $"カテゴリ名は制御文字を含まない {JumpListValidator.MaxCategoryNameLength} 文字以内で入力してください。";
            return;
        }
        string previous = group.CategoryDisplayName;
        group.CategoryDisplayName = name;
        if (Save())
        {
            error.Text = "";
            sync.SelectionChanged(groups.SelectedItem as Group);
        }
        else group.CategoryDisplayName = previous;
        refreshShellControls();
    }
    private void RefreshGroups(Group? selected) { refreshing = true; try { groups.ItemsSource = settings.Groups.OrderBy(g => g.Order).ToArray(); groups.SelectedItem = selected; } finally { refreshing = false; } }
    private void RefreshItems(Item? selected = null) { items.ItemsSource = (groups.SelectedItem as Group)?.Items.OrderBy(i => i.Order).ToArray() ?? []; items.SelectedItem = selected; RefreshItemMoveButtons(); }
    private void RefreshItemMoveButtons()
    {
        var group = groups.SelectedItem as Group; var item = items.SelectedItem as Item;
        editItem.IsEnabled = canSave && item?.Kind == "Task";
        runItem.IsEnabled = item?.Kind == "Task";
        moveItemUp.IsEnabled = canSave && ItemOrder.CanMove(group, item, -1);
        moveItemDown.IsEnabled = canSave && ItemOrder.CanMove(group, item, 1);
    }
    private void MoveItem(int delta)
    {
        if (!CanEdit() || groups.SelectedItem is not Group group || items.SelectedItem is not Item item) return;
        try
        {
            if (!ItemOrder.Move(group, item, delta, () => store.Save(settings))) return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            canSave = false; error.Text = "設定を保存できません。並べ替えを元に戻し、編集・保存を停止しました: " + ex.Message;
            RefreshItems(item);
            return;
        }
        RefreshItems(item); items.ScrollIntoView(item);
        sync.SelectionChanged(group);
    }
    private void Move(int delta) { int count = groups.ItemCount; if (count == 0) return; groups.SelectedIndex = groups.SelectedIndex < 0 ? 0 : (groups.SelectedIndex + delta + count) % count; }
    private void SelectionChanged(bool persist = true)
    {
        var group = groups.SelectedItem as Group; current.Text = "現在: " + (group?.Name ?? "なし"); RefreshItems();
        settings.SelectedGroupId = group?.Id;
        if (!persist || Save()) sync.SelectionChanged(group);
        refreshShellControls();
    }
    private async Task AddGroup()
    {
        if (!CanEdit()) return; var dialog = new EditDialog("グループを追加", ""); if (!await dialog.ShowDialog<bool>(this) || !CanEdit()) return;
        var group = new Group(dialog.NameValue) { Order = settings.Groups.Count == 0 ? 0 : settings.Groups.Max(g => g.Order) + 1 };
        settings.Groups.Add(group); RefreshGroups(group); SelectionChanged();
    }
    private async Task RenameGroup()
    {
        if (!CanEdit() || groups.SelectedItem is not Group group) return; var dialog = new EditDialog("グループ名を変更", group.Name);
        if (!await dialog.ShowDialog<bool>(this) || !CanEdit() || !settings.Groups.Contains(group)) return;
        group.Name = dialog.NameValue; RefreshGroups(group); current.Text = "現在: " + group.Name;
        if (Save()) sync.SelectionChanged(group);
    }
    private async Task DeleteGroup()
    {
        if (!CanEdit() || groups.SelectedItem is not Group group) return;
        if (!await EditDialog.Confirm(this, $"グループ「{group.Name}」とそのアイテムを削除しますか？") || !CanEdit() || !settings.Groups.Contains(group)) return;
        var ordered = settings.Groups.OrderBy(g => g.Order).ToList(); int index = ordered.IndexOf(group); settings.Groups.Remove(group); ordered.Remove(group);
        var selected = ordered.Count == 0 ? null : ordered[Math.Min(index, ordered.Count - 1)]; RefreshGroups(selected); SelectionChanged();
    }
    private async Task AddItem()
    {
        if (!CanEdit() || groups.SelectedItem is not Group group) return; var dialog = new EditDialog("アイテムを追加", "", isItem: true);
        if (!await dialog.ShowDialog<bool>(this) || !CanEdit() || !settings.Groups.Contains(group)) return;
        var item = new Item { Name = dialog.NameValue, Target = dialog.TargetValue, Arguments = dialog.ArgumentsValue, WorkingDirectory = dialog.DirectoryValue, Order = group.Items.Count == 0 ? 0 : group.Items.Max(i => i.Order) + 1 };
        group.Items.Add(item); if (ReferenceEquals(groups.SelectedItem, group)) RefreshItems(item);
        if (Save()) sync.SelectionChanged(groups.SelectedItem as Group);
    }
    private void AddSeparator()
    {
        if (!CanEdit() || groups.SelectedItem is not Group group) return;
        Item added;
        try { added = ItemOrder.InsertSeparator(group, items.SelectedItem as Item, () => store.Save(settings)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { canSave = false; error.Text = "設定を保存できません。追加を元に戻し、編集・保存を停止しました: " + ex.Message; RefreshItems(); return; }
        RefreshItems(added); items.ScrollIntoView(added); sync.SelectionChanged(group);
    }
    private async Task EditItem()
    {
        if (!CanEdit() || groups.SelectedItem is not Group group || items.SelectedItem is not Item item || item.Kind != "Task") return; var dialog = new EditDialog("アイテムを編集", item.Name, item, true);
        if (!await dialog.ShowDialog<bool>(this) || !CanEdit() || !settings.Groups.Contains(group) || !group.Items.Contains(item)) return;
        item.Name = dialog.NameValue; item.Target = dialog.TargetValue; item.Arguments = dialog.ArgumentsValue; item.WorkingDirectory = dialog.DirectoryValue;
        if (ReferenceEquals(groups.SelectedItem, group)) RefreshItems(item);
        if (Save()) sync.SelectionChanged(groups.SelectedItem as Group);
    }
    private async Task DeleteItem()
    {
        if (!CanEdit() || groups.SelectedItem is not Group group || items.SelectedItem is not Item item) return;
        if (!await EditDialog.Confirm(this, item.Kind == "Separator" ? "区切り線を削除しますか？" : $"アイテム「{item.Name}」を削除しますか？") || !CanEdit() || !settings.Groups.Contains(group) || !group.Items.Contains(item)) return;
        try { ItemOrder.Remove(group, item, () => store.Save(settings)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { canSave = false; error.Text = "設定を保存できません。削除を元に戻し、編集・保存を停止しました: " + ex.Message; RefreshItems(item); return; }
        if (ReferenceEquals(groups.SelectedItem, group)) RefreshItems();
        sync.SelectionChanged(groups.SelectedItem as Group);
    }
    private void RunItem()
    {
        if (items.SelectedItem is not Item item) { error.Text = "実行するアイテムを選択してください。"; return; }
        try { ItemLauncher.Start(item); error.Text = ""; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { error.Text = "起動できません: " + ex.Message; }
    }
}
