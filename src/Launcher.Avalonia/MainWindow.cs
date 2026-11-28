using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Selection;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ShellInterop.Core.JumpLists;
namespace Launcher.AvaloniaApp;
public sealed partial class MainWindow : Window
{
    private readonly SettingsStore store = new(SettingsStore.DefaultPath);
    private readonly Settings settings;
    private readonly ShellUpdates shell;
    // AutoShellSync stores the UI callback during construction and invokes it only later.
    private readonly AutoShellSync sync = null!;
    private readonly Action refreshShellControls;
    private bool canSave = true, refreshing;
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
    private bool savePending;
#endif
    private bool CanUseShellSettings => canSave
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
        && !savePending
#endif
        ;
    private SettingsDialog? settingsDialog;
    private readonly AppIpc ipc; private bool closed, closing;
#if LAUNCHER_GENERAL_SHELL_TEST && !LAUNCHER_GENERAL_SHELL_TEST_DELETE
    private const bool deleting = false;
#else
    private bool deleting;
#endif
    public MainWindow()
    {
        string? loadError = null;
        try { settings = store.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            settings = new();
            canSave = false;
            loadError = ex.Message;
        }
        App.ApplyTheme(settings.Theme);
        InitializeComponent();
        if (loadError is not null)
        {
            saveStatus.Text = "設定の保存: 停止（読み込み失敗）";
            ShowError("設定を読み込めません。編集・保存は停止しています: " + loadError);
        }
        shell = new ShellUpdates(settings, store, RecordShellStatus, canUseSettings: () => CanUseShellSettings);

        // Avalonia clears a recycled container's content before clearing its template.
        groups.ItemTemplate = new FuncDataTemplate<Group?>((group, _) => group is null ? null :
            new TextBlock { Text = group.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        items.ItemTemplate = new FuncDataTemplate<Item?>((item, _) => item is null ? null : BuildItemRow(item));
        addGroup.Click += async (_, _) => await AddGroup();
        createFirstGroup.Click += async (_, _) => await AddGroup();
        renameGroup.Click += async (_, _) => await RenameGroup();
        deleteGroup.Click += async (_, _) => await DeleteGroup();
        addItem.Click += async (_, _) => await AddItem();
        createFirstItem.Click += async (_, _) => await AddItem();
        editItem.Click += async (_, _) => await EditItem();
        addSeparator.Click += (_, _) => AddSeparator();
        deleteItem.Click += async (_, _) => await DeleteSelectedItems();
        items.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Delete || e.KeyModifiers != KeyModifiers.None ||
                e.Source is TextBox || !deleteItem.IsEnabled) return;
            e.Handled = true;
            await DeleteSelectedItems();
        };
        runItem.Click += (_, _) => RunItem();
        moveItemUp.Click += (_, _) => MoveItem(-1);
        moveItemDown.Click += (_, _) => MoveItem(1);
        bool wasBusy = false;
        refreshShellControls = RefreshShellButtons;
        sync = new AutoShellSync(shell.UpdateAsync, RefreshShellButtons, shell.SyncKey,
            () => shell.FallbackReason == JumpListFallbackReason.PrivacyAccessDenied);
        ConnectItemDrop();
        openSettings.Click += async (_, _) => await ShowSettings();
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
        retrySave.Click += (_, _) => Save();
#endif

        void RefreshShellButtons()
        {
            bool idle = !shell.IsBusy && !sync.Busy && !deleting;
            bool refreshItems = wasBusy && idle;
            wasBusy = !idle;
            bool enabled = Program.ShellMode && idle && !closing;
            RefreshEditorButtons();
            restoreItem.IsEnabled = enabled && CanUseShellSettings && SingleSelectedItem is { Kind: "Task" } item &&
                item.JumpListVisibility != JumpListItemVisibility.Visible;
#if LAUNCHER_GENERAL_SHELL_TEST
            restoreItem.IsEnabled = false;
#endif
            if (refreshItems) RefreshItems(items.Selection.SelectedItems.OfType<Item>().ToArray());
            updateShell.IsEnabled = enabled && CanUseShellSettings;
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
            retrySave.IsVisible = savePending;
            retrySave.IsEnabled = canSave && idle && !closing;
#endif
            if (settingsDialog is { } dialog)
            {
                bool canDeleteShell = false;
                bool canStartSync = false;
#if LAUNCHER_GENERAL && (!LAUNCHER_GENERAL_SHELL_TEST || LAUNCHER_GENERAL_SHELL_TEST_DELETE)
                canDeleteShell = enabled && sync.State == AutoShellSync.SyncState.Off;
#elif !LAUNCHER_GENERAL_SHELL_TEST
                canDeleteShell = enabled;
#endif
#if !LAUNCHER_GENERAL_SHELL_TEST
                canStartSync = updateShell.IsEnabled && sync.State is AutoShellSync.SyncState.Off or AutoShellSync.SyncState.Blocked;
#endif
                var group = groups.SelectedItem as Group;
                string? category = settings.DisplayMode == LauncherDisplayMode.CustomCategory
                    ? group is null ? "カテゴリ名: —" : $"カテゴリ名（{group.Name}）: {group.CategoryDisplayName}"
                    : null;
                dialog.Update(new SettingsDialog.State(
                    DisplayMode: settings.DisplayMode, CategoryText: category, CanEdit: IsEditingAvailable,
                    HasSelectedGroup: group is not null, CanDeleteShell: canDeleteShell,
                    CanStartSync: canStartSync, CanStopSync: sync.State is AutoShellSync.SyncState.Starting or AutoShellSync.SyncState.On,
                    BuildMode: BuildModeStatus(), GateStatus: GateStatus(), SyncStatus: SyncStatus(),
                    EffectiveMode: "実効表示方式（最後の Shell 更新）: " + EffectiveDisplayText(),
#if LAUNCHER_GENERAL
                    CategorySetName: settings.SelectedCategorySet?.Name ?? "なし"
#else
                    CategorySetName: null
#endif
                    ));
            }
            if (!Program.ShellMode) ToolTip.SetTip(updateShell, "この起動構成では Shell 操作は無効です。");
            else ToolTip.SetTip(updateShell, null);
        }
        if (!Program.ShellMode) shell.CheckConditions();
        items.SelectionChanged += (_, _) => RefreshShellButtons();
        RefreshShellButtons();
        restoreItem.Click += async (_, _) =>
        {
            if (!restoreItem.IsEnabled || groups.SelectedItem is not Group group || SingleSelectedItem is not Item item) return;
            await sync.ManualUpdateAsync(group, () => shell.RestoreItemAsync(group, item.Id));
        };
        async Task ShowSettings()
        {
            if (settingsDialog is not null || closing) return;
            var dialog = new SettingsDialog(settings.Theme);
            dialog.ThemePreviewRequested += App.ApplyTheme;
            dialog.SaveThemeRequested += SaveTheme;
            dialog.DisplayModeRequested += ChangeDisplayMode;
            dialog.EditCategoryRequested += () => EditCategoryName(dialog);
#if LAUNCHER_GENERAL
            dialog.EditCategorySetsRequested += () => EditCategorySets(dialog);
#endif
            dialog.CopyCategoryRequested += () =>
            {
                if (groups.SelectedItem is Group group) SetCategoryName(group, group.Name);
            };
#if !LAUNCHER_GENERAL_SHELL_TEST || LAUNCHER_GENERAL_SHELL_TEST_DELETE
            dialog.DeleteShellRequested += () => DeleteShell(dialog);
#endif
#if !LAUNCHER_GENERAL_SHELL_TEST
            dialog.StartSyncRequested += () => sync.Start(updateShell.IsEnabled, groups.SelectedItem as Group);
#endif
            dialog.SavePaletteRequested += SavePalette;
            dialog.SetPalette(settings.EffectiveEmojiPalette);
            dialog.StopSyncRequested += sync.Stop;
            dialog.DetailsRequested += () => ShowStatusDetails(dialog);
            SettingsDialog.FitToScreen(dialog, this);
            settingsDialog = dialog;
            try
            {
                dialog.UpdateFeedback(saveStatus.Text, error.Text);
                dialog.UpdateShellResult(shellStatus.Text);
                RefreshShellButtons();
                await dialog.ShowDialog(this);
            }
            finally
            {
                settingsDialog = null;
                App.ApplyTheme(settings.Theme);
            }
        }

        updateShell.Click += async (_, _) => await sync.ManualUpdateAsync(groups.SelectedItem as Group);
#if !LAUNCHER_GENERAL_SHELL_TEST || LAUNCHER_GENERAL_SHELL_TEST_DELETE
        async Task DeleteShell(Window owner)
        {
            if (shell.IsBusy || sync.Busy || deleting || closing) return;
#if LAUNCHER_GENERAL
            if (sync.State != AutoShellSync.SyncState.Off) return;
            var confirmation = shell.PrepareDelete();
            RefreshShellButtons();
            if (confirmation is null) return;
#if LAUNCHER_GENERAL_SHELL_TEST
            string target = confirmation.Setup.AppId + "\n" + confirmation.Setup.Executable.Path;
#else
            string target = ShellProfile.AppId + "\n" + confirmation.Executable;
#endif
#else
            bool eligible = shell.CheckDeleteConditions();
            RefreshShellButtons();
            if (!eligible) return;
            string? target = ShellProfile.AppId;
#endif
            bool confirmed = await EditDialog.Confirm(owner, "対象: " + target + "\n現在のカスタム JumpList を削除します。アプリ設定や登録アイテムは削除しません。再登録には改めて Shell 更新が必要です。続けますか？");
            if (!confirmed || closing || deleting) return;
#if LAUNCHER_GENERAL
            if (sync.State != AutoShellSync.SyncState.Off || sync.Busy) return;
#endif
            deleting = true; RefreshShellButtons();
            try
            {
                await sync.StopAndWaitAsync();
                await shell.DeleteAsync(true
#if LAUNCHER_GENERAL
                    , confirmation
#endif
                );
            }
            finally
            {
                deleting = false;
                RefreshShellButtons();
            }
        }
#endif
        groups.SelectionChanged += (_, _) => { if (!refreshing) SelectionChanged(); };
        RefreshGroups(settings.Groups.FirstOrDefault(g => g.Id == settings.SelectedGroupId) ?? settings.Groups.OrderBy(g => g.Order).FirstOrDefault());
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
        // Save the initial selection before a Shell update can read the settings snapshot.
        SelectionChanged(persist: canSave && store.Revision.Length == 0);
#else
        SelectionChanged(persist: false);
#endif
        ipc = new AppIpc(Program.Pipe, action => Dispatcher.UIThread.Post(action), command =>
        {
            if (command.Verb == "run-item" && command.ItemId is Guid id) { ShowError(RunItemService.TryRun(id, store) ?? ""); }
            else if (command.Verb == "next") _ = MoveAsync(1);
            else if (command.Verb == "previous") _ = MoveAsync(-1);
            else if (command.Verb == "activate") { if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Show(); Activate(); }
        });
        Closing += async (_, e) =>
        {
            if (closed) return;
            e.Cancel = true;
            if (closing || deleting || (shell.IsBusy && !sync.Busy)) return;
            closing = true;
#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
            if (savePending && !await EditDialog.Confirm(this, "保存されていない変更があります。破棄して閉じますか？"))
            {
                closing = false;
                return;
            }
#endif
            await sync.StopAndWaitAsync();
            await ipc.DisposeAsync();
            closed = true;
            Close();
        };
    }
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
        if (!canSave) ShowError("設定の読み込みまたは保存に失敗したため、編集は停止しています。");
        else if (sync.Busy || shell.IsBusy || deleting || closing) ShowError("Shell 操作が完了してから編集してください。");
        else return true;
        return false;
    }
    private bool Save()
    {
        if (!canSave) return false;
        try
        {
            SaveSettings();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ShowSaveFailure("設定を保存できません。編集・保存を停止しました: " + ex.Message);
            return false;
        }
    }
    private void ChangeDisplayMode(LauncherDisplayMode requested)
    {
        if (requested == settings.DisplayMode) return;
        if (CanEdit() && settings.TryChangeDisplayMode(requested, Save))
        {
            ShowError("");
            RefreshShellTarget();
            sync.SelectionChanged(groups.SelectedItem as Group);
        }
        refreshShellControls();
    }

    private bool SaveTheme(LauncherTheme theme)
    {
        if (!CanEdit()) return false;
        try
        {
            settings.SaveTheme(theme, () => SaveSettings(allowDeferral: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ShowError("テーマを保存できません。設定の保存を再試行できます: " + ex.Message);
            return false;
        }
        ShowError("");
        return true;
    }

    // The palette is an app preference only: no JumpList update is triggered by saving it.
    private bool SavePalette(List<string> palette)
    {
        if (!CanEdit()) return false;
        var previous = settings.EmojiPalette;
        settings.EmojiPalette = palette;
        try
        {
            // The dialog keeps the draft until this explicit save reaches disk.
            SaveSettings(allowDeferral: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            settings.EmojiPalette = previous;
            ShowError("パレットを保存できません。パレットの保存を再試行できます: " + ex.Message);
            return false;
        }
        ShowError("");
        return true;
    }

#if LAUNCHER_GENERAL
    private async Task EditCategorySets(Window owner)
    {
        if (settings.DisplayMode != LauncherDisplayMode.MultipleCategories || !CanEdit()) return;
        var draft = new CategorySetDraft(settings);
        var dialog = new CategorySetsDialog(draft, settings.Groups, () =>
            CanEdit() && draft.TrySave(settings, Save), settings.EffectiveEmojiPalette);
        SettingsDialog.FitToScreen(dialog, owner);
        if (await dialog.ShowDialog<bool>(owner)) sync.SelectionChanged(groups.SelectedItem as Group);
        refreshShellControls();
    }
#endif

    private async Task EditCategoryName(Window owner)
    {
        if (settings.DisplayMode != LauncherDisplayMode.CustomCategory ||
            !CanEdit() || groups.SelectedItem is not Group group) return;
        var dialog = new EditDialog("カテゴリ名を変更", group.CategoryDisplayName, palette: settings.EffectiveEmojiPalette);
        if (await dialog.ShowDialog<bool>(owner)) SetCategoryName(group, dialog.NameValue);
    }
    private void SetCategoryName(Group group, string name)
    {
        if (settings.DisplayMode != LauncherDisplayMode.CustomCategory ||
            !CanEdit() || !settings.Groups.Contains(group) || name == group.CategoryDisplayName) return;
        if (string.IsNullOrWhiteSpace(name) || name.Length > JumpListValidator.MaxCategoryNameLength || name.Any(char.IsControl))
        {
            ShowError($"カテゴリ名は制御文字を含まない {JumpListValidator.MaxCategoryNameLength} 文字以内で入力してください。");
            return;
        }
        string previous = group.CategoryDisplayName;
        group.CategoryDisplayName = name;
        if (Save())
        {
            ShowError("");
            sync.SelectionChanged(groups.SelectedItem as Group);
        }
        else group.CategoryDisplayName = previous;
        refreshShellControls();
    }
    private void RefreshGroups(Group? selected)
    {
        refreshing = true;
        try
        {
            groups.ItemsSource = settings.Groups.OrderBy(g => g.Order).ToArray();
            groups.SelectedItem = selected;
            emptyGroups.IsVisible = groups.ItemCount == 0;
            groups.IsVisible = !emptyGroups.IsVisible;
        }
        finally { refreshing = false; }
    }

    private void RefreshItems(params Item[] selected)
    {
        var group = groups.SelectedItem as Group;
        var ordered = group?.Items.OrderBy(i => i.Order).ToArray() ?? [];
        items.ItemsSource = ordered;
        var selectedIds = selected.Select(item => item.Id).ToHashSet();
        using (items.Selection.BatchUpdate())
        {
            items.Selection.Clear();
            for (int i = 0; i < ordered.Length && selectedIds.Count > 0; i++)
                if (selectedIds.Remove(ordered[i].Id)) items.Selection.Select(i);
        }
        itemCount.Text = group is null ? "" : $"アイテム {items.ItemCount} 件";
        emptyItems.IsVisible = items.ItemCount == 0;
        items.IsVisible = !emptyItems.IsVisible;
        emptyItemsMessage.Text = group is null ? "左の一覧からグループを選択してください" : "ファイルやフォルダーをここにドロップ";
        createFirstItem.IsVisible = group is not null;
        RefreshEditorButtons();
    }

    private bool IsEditingAvailable => canSave && !sync.Busy && !shell.IsBusy && !deleting && !closing;

    private Item? SingleSelectedItem => items.Selection.Count == 1 ? items.SelectedItem as Item : null;

    private void RefreshEditorButtons()
    {
        var group = groups.SelectedItem as Group;
        var item = SingleSelectedItem;
        bool editable = IsEditingAvailable;
        bool editableGroup = editable && group is not null;
        createFirstGroup.IsEnabled = addGroup.IsEnabled = editable;
        renameGroup.IsEnabled = deleteGroup.IsEnabled = editableGroup;
        createFirstItem.IsEnabled = addItem.IsEnabled = addSeparator.IsEnabled = editableGroup;
        editItem.IsEnabled = editableGroup && item?.Kind == "Task";
        deleteItem.IsEnabled = editableGroup && items.Selection.Count > 0;
        runItem.IsEnabled = item?.Kind == "Task";
        moveItemUp.IsEnabled = editable && ItemOrder.CanMove(group, item, -1);
        moveItemDown.IsEnabled = editable && ItemOrder.CanMove(group, item, 1);
    }

    private void MoveItem(int delta)
    {
        if (!CanEdit() || groups.SelectedItem is not Group group || SingleSelectedItem is not Item item) return;
        MoveItem(group, item, delta);
    }

    private bool MoveItem(Group group, Item item, int delta)
    {
        try
        {
            if (!ItemOrder.Move(group, item, delta, SaveSettings)) return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ShowSaveFailure("設定を保存できません。並べ替えを元に戻し、編集・保存を停止しました: " + ex.Message);
            RefreshItems(item);
            return false;
        }
        RefreshItems(item); items.ScrollIntoView(item);
        sync.SelectionChanged(group);
        return true;
    }
    private readonly Queue<int> setMoves = new();
    private bool drainingSetMoves;

    private async Task MoveAsync(int delta)
    {
        if (settings.DisplayMode != LauncherDisplayMode.MultipleCategories)
        {
            MoveGroup(delta);
            return;
        }

        setMoves.Enqueue(delta);
        if (drainingSetMoves) return;
        drainingSetMoves = true;
        try
        {
            while (setMoves.TryDequeue(out int direction))
            {
                await sync.WaitForIdleAsync();
                if (closing || deleting || !canSave || settings.DisplayMode != LauncherDisplayMode.MultipleCategories)
                {
                    setMoves.Clear();
                    return;
                }

                var previous = settings.SelectedCategorySetId;
                var next = settings.GetAdjacentCategorySetId(direction);
                settings.SelectedCategorySetId = next;
                if (previous != next && !Save())
                {
                    settings.SelectedCategorySetId = previous;
                    setMoves.Clear();
                    return;
                }

                RefreshShellTarget();
                await sync.ManualUpdateAsync(groups.SelectedItem as Group, explicitSelection: true);
            }
        }
        finally { drainingSetMoves = false; }
    }

    private void MoveGroup(int delta) { int count = groups.ItemCount; if (count == 0) return; groups.SelectedIndex = groups.SelectedIndex < 0 ? 0 : (groups.SelectedIndex + delta + count) % count; }
    private void SelectionChanged(bool persist = true)
    {
        var group = groups.SelectedItem as Group;
        RefreshGroupHeading(group);
        RefreshItems();
        settings.SelectedGroupId = group?.Id;
        if (!persist || Save()) sync.SelectionChanged(group);
        refreshShellControls();
    }
    private string? ValidateGroupName(string name, Group? current = null) =>
        LauncherNames.Conflicts(name, settings.Groups.Where(group => group.Id != current?.Id).Select(group => group.Name), current?.Name)
            ? "同じ名前のグループが既に存在します。別の名前を指定してください。\n（大文字と小文字は区別されません）"
            : null;

    private async Task AddGroup()
    {
        if (!CanEdit()) return;
        var initialName = LauncherNames.NextAvailable("新しいグループ", settings.Groups.Select(group => group.Name));
        var dialog = new EditDialog("グループを追加", initialName, selectInitialName: true,
            palette: settings.EffectiveEmojiPalette, validateName: name => ValidateGroupName(name));
        if (!await dialog.ShowDialog<bool>(this) || !CanEdit()) return;
        var group = new Group(dialog.NameValue) { Order = settings.Groups.Count == 0 ? 0 : settings.Groups.Max(g => g.Order) + 1 };
        settings.Groups.Add(group); RefreshGroups(group); SelectionChanged();
    }
    private async Task RenameGroup()
    {
        if (!CanEdit() || groups.SelectedItem is not Group group) return;
        var dialog = new EditDialog("グループ名を変更", group.Name, palette: settings.EffectiveEmojiPalette,
            validateName: name => ValidateGroupName(name, group));
        if (!await dialog.ShowDialog<bool>(this) || !CanEdit() || !settings.Groups.Contains(group)) return;
        group.Name = dialog.NameValue;
        RefreshGroups(group);
        RefreshGroupHeading(group);
        if (Save()) sync.SelectionChanged(group);
        refreshShellControls();
    }
    private async Task DeleteGroup()
    {
        if (!CanEdit() || groups.SelectedItem is not Group group) return;
        string references = settings.CategorySets.Count(set => set.GroupIds.Contains(group.Id)) is > 0 and int count
            ? $"（参照している {count} 件のセットからも解除します）" : "";
        if (!await EditDialog.Confirm(this, $"グループ「{group.Name}」とそのアイテムを削除しますか？{references}") || !CanEdit() || !settings.Groups.Contains(group)) return;
        var ordered = settings.Groups.OrderBy(g => g.Order).ToList(); int index = ordered.IndexOf(group); settings.Groups.Remove(group); ordered.Remove(group);
        foreach (var set in settings.CategorySets) set.GroupIds.Remove(group.Id);
        var selected = ordered.Count == 0 ? null : ordered[Math.Min(index, ordered.Count - 1)]; RefreshGroups(selected); SelectionChanged();
    }
    private async Task AddItem()
    {
        if (!CanEdit() || groups.SelectedItem is not Group group) return; var dialog = new EditDialog("アイテムを追加", "", isItem: true, palette: settings.EffectiveEmojiPalette);
        if (!await dialog.ShowDialog<bool>(this) || !CanEdit() || !settings.Groups.Contains(group)) return;
        var item = new Item
        {
            Name = dialog.NameValue, Target = dialog.TargetValue, Arguments = dialog.ArgumentsValue,
            WorkingDirectory = dialog.DirectoryValue, RunAsAdministrator = dialog.RunAsAdministratorValue,
            CustomIcon = dialog.CustomIconValue
        };
        AddItems(group, [item]);
    }

    private bool AddItems(Group group, Item[] additions)
    {
        try { ItemRegistration.Append(group, additions, SaveSettings); }
        catch (ArgumentException ex)
        {
            ShowError(ex.Message);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ShowSaveFailure("設定を保存できません。アイテムの追加を元に戻しました: " + ex.Message);
            return false;
        }

        if (ReferenceEquals(groups.SelectedItem, group))
        {
            var selected = additions[^1];
            RefreshItems(selected);
            items.ScrollIntoView(selected);
        }
        ShowError("");
        sync.SelectionChanged(groups.SelectedItem as Group);
        return true;
    }
    private void AddSeparator()
    {
        if (!CanEdit() || groups.SelectedItem is not Group group) return;
        Item added;
        try { added = ItemOrder.InsertSeparator(group, SingleSelectedItem, SaveSettings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { ShowSaveFailure("設定を保存できません。追加を元に戻し、編集・保存を停止しました: " + ex.Message); RefreshItems(); return; }
        RefreshItems(added); items.ScrollIntoView(added); sync.SelectionChanged(group);
    }
    private async Task EditItem()
    {
        if (!CanEdit() || groups.SelectedItem is not Group group || SingleSelectedItem is not { Kind: "Task" } item) return; var dialog = new EditDialog("アイテムを編集", item.Name, item, true, palette: settings.EffectiveEmojiPalette);
        if (!await dialog.ShowDialog<bool>(this) || !CanEdit() || !settings.Groups.Contains(group) || !group.Items.Contains(item)) return;
        var previous = (item.Name, item.Target, item.Arguments, item.WorkingDirectory, item.RunAsAdministrator, item.CustomIcon);
        (item.Name, item.Target, item.Arguments, item.WorkingDirectory, item.RunAsAdministrator, item.CustomIcon) =
            (dialog.NameValue, dialog.TargetValue, dialog.ArgumentsValue, dialog.DirectoryValue, dialog.RunAsAdministratorValue, dialog.CustomIconValue);
        if (!Save())
        {
            (item.Name, item.Target, item.Arguments, item.WorkingDirectory, item.RunAsAdministrator, item.CustomIcon) = previous;
            return;
        }
        if (ReferenceEquals(groups.SelectedItem, group)) RefreshItems(item);
        ShowError("");
        sync.SelectionChanged(groups.SelectedItem as Group);
    }
    private async Task DeleteSelectedItems()
    {
        if (!CanEdit() || groups.SelectedItem is not Group group) return;
        var selected = items.Selection.SelectedItems.OfType<Item>().ToArray();
        if (selected.Length == 0) return;
        Guid groupId = group.Id;
        var itemIds = selected.Select(item => item.Id).ToHashSet();
        string message = selected.Length > 1 ? $"選択した{selected.Length}件のアイテムを削除しますか？"
            : selected[0].Kind == "Separator" ? "区切り線を削除しますか？"
            : $"アイテム「{selected[0].Name}」を削除しますか？";
        if (!await EditDialog.Confirm(this, message) || !CanEdit() ||
            !ReferenceEquals(groups.SelectedItem, group) ||
            !ReferenceEquals(settings.Groups.Find(candidate => candidate.Id == groupId), group) ||
            !itemIds.SetEquals(items.Selection.SelectedItems.OfType<Item>().Select(item => item.Id))) return;

        try
        {
            if (!ItemOrder.Remove(group, itemIds, SaveSettings)) return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ShowSaveFailure("設定を保存できません。削除を元に戻し、編集・保存を停止しました: " + ex.Message);
            RefreshItems(selected);
            return;
        }

        ShowError("");
        RefreshItems();
        sync.SelectionChanged(group);
    }
    private void RunItem()
    {
        if (SingleSelectedItem is not { Kind: "Task" } item) return;
        try { ItemLauncher.Start(item); ShowError(""); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { ShowError("起動できません: " + ex.Message); }
    }
}
