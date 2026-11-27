using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Launcher.AvaloniaApp;

public sealed partial class MainWindow
{
    private static readonly DataFormat<byte[]> ShellIdListFormat = DataFormat.CreateBytesPlatformFormat("Shell IDList Array");
    private readonly SemaphoreSlim iconWorker = new(1);

    private void ConnectItemDrop()
    {
        DragDrop.AddDragEnterHandler(itemDropArea, OnItemDragOver);
        DragDrop.AddDragOverHandler(itemDropArea, OnItemDragOver);
        DragDrop.AddDragLeaveHandler(itemDropArea, (_, _) =>
        {
            itemDropHighlight.IsVisible = false;
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
            ClearItemReorderCue();
#endif
        });
        DragDrop.AddDropHandler(itemDropArea, OnItemDrop);
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
        ConnectItemReorder();
#endif
    }

    private bool CanAcceptDrop(DragEventArgs e) =>
        IsEditingAvailable && groups.SelectedItem is Group &&
        (((e.DragEffects & DragDropEffects.Copy) != 0 && e.DataTransfer.Formats.Contains(DataFormat.File)) ||
         ((e.DragEffects & (DragDropEffects.Copy | DragDropEffects.Link)) != 0 && e.DataTransfer.Formats.Contains(ShellIdListFormat)));

    private static DragDropEffects RegistrationEffect(DragDropEffects offered) =>
        (offered & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.Link;

    private void OnItemDragOver(object? sender, DragEventArgs e)
    {
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
        if (TryHandleItemReorder(e, drop: false)) return;
#endif
        bool accepted = CanAcceptDrop(e);
        itemDropHighlight.IsVisible = accepted;
        e.DragEffects = accepted ? RegistrationEffect(e.DragEffects) : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnItemDrop(object? sender, DragEventArgs e)
    {
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
        if (TryHandleItemReorder(e, drop: true)) return;
#endif
        itemDropHighlight.IsVisible = false;
        e.Handled = true;
        bool accepted = CanAcceptDrop(e);
        var effect = RegistrationEffect(e.DragEffects);
        e.DragEffects = DragDropEffects.None;
        if (!accepted || groups.SelectedItem is not Group group) return;
        try
        {
            var transfer = e.DataTransfer;
            bool hasFiles = transfer.Formats.Contains(DataFormat.File);
            Item[] additions;
            if (transfer.Formats.Contains(ShellIdListFormat) && transfer.TryGetValue(ShellIdListFormat) is { } data)
            {
                // Prefer the established path sequence for ordinary CF_HDROP. A mixed native
                // selection is read from CIDA in its original order so virtual items aren't lost.
                var files = hasFiles ? transfer.TryGetFiles() : null;
                var paths = files?.Select(file => file.TryGetLocalPath()).ToArray();
                additions = ShellFolder.ReadDrop(data,
                    paths is { Length: > 0 } && paths.All(path => path is not null)
                        ? () => ItemRegistration.FromDroppedPaths(paths) : null,
                    allowFileOnly: effect == DragDropEffects.Copy);
            }
            else if (effect == DragDropEffects.Copy && hasFiles && transfer.TryGetFiles() is { Length: > 0 } files)
                additions = ItemRegistration.FromDroppedPaths(files.Select(file => file.TryGetLocalPath()));
            else throw new ArgumentException("ファイルのパスまたは Shell の識別情報を取得できません。");
            if (AddItems(group, additions)) e.DragEffects = effect;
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
            string detail = (item.AppsFolderAumid ?? item.ShellParsingName) is { } shellName ? "Windows Shell: " + shellName : item.Target;
            content.Children.Add(new TextBlock
            {
                Text = detail,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            ToolTip.SetTip(content, detail);
        }

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(item.Kind == "Task" ? $"32,{IconSlotSize},*" : "32,*"),
            ColumnSpacing = 8,
            MinHeight = 36,
            Children = { order, content }
        };
        if (item.Kind == "Task")
        {
            var icon = BuildItemIcon(item.Target, item.ShellParsingName, item.CustomIcon, item.AppsFolderAumid);
            Grid.SetColumn(icon, 1);
            row.Children.Add(icon);
        }
        Grid.SetColumn(content, item.Kind == "Task" ? 2 : 1);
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

    private void SaveSettings() => SaveSettings(allowDeferral: true);

    private void SaveSettings(bool allowDeferral)
    {
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
        // Editing callers keep their accepted changes in memory on deferral.
        if (!allowDeferral) store.Save(settings);
        var deferredReason = allowDeferral ? store.SaveOrDefer(settings) : null;
        bool wasPending = savePending;
        savePending = deferredReason is not null;
        if (savePending)
        {
            saveStatus.Text = "設定の保存: 保留（変更は画面に保持） " + deferredReason;
            if (sync.State != AutoShellSync.SyncState.Off) sync.Stop();
            refreshShellControls();
            settingsDialog?.UpdateFeedback(saveStatus.Text, error.Text);
            return;
        }
        if (wasPending) refreshShellControls();
#else
        store.Save(settings);
#endif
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
