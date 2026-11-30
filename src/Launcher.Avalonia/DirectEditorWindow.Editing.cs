using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Launcher.AvaloniaApp;

internal sealed partial class DirectEditorWindow
{
    private sealed record ClipboardEntry(DirectEditTransfer Transfer, bool Cut, string? Revision);
    private ClipboardEntry? clipboard;
    private Guid? selectedEntry;
    private bool CanEdit => !busy && !loadFailed;

    private static Button EditButton(string title, Func<Task> action, bool enabled)
    {
        var button = Button(title, action);
        button.IsEnabled = enabled;
        return button;
    }

    private DirectEditTransfer? Capture(DirectEditNode node, Guid? entryId) =>
        DirectEditTransfer.Capture(draft, node, entryId);

    private static DirectEditNode PasteTarget(DirectEditTransfer transfer, DirectEditNode node) =>
        transfer.Value is OwnedEntry ? node : new(node.ListId);

    private bool CanPaste(DirectEditNode node)
    {
        if (!CanEdit || clipboard is not { } data) return false;
        if (data.Cut && (data.Revision != saved.Revision ||
            !Equals(data.Transfer.Value, data.Transfer.Resolve(draft)))) return false;
        var target = PasteTarget(data.Transfer, node);
        return data.Transfer.CanApply(draft, target, data.Transfer.Count(draft, target), !data.Cut);
    }

    private Task Copy(DirectEditNode node, Guid? entryId, bool cut)
    {
        if (CanEdit && Capture(node, entryId) is { } transfer)
        {
            clipboard = new(transfer, cut, saved.Revision);
            Message(cut ? "切り取りを予約しました。貼り付け時に移動します。" : "コピーしました。");
        }
        return Task.CompletedTask;
    }

    private Task Paste(DirectEditNode node)
    {
        if (clipboard is not { } data || !CanPaste(node))
        {
            Message("貼り付け先を確認してください。移動元が変更された場合は切り取り直してください。");
            return Task.CompletedTask;
        }

        if (data.Cut && (store.Load().Snapshot is not { } current || current.Revision != data.Revision))
        {
            Message("保存済み設定が変わったか読み込めません。移動元と編集中の設定を保持しました。");
            return Task.CompletedTask;
        }

        var target = PasteTarget(data.Transfer, node);
        if (ApplyTransfer(data.Transfer, target, data.Transfer.Count(draft, target), !data.Cut) && data.Cut)
            clipboard = null;
        return Task.CompletedTask;
    }

    private bool ApplyTransfer(DirectEditTransfer transfer, DirectEditNode target, int index, bool copy)
    {
        if (!CanEdit) return false;
        try
        {
            var updated = transfer.Apply(draft, target, index, copy, out var node, out var entryId);
            if (updated == draft) return false;
            updated.Validate();
            selection = node;
            selectedEntry = entryId;
            _ = Change(() => updated);
            FocusEditedSelection();
            return true;
        }
        catch (InvalidDataException ex)
        {
            Message(ex.Message);
            return false;
        }
    }

    private void FocusEditedSelection()
    {
        if (itemList is { SelectedItem: ListBoxItem row } items)
        {
            items.ScrollIntoView(row);
            row.Focus();
        }
        else nodes.GetValueOrDefault(selection)?.Focus();
    }

    private int TransferIndex(DirectEditTransfer transfer) => transfer.Value switch
    {
        OwnedEntry entry => transfer.Source.Entries(transfer.Source.List(draft)).IndexOf(entry),
        OwnedCategory category => transfer.Source.List(draft)!.Categories.IndexOf(category),
        OwnedJumpList list => draft.JumpLists.IndexOf(list),
        _ => -1
    };

    private bool CanStep(DirectEditTransfer transfer, int delta)
    {
        int position = TransferIndex(transfer);
        return position >= 0 && position + delta >= 0 &&
            position + delta < transfer.Count(draft, PasteTarget(transfer, transfer.Source));
    }

    private Task Step(DirectEditNode node, Guid? entryId, int delta, bool requireEntry = false)
    {
        if ((!requireEntry || entryId is not null) &&
            Capture(node, entryId) is { } transfer && CanStep(transfer, delta))
            ApplyTransfer(transfer, PasteTarget(transfer, node), TransferIndex(transfer) + (delta > 0 ? 2 : -1), false);
        return Task.CompletedTask;
    }

    private Task Duplicate(DirectEditTransfer transfer)
    {
        ApplyTransfer(transfer, PasteTarget(transfer, transfer.Source), TransferIndex(transfer) + 1, true);
        return Task.CompletedTask;
    }

    private async Task PickDestination(DirectEditTransfer transfer, bool copy)
    {
        var destinations = new TreeView { Height = 260 };
        bool IsAllowed(DirectEditNode node) =>
            transfer.CanApply(draft, node, transfer.Count(draft, node), copy);
        foreach (var list in draft.JumpLists)
        {
            var rootNode = new DirectEditNode(list.Id);
            var item = new TreeViewItem { Header = list.Name, Tag = rootNode, IsExpanded = true };
            if (transfer.Value is OwnedEntry)
            {
                var containers = list.Categories.Select(category => (Node: new DirectEditNode(list.Id, category.Id), category.Name))
                    .Append((Node: new DirectEditNode(list.Id, Tasks: true), Name: "Tasks"));
                foreach (var container in containers.Where(container => IsAllowed(container.Node)))
                    item.Items.Add(new TreeViewItem { Header = container.Name, Tag = container.Node });
            }
            destinations.Items.Add(item);
        }
        string title = copy ? "コピー先" : "移動先";
        var ok = new Button { Content = copy ? "コピー" : "移動", IsDefault = true, IsEnabled = false };
        var cancel = new Button { Content = "キャンセル", IsCancel = true };
        var dialog = new Window
        {
            Title = title, Width = 380, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Content = new StackPanel { Margin = new Thickness(12), Spacing = 8, Children = { destinations,
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { ok, cancel } } } }
        };
        destinations.SelectionChanged += (_, _) => ok.IsEnabled =
            destinations.SelectedItem is TreeViewItem { Tag: DirectEditNode node } && IsAllowed(node);
        ok.Click += (_, _) => dialog.Close((destinations.SelectedItem as TreeViewItem)?.Tag);
        cancel.Click += (_, _) => dialog.Close();
        if (await dialog.ShowDialog<DirectEditNode?>(this) is { } target)
            ApplyTransfer(transfer, target, transfer.Count(draft, target), copy);
    }

    private int EntryIndex(Guid id)
    {
        var entry = Entries.FirstOrDefault(item => item.Id == id);
        return entry is null ? -1 : Entries.IndexOf(entry);
    }

    private Task EditSelected(Guid id)
    {
        int index = EntryIndex(id);
        return index < 0 ? Task.CompletedTask : EditEntry(index);
    }

    private Task AddSeparator()
    {
        if (CanEdit && selection.Tasks) SetEntries(Entries.Add(OwnedSeparator.Create()));
        return Task.CompletedTask;
    }

    private Task DeleteSelected(DirectEditNode node, Guid? entryId)
    {
        if (!CanEdit || selection != node) return Task.CompletedTask;
        if (entryId is { } id) return DeleteEntry(EntryIndex(id));
        if (node.Tasks) return Task.CompletedTask;
        return node.IsRoot ? DeleteList() : DeleteCategory();
    }

    private void ConnectEditorKeys()
    {
        AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (!CanEdit || e.Source is not Visual visual || visual is TextBox ||
                visual.FindAncestorOfType<TextBox>() is not null) return;
            bool inTree = visual == tree || visual.FindAncestorOfType<TreeView>() == tree;
            bool inList = itemList is not null && (visual == itemList || visual.FindAncestorOfType<ListBox>() == itemList);
            if (!inTree && !inList) return;
            var node = selection;
            Guid? entryId = inList ? selectedEntry : null;
            var transfer = inTree || entryId is not null ? Capture(node, entryId) : null;
            Task? action = (e.KeyModifiers, e.Key) switch
            {
                (KeyModifiers.Control, Key.C) when transfer is not null => Copy(node, entryId, false),
                (KeyModifiers.Control, Key.X) when transfer is not null => Copy(node, entryId, true),
                (KeyModifiers.Control, Key.V) => Paste(node),
                (KeyModifiers.None, Key.F2) when entryId is { } id => EditSelected(id),
                (KeyModifiers.None, Key.F2) when inTree && !node.Tasks => Rename(),
                (KeyModifiers.None, Key.Delete) when inTree || entryId is not null => DeleteSelected(node, entryId),
                _ => null
            };
            if (action is null) return;
            e.Handled = true;
            await action;
        }, RoutingStrategies.Bubble);
    }

    private void ConnectMenu(Border surface, DirectEditNode node, Guid? entryId, bool treeNode)
    {
        var menu = new ContextMenu();
        surface.ContextMenu = menu;
        menu.Opening += (_, e) =>
        {
            if (!CanEdit || node.List(draft) is null || (!treeNode && selection != node))
            {
                e.Cancel = true;
                return;
            }
            if (treeNode) tree.SelectedItem = nodes[node];
            else if (itemList is { } items)
                items.SelectedIndex = entryId is { } id ? EntryIndex(id) : -1;

            menu.Items.Clear();
            void Add(string title, Func<Task> run, bool enabled = true)
            {
                var item = new MenuItem { Header = title, IsEnabled = enabled };
                item.Click += async (_, _) =>
                {
                    if (CanEdit && node == selection) await run();
                };
                menu.Items.Add(item);
            }

            var transfer = Capture(node, entryId);
            if (entryId is { } linkId)
                Add("編集", () => EditSelected(linkId), transfer?.Value is OwnedLink);
            else if (treeNode && node.IsRoot)
            {
                Add("カテゴリ追加", AddCategory);
                Add("名称変更", Rename);
                Add("このJumpListを反映", Apply, CanPublish);
            }
            else
            {
                Add("項目を追加", () => EditEntry(-1));
                if (node.Tasks) Add("区切り線を追加", AddSeparator);
                else if (treeNode) Add("名称変更", Rename);
            }

            Add("貼り付け", () => Paste(node), CanPaste(node));
            if (transfer is not null && (treeNode || entryId is not null))
            {
                Add("コピー", () => Copy(node, entryId, false));
                Add("切り取り", () => Copy(node, entryId, true));
                Add("複製", () => Duplicate(transfer));
                if (transfer.Value is OwnedCategory) Add("コピー先を選択…", () => PickDestination(transfer, true));
                if (transfer.Value is not OwnedJumpList) Add("移動先を選択…", () => PickDestination(transfer, false));
                Add("上へ", () => Step(node, entryId, -1), CanStep(transfer, -1));
                Add("下へ", () => Step(node, entryId, 1), CanStep(transfer, 1));
                Add("削除", () => DeleteSelected(node, entryId), !node.IsRoot || draft.JumpLists.Length > 1);
            }
        };
    }
}
