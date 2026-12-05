using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Launcher.AvaloniaApp;

internal sealed partial class DirectEditorWindow : Window
{
    private readonly DirectJumpListStore store;
    private readonly DirectShellService shell;
    private readonly string appId;
    private readonly string scope;
    private readonly bool review;
    private readonly JumpListSlotSettings? slotSettings;
    private readonly Action<int>? selectSlotScenario;
    private readonly Func<string, Task<DirectShellOutcome>?>? simulateMeasurement;
    private readonly Button measurementRecovery;
    private bool measurementActive;
    private readonly TreeView tree = new();
    private readonly StackPanel editor = new() { Spacing = 8 };
    private readonly StackPanel preview = new() { Spacing = 8 };
    private readonly TextBlock status = Label("");
    private readonly Grid panes = new() { ColumnDefinitions = new("240,5,*,5,0.7*") };
    private readonly DockPanel root = new() { Margin = new Thickness(12) };
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(750) };
    private readonly Dictionary<DirectEditNode, TreeViewItem> nodes = [];
    private DirectSettingsSnapshot saved;
    private DirectJumpListSettings draft;
    private DirectEditNode selection;
    private (DirectPublication? LastSuccess, bool RecoveryRequired, DirectShellOutcome LastOutcome) publication;
    private bool rebuilding;
    private bool busy;
    private bool previewOpen = true;
    private GridLength previewWidth = new(0.7, GridUnitType.Star);
    private bool publishedView;
    private bool allowClose;
    private bool resolvingClose;
    private bool stateUnreadable;
    private readonly bool loadFailed;
    private ListBox? itemList;

    internal DirectEditorWindow(DirectJumpListStore store, DirectShellService shell,
        string appId, string scope, bool review, JumpListSlotSettings? slotSettings, Action<int>? selectSlotScenario,
        Func<string, Task<DirectShellOutcome>?>? simulateMeasurement = null)
    {
        this.store = store;
        this.shell = shell;
        this.appId = appId;
        this.scope = scope;
        this.review = review;
        this.slotSettings = slotSettings;
        this.selectSlotScenario = selectSlotScenario;
        this.simulateMeasurement = simulateMeasurement;
        Title = review ? "JumpList Launcher — UI確認" : "JumpList Launcher";
        Width = 1160;
        Height = 720;
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var loaded = store.Load();
        loadFailed = loaded.Snapshot is null;
        saved = loaded.Snapshot ?? new(DirectJumpListSettings.Initial(), null);
        draft = saved.Settings;
        selection = new(draft.JumpLists[0].Id);
        App.ApplyTheme(draft.Theme);

        var toolbar = Buttons(
            Button("保存", async () => await Save()),
            Button("取消", Discard),
            Button("明示反映", Apply),
            Button("前のJumpList", () => Navigate(false)),
            Button("次のJumpList", () => Navigate(true)),
            Button("設定", Preferences),
            Button("診断", Diagnostics),
            Button("プレビュー開閉", TogglePreview));
        measurementRecovery = Button("測定状態を確認・復旧", () => OpenSlotSettings(this));
        measurementRecovery.IsVisible = false;
        toolbar.Children.Add(measurementRecovery);
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(toolbar);
        root.Children.Add(status);
        root.Children.Add(panes);
        Content = root;

        var left = new DockPanel { Margin = new Thickness(0, 8, 6, 8) };
        var creation = Buttons(Button("＋ JumpList", AddList), Button("＋ カテゴリ追加", AddCategory));
        DockPanel.SetDock(creation, Dock.Top);
        left.Children.Add(creation);
        left.Children.Add(tree);
        AddPane(left, 0);
        AddPane(Splitter(), 1);
        AddPane(new ScrollViewer { Content = editor, Margin = new Thickness(10, 8) }, 2);
        AddPane(Splitter(), 3);
        AddPane(new ScrollViewer { Content = preview, Margin = new Thickness(10, 8) }, 4);
        panes.ColumnDefinitions[0].MinWidth = 125;
        panes.ColumnDefinitions[2].MinWidth = 215;
        panes.ColumnDefinitions[4].MinWidth = 140;

        tree.SelectionChanged += (_, _) =>
        {
            if (rebuilding || tree.SelectedItem is not TreeViewItem { Tag: DirectEditNode node }) return;
            selection = node;
            selectedEntry = null;
            RenderEditor();
            RenderPreview();
        };
        ConnectEditorKeys();
        refresh.Tick += (_, _) => { if (!busy) RefreshPublication(); };
        Opened += (_, _) => refresh.Start();
        Closed += (_, _) => refresh.Stop();
        Closing += async (_, e) =>
        {
            if (allowClose) return;
            if (busy || resolvingClose) { e.Cancel = true; return; }
            if (!Dirty) return;
            e.Cancel = true;
            resolvingClose = true;
            try
            {
                if (await ResolveDraft())
                {
                    allowClose = true;
                    Close();
                }
            }
            finally { resolvingClose = false; }
        };

        RefreshPublication();
        Render();
        if (loadFailed)
        {
            Message($"設定を読み込めません。設定ファイルを保全しました。 {loaded.Status} {loaded.Error?.Message} 修復またはバックアップの確認後に再起動してください。");
            panes.IsEnabled = false;
            foreach (var button in toolbar.Children.OfType<Button>().Where(button => button != measurementRecovery && (string?)button.Content != "診断"))
                button.IsEnabled = false;
        }
        else Message(review ? "隔離確認用。実Shellへの発行と項目起動は無効です。" :
            loaded.Status == DirectSettingsStatus.Missing ? "初回構成です。保存してから明示反映できます。" :
            "旧リンクが残っている場合は、使用するJumpListを選んで明示反映してください。");
    }

#if LAUNCHER_GENERAL_SHELL_TEST
    internal Action RequireTestEligibility { private get; set; } =
        () => throw new ShellRefusedException(ShellRefusal.OperationNotPermitted);
#endif

    private bool Dirty => draft != saved.Settings;
    private OwnedJumpList Current => draft.JumpLists.First(list => list.Id == selection.ListId);
    private OwnedCategory? Category => Current.Categories.FirstOrDefault(category => category.Id == selection.CategoryId);
    private ImmutableArray<OwnedEntry> Entries => selection.Tasks ? Current.Tasks.Items : Category?.Items ?? [];
    private bool CanPublish => !review && !stateUnreadable && Program.ShellMode;

    private void AddPane(Control control, int column)
    {
        Grid.SetColumn(control, column);
        panes.Children.Add(control);
    }

    private static GridSplitter Splitter() => new()
    {
        ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
        HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
        Background = Brushes.Gray
    };

    private static TextBlock Label(string text, bool bold = false) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal
    };

    private static Button Button(string title, Func<Task> action)
    {
        var button = new Button { Content = title, Margin = new Thickness(0, 0, 5, 5) };
        button.Click += async (_, _) => await action();
        return button;
    }

    private static WrapPanel Buttons(params Button[] buttons)
    {
        var row = new WrapPanel();
        foreach (var button in buttons) row.Children.Add(button);
        return row;
    }

    private void Message(string text) => status.Text = text;

    private void RefreshPublication()
    {
        try
        {
            measurementActive = shell.ReadMeasurement().Session is not null;
            measurementRecovery.IsVisible = measurementActive && slotSettings is not null;
            if (loadFailed) return;
            var current = shell.ReadStatus();
            stateUnreadable = false;
            if (current.LastSuccess?.Operation == publication.LastSuccess?.Operation &&
                current.RecoveryRequired == publication.RecoveryRequired && current.LastOutcome == publication.LastOutcome) return;
            publication = current;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            stateUnreadable = true;
            publication = (null, true, DirectShellOutcome.Unknown);
        }
        RenderTree();
        RenderPreview();
    }

    private void Render()
    {
        if (!draft.JumpLists.Any(list => list.Id == selection.ListId)) selection = new(draft.JumpLists[0].Id);
        if (selection.CategoryId is not null && Category is null) selection = new(Current.Id);
        RenderTree();
        RenderEditor();
        RenderPreview();
    }

    private void RenderTree()
    {
        bool restoreFocus = tree.IsKeyboardFocusWithin;
        bool firstRender = nodes.Count == 0;
        var expanded = nodes.Where(pair => pair.Value.IsExpanded).Select(pair => pair.Key).ToHashSet();
        rebuilding = true;
        try
        {
            nodes.Clear();
            tree.Items.Clear();
            foreach (var list in draft.JumpLists)
            {
                var key = new DirectEditNode(list.Id);
                bool last = publication.LastSuccess?.ListId == list.Id;
                string suffix = last ? "  " + PublicationText(list.Id) : "";
                var item = TreeItem(key, list.Name + suffix, last);
                foreach (var category in list.Categories) item.Items.Add(TreeItem(new(list.Id, category.Id), category.Name));
                item.Items.Add(TreeItem(new(list.Id, Tasks: true), "Tasks"));
                item.IsExpanded = expanded.Contains(key) || ((firstRender || !selection.IsRoot) && selection.ListId == list.Id);
                tree.Items.Add(item);
            }
            tree.SelectedItem = nodes.GetValueOrDefault(selection);
            if (restoreFocus && tree.SelectedItem is TreeViewItem active) active.Focus();
        }
        finally { rebuilding = false; }
    }

    private TreeViewItem TreeItem(DirectEditNode key, string text, bool bold = false)
    {
        var surface = EditSurface(Label(text, bold));
        ConnectSurface(surface, key, null, treeNode: true);
        var item = new TreeViewItem { Header = surface, Tag = key };
        nodes.Add(key, item);
        return item;
    }

    private string PublicationText(Guid id)
    {
        if (publication.RecoveryRequired) return "Shell状態不明・復旧が必要";
        if (publication.LastSuccess is not { } success) return "未発行";
        if (success.ListId != id) return "使用中ではありません";
        bool alternative = success.Outcome == DirectShellOutcome.Alternative;
        if (saved.Revision != success.Revision && !MatchesPublication(success))
            return alternative ? "保存済み・未反映（前回はTasks代替）" : "保存済み・未反映";
        return alternative ? "Tasks代替で反映済み" : "反映済み";
    }

    private bool MatchesPublication(DirectPublication success)
    {
        if (!saved.Settings.JumpLists.Any(list => list.Id == success.ListId)) return false;
        var plan = Plan(saved.Settings, success.ListId);
        var effective = DirectShellProjection.Describe(success.Outcome == DirectShellOutcome.Alternative
            ? plan.Alternative : plan.Normal);
        return effective.Length == success.Effective.Length && effective.Zip(success.Effective).All(pair =>
            pair.First.Category == pair.Second.Category &&
            pair.First.Entries.Select(entry => (entry?.Title, entry?.Arguments))
                .SequenceEqual(pair.Second.Entries.Select(entry => (entry?.Title, entry?.Arguments))));
    }

    private void RenderEditor()
    {
        editor.Children.Clear();
        itemList = null;
        var list = Current;
        editor.Children.Add(Label(list.Name, true));
        if (selection.CategoryId is null && !selection.Tasks)
        {
            editor.Children.Add(Label($"カテゴリ {list.Categories.Length}件 / Tasks {list.Tasks.Items.Length}件"));
            var listTransfer = Capture(selection, null)!;
            var listNode = selection;
            editor.Children.Add(Buttons(Button("名称変更", Rename),
                EditButton("JumpListを削除", DeleteList, draft.JumpLists.Length > 1)));
            editor.Children.Add(Buttons(EditButton("上へ", () => Step(listNode, null, -1), CanStep(listTransfer, -1)),
                EditButton("下へ", () => Step(listNode, null, 1), CanStep(listTransfer, 1)),
                Button("貼り付け", () => Paste(listNode))));
            foreach (var category in list.Categories) editor.Children.Add(Label($"{category.Name}  {category.Items.Length}件"));
            return;
        }

        editor.Children.Add(Label(selection.Tasks ? "Tasks" : Category!.Name, true));
        var items = new ListBox { MinHeight = 80, Background = Brushes.Transparent };
        var node = selection;
        foreach (var entry in Entries)
        {
            var surface = EditSurface(Label(entry is OwnedLink link ? link.Name : "区切り線"));
            ConnectSurface(surface, node, entry.Id);
            items.Items.Add(new ListBoxItem { Content = surface, Tag = entry.Id,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = default });
        }
        var background = EditSurface(items);
        ConnectSurface(background, node, null);
        editor.Children.Add(background);
        itemList = items;
        var buttons = Buttons(Button("項目を追加", () => EditEntry(-1)),
            Button("編集", () => EditEntry(items.SelectedIndex)),
            Button("削除", () => DeleteEntry(items.SelectedIndex)),
            Button("起動", () => Launch(items.SelectedIndex)));
        var up = EditButton("上へ", () => Step(node, selectedEntry, -1, requireEntry: true), false);
        var down = EditButton("下へ", () => Step(node, selectedEntry, 1, requireEntry: true), false);
        items.SelectionChanged += (_, _) =>
        {
            bool selected = items.SelectedIndex >= 0;
            selectedEntry = items.SelectedItem is ListBoxItem { Tag: Guid id } ? id : null;
            buttons.Children[1].IsEnabled = selected && Entries[items.SelectedIndex] is OwnedLink;
            buttons.Children[2].IsEnabled = selected;
            up.IsEnabled = items.SelectedIndex > 0;
            down.IsEnabled = selected && items.SelectedIndex + 1 < items.Items.Count;
            buttons.Children[3].IsEnabled = !review && selected && Entries[items.SelectedIndex] is OwnedLink;
        };
        for (int i = 1; i < 4; i++) buttons.Children[i].IsEnabled = false;
        items.SelectedItem = items.Items.OfType<ListBoxItem>().FirstOrDefault(row => (Guid?)row.Tag == selectedEntry);
        editor.Children.Add(buttons);
        editor.Children.Add(Buttons(up, down, Button("貼り付け", () => Paste(node))));
        editor.Children.Add(selection.Tasks
            ? Buttons(Button("区切り線を追加", AddSeparator))
            : Buttons(Button("カテゴリ名を変更", Rename), Button("カテゴリを削除", DeleteCategory)));
    }

    private DirectShellPlan Plan(DirectJumpListSettings settings, Guid id) => DirectShellProjection.Build(
        new(settings, saved.Revision ?? "draft"), id, appId, Environment.ProcessPath!, scope,
        publication.LastSuccess?.ExcludedIds.ToHashSet(StringComparer.Ordinal) ?? []);

    private void RenderPreview()
    {
        preview.Children.Clear();
        if (!previewOpen) return;
        preview.Children.Add(Buttons(
            Button("編集中", () => SelectPreview(false)),
            Button("反映済み", () => SelectPreview(true))));
        preview.Children.Add(Label(publishedView ? "反映済みの構成" : "編集中の構成", true));
        preview.Children.Add(Label(PublicationText(selection.ListId)));
        if (!publication.RecoveryRequired &&
            publication.LastOutcome is DirectShellOutcome.RemovalPending or DirectShellOutcome.RemovalUnverified)
            preview.Children.Add(Label(OutcomeText(publication.LastOutcome)));
        if (publishedView && publication.LastSuccess is { } last)
        {
            string name = saved.Settings.JumpLists.FirstOrDefault(list => list.Id == last.ListId)?.Name ?? last.ListId.ToString();
            preview.Children.Add(Label($"最後の発行対象: {name}", true));
        }
        if (Dirty) preview.Children.Add(Label("未保存の編集あり"));
        try
        {
            DirectPublishedBlock[] blocks;
            if (publishedView)
            {
                if (publication.LastSuccess is not { } previous) return;
                if (publication.RecoveryRequired) preview.Children.Add(Label("以下は最後に確認できた発行履歴です。"));
                blocks = previous.Effective;
            }
            else
            {
                var plan = Plan(draft, selection.ListId);
                blocks = DirectShellProjection.Describe(plan.Normal);
            }
            foreach (var block in blocks.OrderBy(block => block.Category is null))
            {
                var node = block.Category is null ? new DirectEditNode(Current.Id, Tasks: true) :
                    new DirectEditNode(Current.Id, Current.Categories.FirstOrDefault(category => category.Name == block.Category)?.Id);
                string title = block.Category is null && publishedView && publication.LastSuccess?.Outcome == DirectShellOutcome.Alternative
                    ? "Tasks（代替構成）" : block.Category ?? "Tasks";
                preview.Children.Add(publishedView ? Label(title, true) : Button(title, () => SelectFromPreview(node)));
                foreach (var entry in block.Entries)
                {
                    var parts = entry?.Arguments.Split(' ');
                    if (!publishedView && parts is [DirectShellProjection.RunVerb, _, var key, _] &&
                        Guid.TryParseExact(key, "N", out var itemId))
                        preview.Children.Add(Button(entry!.Title, () => SelectFromPreview(node, itemId)));
                    else
                        preview.Children.Add(Label(entry?.Title ?? "────────"));
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            preview.Children.Add(Label(ex.Message));
        }
    }

    private Task SelectFromPreview(DirectEditNode node, Guid? itemId = null)
    {
        tree.SelectedItem = nodes.GetValueOrDefault(node);
        if (itemId is { } id && itemList is { } items)
        {
            items.SelectedIndex = Entries.IndexOf(Entries.FirstOrDefault(entry => entry.Id == id)!);
            if (items.SelectedItem is { } selected) items.ScrollIntoView(selected);
        }
        return Task.CompletedTask;
    }

    private Task TogglePreview()
    {
        previewOpen = !previewOpen;
        panes.Children[3].IsVisible = panes.Children[4].IsVisible = previewOpen;
        if (!previewOpen) previewWidth = panes.ColumnDefinitions[4].Width;
        panes.ColumnDefinitions[3].Width = new GridLength(previewOpen ? 5 : 0);
        panes.ColumnDefinitions[4].MinWidth = previewOpen ? 140 : 0;
        panes.ColumnDefinitions[4].Width = previewOpen ? previewWidth : new GridLength(0);
        RenderPreview();
        return Task.CompletedTask;
    }

    private Task SelectPreview(bool published)
    {
        publishedView = published;
        RenderPreview();
        return Task.CompletedTask;
    }

    private Task Change(Func<DirectJumpListSettings> edit)
    {
        try
        {
            var updated = edit();
            updated.Validate();
            if (!SetDraft(updated)) return Task.CompletedTask;
        }
        catch (InvalidDataException ex) { Message(ex.Message); }
        Render();
        return Task.CompletedTask;
    }

    private bool SetDraft(DirectJumpListSettings updated)
    {
        if (draft == updated) return false;
        draft = updated;
        Message("未保存の編集があります。");
        return true;
    }

    private IReadOnlyList<string> Palette => draft.EmojiPalette is { } custom ? custom : EmojiPalette.Defaults;

    private async Task<string?> AskName(string title, string value = "")
    {
        var dialog = new EditDialog(title, value, selectInitialName: true, palette: Palette);
        return await dialog.ShowDialog<bool>(this) ? dialog.NameValue : null;
    }

    private DirectJumpListSettings Replace(OwnedJumpList list) =>
        draft with { JumpLists = draft.JumpLists.Replace(Current, list) };

    private async Task AddList()
    {
        if (await AskName("JumpListを追加") is not { } name) return;
        await Change(() =>
        {
            var list = OwnedJumpList.Create(name);
            selection = new(list.Id);
            return draft with { JumpLists = draft.JumpLists.Add(list) };
        });
    }

    private Task AddCategory() => EditCategoryName();

    private async Task EditCategoryName(OwnedCategory? category = null)
    {
        var list = Current;
        DirectJumpListSettings? validated = null;
        var newSelection = selection;

        string? ValidateName(string name)
        {
            try
            {
                var added = category is null ? OwnedCategory.Create(name) : null;
                var updatedList = added is null
                    ? list.RenameCategory(category!.Id, name)
                    : list with { Categories = list.Categories.Add(added) };
                var updated = Replace(updatedList);
                updated.Validate();
                validated = updated;
                if (added is not null) newSelection = new(list.Id, added.Id);
                return null;
            }
            catch (InvalidDataException ex) { return ex.Message; }
        }

        var dialog = new EditDialog(category is null ? "カテゴリを追加" : "名称変更",
            category?.Name ?? "", selectInitialName: true, palette: Palette, validateName: ValidateName);
        if (!await dialog.ShowDialog<bool>(this) || validated is null) return;
        selection = newSelection;
        if (SetDraft(validated)) Render();
    }

    private async Task Rename()
    {
        if (Category is { } category)
        {
            await EditCategoryName(category);
            return;
        }

        if (await AskName("名称変更", Current.Name) is not { } name) return;
        await Change(() => draft.RenameJumpList(Current.Id, name));
    }

    private async Task DeleteCategory()
    {
        var category = Category!;
        if (!await EditDialog.Confirm(this, $"「{category.Name}」を削除しますか？")) return;
        await Change(() => Replace(Current with { Categories = Current.Categories.Remove(category) }));
    }

    private void SetEntries(ImmutableArray<OwnedEntry> entries)
    {
        _ = Change(() => selection.Tasks ? Replace(Current with { Tasks = new(entries) }) :
            Replace(Current with { Categories = Current.Categories.Replace(Category!, Category! with { Items = entries }) }));
    }

    private async Task EditEntry(int index)
    {
        var existing = index < 0 ? null : Entries.ElementAtOrDefault(index) as OwnedLink;
        if (index >= 0 && existing is null) return;
        var item = existing is null ? null : DirectLaunch.From(existing).ToItem(existing.Id);
        if (item is not null) item.Name = existing!.Name;
        var dialog = new EditDialog(existing is null ? "項目を追加" : "項目を編集",
            existing?.Name ?? "", item, isItem: true, palette: Palette);
        if (!await dialog.ShowDialog<bool>(this)) return;
        var link = new OwnedLink(existing?.Id ?? Guid.NewGuid(), dialog.NameValue, dialog.TargetValue,
            dialog.ArgumentsValue, dialog.DirectoryValue, dialog.RunAsAdministratorValue, dialog.CustomIconValue,
            existing?.ShellParsingName, existing?.AppsFolderAumid);
        if (existing?.ShellParsingName is not null || existing?.AppsFolderAumid is not null)
            link = existing with { Name = dialog.NameValue, CustomIcon = dialog.CustomIconValue };
        selectedEntry = link.Id;
        SetEntries(index < 0 ? Entries.Add(link) : Entries.SetItem(index, link));
    }

    private async Task DeleteEntry(int index)
    {
        if (index >= 0 && await EditDialog.Confirm(this, "選択した項目を削除しますか？"))
            SetEntries(Entries.RemoveAt(index));
    }

    internal void ShowLaunchError(string message) => Message(message);

    private Task Launch(int index)
    {
        if (!review && index >= 0 && Entries[index] is OwnedLink link)
        {
            DirectLaunchFeedback.TryStart(DirectLaunch.From(link).ToItem(link.Id), item =>
            {
#if LAUNCHER_GENERAL_SHELL_TEST
                RequireTestEligibility();
#endif
                ItemLauncher.Start(item);
            }, ShowLaunchError);
        }
        return Task.CompletedTask;
    }

    private async Task<T> Run<T>(Func<T> action)
    {
        busy = true;
        root.IsEnabled = false;
        try { return await Task.Run(action); }
        finally
        {
            root.IsEnabled = true;
            busy = false;
            RefreshPublication();
        }
    }

    private async Task<bool> Save(bool synchronize = true)
    {
        if (!Dirty && saved.Revision is not null) return true;
#if LAUNCHER_GENERAL_SHELL_TEST
        try { RequireTestEligibility(); }
        catch (Exception ex) { Message(ex.Message); return false; }
        synchronize = false;
#endif
        var previous = saved;
        var settings = draft;
        var result = await Run(() =>
        {
            var written = store.Save(settings, previous.Revision);
            var synced = synchronize && CanPublish && written.Status == DirectSettingsStatus.Saved
                ? shell.AfterSave(previous, written) : DirectShellOutcome.Skipped;
            return (written, synced);
        });
        if (result.written.Status != DirectSettingsStatus.Saved)
        {
            Message($"保存できません。編集を保持しています。 {result.written.Status} {result.written.Error?.Message}");
            return false;
        }
        saved = result.written.Snapshot!;
        if (clipboard is { Cut: true }) clipboard = null;
        draft = saved.Settings;
        Message(result.synced == DirectShellOutcome.Skipped ? "設定を保存しました。" :
            "設定を保存しました。自動同期 " + OutcomeText(result.synced));
        Render();
        return true;
    }

    private Task Discard()
    {
        draft = saved.Settings;
        if (clipboard is { Cut: true }) clipboard = null;
        App.ApplyTheme(draft.Theme);
        Message("未保存の編集を取り消しました。");
        Render();
        return Task.CompletedTask;
    }

    private async Task<bool> ResolveDraft(bool synchronize = true)
    {
        if (!Dirty) return true;
        var dialog = new Window { Title = "未保存の編集", SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10,
            Children = { Label("続行する前に、編集を保存するか取り消してください。"),
                Buttons(Button("保存", () => Finish(1)), Button("編集を取消", () => Finish(2)), Button("戻る", () => Finish(0))) }
        };
        Task Finish(int choice) { dialog.Close(choice); return Task.CompletedTask; }
        switch (await dialog.ShowDialog<int>(this))
        {
            case 1: return await Save(synchronize);
            case 2: await Discard(); return true;
            default: return false;
        }
    }

    private async Task Apply()
    {
        if (MeasurementBlocksOperation()) return;
        if (!CanPublish)
        {
            Message(stateUnreadable ? "発行履歴を読み込めません。履歴を保全し、診断を確認してください。" :
                "この構成では実Shellへの発行は無効です。");
            return;
        }
        var target = selection.ListId;
        var savedTarget = saved.Settings.JumpLists.FirstOrDefault(list => list.Id == target);
        if (savedTarget != Current && !await ResolveDraft(synchronize: false)) return;
        if (!saved.Settings.JumpLists.Any(list => list.Id == target)) return;
        if (saved.Revision is null && !await Save(synchronize: false)) return;
        bool recover = publication.RecoveryRequired;
        if (recover && !await EditDialog.Confirm(this, "Shell状態が不明です。選択した構成を明示的に再反映しますか？")) return;
        Message(OutcomeText(await Run(() => shell.Apply(target, recover))));
    }

    private async Task Navigate(bool next)
    {
        if (MeasurementBlocksOperation()) return;
        if (!CanPublish)
        {
            Message(stateUnreadable ? "発行履歴を読み込めません。履歴を保全し、診断を確認してください。" :
                "この構成では実Shellへの発行は無効です。");
            return;
        }
        if (!await ResolveDraft(synchronize: false)) return;
        var result = await Run(() => shell.Navigate(next));
        if (result is DirectShellOutcome.Normal or DirectShellOutcome.Alternative && publication.LastSuccess is { } active)
        {
            selection = new(active.ListId);
            Render();
        }
        Message(OutcomeText(result));
    }

    private async Task DeleteList()
    {
#if LAUNCHER_GENERAL_SHELL_TEST
        await Task.CompletedTask;
        Message("隔離試験ではJumpListの削除を無効にしています。");
#else
        if (publication.LastSuccess?.ListId == selection.ListId && MeasurementBlocksOperation()) return;
        if (publication.RecoveryRequired)
        {
            Message("発行状態を確認できるまでJumpListの削除を保留します。");
            return;
        }
        if (draft.JumpLists.Length <= 1) { Message("最後のJumpListは削除できません。"); return; }
        var id = selection.ListId;
        if (!await ResolveDraft()) return;
        var list = saved.Settings.JumpLists.FirstOrDefault(candidate => candidate.Id == id);
        if (list is null || saved.Revision is not { } revision || saved.Settings.JumpLists.Length <= 1) return;
        var lists = saved.Settings.JumpLists;
        bool active = publication.LastSuccess?.ListId == id;
        var next = lists[(lists.IndexOf(list) + 1) % lists.Length];
        string prompt = active ? $"「{list.Name}」を削除する前に「{next.Name}」へ切り替えます。" : $"「{list.Name}」を削除しますか？";
        if (!await EditDialog.Confirm(this, prompt)) return;
        if (active && !CanPublish) { Message("使用中のJumpListを切り替えられないため削除を保留しました。"); return; }
        var result = await Run(() => shell.Delete(id, revision, active));
        if (result == DirectShellOutcome.Deleted)
        {
            var loaded = await Run(store.Load);
            if (loaded.Snapshot is { } snapshot)
            {
                saved = snapshot;
                draft = snapshot.Settings;
                selection = new(next.Id);
                Render();
            }
            else
            {
                Message("削除は保存されましたが再読込できません。アプリを開き直してください。");
                return;
            }
        }
        Message(OutcomeText(result));
#endif
    }

    private static string OutcomeText(DirectShellOutcome result) => result switch
    {
        DirectShellOutcome.Normal => "反映済み。",
        DirectShellOutcome.Alternative => "Tasks代替で反映済み。",
        DirectShellOutcome.Deleted => "JumpListを削除しました。",
        DirectShellOutcome.Unknown => "Shell状態不明。明示再反映による復旧が必要です。",
        DirectShellOutcome.StateSaveFailed => "発行状態または除外情報の保存に失敗しました。診断で復旧の要否を確認してください。",
        DirectShellOutcome.Skipped => "発行は保留されました。構成と使用中状態を確認してください。",
        DirectShellOutcome.RemovalPending => "削除済み項目の除外を保存しました。発行は未完了です。明示反映で再操作できます。",
        DirectShellOutcome.RemovalUnverified => "削除済み項目の照合結果を確認できず、発行を中止しました。診断を確認してください。",
        DirectShellOutcome.Unchanged or DirectShellOutcome.PreparationFailed => "発行に失敗しました。以前の反映履歴を保持しています。",
        _ => $"処理できませんでした。 {result}"
    };

    private Task Diagnostics()
    {
        var details = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            Text = string.Join(Environment.NewLine, status.Text,
                $"構成: {ShellProfile.ModeName}", $"AUMID: {appId}", $"プロファイル: {scope}",
                $"設定版: {saved.Revision ?? "未保存"}", $"発行版: {publication.LastSuccess?.Revision ?? "なし"}",
                $"直近の発行結果: {publication.LastOutcome}", $"要復旧: {publication.RecoveryRequired}",
                $"発行操作: {(CanPublish ? "有効" : "無効")}")
        };
        var dialog = new Window { Title = "保存・Shell操作の詳細", Width = 580, Height = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = details };
        SettingsDialog.FitToScreen(dialog, this);
        return dialog.ShowDialog(this);
    }

    private async Task Preferences()
    {
        var dialog = new Window { Title = "設定", Width = 440, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var theme = new ComboBox { ItemsSource = Enum.GetValues<LauncherTheme>(), SelectedItem = draft.Theme };
        var sync = new CheckBox { Content = "使用中のJumpListを自動同期", IsChecked = draft.AutoShellSync };
#if LAUNCHER_GENERAL_SHELL_TEST
        sync.IsEnabled = false;
#endif
        var custom = new CheckBox { Content = "カスタム絵文字パレット", IsChecked = draft.EmojiPalette.HasValue };
        var palette = new TextBox { Text = EmojiPalette.Format(Palette), AcceptsReturn = true, MinHeight = 80,
            IsEnabled = custom.IsChecked == true };
        theme.SelectionChanged += (_, _) => { if (theme.SelectedItem is LauncherTheme value) App.ApplyTheme(value); };
        custom.IsCheckedChanged += (_, _) => palette.IsEnabled = custom.IsChecked == true;
        var preferences = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 8,
            Children = { Label("テーマ"), theme, sync, custom, Label("絵文字の追加・削除・順序はテキストで編集できます。"), palette }
        };
        if (slotSettings is not null)
            preferences.Children.Add(Button("JumpList表示件数…", () => OpenSlotSettings(dialog)));
        preferences.Children.Add(Buttons(Button("適用", () => Finish(true)), Button("取消", () => Finish(false))));
        dialog.Content = preferences;
        Task Finish(bool accepted) { dialog.Close(accepted); return Task.CompletedTask; }
        if (await dialog.ShowDialog<bool>(this))
        {
            await Change(() => draft with
            {
                Theme = (LauncherTheme)theme.SelectedItem!,
                AutoShellSync = sync.IsChecked == true,
                EmojiPalette = custom.IsChecked == true ? [.. EmojiPalette.Parse(palette.Text)] : null
            });
        }
        App.ApplyTheme(draft.Theme);
    }

    private bool MeasurementBlocksOperation()
    {
        RefreshPublication();
        if (!measurementActive) return false;
        Message("測定中です。「測定状態を確認・復旧」から測定を終了してください。");
        return true;
    }

    private async Task OpenSlotSettings(Window owner)
    {
        if (slotSettings is not { } slots) return;
        var counts = new JumpListSlotDialog(slots, review, selectSlotScenario,
#if LAUNCHER_UI_REVIEW || (LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST)
            shell, review ? simulateMeasurement : null,
            review ? PrepareReviewPublication : null);
#else
            null, null);
#endif
        SettingsDialog.FitToScreen(counts, owner);
        await counts.ShowDialog(owner);
        RefreshPublication();
    }

    private Task<DirectShellOutcome> PrepareReviewPublication() =>
        slotSettings!.PrepareReviewPublication(shell, saved, async () =>
            // Applying a simulated slot value does not create the editor's first configuration.
            !loadFailed && !Dirty && await Save(synchronize: false) ? saved : null);
}
