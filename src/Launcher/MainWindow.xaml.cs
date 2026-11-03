using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Launcher;

public partial class MainWindow : Window
{
    private readonly JumpListService jumpLists;
    private readonly GroupController groups;
    private readonly GroupEditor editor;
    private Guid selectedGroupId;
    private Guid? selectedItemId;
    private bool rebuildingOverview;
    private bool dark = true;
    private ItemEditDraft? itemDraft;
    private bool HasChanges => editor.HasChanges || itemDraft?.HasChanges == true;

    public MainWindow(GroupController groups, JumpListService jumpLists)
    {
        this.groups = groups;
        this.jumpLists = jumpLists;
        editor = new(groups);
        selectedGroupId = groups.ActiveGroupId;
        InitializeComponent();
        if (AppIdentity.IsDev) CheckButton.Content = "動作確認";
        Title = AppIdentity.DisplayName;
        AppNameText.Text = AppIdentity.DisplayName;
        ChannelText.Text = AppIdentity.IsDev ? "設定 / グループ・アイテム管理 · Dev" : "設定 / グループ・アイテム管理";
        RefreshOverview();
    }

    private void RefreshOverview()
    {
        var overview = SettingsOverview.Create(editor.Draft, selectedGroupId);
        selectedGroupId = overview.SelectedGroupId;
        selectedItemId = overview.Items.Any(i => i.Id == selectedItemId)
            ? selectedItemId : overview.Items.FirstOrDefault()?.Id;
        rebuildingOverview = true;
        try
        {
            var active = groups.Settings.Groups.Single(g => g.Id == groups.ActiveGroupId);
            GroupText.Text = $"現在のアクティブグループ: {active.Name} ({active.Id})";
            BrowsedGroupText.Text = editor.Draft.Settings.Groups.Single(g => g.Id == selectedGroupId).Name;
            CountText.Text = $"{overview.Items.Count} 個のアイテム";
            GroupList.ItemsSource = overview.Groups;
            GroupList.SelectedValue = selectedGroupId;
            ItemList.ItemsSource = overview.Items;
            ItemList.SelectedValue = selectedItemId;
            EmptyItemsText.Text = overview.EmptyText;
            UpdateDirtyState();
            UpdateDetails();
        }
        finally { rebuildingOverview = false; }
    }

    private void GroupList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (rebuildingOverview || GroupList.SelectedValue is not Guid id) return;
        if (!AcceptItem()) { RefreshOverview(); return; }
        SetItemDraft(null);
        selectedGroupId = id;
        RefreshOverview();
    }

    private void ItemList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (rebuildingOverview) return;
        var next = ItemList.SelectedValue is Guid id ? id : (Guid?)null;
        if (!AcceptItem()) { RefreshOverview(); return; }
        SetItemDraft(null);
        selectedItemId = next;
        RefreshOverview();
    }

    private void UpdateDetails()
    {
        var item = editor.Draft.Settings.Items.SingleOrDefault(i => i.Id == selectedItemId);
        if (itemDraft is null && item is not null) SetItemDraft(new(item));
        NoItemText.Visibility = itemDraft is null ? Visibility.Visible : Visibility.Collapsed;
        ItemEditor.Visibility = itemDraft is null ? Visibility.Collapsed : Visibility.Visible;
        DeleteItemButton.IsEnabled = itemDraft is not null;
    }

    private void SetItemDraft(ItemEditDraft? value)
    {
        if (itemDraft is not null) itemDraft.Changed -= ItemChanged;
        itemDraft = value;
        if (itemDraft is not null) itemDraft.Changed += ItemChanged;
        ItemEditor.DataContext = itemDraft;
        UpdateDirtyState();
    }

    private void ItemChanged(object? sender, EventArgs e) => UpdateDirtyState();
    private void UpdateDirtyState()
    {
        DirtyText.Text = HasChanges ? "● 未保存の変更があります" : "保存済み";
        SaveButton.IsEnabled = CancelButton.IsEnabled = HasChanges;
    }

    // Valid fields join the shared draft on selection or Save. Invalid fields stay visible.
    private bool AcceptItem()
    {
        if (itemDraft?.HasChanges != true) return true;
        if (!itemDraft.TryAccept(out var item))
        {
            StatusText.Text = "入力エラーを修正するか「この項目を戻す」で取り消してください。";
            return false;
        }
        try
        {
            if (itemDraft.IsNew) editor.AddItem(item); else editor.UpdateItem(item);
            selectedItemId = item.Id;
            SetItemDraft(null);
            return true;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or OverflowException)
        {
            StatusText.Text = "変更を反映できません。入力内容を保持しています。\n" + error.Message;
            return false;
        }
    }

    private void AddItem_Click(object sender, RoutedEventArgs e)
    {
        if (!AcceptItem()) return;
        SetItemDraft(ItemEditDraft.Create(selectedGroupId, 0)); // Controller assigns the tail order.
        UpdateDetails();
        ItemEditor.FocusName();
        StatusText.Text = "新しいアイテムを入力してください。上部の「保存」で確定します。";
    }

    private void ApplyItem_Click(object? sender, EventArgs e)
    {
        if (!AcceptItem()) return;
        RefreshOverview();
        StatusText.Text = "アイテムを下書きに反映しました。上部の「保存」で確定します。";
    }

    private void RevertItem_Click(object? sender, EventArgs e)
    {
        SetItemDraft(null);
        RefreshOverview();
        StatusText.Text = "この項目の入力を下書きの状態に戻しました。全変更の取消は上部の「変更を戻す」です。";
    }

    private void DeleteItem_Click(object sender, RoutedEventArgs e)
    {
        if (itemDraft is null) return;
        var name = itemDraft.Name;
        if (MessageBox.Show(this, $"「{name}」を削除しますか？\n保存前なら上部の「変更を戻す」で復元できます。",
            "アイテムの削除", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!itemDraft.IsNew) editor.DeleteItem(itemDraft.Value.Id);
        SetItemDraft(null);
        selectedItemId = null;
        RefreshOverview();
        StatusText.Text = "アイテムを削除しました。保存で確定します。";
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (!AcceptItem()) return;
        SetItemDraft(null);
        var dialog = new GroupNameDialog("グループを追加", "", name => selectedGroupId = editor.Add(name)) { Owner = this };
        var added = dialog.ShowDialog() == true;
        RefreshOverview();
        if (added) StatusText.Text = "グループを追加しました。保存で確定します。";
    }

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        var id = selectedGroupId;
        var group = editor.Draft.Settings.Groups.Single(g => g.Id == id);
        var dialog = new GroupNameDialog("グループの名前を変更", group.Name, name => editor.Rename(id, name)) { Owner = this };
        if (dialog.ShowDialog() == true) { RefreshOverview(); StatusText.Text = "名前を変更しました。保存で確定します。"; }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (!AcceptItem()) return;
        RefreshOverview();
        var id = selectedGroupId;
        var reason = editor.DeleteBlockReason(id);
        if (reason is not null)
        {
            MessageBox.Show(this, reason, "グループを削除できません", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var group = editor.Draft.Settings.Groups.Single(g => g.Id == id);
        if (MessageBox.Show(this, $"「{group.Name}」を削除しますか？\n所属アイテムは0個です。保存前なら「変更を戻す」で取り消せます。",
            "グループの削除", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        editor.Delete(id);
        SetItemDraft(null);
        RefreshOverview();
        StatusText.Text = "グループを削除しました。保存で確定します。";
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        editor.Cancel();
        SetItemDraft(null);
        RefreshOverview();
        StatusText.Text = "グループ・アイテムの未保存変更をすべて取り消しました。";
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveDraft();

    private bool SaveDraft()
    {
        if (!AcceptItem()) { RefreshOverview(); return false; }
        SaveButton.IsEnabled = false;
        StatusText.Text = "設定を保存しています…";
        try
        {
            var result = editor.Save(jumpLists);
            RefreshOverview();
            var errors = string.Join("\n", result.Errors.Select(error => $"{error.Path}: {error.Message}"));
            StatusText.Text = !result.Saved ? "保存に失敗しました。編集内容を保持しています。\n" + errors
                : !result.ShellUpdated ? "設定は保存済みですが、JumpList更新に失敗しました。Shell状態は未確認です。\n" + errors
                : !AppIdentity.ShellEnabled ? "設定を保存しました。Shell連携は未登録または隔離確認のため無効です。"
                : "設定を保存し、JumpListを更新しました。";
            return result.Saved;
        }
        finally { UpdateDirtyState(); }
    }

    public bool ConfirmClose()
    {
        if (!HasChanges) return true;
        var choice = MessageBox.Show(this, "未保存の変更があります。保存して終了しますか？\n「いいえ」で変更を破棄、「キャンセル」で画面に戻ります。",
            "終了前の確認", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (choice == MessageBoxResult.Cancel) return false;
        if (choice == MessageBoxResult.No) return true;
        if (!SaveDraft())
        {
            MessageBox.Show(this, StatusText.Text, "保存できませんでした", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        if (!jumpLists.ShellStateKnown)
        {
            MessageBox.Show(this, StatusText.Text, "JumpList更新エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        return true;
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        dark = !dark;
        var mode = dark ? "Dark" : "Light";
        Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.{mode}.xaml")
        };
    }

    public int ChangeGroup(GroupCommand command, CancellationToken cancellation = default)
    {
        int group;
        try { group = jumpLists.ChangeGroup(command, cancellation); }
        catch (Exception exception)
        {
            StatusText.Text = $"JumpList更新に失敗しました: {exception.Message}";
            throw;
        }
        editor.Synchronize();
        RefreshOverview();
        StatusText.Text = $"{command} を受信 → グループ{group}";
        return group;
    }

    private async void CheckJumpCommand_Click(object sender, RoutedEventArgs e)
    {
        CheckButton.IsEnabled = false;
        try
        {
#if JLL_DEV_NAV_ASM
            await Task.CompletedTask;
            StatusText.Text = $"{AppIdentity.DisplayName}: Dev window messages / MASM helpers (no IPC v2)";
#else
            StatusText.Text = await JumpCommandClient.GetVersionAsync(Path.Combine(AppContext.BaseDirectory, "JumpCommand.exe"));
#endif
        }
        catch (Exception exception) { StatusText.Text = $"動作確認に失敗しました: {exception.Message}"; }
        finally { CheckButton.IsEnabled = true; }
    }
}
