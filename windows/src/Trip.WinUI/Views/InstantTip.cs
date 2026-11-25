using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Trip.WinUI.Views;

// Bar charts retain native tooltip placement. Other budget rows opt into a
// reusable, non-interactive popup positioned in XamlRoot coordinates.
public static class InstantTip
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string), typeof(InstantTip), new PropertyMetadata("", Changed));
    public static readonly DependencyProperty FollowPointerProperty = DependencyProperty.RegisterAttached("FollowPointer", typeof(bool), typeof(InstantTip), new PropertyMetadata(false, Changed));
    public static bool GetFollowPointer(DependencyObject element) => (bool)element.GetValue(FollowPointerProperty);
    public static void SetFollowPointer(DependencyObject element, bool value) => element.SetValue(FollowPointerProperty, value);
    static readonly ConditionalWeakTable<FrameworkElement, Presenter> Presenters = new();
    public static string GetText(DependencyObject element) => (string)element.GetValue(TextProperty);
    public static void SetText(DependencyObject element, string value) => element.SetValue(TextProperty, value);
    internal static void ShowAt(FrameworkElement target, Point point) => Presenters.GetValue(target, key => new Presenter(key)).Open(point);
    internal static Rect Bounds(FrameworkElement target) => Presenters.TryGetValue(target, out var presenter) ? presenter.Bounds : default;
    internal static void Hide(FrameworkElement target) { if (Presenters.TryGetValue(target, out var presenter)) presenter.Close(); }
    internal static bool IsOpen(FrameworkElement target) => Presenters.TryGetValue(target, out var presenter) && presenter.IsOpen;
    static void Changed(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is FrameworkElement target) Presenters.GetValue(target, key => new Presenter(key)).Update();
    }
    sealed class Presenter
    {
        readonly FrameworkElement target;
        readonly TextBlock text = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 320, FontSize = 13, LineHeight = 22 };
        readonly ToolTip tip;
        readonly Popup popup = new() { IsHitTestVisible = false, IsLightDismissEnabled = false };
        readonly Border surface = new() { Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), IsHitTestVisible = false };
        readonly List<ScrollViewer> scrollOwners = [];
        XamlRoot? openRoot;
        // A 1000 Hz mouse reports far more moves than frames; position once per rendered frame.
        Point pendingPoint; bool positionQueued;
        ElementTheme? paintedTheme; double measuredWidth = -1;
        public bool IsOpen => tip.IsOpen || popup.IsOpen;
        public Rect Bounds => new(popup.HorizontalOffset, popup.VerticalOffset, surface.DesiredSize.Width, surface.DesiredSize.Height);
        public Presenter(FrameworkElement target)
        {
            this.target = target;
            tip = new ToolTip { Content = text, Placement = Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Mouse, IsHitTestVisible = false, Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(8) };
            ToolTipService.SetToolTip(target, tip);
            target.PointerEntered += (_, e) => Open(e.GetCurrentPoint(target.XamlRoot.Content).Position);
            target.PointerMoved += (_, e) => { if (popup.IsOpen) QueuePosition(e.GetCurrentPoint(target.XamlRoot.Content).Position); };
            target.PointerExited += (_, _) => Close();
            target.PointerPressed += (_, _) => Close();
            target.Unloaded += (_, _) => Close();
            target.ActualThemeChanged += (_, _) => { Close(); tip.RequestedTheme = target.ActualTheme; };
        }
        public void Update()
        {
            Close();
            text.Text = GetText(target); measuredWidth = -1;
            bool follow = GetFollowPointer(target);
            tip.Content = null; surface.Child = null;
            if (follow) surface.Child = text; else tip.Content = text;
            ToolTipService.SetToolTip(target, follow || string.IsNullOrWhiteSpace(text.Text) ? null : tip);
        }
        public void Open(Point point)
        {
            if (!target.IsLoaded || string.IsNullOrWhiteSpace(GetText(target))) return;
            if (GetFollowPointer(target))
            {
                // Hovering across many chart parts reopens tips constantly; only redo work that changed.
                var theme = target.ActualTheme;
                if (paintedTheme != theme)
                {
                    surface.RequestedTheme = theme;
                    surface.Background = Palette.Get("TipSurfaceBrush", theme);
                    surface.BorderBrush = Palette.Get("TipStrokeBrush", theme);
                    text.Foreground = Palette.Get("TipTextBrush", theme);
                    paintedTheme = theme; measuredWidth = -1;
                }
                if (!ReferenceEquals(popup.XamlRoot, target.XamlRoot)) popup.XamlRoot = target.XamlRoot;
                if (!ReferenceEquals(popup.Child, surface)) popup.Child = surface;
                double maxWidth = Math.Max(1, Math.Min(350, target.XamlRoot.Size.Width - 16));
                if (maxWidth != measuredWidth) { surface.MaxWidth = maxWidth; surface.Measure(new Size(maxWidth, double.PositiveInfinity)); measuredWidth = maxWidth; }
                Position(point);
                if (!popup.IsOpen)
                {
                    for (DependencyObject? ancestor = target; ancestor != null; ancestor = VisualTreeHelper.GetParent(ancestor))
                        if (ancestor is ScrollViewer scroll) { scroll.ViewChanging += Scrolled; scrollOwners.Add(scroll); }
                    openRoot = target.XamlRoot; openRoot.Changed += RootChanged;
                    popup.IsOpen = true;
                }
                return;
            }
            tip.RequestedTheme = target.ActualTheme;
            tip.IsOpen = true;
        }
        void Position(Point point)
        {
            var viewport = target.XamlRoot.Size;
            var size = surface.DesiredSize;
            double x = point.X + 14, y = point.Y + 18;
            if (x + size.Width > viewport.Width - 8) x = point.X - size.Width - 14;
            if (y + size.Height > viewport.Height - 8) y = point.Y - size.Height - 12;
            popup.HorizontalOffset = Math.Clamp(x, 8, Math.Max(8, viewport.Width - size.Width - 8));
            popup.VerticalOffset = Math.Clamp(y, 8, Math.Max(8, viewport.Height - size.Height - 8));
        }
        void QueuePosition(Point point)
        {
            pendingPoint = point;
            if (positionQueued) return;
            positionQueued = true; CompositionTarget.Rendering += ApplyPosition;
        }
        void ApplyPosition(object? sender, object e)
        {
            CompositionTarget.Rendering -= ApplyPosition; positionQueued = false;
            if (popup.IsOpen) Position(pendingPoint);
        }
        void Scrolled(object? sender, ScrollViewerViewChangingEventArgs e) => Close();
        void RootChanged(XamlRoot sender, XamlRootChangedEventArgs e) => Close();
        public void Close()
        {
            tip.IsOpen = false; popup.IsOpen = false;
            if (positionQueued) { CompositionTarget.Rendering -= ApplyPosition; positionQueued = false; }
            foreach (var scroll in scrollOwners) scroll.ViewChanging -= Scrolled;
            scrollOwners.Clear();
            if (openRoot != null) { openRoot.Changed -= RootChanged; openRoot = null; }
        }
    }
}

