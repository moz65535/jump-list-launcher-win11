using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Launcher.AvaloniaApp;

public sealed partial class MainWindow
{
    private void ConnectItemDrop()
    {
        DragDrop.AddDragEnterHandler(itemDropArea, OnItemDragOver);
        DragDrop.AddDragOverHandler(itemDropArea, OnItemDragOver);
        DragDrop.AddDragLeaveHandler(itemDropArea, (_, _) => itemDropHighlight.IsVisible = false);
        DragDrop.AddDropHandler(itemDropArea, OnItemDrop);
    }

    private bool CanAcceptDrop(DragEventArgs e) =>
        IsEditingAvailable && groups.SelectedItem is Group &&
        (e.DragEffects & DragDropEffects.Copy) != 0 && e.DataTransfer.Formats.Contains(DataFormat.File);

    private void OnItemDragOver(object? sender, DragEventArgs e)
    {
        bool accepted = CanAcceptDrop(e);
        itemDropHighlight.IsVisible = accepted;
        e.DragEffects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnItemDrop(object? sender, DragEventArgs e)
    {
        itemDropHighlight.IsVisible = false;
        e.Handled = true;
        bool accepted = CanAcceptDrop(e);
        e.DragEffects = DragDropEffects.None;
        if (!accepted || groups.SelectedItem is not Group group) return;
        try
        {
            if (e.DataTransfer.TryGetFiles() is not { Length: > 0 } files)
            {
                ShowError("ドロップしたファイル・フォルダーを取得できません。");
                return;
            }
            var additions = ItemRegistration.FromDroppedPaths(files.Select(file => file.TryGetLocalPath()));
            if (AddItems(group, additions)) e.DragEffects = DragDropEffects.Copy;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException
            or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            ShowError("ドロップしたアイテムを登録できません: " + ex.Message);
        }
    }

    private Control BuildItemRow(Item item)
    {
        var order = new TextBlock
        {
            Text = (items.Items.IndexOf(item) + 1).ToString(),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var name = new TextBlock { Text = item.ToString(), TextTrimming = TextTrimming.CharacterEllipsis };
        var content = new StackPanel { Children = { name }, VerticalAlignment = VerticalAlignment.Center };
        if (item.Kind == "Task")
        {
            content.Children.Add(new TextBlock
            {
                Text = item.Target,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            ToolTip.SetTip(content, item.Target);
        }

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("32,*"),
            ColumnSpacing = 8,
            MinHeight = 36,
            Children = { order, content }
        };
        Grid.SetColumn(content, 1);
        return row;
    }

    private void RefreshGroupHeading(Group? group)
    {
        groupHeading.Text = group?.Name ?? "グループ未選択";
        ToolTip.SetTip(groupHeading, group?.Name);
        RefreshShellTarget();
    }

    private void RefreshShellTarget()
    {
        var group = groups.SelectedItem as Group;
        string target = settings.DisplayMode == LauncherDisplayMode.MultipleCategories
            ? $"全グループのカテゴリ、現在のグループ: {group?.Name ?? "なし"}"
            : group?.Name ?? "ナビゲーションのみ";
        shellTarget.Text = "Shell反映対象: " + target;
    }

    private void SaveSettings()
    {
        store.Save(settings);
        saveStatus.Text = "設定の保存: 保存済み";
        settingsDialog?.UpdateFeedback(saveStatus.Text, error.Text);
    }

    private void ShowSaveFailure(string message)
    {
        canSave = false;
        saveStatus.Text = "設定の保存: 失敗";
        ShowError(message);
        refreshShellControls();
    }

    private void ShowError(string message)
    {
        error.Text = message;
        error.IsVisible = message.Length > 0;
        settingsDialog?.UpdateFeedback(saveStatus.Text, message);
    }

    private void RecordShellStatus(string message)
    {
        shellStatus.Text = "直近の Shell 操作: " + message;
        ToolTip.SetTip(shellStatus, shellStatus.Text);
        settingsDialog?.UpdateShellResult(shellStatus.Text);
    }

    private static string BuildModeStatus()
    {
        string mode = "ビルドモード: " + ShellProfile.ModeName;
#if LAUNCHER_DEVELOPMENT_VM
        if (Program.ShellMode) mode += "（VM Shell 検証起動）";
#endif
        return mode;
    }

    private string GateStatus() => shell.GateState switch
    {
        ShellUpdates.GateResult.Pass => "安全条件: PASS（操作直前に再確認）",
        ShellUpdates.GateResult.Blocked => shell.LastCheckDetail is { } reason
            ? "安全条件: BLOCKED / " + reason : "安全条件: BLOCKED",
        _ => "安全条件: 未確認"
    };

    private string SyncStatus() => "自動同期: " + sync.State.ToString().ToUpperInvariant();

    private Task ShowStatusDetails(Window owner)
    {
        string gateStatus = GateStatus();
        var details = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Text = string.Join(Environment.NewLine + Environment.NewLine,
                new[] { saveStatus.Text, shellTarget.Text, shellStatus.Text, error.Text, BuildModeStatus(),
                        gateStatus, SyncStatus(),
                        "実効表示方式（最後の Shell 更新）: " + EffectiveDisplayText() }.Where(line => !string.IsNullOrEmpty(line)))
        };
        var close = new Button { Content = "閉じる", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new Grid
        {
            Margin = new Thickness(16),
            RowDefinitions = new RowDefinitions("*,Auto"),
            RowSpacing = 12,
            Children = { details, close }
        };
        Grid.SetRow(close, 1);
        var dialog = new Window
        {
            Title = "保存・Shell 操作の詳細",
            Width = 580,
            Height = 400,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel
        };
        close.Click += (_, _) => dialog.Close();
        SettingsDialog.FitToScreen(dialog, owner);
        return dialog.ShowDialog(owner);
    }
}
