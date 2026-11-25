using System.Collections.ObjectModel;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Trip.WinUI.Views;

// List slots keep their original geometry during a drag. Only the preview moves;
// the editor's draft receives one Move when the pointer is released.
internal sealed class PlatformOrderView : Grid
{
    const double RowHeight = 40;
    readonly ListView list;
    readonly ObservableCollection<string> draft;
    readonly Border ghost;
    readonly TextBlock caption = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    ScrollViewer? scroll;
    Pointer? pointer;
    readonly Dictionary<ListViewItem, Storyboard> animations = [];
    readonly Dictionary<ListViewItem, double> shifts = [];
    double pressedY, currentY, anchor;
    int from, target;
    bool dragging;
    TimeSpan? previousFrame;

    internal PlatformOrderView(ListView list, ObservableCollection<string> draft)
    {
        this.list = list;
        this.draft = draft;
        var rowStyle = new Style(typeof(ListViewItem));
        rowStyle.Setters.Add(new Setter(HeightProperty, RowHeight));
        rowStyle.Setters.Add(new Setter(MinHeightProperty, RowHeight));
        rowStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        list.ItemContainerStyle = rowStyle;
        list.ContainerContentChanging += (_, args) =>
        {
            if (args.ItemContainer.ContentTemplateRoot is not FrameworkElement content) return;
            content.PointerPressed -= Press;
            if (!args.InRecycleQueue) content.PointerPressed += Press;
        };
        Children.Add(list);
        ghost = new Border { Child = caption, IsHitTestVisible = false, Height = RowHeight, CornerRadius = new CornerRadius(5),
            Padding = new Thickness(16, 0, 12, 0), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed, RenderTransform = new TranslateTransform() };
        Children.Add(ghost);
        AddHandler(PointerPressedEvent, new PointerEventHandler(Press), true);
        AddHandler(PointerMovedEvent, new PointerEventHandler(Move), true);
        AddHandler(PointerReleasedEvent, new PointerEventHandler(Release), true);
        PointerCanceled += (_, e) => { if (Matches(e)) Finish(false); };
        PointerCaptureLost += (_, e) => { if (Matches(e)) Finish(false); };
        Unloaded += (_, _) => Finish(false);
    }

    bool Matches(PointerRoutedEventArgs e) => pointer?.PointerId == e.Pointer.PointerId;

    void Press(object sender, PointerRoutedEventArgs e)
    {
        if (pointer != null || e.Pointer.PointerDeviceType != PointerDeviceType.Mouse || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        DependencyObject? node = e.OriginalSource as DependencyObject;
        while (node != null && node is not ListViewItem) node = VisualTreeHelper.GetParent(node);
        if (node is not ListViewItem row || list.IndexFromContainer(row) < 0 || !CapturePointer(e.Pointer)) return;
        pointer = e.Pointer;
        from = target = list.IndexFromContainer(row);
        list.SelectedIndex = from;
        pressedY = currentY = e.GetCurrentPoint(this).Position.Y;
        anchor = e.GetCurrentPoint(row).Position.Y;
        node = row;
        while (node != null && node is not ScrollViewer) node = VisualTreeHelper.GetParent(node);
        scroll = node as ScrollViewer;
        e.Handled = true;
    }

    void Move(object sender, PointerRoutedEventArgs e)
    {
        if (!Matches(e)) return;
        currentY = e.GetCurrentPoint(this).Position.Y;
        if (!dragging && Math.Abs(currentY - pressedY) >= 4)
        {
            dragging = true;
            caption.Text = draft[from];
            ghost.Background = Palette.Get("ElevatedSurfaceBrush", this);
            ghost.BorderBrush = Palette.Get("AccentHairlineBrush", this);
            ghost.Visibility = Visibility.Visible;
            Preview();
            CompositionTarget.Rendering += Frame;
        }
        e.Handled = true;
    }

    void Frame(object? sender, object args)
    {
        var now = ((RenderingEventArgs)args).RenderingTime;
        double seconds = previousFrame.HasValue ? Math.Clamp((now - previousFrame.Value).TotalSeconds, 0, .05) : 0;
        previousFrame = now;
        if (scroll != null)
        {
            double edge = Math.Min(32, ActualHeight / 3);
            double speed = currentY < edge ? currentY - edge : Math.Max(0, currentY - ActualHeight + edge);
            double offset = Math.Clamp(scroll.VerticalOffset + Math.Clamp(speed / edge, -1, 1) * 480 * seconds, 0, scroll.ScrollableHeight);
            if (Math.Abs(offset - scroll.VerticalOffset) >= .5) scroll.ChangeView(null, offset, null, true);
        }
        Preview();
    }

    void Preview()
    {
        double top = Math.Clamp(currentY - anchor, 0, Math.Max(0, ActualHeight - RowHeight));
        ((TranslateTransform)ghost.RenderTransform).Y = top;
        target = Math.Clamp((int)Math.Floor((top + RowHeight / 2 + (scroll?.VerticalOffset ?? 0)) / RowHeight), 0, draft.Count - 1);
        if (list.ItemsPanelRoot is not Panel panel) return;
        foreach (var child in panel.Children.OfType<ListViewItem>())
        {
            int i = list.IndexFromContainer(child);
            child.Opacity = i == from ? 0 : 1;
            double offset = i > from && i <= target ? -RowHeight : i < from && i >= target ? RowHeight : 0;
            if (child.RenderTransform is not TranslateTransform shift) child.RenderTransform = shift = new TranslateTransform();
            if (shifts.GetValueOrDefault(child) == offset) continue;
            shifts[child] = offset;
            if (child.RenderTransform is TranslateTransform transform)
            {
                var slide = new DoubleAnimation { From = transform.Y, To = offset,
                    Duration = TimeSpan.FromMilliseconds(95), EnableDependentAnimation = true,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                Storyboard.SetTarget(slide, transform);
                Storyboard.SetTargetProperty(slide, "Y");
                var story = new Storyboard(); story.Children.Add(slide);
                if (animations.Remove(child, out var previous)) previous.Stop();
                animations[child] = story;
                story.Begin();
            }
        }
    }

    void Release(object sender, PointerRoutedEventArgs e)
    {
        if (!Matches(e)) return;
        currentY = e.GetCurrentPoint(this).Position.Y;
        if (dragging) Preview();
        Finish(true);
        e.Handled = true;
    }

    void Finish(bool commit)
    {
        var captured = pointer;
        if (captured == null) return;
        pointer = null;
        ReleasePointerCapture(captured);
        CompositionTarget.Rendering -= Frame;
        previousFrame = null;
        ghost.Visibility = Visibility.Collapsed;
        foreach (var animation in animations.Values) animation.Stop();
        animations.Clear(); shifts.Clear();
        if (dragging && list.ItemsPanelRoot is Panel panel)
            foreach (var child in panel.Children.OfType<ListViewItem>())
            {
                child.Opacity = 1;
                if (child.RenderTransform is TranslateTransform shift) shift.Y = 0;
            }
        if (dragging && commit && from != target)
        {
            draft.Move(from, target);
            list.SelectedIndex = target;
        }
        dragging = false;
        scroll = null;
    }
}
