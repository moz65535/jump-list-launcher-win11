#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Launcher.AvaloniaApp;

public sealed partial class MainWindow
{
    private sealed record ItemDrag(Group Group, Item Item);
    private static readonly DataFormat<ItemDrag> ItemReorderFormat =
        DataFormat.CreateInProcessFormat<ItemDrag>("jumplist-launcher-item-reorder");
    private (ItemDrag Drag, PointerPressedEventArgs Press, Point Start)? itemDragCandidate;
    private ItemDrag? activeItemDrag;
    private readonly DispatcherTimer itemDragScroll = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private Point itemDragPosition;

    private void ConnectItemReorder()
    {
        items.AddHandler(PointerPressedEvent, OnItemDragPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnItemDragMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, _) => itemDragCandidate = null, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Escape) itemDragCandidate = null; }, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => itemDragCandidate = null;
        itemDragScroll.Tick += (_, _) => UpdateItemDragScroll();
    }

    private void OnItemDragPressed(object? sender, PointerPressedEventArgs e)
    {
        itemDragCandidate = null;
        var point = e.GetCurrentPoint(this);
        if (activeItemDrag is not null || !IsEditingAvailable || e.Pointer.Type != PointerType.Mouse ||
            point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            e.ClickCount != 1 || e.KeyModifiers != KeyModifiers.None || items.Selection.Count > 1 ||
            groups.SelectedItem is not Group group || e.Source is not Visual source ||
            source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not ListBoxItem row ||
            items.ItemFromContainer(row) is not Item item) return;

        itemDragCandidate = (new ItemDrag(group, item), e, point.Position);
    }

    private async void OnItemDragMoved(object? sender, PointerEventArgs e)
    {
        if (itemDragCandidate is not { } candidate || candidate.Press.Pointer != e.Pointer) return;
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed || !CanReorder(candidate.Drag))
        {
            itemDragCandidate = null;
            return;
        }

        var movement = point.Position - candidate.Start;
        const double dragThreshold = 6;
        if (Math.Abs(movement.X) < dragThreshold && Math.Abs(movement.Y) < dragThreshold) return;

        itemDragCandidate = null;
        activeItemDrag = candidate.Drag;
        e.Handled = true;
        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.Create(ItemReorderFormat, candidate.Drag));
        try { await DragDrop.DoDragDropAsync(candidate.Press, transfer, DragDropEffects.Move); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            ShowError("アイテムをドラッグできません: " + ex.Message);
        }
        finally
        {
            activeItemDrag = null;
            ClearItemReorderCue();
        }
    }

    private bool CanReorder(ItemDrag drag) =>
        IsEditingAvailable && ReferenceEquals(groups.SelectedItem, drag.Group) &&
        ReferenceEquals(SingleSelectedItem, drag.Item) && drag.Group.Items.Contains(drag.Item);

    private bool TryHandleItemReorder(DragEventArgs e, bool drop)
    {
        if (!e.DataTransfer.Formats.Contains(ItemReorderFormat)) return false;
        var offered = e.DragEffects;
        e.Handled = true;
        e.DragEffects = DragDropEffects.None;
        itemDropHighlight.IsVisible = false;
        itemDragPosition = e.GetPosition(itemDropArea);
        if (activeItemDrag is not { } drag || !ReferenceEquals(e.DataTransfer.TryGetValue(ItemReorderFormat), drag) ||
            (offered & DragDropEffects.Move) == 0 || !CanReorder(drag) ||
            GetItemInsertion(itemDragPosition) is not { } insertion)
        {
            ClearItemReorderCue();
            return true;
        }

        if (drop)
        {
            ClearItemReorderCue();
            int source = items.Items.IndexOf(drag.Item);
            // A slot after the source shifts left when the source is removed.
            int delta = insertion.Slot - source - (insertion.Slot > source ? 1 : 0);
            if (source >= 0 && MoveItem(drag.Group, drag.Item, delta))
                e.DragEffects = DragDropEffects.Move;
        }
        else
        {
            ShowItemInsertion(insertion.Viewport, insertion.Y);
            itemDragScroll.Start();
            e.DragEffects = DragDropEffects.Move;
        }
        return true;
    }

    private (int Slot, Rect Viewport, double Y)? GetItemInsertion(Point position)
    {
        var presenter = items.FindDescendantOfType<ScrollContentPresenter>();
        if (presenter is null || presenter.TranslatePoint(default, itemDropArea) is not Point origin) return null;
        var viewport = new Rect(origin, presenter.Bounds.Size);
        if (!viewport.Contains(position)) return null;

        (int Slot, Rect Viewport, double Y)? afterLastVisibleRow = null;
        foreach (var row in items.GetRealizedContainers().OrderBy(items.IndexFromContainer))
        {
            int index = items.IndexFromContainer(row);
            if (index < 0 || row.TranslatePoint(default, itemDropArea) is not Point top) continue;
            double bottom = top.Y + row.Bounds.Height;
            if (bottom <= viewport.Top || top.Y >= viewport.Bottom) continue;

            if (position.Y < top.Y + row.Bounds.Height / 2)
                return (index, viewport, top.Y);
            afterLastVisibleRow = (index + 1, viewport, bottom);
            if (position.Y < bottom) break;
        }
        return afterLastVisibleRow;
    }

    private void ShowItemInsertion(Rect viewport, double y)
    {
        const double inset = 4;
        Canvas.SetLeft(itemReorderLine, viewport.Left + inset);
        Canvas.SetTop(itemReorderLine, Math.Clamp(y - 1, viewport.Top, Math.Max(viewport.Top, viewport.Bottom - 2)));
        itemReorderLine.Width = Math.Max(0, viewport.Width - inset * 2);
        itemReorderLine.IsVisible = true;
    }

    private void UpdateItemDragScroll()
    {
        if (activeItemDrag is not { } drag || !CanReorder(drag) ||
            GetItemInsertion(itemDragPosition) is not { } insertion)
        {
            ClearItemReorderCue();
            return;
        }

        ShowItemInsertion(insertion.Viewport, insertion.Y);
        if (items.Scroll is not ScrollViewer scroll) return;
        double edge = Math.Min(24, insertion.Viewport.Height / 4);
        if (itemDragPosition.Y < insertion.Viewport.Top + edge) scroll.LineUp();
        else if (itemDragPosition.Y > insertion.Viewport.Bottom - edge) scroll.LineDown();
    }

    private void ClearItemReorderCue()
    {
        itemDragScroll.Stop();
        itemReorderLine.IsVisible = false;
    }
}
#endif
