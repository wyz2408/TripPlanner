using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Trip.App.ViewModels;
using Trip.WinUI.Views;
using Windows.Foundation;

namespace Trip.WinUI;

public sealed partial class MainWindow
{
    string? dragId;
    Point dragStart, dragPoint, dragAnchor;
    Image? dragGhost;
    Border? dragCard;
    DragGrip? dragGrip;
    ScrollViewer? dragScroll;
    Panel? dropBringIntoViewPanel;
    double dragScrollOffset;
    double? wheelScrollTarget;
    bool preparingDrag, finishingDrag, suppressDropBringIntoView;
    Task? preparingTask;
    int dragRevision;
    readonly HashSet<FrameworkElement> dragContainers = [];
    int dragFrom, dragTarget;
    double dragHeight, initialScrollOffset;
    readonly Dictionary<string, (double Top, double Height)> dragBounds = [];
    readonly Dictionary<string, double> previewOffsets = [];
    // Pointer input is coalesced: moves only record a position and the per-frame loop does the work.
    // A 1000 Hz mouse would otherwise re-run hit testing and reflow several times per displayed frame.
    bool dragInputAttached, dragFramesHooked, pointerDirty, reorderDirty, autoScrolling;
    TimeSpan? lastDragFrame;
    double scrollVelocity;
    const double EdgeZone = 56, MaxScrollSpeed = 900; // DIP and DIP per second
    public bool IsDragging => dragId != null;
    // While a module is being dragged the system cursor is confined to the window, so the
    // pointer cannot run off while the card is still in hand. Released on every way a drag ends.
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")] static extern bool ClipCursor(ref NativeRect rect);
    [DllImport("user32.dll", EntryPoint = "ClipCursor")] static extern bool UnclipCursor(nint none);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint hwnd, ref NativePoint point);
    bool cursorConfined;
    void ConfineCursor()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!GetClientRect(hwnd, out var client)) return;
        var topLeft = new NativePoint { X = client.Left, Y = client.Top }; var bottomRight = new NativePoint { X = client.Right, Y = client.Bottom };
        if (!ClientToScreen(hwnd, ref topLeft) || !ClientToScreen(hwnd, ref bottomRight)) return;
        var area = new NativeRect { Left = topLeft.X, Top = topLeft.Y, Right = bottomRight.X, Bottom = bottomRight.Y };
        cursorConfined = ClipCursor(ref area);
    }
    void ReleaseCursor() { if (!cursorConfined) return; cursorConfined = false; UnclipCursor(0); }
#if DEBUG
    internal async Task VerifyDropViewport(string output)
    {
        var samples = new List<string>();
        try
        {
            await Task.Delay(400);
            await VerifyStableDragPreview();
            samples.Add("PASS 抓点高度不改变模块中心换位阈值");
            var scroll = Descendant<ScrollViewer>(Modules)!;
            foreach (var (index, distance) in new[] { (16, 1), (24, -1), (30, 2), (38, -2) })
            {
                ViewModel.SelectedItem = ViewModel.Items[index].Id;
                Modules.ScrollIntoView(ViewModel.Items[index - 2], ScrollIntoViewAlignment.Leading);
                await Task.Delay(300);
                Modules.UpdateLayout();
                var row = ViewModel.Items[index];
                var target = ViewModel.Items[index + distance];
                var origin = (FrameworkElement)Modules.ContainerFromItem(row);
                var destination = (FrameworkElement)Modules.ContainerFromItem(target);
                var anchor = (FrameworkElement)Modules.ContainerFromIndex(distance > 0 ? index - 1 : index + 1);
                Descendant<DragGrip>(origin)!.Focus(FocusState.Programmatic);
                await Task.Delay(150);
                dragId = row.Id; dragFrom = index; dragTarget = index + distance;
                dragScroll = scroll; initialScrollOffset = dragScrollOffset = scroll.VerticalOffset;
                dragCard = Card(origin);
                dragGhost = new Image { Width = dragCard!.ActualWidth, Height = dragCard.ActualHeight };
                dragHeight = origin.ActualHeight;
                dragBounds[target.Id] = (destination.TransformToVisual(Root).TransformPoint(new Point()).Y, destination.ActualHeight);
                DragLayer.Children.Add(dragGhost);
                Canvas.SetLeft(dragGhost, 0); Canvas.SetTop(dragGhost, 0);
                FadeSource();
                dragContainers.Add(destination);
                Motion.Offset(destination, distance > 0 ? -dragHeight : dragHeight);
                var recycled = new Border { Opacity = 0 };
                dragContainers.Add(recycled);
                Motion.Offset(recycled, dragHeight);
                finishingDrag = true;
                double expected = scroll.VerticalOffset;
                var anchorRow = (ItemRow)anchor.DataContext;
                double anchorY = anchor.TransformToVisual(Root).TransformPoint(new Point()).Y;
                double maxScroll = 0, maxAnchor = 0;
                void Sample(object? sender, object args)
                {
                    maxScroll = Math.Max(maxScroll, Math.Abs(scroll.VerticalOffset - expected));
                    if (Modules.ContainerFromItem(anchorRow) is FrameworkElement visible)
                        maxAnchor = Math.Max(maxAnchor, Math.Abs(visible.TransformToVisual(Root).TransformPoint(new Point()).Y - anchorY));
                }
                CompositionTarget.Rendering += Sample;
                try
                {
                    await CommitModuleDrop();
                    ClearDrag(); finishingDrag = false;
                    // WinUI can request centering a moved container after pointer/capture cleanup.
                    if (Modules.ContainerFromItem(row) is FrameworkElement moved)
                        moved.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = .5, AnimationDesired = false });
                    await Task.Delay(550);
                }
                finally { CompositionTarget.Rendering -= Sample; }
                if (recycled.Opacity != 1) throw new InvalidOperationException("离屏容器未恢复可见状态");
                samples.Add($"{index}/{distance}: scroll={maxScroll:F1} anchor={maxAnchor:F1}");
                foreach (var visibleRow in ViewModel.Items)
                    if (Modules.ContainerFromItem(visibleRow) is FrameworkElement container)
                    {
                        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(container);
                        visual.Properties.TryGetVector3("Translation", out var translation);
                        if (container.Opacity != 1 || translation != System.Numerics.Vector3.Zero)
                            throw new InvalidOperationException("拖动结束后卡片仍有隐藏或让位状态");
                    }
                if (ViewModel.Items[index + distance].Id != row.Id) throw new InvalidOperationException("排序未生效");
                // Virtualization may revise estimated offscreen heights and its numeric offset.
                // The user-visible invariant is the screen position, not that estimate.
                if (maxAnchor > 1) throw new InvalidOperationException("拖动后时间线发生位移");
                await ViewModel.Execute("undo");
            }
            samples.Add("PASS 拖放后时间线与未参与拖放的卡片位置稳定");
        }
        catch (Exception e) { samples.Add("FAIL " + e); }
        finally { ClearDrag(); finishingDrag = false; }
        await File.WriteAllLinesAsync(Path.Combine(output, "drop-scroll.txt"), samples);
    }

    internal async Task VerifyStableDragPreview()
    {
        Modules.UpdateLayout();
        var original = ViewModel.Items.Select(x => x.Id).ToArray();
        if (original.Length < 2) throw new InvalidOperationException("需要两个模块进行拖动验收");
        dragId = original[0]; dragFrom = dragTarget = 0;
        dragBounds.Clear(); previewOffsets.Clear();
        dragScroll = Descendant<ScrollViewer>(Modules); initialScrollOffset = dragScrollOffset = dragScroll?.VerticalOffset ?? 0;
        foreach (var row in ViewModel.Items)
            if (Modules.ContainerFromItem(row) is FrameworkElement item)
            {
                Motion.Reset(item);
                dragBounds[row.Id] = (item.TransformToVisual(Root).TransformPoint(new Point()).Y,item.ActualHeight+12);
            }
        dragHeight = dragBounds[original[0]].Height;
        var second = dragBounds[original[1]];
        dragCard = Card(Modules.ContainerFromItem(ViewModel.Items[0]) as FrameworkElement);
        dragGhost = new Image { Width = dragCard!.ActualWidth, Height = dragCard.ActualHeight };
        DragLayer.Children.Add(dragGhost);
        var midpoint = second.Top + second.Height / 2;
        void PositionCenter(double center)
        {
            dragPoint = new Point(600, center + dragAnchor.Y - dragGhost.Height / 2);
            MoveGhost();
        }
        try
        {
            foreach (double fraction in new[] { .15, .85 })
            {
                dragAnchor = new Point(0, dragGhost.Height * fraction);
                PositionCenter(midpoint - 8);
                PreviewReorder();
                if (dragTarget != 0) throw new InvalidOperationException("模块中心越线前提前换位");
                PositionCenter(midpoint + 12);
                PreviewReorder();
                if (dragTarget != 1) throw new InvalidOperationException("模块中心越线后未换位");
            }
            for (int repeat=0;repeat<18;repeat++)
            {
                PreviewReorder(); await Task.Delay(20);
                if (dragTarget!=1 || !original.SequenceEqual(ViewModel.Items.Select(x=>x.Id))) throw new InvalidOperationException("让位过程中落点振荡或提前修改顺序");
            }
            finishingDrag = true;
            await CommitModuleDrop();
            if (ViewModel.Items[1].Id != original[0]) throw new InvalidOperationException($"放置未提交排序：target={dragTarget} from={dragFrom} before=[{string.Join(",", original.Select(x => x[..4]))}] after=[{string.Join(",", ViewModel.Items.Select(x => x.Id[..4]))}] notice={ViewModel.Notice}");
            ClearDrag(); finishingDrag = false;
            await ViewModel.Execute("undo"); await ViewModel.Flush();
            if (!original.SequenceEqual(ViewModel.Items.Select(x=>x.Id))) throw new InvalidOperationException("拖动无法撤销");
        }
        finally { ClearDrag(); finishingDrag = false; }
    }
#endif

    void InitializeDragging()
    {
        // Reordering a focused grip must not scroll its newly positioned container into view; nor may each
        // sidebar step re-scroll a focused card into view (that cost about 90 ms on the first step).
        Modules.BringIntoViewRequested += SuppressTimelineBringIntoView;
        Modules.ContainerContentChanging += (_, e) =>
        {
            AttachTimelineViewportGuard();
            // Reset before reuse, including during commit and after the drag ends.
            if (dragContainers.Remove(e.ItemContainer)) ResetDragContainer(e.ItemContainer);
            if (!IsDragging || finishingDrag || e.InRecycleQueue || e.Item is not ItemRow row) return;
            dragContainers.Add(e.ItemContainer);
            ResetDragContainer(e.ItemContainer);
            e.ItemContainer.Opacity = row.Id == dragId ? 0 : 1;
            previewOffsets.Remove(row.Id);
            // Re-entering the viewport must restore the current gap immediately,
            // not animate again from the container's unshifted layout slot.
            if (row.Id != dragId && dragBounds.ContainsKey(row.Id))
            {
                int index = ViewModel.Items.IndexOf(row);
                double offset = index > dragFrom && index <= dragTarget ? -dragHeight
                    : index >= dragTarget && index < dragFrom ? dragHeight : 0;
                var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(e.ItemContainer);
                visual.Properties.InsertVector3("Translation", new System.Numerics.Vector3(0, (float)offset, 0));
                previewOffsets[row.Id] = offset;
            }
            reorderDirty = true;
        };
        // Only explicit keyboard navigation may resume focus-driven scrolling after a drop.
        Modules.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) => suppressDropBringIntoView = false), true);
        Root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnDragWheel), true);
        Activated += (_, e) => { if (e.WindowActivationState != WindowActivationState.Deactivated) return; CancelModuleDrag(); ReleaseCursor(); };
        Closed += (_, _) => ReleaseCursor();
    }
    void AttachTimelineViewportGuard()
    {
        var panel = Modules.ItemsPanelRoot;
        if (panel == null || ReferenceEquals(panel, dropBringIntoViewPanel)) return;
        if (dropBringIntoViewPanel != null)
            dropBringIntoViewPanel.BringIntoViewRequested -= SuppressTimelineBringIntoView;
        dropBringIntoViewPanel = panel;
        panel.BringIntoViewRequested += SuppressTimelineBringIntoView;
    }

    void SuppressTimelineBringIntoView(UIElement sender, BringIntoViewRequestedEventArgs args)
    {
        if (IsDragging || suppressDropBringIntoView || PaneAnimating) args.Handled = true;
    }

    // Window-wide pointer handlers exist only while a drag is in progress, so ordinary mouse
    // movement anywhere in the window never crosses into managed code.
    void AttachDragInput()
    {
        if (dragInputAttached) return;
        dragInputAttached = true;
        Root.PointerMoved += OnDragPointerMoved;
        Root.PointerReleased += OnDragPointerReleased;
        Root.PointerCanceled += OnDragPointerCanceled;
        Root.PointerCaptureLost += OnDragCaptureLost;
    }
    void DetachDragInput()
    {
        if (!dragInputAttached) return;
        dragInputAttached = false;
        Root.PointerMoved -= OnDragPointerMoved;
        Root.PointerReleased -= OnDragPointerReleased;
        Root.PointerCanceled -= OnDragPointerCanceled;
        Root.PointerCaptureLost -= OnDragCaptureLost;
    }
    void OnDragPointerCanceled(object sender, PointerRoutedEventArgs e) => CancelModuleDrag();
    void OnDragCaptureLost(object sender, PointerRoutedEventArgs e) { if (!finishingDrag) CancelModuleDrag(); }
    void HookDragFrames()
    {
        if (dragFramesHooked) return;
        dragFramesHooked = true; lastDragFrame = null; scrollVelocity = 0;
        CompositionTarget.Rendering += OnDragFrame;
    }
    void UnhookDragFrames()
    {
        if (!dragFramesHooked) return;
        dragFramesHooked = false; autoScrolling = false;
        CompositionTarget.Rendering -= OnDragFrame;
    }
    static T? Descendant<T>(DependencyObject root, Func<T, bool>? accept = null) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && (accept == null || accept(match))) return match;
            var nested = Descendant(child, accept); if (nested != null) return nested;
        }
        return null;
    }
    static Border? Card(FrameworkElement? container)
    {
        if (container == null) return null;
        var grid = Descendant<Grid>(container);
        return grid?.Children.OfType<Border>().FirstOrDefault(x => Grid.GetColumn(x) == 1);
    }
    void OnGripPressed(object sender, PointerRoutedEventArgs e)
    {
        if (IsDragging || sender is not FrameworkElement { DataContext: ItemRow row } grip) return;
        if (!e.GetCurrentPoint(Root).Properties.IsLeftButtonPressed) return;
        dragId = row.Id;
        dragStart = dragPoint = e.GetCurrentPoint(Root).Position;
        dragCard = Card(Modules.ContainerFromItem(row) as FrameworkElement);
        if (dragCard == null || !Root.CapturePointer(e.Pointer)) { dragId = null; return; }
        dragGrip = grip as DragGrip;
        AttachDragInput();
        var origin = dragCard.TransformToVisual(Root).TransformPoint(new Point());
        dragAnchor = new Point(dragStart.X - origin.X, dragStart.Y - origin.Y);
        e.Handled = true;
    }
    async Task PrepareDrag()
    {
        if (dragCard == null || preparingDrag) return;
        preparingDrag = true; int revision = dragRevision;
        try
        {
            var bitmap = new RenderTargetBitmap(); await bitmap.RenderAsync(dragCard);
            if (!IsDragging || revision != dragRevision) return;
            dragGhost = new Image { Source = bitmap, Width = dragCard.ActualWidth, Height = dragCard.ActualHeight, Opacity = 1 };
            DragLayer.Children.Add(dragGhost); MoveGhost();
            dragScroll = Descendant<ScrollViewer>(Modules);
            if (dragScroll != null) { dragScrollOffset = dragScroll.VerticalOffset; dragScroll.ViewChanged += KeepDragViewport; }
            dragFrom = dragTarget = ViewModel.Items.ToList().FindIndex(x => x.Id == dragId);
            initialScrollOffset = dragScroll?.VerticalOffset ?? 0;
            dragBounds.Clear(); previewOffsets.Clear();
            foreach (var row in ViewModel.Items)
                if (Modules.ContainerFromItem(row) is FrameworkElement item)
                {
                    Motion.Reset(item);
                    dragBounds[row.Id] = (item.TransformToVisual(Root).TransformPoint(new Point()).Y, item.ActualHeight + 12);
                }
            dragHeight = dragBounds.GetValueOrDefault(dragId!).Height;
            HookDragFrames(); FadeSource(); ConfineCursor();
        }
        catch (Exception error) { Report("拖动未能开始：" + error.Message); CancelModuleDrag(); }
        finally { preparingDrag = false; }
    }
    // Speed rises smoothly with how far the pointer is inside the edge band (or past the edge).
    double TargetScrollSpeed()
    {
        var top = Modules.TransformToVisual(Root).TransformPoint(new Point()).Y;
        double relative = dragPoint.Y - top, height = Modules.ActualHeight;
        double depth = relative < EdgeZone ? (EdgeZone - relative) / EdgeZone : relative > height - EdgeZone ? (relative - height + EdgeZone) / EdgeZone : 0;
        if (depth <= 0) return 0;
        double eased = Math.Pow(Math.Min(depth, 1.5) / 1.5, 1.6);
        return (relative < EdgeZone ? -1 : 1) * MaxScrollSpeed * eased;
    }
    void OnDragFrame(object? sender, object e)
    {
        if (!IsDragging || dragGhost == null || finishingDrag) return;
        var now = ((RenderingEventArgs)e).RenderingTime;
        double dt = lastDragFrame is TimeSpan last ? Math.Clamp((now - last).TotalSeconds, 0, .05) : 0;
        lastDragFrame = now;
        if (pointerDirty) MoveGhost();
        autoScrolling = false;
        if (dragScroll != null && dt > 0)
        {
            double next = dragScrollOffset;
            if (wheelScrollTarget is double wheelTarget)
            {
                // Keep wheel scrolling in the same frame loop. A native animated ChangeView
                // can continue scrolling during the drop animation after the pointer is released.
                next += (wheelTarget - next) * Math.Min(1, dt * 19);
                if (Math.Abs(wheelTarget - next) < .5) { next = wheelTarget; wheelScrollTarget = null; }
            }
            else
            {
                double target = TargetScrollSpeed();
                scrollVelocity += (target - scrollVelocity) * Math.Min(1, dt * 14);
                if (Math.Abs(target) < .5 && Math.Abs(scrollVelocity) < 8) scrollVelocity = 0;
                next = Math.Clamp(next + scrollVelocity * dt, 0, dragScroll.ScrollableHeight);
            }
            if (next != dragScrollOffset)
            {
                dragScrollOffset = next;
                autoScrolling = true;
                dragScroll.ChangeView(null, next, null, true);
                reorderDirty = true;
            }
        }
        if (pointerDirty || reorderDirty) PreviewReorder();
        pointerDirty = reorderDirty = false;
    }
    void OnDragPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!IsDragging || finishingDrag) return;
        dragPoint = e.GetCurrentPoint(Root).Position;
        if (dragGhost == null)
        {
            if (!preparingDrag && Math.Abs(dragPoint.Y - dragStart.Y) + Math.Abs(dragPoint.X - dragStart.X) >= 7) preparingTask = PrepareDrag();
            return;
        }
        pointerDirty = true; e.Handled = true;
    }
    void MoveGhost()
    {
        if (dragGhost == null) return;
        // The card tracks the pointer 1:1 anywhere in the window. Only when the pointer leaves the
        // window does it stop at the edge, since it cannot be drawn outside and would vanish from sight.
        // Edge scrolling follows the pointer; reordering follows the displayed card center.
        double x = Math.Clamp(dragPoint.X, 0, Root.ActualWidth), y = Math.Clamp(dragPoint.Y, 0, Root.ActualHeight);
        Canvas.SetLeft(dragGhost, x - dragAnchor.X); Canvas.SetTop(dragGhost, y - dragAnchor.Y);
    }
    void KeepDragViewport(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!IsDragging || dragScroll == null || finishingDrag) return;
        if (!autoScrolling && wheelScrollTarget == null) dragScrollOffset = dragScroll.VerticalOffset;
        reorderDirty = true;
    }
    void OnDragWheel(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled || dragGhost == null || dragScroll == null || finishingDrag) return;
        var properties = e.GetCurrentPoint(Root).Properties;
        if (properties.IsHorizontalMouseWheel) return;
        wheelScrollTarget = Math.Clamp((wheelScrollTarget ?? dragScroll.VerticalOffset) - properties.MouseWheelDelta * .6, 0, dragScroll.ScrollableHeight);
        scrollVelocity = 0;
        if (!Motion.Enabled)
        {
            dragScroll.ChangeView(null, wheelScrollTarget, null, true);
            wheelScrollTarget = null;
        }
        e.Handled = true;
    }
    Dictionary<string, double> CaptureModulePositions()
    {
        var positions = new Dictionary<string, double>();
        foreach (var row in ViewModel.Items)
            if (Modules.ContainerFromItem(row) is FrameworkElement item) positions[row.Id] = item.TransformToVisual(Root).TransformPoint(new Point()).Y;
        return positions;
    }
    void AnimateModulePositions(Dictionary<string, double> positions)
    {
        Modules.UpdateLayout();
        foreach (var row in ViewModel.Items)
            if (row.Id != dragId && positions.TryGetValue(row.Id, out var before) && Modules.ContainerFromItem(row) is FrameworkElement item)
                Motion.Reposition(item, before - item.TransformToVisual(Root).TransformPoint(new Point()).Y);
    }
    void PreviewReorder()
    {
        if (dragId == null || dragGhost == null) return;
        double cardCenterY = Canvas.GetTop(dragGhost) + dragGhost.Height / 2;
        double scrollDelta = (dragScroll?.VerticalOffset ?? 0) - initialScrollOffset;
        int target = dragFrom;
        // Hit-test stable layout slots, never positions modified by an in-flight animation.
        for (int i = 0; i < ViewModel.Items.Count; i++)
        {
            var row = ViewModel.Items[i];
            if (!dragBounds.TryGetValue(row.Id, out var bounds))
            {
                if (Modules.ContainerFromItem(row) is not FrameworkElement realized) continue;
                bounds = (realized.TransformToVisual(Root).TransformPoint(new Point()).Y + scrollDelta, realized.ActualHeight + 12);
                dragBounds[row.Id] = bounds;
            }
            double midpoint = bounds.Top - scrollDelta + bounds.Height / 2;
            if (i > dragFrom && cardCenterY > midpoint + 6) target = i;
            if (i < dragFrom && cardCenterY < midpoint - 6) { target = i; break; }
        }
        dragTarget = target;
        for (int i = 0; i < ViewModel.Items.Count; i++)
        {
            var row = ViewModel.Items[i];
            if (i == dragFrom || Modules.ContainerFromItem(row) is not FrameworkElement item) continue;
            double offset = i > dragFrom && i <= target ? -dragHeight : i < dragFrom && i >= target ? dragHeight : 0;
            if (previewOffsets.GetValueOrDefault(row.Id) == offset) continue;
            dragContainers.Add(item);
            previewOffsets[row.Id] = offset; Motion.Offset(item, offset);
        }
    }
    void FadeSource()
    {
        for (int i = 0; i < ViewModel.Items.Count; i++) if (Modules.ContainerFromIndex(i) is FrameworkElement item)
        {
            dragContainers.Add(item);
            item.Opacity = ViewModel.Items[i].Id == dragId ? 0 : 1;
        }
    }
    async void OnDragPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!IsDragging || finishingDrag) return;
        if (dragGhost == null && preparingTask == null) { CancelModuleDrag(); return; }
        var point = e.GetCurrentPoint(Modules).Position;
        if (point.X < 0 || point.X > Modules.ActualWidth || point.Y < 0 || point.Y > Modules.ActualHeight) { CancelModuleDrag(); return; }
        e.Handled = true;
        finishingDrag = true;
        UnhookDragFrames();
        wheelScrollTarget = null;
        dragPoint = e.GetCurrentPoint(Root).Position;
        try
        {
            if (preparingTask != null) await preparingTask;
            UnhookDragFrames();
            if (dragGhost == null || dragId == null) return;
            MoveGhost(); PreviewReorder();
            await CommitModuleDrop();
        }
        catch (Exception error) { Report("拖动未能完成：" + error.Message); }
        finally { ClearDrag(); finishingDrag = false; }
    }
    async Task CommitModuleDrop()
    {
        // The ghost lives above the page, outside the ScrollViewer's clipping.
        // Apply the timeline boundary before settling, not after the animation ends.
        var viewport = Modules.TransformToVisual(DragLayer).TransformBounds(
            new Rect(0, 0, Modules.ActualWidth, Modules.ActualHeight));
        DragLayer.Clip = new RectangleGeometry { Rect = viewport };
        Modules.UpdateLayout();
        var id = dragId!;
        var targetRow = ViewModel.Items[dragTarget];
        var target = Card(Modules.ContainerFromItem(targetRow) as FrameworkElement);
        if (target != null && dragBounds.TryGetValue(targetRow.Id, out var slot))
        {
            var origin = dragCard!.TransformToVisual(Root).TransformPoint(new Point());
            double y = slot.Top - ((dragScroll?.VerticalOffset ?? 0) - initialScrollOffset);
            if (dragTarget > dragFrom) y += slot.Height - dragHeight;
            await Motion.Settle(dragGhost!, origin.X - Canvas.GetLeft(dragGhost), y - Canvas.GetTop(dragGhost));
        }
        string? before = dragTarget > dragFrom
            ? (dragTarget + 1 < ViewModel.Items.Count ? ViewModel.Items[dragTarget + 1].Id : null)
            : ViewModel.Items[dragTarget].Id;
        if (dragTarget == dragFrom) return;
        // Do not move focus, center a card, or correct the viewport after dropping.
        // KeepScrollOffset owns the viewport; reject delayed focus visibility requests
        // until the user explicitly starts keyboard navigation.
        AttachTimelineViewportGuard();
        suppressDropBringIntoView = true;
        ResetDragContainers();
        ViewModel.Reorder(id, before);
        Modules.UpdateLayout();
    }

    static void ResetDragContainer(FrameworkElement item)
    {
        Motion.Reset(item);
        item.Opacity = 1;
    }

    void ResetDragContainers()
    {
        // Include recycled/offscreen containers, not just ContainerFromIndex results.
        foreach (var item in dragContainers) ResetDragContainer(item);
        dragContainers.Clear();
        previewOffsets.Clear();
    }

    public void CancelModuleDrag()
    {
        if (!IsDragging || finishingDrag) return;
        ClearDrag();
    }
    void ClearDrag()
    {
        dragId = null; dragRevision++; wheelScrollTarget = null; pointerDirty = reorderDirty = false;
        UnhookDragFrames(); DetachDragInput(); ReleaseCursor();
        if (dragScroll != null) { dragScroll.ViewChanged -= KeepDragViewport; dragScroll = null; }
        DragLayer.Children.Clear(); DragLayer.Clip = null; dragGhost = null; preparingTask = null; dragCard = null;
        dragGrip?.ResetState(); dragGrip = null;
        ResetDragContainers();
        for (int i = 0; i < ViewModel.Items.Count; i++)
            if (Modules.ContainerFromIndex(i) is FrameworkElement item) ResetDragContainer(item);
        Root.ReleasePointerCaptures();
    }
}
