using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Launcher.AvaloniaApp;

internal sealed partial class DirectEditorWindow
{
    private static readonly DataFormat<string> InternalFormat = DataFormat.CreateStringApplicationFormat("direct-jumplist-edit");
    private sealed record DragSession(DirectEditTransfer Transfer, string Token, DirectJumpListSettings Draft);
    private sealed record DropPlan(DirectEditNode Target, int Index, DragDropEffects Effect, int Edge);
    private DragSession? dragging;
    private Border? dropIndicator;

    private static Border EditSurface(Control child) => new()
    {
        Child = child, Background = Brushes.Transparent, Padding = new Thickness(2)
    };

    private void ConnectSurface(Border surface, DirectEditNode node, Guid? entryId, bool treeNode = false)
    {
        ConnectMenu(surface, node, entryId, treeNode);
        DragDrop.SetAllowDrop(surface, true);
        DragDrop.AddDragOverHandler(surface, (_, e) =>
        {
            e.Handled = true;
            var plan = PlanDrop(e, surface, node, entryId, treeNode);
            SetDropIndicator(surface, plan);
            e.DragEffects = plan?.Effect ?? DragDropEffects.None;
        });
        DragDrop.AddDragLeaveHandler(surface, (_, _) =>
        {
            if (dropIndicator == surface) SetDropIndicator(surface, null);
        });
        DragDrop.AddDropHandler(surface, (_, e) =>
        {
            e.Handled = true;
            var plan = PlanDrop(e, surface, node, entryId, treeNode);
            SetDropIndicator(surface, null);
            e.DragEffects = DragDropEffects.None;
            if (plan is null) return;

            if (e.DataTransfer.Formats.Contains(InternalFormat))
            {
                if (dragging is { } session && ApplyTransfer(session.Transfer, plan.Target, plan.Index,
                    plan.Effect == DragDropEffects.Copy))
                    e.DragEffects = plan.Effect;
                return;
            }

            try
            {
                var entries = DropRegistration.Read(e.DataTransfer, plan.Effect).Select(OwnedLink.FromRegistration);
                var updated = plan.Target.SetEntries(draft,
                    plan.Target.Entries(plan.Target.List(draft)).InsertRange(plan.Index, entries));
                updated.Validate();
                selection = plan.Target;
                selectedEntry = plan.Target.Entries(plan.Target.List(updated))[plan.Index].Id;
                _ = Change(() => updated);
                FocusEditedSelection();
                e.DragEffects = plan.Effect;
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException or UnauthorizedAccessException or
                NotSupportedException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                Message("ドロップした項目を登録できません。 " + ex.Message);
            }
        });

        if ((!treeNode && entryId is null) || node.Tasks && entryId is null) return;
        PointerPressedEventArgs? pressed = null;
        Point start = default;
        surface.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(surface).Properties.IsLeftButtonPressed) return;
            pressed = e;
            start = e.GetPosition(surface);
        }, RoutingStrategies.Tunnel);
        surface.AddHandler(PointerReleasedEvent, (_, _) => pressed = null, RoutingStrategies.Tunnel);
        surface.AddHandler(PointerMovedEvent, async (_, e) =>
        {
            if (pressed is null || dragging is not null || !CanEdit) return;
            if (!e.GetCurrentPoint(surface).Properties.IsLeftButtonPressed)
            {
                pressed = null;
                return;
            }
            var delta = e.GetPosition(surface) - start;
            if (Math.Abs(delta.X) < 5 && Math.Abs(delta.Y) < 5) return;
            var trigger = pressed;
            pressed = null;
            if (Capture(node, entryId) is not { } source) return;
            var session = new DragSession(source, Guid.NewGuid().ToString("N"), draft);
            dragging = session;
            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.Create(InternalFormat, session.Token));
            try { await DragDrop.DoDragDropAsync(trigger, transfer, DragDropEffects.Copy | DragDropEffects.Move); }
            finally
            {
                dragging = null;
                SetDropIndicator(surface, null);
            }
        }, RoutingStrategies.Tunnel);
    }

    private DropPlan? PlanDrop(DragEventArgs e, Border surface, DirectEditNode node, Guid? anchor, bool treeNode)
    {
        if (!CanEdit || node.List(draft) is not { } list) return null;
        bool before = e.GetPosition(surface).Y < surface.Bounds.Height / 2;
        int edge = before ? -1 : 1;
        int offset = before ? 0 : 1;
        if (!e.DataTransfer.Formats.Contains(InternalFormat))
        {
            var entries = node.Entries(list);
            int index = EntryInsertion(entries, anchor, offset);
            return index >= 0 && DropRegistration.Accepts(e)
                ? new(node, index, DropRegistration.Effect(e.DragEffects), anchor is null ? 0 : edge) : null;
        }

        if (dragging is not { } drag || drag.Draft != draft ||
            e.DataTransfer.TryGetValue(InternalFormat) != drag.Token ||
            !Equals(drag.Transfer.Value, drag.Transfer.Resolve(draft))) return null;
        bool copy = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var effect = copy ? DragDropEffects.Copy : DragDropEffects.Move;
        DirectEditNode target = node;
        int insertion;
        switch (drag.Transfer.Value)
        {
            case OwnedEntry:
                insertion = EntryInsertion(node.Entries(list), anchor, offset);
                if (anchor is null) edge = 0;
                break;
            case OwnedJumpList when treeNode && node.IsRoot:
                insertion = draft.JumpLists.IndexOf(list) + offset;
                break;
            case OwnedCategory when treeNode:
                target = new(node.ListId);
                var category = node.Category(list);
                insertion = category is null ? list.Categories.Length : list.Categories.IndexOf(category) + offset;
                edge = node.Tasks ? -1 : node.IsRoot ? 0 : edge;
                break;
            default:
                return null;
        }
        return drag.Transfer.CanApply(draft, target, insertion, copy) ? new(target, insertion, effect, edge) : null;
    }

    private static int EntryInsertion(ImmutableArray<OwnedEntry> entries, Guid? anchor, int offset)
    {
        if (entries.IsDefault) return -1;
        if (anchor is null) return entries.Length;
        var existing = entries.FirstOrDefault(entry => entry.Id == anchor);
        return existing is null ? -1 : entries.IndexOf(existing) + offset;
    }

    private void SetDropIndicator(Border surface, DropPlan? plan)
    {
        if (dropIndicator is { } previous)
        {
            previous.BorderThickness = default;
            previous.Padding = new Thickness(2);
        }
        dropIndicator = null;
        if (plan is null) return;
        dropIndicator = surface;
        surface.BorderBrush = Brushes.DodgerBlue;
        var border = plan.Edge switch
        {
            -1 => new Thickness(0, 2, 0, 0),
            1 => new Thickness(0, 0, 0, 2),
            _ => new Thickness(2)
        };
        surface.BorderThickness = border;
        surface.Padding = new Thickness(2 - border.Left, 2 - border.Top, 2 - border.Right, 2 - border.Bottom);
    }
}
