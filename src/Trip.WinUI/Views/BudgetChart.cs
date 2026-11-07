using System.Collections.Specialized;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Trip.App.ViewModels;
using Windows.Foundation;

namespace Trip.WinUI.Views;
public sealed class BudgetChart : Canvas
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(object), typeof(BudgetChart), new PropertyMetadata(null, Changed));
    public object? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public string Mode { get; set; } = "Days";
    public BudgetChart() { SizeChanged += (_, _) => QueueDraw(); ActualThemeChanged += (_, _) => QueueDraw(); Loaded += (_,_) => QueueDraw(); }
    static void Changed(DependencyObject o, DependencyPropertyChangedEventArgs e) { var chart = (BudgetChart)o; if (e.OldValue is INotifyCollectionChanged old) old.CollectionChanged -= chart.Changed; if (e.NewValue is INotifyCollectionChanged next) next.CollectionChanged += chart.Changed; chart.QueueDraw(); }
    bool pendingDraw;
    const double MessageHeight = 180;
    (double Width, double Height, ElementTheme Theme, string Mode)? renderedSurface;
    BudgetGroup[] renderedRows = [];
    // Entrance targets recorded by the last draw.
    readonly List<(Microsoft.UI.Xaml.Shapes.Path Path, ArcSegment Arc, double Start, double Sweep, double Radius, Point Center)> sectors = [];
    readonly List<UIElement[]> legend = [];
    readonly List<Rectangle> bars = [];
    (TextBlock Text, double Total)? centreTotal;
    bool entranceQueued; int entranceTicket;
    public bool EntrancePlaying { get; private set; }
    void Changed(object? sender, NotifyCollectionChangedEventArgs e)
    { QueueDraw(); }
    void QueueDraw()
    {
        if (pendingDraw) return;
        pendingDraw = true;
        DispatcherQueue.TryEnqueue(() => { pendingDraw = false; Draw(); });
    }
    void AttachHover(FrameworkElement element, BudgetGroup row)
    {
        element.IsHitTestVisible = true;
        string original = string.IsNullOrWhiteSpace(row.Original) ? "暂无费用" : row.Original;
        string text = $"{row.Label}\n{original}";
        AutomationProperties.SetName(element, text);
        InstantTip.SetFollowPointer(element, true);
        InstantTip.SetText(element, text);
        element.PointerEntered += (_, _) => element.Opacity = .84;
        element.PointerExited += (_, _) => element.Opacity = 1;
    }
    Brush Ink = new SolidColorBrush(Colors.Gray);
    static readonly Brush Clear = new SolidColorBrush(Colors.Transparent);
    static Brush Color(string hex) => new SolidColorBrush(Windows.UI.Color.FromArgb(255, System.Convert.ToByte(hex.Substring(1, 2), 16), System.Convert.ToByte(hex.Substring(3, 2), 16), System.Convert.ToByte(hex.Substring(5, 2), 16)));
    TextBlock Label(string text, double x, double y, double size = 12, double centeredWidth = 0)
    {
        var t = new TextBlock { Text = text, FontSize = size, Foreground = Ink, IsHitTestVisible = false };
        if (centeredWidth > 0) { t.Width = centeredWidth; t.TextAlignment = TextAlignment.Center; t.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold; }
        SetLeft(t, x); SetTop(t, y); Children.Add(t); return t;
    }
    // Plays the load animation the next time the chart draws (each time the budget page opens), in the
    // HTML version's motion language: curve cubic-bezier(.22,1,.36,1), bars growing from the baseline
    // (scale .2 to 1, opacity .5 to 1, 350 ms), plus a clockwise ring sweep with a counting total.
    public void PlayEntrance()
    {
        if (!Motion.Enabled) return;
        entranceQueued = true; renderedSurface = null; QueueDraw();
    }
    void Draw()
    {
        DrawChart();
        if (entranceQueued && ActualWidth >= 10) { entranceQueued = false; StartEntrance(); }
    }
    void DrawChart()
    {
        if (ActualWidth < 10) return;
        var rows = (Data as IEnumerable<BudgetGroup>)?.ToList() ?? [];
        // The category chart sets its own height from its rows, so that height must not count as a resize.
        var surface = (ActualWidth, Mode == "Categories" ? 0 : ActualHeight, ActualTheme, Mode);
        if (renderedSurface == surface && renderedRows.SequenceEqual(rows)) return;
        renderedSurface = surface;
        renderedRows = rows.ToArray();
        // A redraw replaces every element, so stop an entrance that is still running.
        entranceTicket++; EntrancePlaying = false;
        Children.Clear(); sectors.Clear(); legend.Clear(); bars.Clear(); centreTotal = null;
        Ink = Palette.Get("ChartInkBrush", this);
        var hover = Palette.Get("ChartHoverBrush", this);
        if (rows.Count == 0) { if (Mode == "Categories") Height = MessageHeight; Label("暂无费用", 20, 80); return; }
        if (rows.Any(r => r.Total == null)) { if (Mode == "Categories") Height = MessageHeight; Label("补全汇率后显示图表", 20, 80); return; }
        double width = ActualWidth, height = ActualHeight;

        if (Mode == "Categories")
        {
            double total = (double)rows.Sum(x => x.Total ?? 0); if (total <= 0) { Height = MessageHeight; Label("添加行程金额后显示费用占比", 20, 80); return; }
            // Ring centred on top, legend rows underneath; the chart grows to fit its rows instead of a fixed height.
            const double ring = 25, row = 32;
            double radius = Math.Clamp(width * .2, 56, 86), cx = width / 2, cy = radius + ring / 2 + 4, angle = -Math.PI / 2;
            foreach (var r in rows.Where(r => r.Total > 0)) { double sweep = (double)r.Total! / total * 2 * Math.PI; double end = angle + Math.Min(sweep, 2 * Math.PI - .0001); var path = new Microsoft.UI.Xaml.Shapes.Path { Stroke = Color(r.Color), StrokeThickness = ring }; var geometry = new PathGeometry(); var figure = new PathFigure { StartPoint = new Point(cx + radius * Math.Cos(angle), cy + radius * Math.Sin(angle)), IsClosed = false }; var arc = new ArcSegment { Point = new Point(cx + radius * Math.Cos(end), cy + radius * Math.Sin(end)), Size = new Size(radius, radius), SweepDirection = SweepDirection.Clockwise, IsLargeArc = sweep > Math.PI }; figure.Segments.Add(arc); geometry.Figures.Add(figure); path.Data = geometry; AttachHover(path, r); Children.Add(path); sectors.Add((path, arc, angle, end - angle, radius, new Point(cx, cy))); angle += sweep; }
            Label("合计 · 人民币", cx - radius + 12, cy - 24, 10, (radius - 12) * 2); centreTotal = (Label("¥ " + total.ToString("N0"), cx - radius + 10, cy - 3, 14, (radius - 10) * 2), total);
            double top = cy + radius + ring / 2 + 20;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; double y = top + i * row;
                var dot = new Ellipse { Width = 8, Height = 8, Fill = Color(r.Color) }; SetLeft(dot, 8); SetTop(dot, y + 12); Children.Add(dot);
                var name = Label(r.Label, 24, y + 6);
                var amount = Label($"RMB {r.Total:N2}", width - 168, y + 6); amount.Width = 160; amount.TextAlignment = TextAlignment.Right;
                legend.Add([dot, name, amount]);
                var legendHit = new Rectangle { Width = Math.Max(1, width), Height = row, Fill = Clear }; SetTop(legendHit, y);
                AttachHover(legendHit, r); Children.Add(legendHit);
            }
            Height = top + rows.Count * row;
            return;
        }
        double plotWidth = Math.Max(1, width - 65), plotHeight = height - 45, max = Math.Max(1, (double)rows.Max(r => r.Total ?? 0)), step = plotWidth / rows.Count; for (int i = 0; i <= 4; i++) { double y = 8 + plotHeight * i / 4; var line = new Line { X1 = 53, X2 = width - 6, Y1 = y, Y2 = y, Stroke = Ink, Opacity = .15 }; Children.Add(line); Label((max * (4 - i) / 4).ToString("N0"), 0, y - 6, 10); }
        for (int i = 0; i < rows.Count; i++) { var r = rows[i]; double h = (double)(r.Total ?? 0) / max * plotHeight, w = Math.Max(.5, Math.Min(34, step * .65)); var hit = new Rectangle { Width = Math.Max(1, step), Height = plotHeight, Fill = Clear };
            SetLeft(hit, 59 + step * i); SetTop(hit, 8);
            InstantTip.SetText(hit, $"{r.Label}\n{(string.IsNullOrWhiteSpace(r.Original) ? "暂无费用" : r.Original)}");
            AutomationProperties.SetName(hit, $"{r.Label} {r.Original}");
            hit.PointerEntered += (_, _) => hit.Fill = hover;
            hit.PointerExited += (_, _) => hit.Fill = Clear;
            Children.Add(hit);
            var bar = new Rectangle { Width = w, Height = Math.Max(1, h), RadiusX = Math.Min(3, w / 3), RadiusY = 3, Fill = Color(r.Color), IsHitTestVisible = false }; SetLeft(bar, 59 + step * i + (step - w) / 2); SetTop(bar, 8 + plotHeight - h); Children.Add(bar); bars.Add(bar); if (i % Math.Max(1, (int)Math.Ceiling(rows.Count / 12d)) == 0) Label(r.Label.Substring(5, 5), 54 + step * i, plotHeight + 18, 10); }
    }

    void StartEntrance()
    {
        int ticket = ++entranceTicket;
        var compositor = ElementCompositionPreview.GetElementVisual(this).Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(.22f, 1), new Vector2(.36f, 1));
        TimeSpan Ms(double value) => TimeSpan.FromMilliseconds(value);
        ScalarKeyFrameAnimation Fade(float from, double duration, double delay)
        {
            var a = compositor.CreateScalarKeyFrameAnimation(); a.InsertKeyFrame(0, from); a.InsertKeyFrame(1, 1, ease);
            a.Duration = Ms(duration); a.DelayTime = Ms(delay); a.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay; return a;
        }
        // Daily bars grow from the baseline, left to right.
        for (int i = 0; i < bars.Count; i++)
        {
            var bar = bars[i]; var visual = ElementCompositionPreview.GetElementVisual(bar); double delay = Math.Min(i * 18, 240);
            visual.CenterPoint = new Vector3((float)bar.Width / 2, (float)bar.Height, 0);
            var grow = compositor.CreateVector3KeyFrameAnimation(); grow.InsertKeyFrame(0, new Vector3(1, .2f, 1)); grow.InsertKeyFrame(1, Vector3.One, ease);
            grow.Duration = Ms(350); grow.DelayTime = Ms(delay); grow.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            visual.StartAnimation("Scale", grow); visual.StartAnimation("Opacity", Fade(.5f, 350, delay));
        }
        // Legend rows rise 6 px into place one after another, like modules entering the timeline.
        for (int i = 0; i < legend.Count; i++)
            foreach (var element in legend[i])
            {
                ElementCompositionPreview.SetIsTranslationEnabled(element, true);
                var visual = ElementCompositionPreview.GetElementVisual(element); double delay = 120 + Math.Min(i * 40, 280);
                var rise = compositor.CreateVector3KeyFrameAnimation(); rise.InsertKeyFrame(0, new Vector3(0, 6, 0)); rise.InsertKeyFrame(1, Vector3.Zero, ease);
                rise.Duration = Ms(300); rise.DelayTime = Ms(delay); rise.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
                visual.StartAnimation("Translation", rise); visual.StartAnimation("Opacity", Fade(0, 300, delay));
            }
        if (sectors.Count == 0) return;
        // The ring sweeps clockwise from the top while the centre total counts up. Arc geometry is
        // updated per frame (a handful of paths); everything else runs on the compositor.
        // The clock starts on the first rendered frame, so a slow first layout of the page cannot skip the sweep.
        System.Diagnostics.Stopwatch? clock = null; EntrancePlaying = true; Reveal(0);
        EventHandler<object>? tick = null;
        tick = (_, _) =>
        {
            if (ticket != entranceTicket) { CompositionTarget.Rendering -= tick; return; }
            clock ??= System.Diagnostics.Stopwatch.StartNew();
            double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / 650);
            Reveal(Bezier(t, .22, 1, .36, 1));
            if (t >= 1) { CompositionTarget.Rendering -= tick; EntrancePlaying = false; }
        };
        CompositionTarget.Rendering += tick;
    }
    void Reveal(double progress)
    {
        double shown = progress * 2 * Math.PI, origin = -Math.PI / 2;
        foreach (var (path, arc, start, sweep, radius, centre) in sectors)
        {
            double visible = Math.Clamp(shown - (start - origin), 0, sweep);
            path.Visibility = visible <= 0 ? Visibility.Collapsed : Visibility.Visible; if (visible <= 0) continue;
            double end = start + visible;
            arc.Point = new Point(centre.X + radius * Math.Cos(end), centre.Y + radius * Math.Sin(end)); arc.IsLargeArc = visible > Math.PI;
        }
        if (centreTotal is { } c) c.Text.Text = "¥ " + (progress >= 1 ? c.Total : Math.Round(c.Total * progress)).ToString("N0");
    }
    // CSS-style cubic-bezier easing: solve x(s) = t for s by Newton steps, then return y(s).
    static double Bezier(double t, double x1, double y1, double x2, double y2)
    {
        static double Curve(double s, double a, double b) => 3 * a * s * (1 - s) * (1 - s) + 3 * b * s * s * (1 - s) + s * s * s;
        static double Slope(double s, double a, double b) => 3 * a * (1 - s) * (1 - s) + 6 * (b - a) * s * (1 - s) + 3 * (1 - b) * s * s;
        double u = t;
        for (int i = 0; i < 8; i++) { double d = Slope(u, x1, x2); if (Math.Abs(d) < 1e-6) break; u = Math.Clamp(u - (Curve(u, x1, x2) - t) / d, 0, 1); }
        return Curve(u, y1, y2);
    }
}
