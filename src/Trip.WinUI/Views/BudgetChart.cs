using System.Collections.Specialized;
using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Trip.App.ViewModels;
using Windows.Foundation;

namespace Trip.WinUI.Views;

// Elements are created only when the data, theme or mode change. A resize (window, sidebar animation)
// only re-places the existing elements, so it costs no element creation or text measuring per frame.
public sealed class BudgetChart : Canvas
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(object), typeof(BudgetChart), new PropertyMetadata(null, Changed));
    public object? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public string Mode { get; set; } = "Days";
    public BudgetChart() { SizeChanged += (_, _) => QueueDraw(); ActualThemeChanged += (_, _) => QueueDraw(); Loaded += (_, _) => QueueDraw(); }
    static void Changed(DependencyObject o, DependencyPropertyChangedEventArgs e) { var chart = (BudgetChart)o; if (e.OldValue is INotifyCollectionChanged old) old.CollectionChanged -= chart.Changed; if (e.NewValue is INotifyCollectionChanged next) next.CollectionChanged += chart.Changed; chart.QueueDraw(); }
    void Changed(object? sender, NotifyCollectionChangedEventArgs e) => QueueDraw();

    const double MessageHeight = 180, Ring = 25, LegendRow = 32;
    bool pendingDraw;
    (ElementTheme Theme, string Mode)? builtFor;
    BudgetGroup[] builtRows = [];
    (double Width, double Height)? placedAt;
    readonly List<Action<double, double>> placers = [];
    // Entrance targets.
    readonly List<(Microsoft.UI.Xaml.Shapes.Path Path, PathFigure Figure, ArcSegment Arc, double Start, double Sweep)> sectors = [];
    readonly List<UIElement[]> legend = [];
    readonly List<Rectangle> bars = [];
    (TextBlock Text, double Total)? centreTotal;
    double radius, cx, cy, reveal = 1;
    bool entranceQueued; int entranceTicket;
    public bool EntrancePlaying { get; private set; }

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
    TextBlock Label(string text, double size = 12, bool centered = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, Foreground = Ink, IsHitTestVisible = false };
        if (centered) { t.TextAlignment = TextAlignment.Center; t.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold; }
        Children.Add(t); return t;
    }
    void Place(UIElement element, Func<double, double, (double X, double Y)> at) => placers.Add((w, h) => { var (x, y) = at(w, h); SetLeft(element, x); SetTop(element, y); });

    // Plays the load animation the next time the chart draws (each time the budget page opens).
    public void PlayEntrance()
    {
        if (!Motion.Enabled) return;
        entranceQueued = true; QueueDraw();
    }
    void Draw()
    {
        if (ActualWidth < 10) return;
        var rows = (Data as IEnumerable<BudgetGroup>)?.ToList() ?? [];
        if (builtFor != (ActualTheme, Mode) || !builtRows.SequenceEqual(rows)) Build(rows);
        // The category chart sets its own height from its rows, so only its width counts as a resize.
        var size = (ActualWidth, Mode == "Categories" ? 0 : ActualHeight);
        if (placedAt != size) { placedAt = size; foreach (var place in placers) place(ActualWidth, ActualHeight); }
        if (entranceQueued) { entranceQueued = false; StartEntrance(); }
    }

    void Build(List<BudgetGroup> rows)
    {
        builtFor = (ActualTheme, Mode); builtRows = rows.ToArray(); placedAt = null;
        // New elements replace the old ones, so an entrance still running on them stops.
        entranceTicket++; EntrancePlaying = false; reveal = 1;
        Children.Clear(); placers.Clear(); sectors.Clear(); legend.Clear(); bars.Clear(); centreTotal = null;
        Ink = Palette.Get("ChartInkBrush", this);
        void Message(string text) { if (Mode == "Categories") Height = MessageHeight; var label = Label(text); SetLeft(label, 20); SetTop(label, 80); }
        if (rows.Count == 0) { Message("暂无费用"); return; }
        if (rows.Any(r => r.Total == null)) { Message("补全汇率后显示图表"); return; }
        if (Mode == "Categories") BuildCategories(rows); else BuildDays(rows);
    }

    // Ring centred on top, legend rows underneath; the chart grows to fit its rows.
    void BuildCategories(List<BudgetGroup> rows)
    {
        double total = (double)rows.Sum(x => x.Total ?? 0);
        if (total <= 0) { Height = MessageHeight; var label = Label("添加行程金额后显示费用占比"); SetLeft(label, 20); SetTop(label, 80); return; }
        double angle = -Math.PI / 2;
        foreach (var r in rows.Where(r => r.Total > 0))
        {
            double sweep = Math.Min((double)r.Total! / total * 2 * Math.PI, 2 * Math.PI - .0001);
            var arc = new ArcSegment { SweepDirection = SweepDirection.Clockwise };
            var figure = new PathFigure { IsClosed = false }; figure.Segments.Add(arc);
            var geometry = new PathGeometry(); geometry.Figures.Add(figure);
            var path = new Microsoft.UI.Xaml.Shapes.Path { Stroke = Color(r.Color), StrokeThickness = Ring, Data = geometry };
            AttachHover(path, r); Children.Add(path); sectors.Add((path, figure, arc, angle, sweep));
            angle += (double)r.Total! / total * 2 * Math.PI;
        }
        var caption = Label("合计 · 人民币", 10, true); var amount = Label("¥ " + total.ToString("N0"), 14, true); centreTotal = (amount, total);
        placers.Add((w, _) =>
        {
            radius = Math.Clamp(w * .2, 56, 86); cx = w / 2; cy = radius + Ring / 2 + 4;
            caption.Width = (radius - 12) * 2; SetLeft(caption, cx - radius + 12); SetTop(caption, cy - 24);
            amount.Width = (radius - 10) * 2; SetLeft(amount, cx - radius + 10); SetTop(amount, cy - 3);
            Reveal(reveal);
            Height = Top() + rows.Count * LegendRow;
        });
        double Top() => cy + radius + Ring / 2 + 20;
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i]; int index = i;
            var dot = new Ellipse { Width = 8, Height = 8, Fill = Color(r.Color) }; Children.Add(dot);
            var name = Label(r.Label);
            var value = Label($"RMB {r.Total:N2}"); value.Width = 160; value.TextAlignment = TextAlignment.Right;
            var hit = new Rectangle { Height = LegendRow, Fill = Clear }; AttachHover(hit, r); Children.Add(hit);
            legend.Add([dot, name, value]);
            placers.Add((w, _) =>
            {
                double y = Top() + index * LegendRow;
                SetLeft(dot, 8); SetTop(dot, y + 12); SetLeft(name, 24); SetTop(name, y + 6); SetLeft(value, w - 168); SetTop(value, y + 6);
                hit.Width = Math.Max(1, w); SetTop(hit, y);
            });
        }
    }

    void BuildDays(List<BudgetGroup> rows)
    {
        var hover = Palette.Get("ChartHoverBrush", this);
        double max = Math.Max(1, (double)rows.Max(r => r.Total ?? 0));
        static double PlotHeight(double h) => h - 45;
        for (int i = 0; i <= 4; i++)
        {
            int line = i; var rule = new Line { X1 = 53, Stroke = Ink, Opacity = .15 }; Children.Add(rule);
            var tick = Label((max * (4 - i) / 4).ToString("N0"), 10);
            placers.Add((w, h) => { double y = 8 + PlotHeight(h) * line / 4; rule.X2 = w - 6; rule.Y1 = rule.Y2 = y; SetLeft(tick, 0); SetTop(tick, y - 6); });
        }
        int labelEvery = Math.Max(1, (int)Math.Ceiling(rows.Count / 12d));
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i]; int index = i; double share = (double)(r.Total ?? 0) / max;
            var hit = new Rectangle { Fill = Clear };
            InstantTip.SetText(hit, $"{r.Label}\n{(string.IsNullOrWhiteSpace(r.Original) ? "暂无费用" : r.Original)}");
            AutomationProperties.SetName(hit, $"{r.Label} {r.Original}");
            hit.PointerEntered += (_, _) => hit.Fill = hover; hit.PointerExited += (_, _) => hit.Fill = Clear;
            Children.Add(hit);
            var bar = new Rectangle { RadiusY = 3, Fill = Color(r.Color), IsHitTestVisible = false }; Children.Add(bar); bars.Add(bar);
            var date = index % labelEvery == 0 ? Label(r.Label.Substring(5, 5), 10) : null;
            placers.Add((w, h) =>
            {
                double plot = PlotHeight(h), step = Math.Max(1, w - 65) / rows.Count, width = Math.Max(.5, Math.Min(34, step * .65)), height = Math.Max(1, share * plot);
                hit.Width = Math.Max(1, step); hit.Height = plot; SetLeft(hit, 59 + step * index); SetTop(hit, 8);
                bar.Width = width; bar.Height = height; bar.RadiusX = Math.Min(3, width / 3); SetLeft(bar, 59 + step * index + (step - width) / 2); SetTop(bar, 8 + plot - height);
                if (date != null) { SetLeft(date, 54 + step * index); SetTop(date, plot + 18); }
            });
        }
    }

    // Arc geometry for the current reveal (1 = whole ring), from the current centre and radius. All segments
    // grow together, each from its own start angle to its own end.
    void Reveal(double progress)
    {
        reveal = progress;
        foreach (var (path, figure, arc, start, sweep) in sectors)
        {
            double visible = sweep * Math.Clamp(progress, 0, 1);
            path.Visibility = visible <= 0 ? Visibility.Collapsed : Visibility.Visible; if (visible <= 0) continue;
            double end = start + visible;
            figure.StartPoint = new Point(cx + radius * Math.Cos(start), cy + radius * Math.Sin(start));
            arc.Point = new Point(cx + radius * Math.Cos(end), cy + radius * Math.Sin(end)); arc.Size = new Size(radius, radius); arc.IsLargeArc = visible > Math.PI;
        }
        if (centreTotal is { } c) c.Text.Text = "¥ " + (progress >= 1 ? c.Total : Math.Round(c.Total * progress)).ToString("N0");
    }

    // Load animation, quick and with acceleration, as in lively dashboards: growth uses an accelerate-then-settle
    // curve (slow start, fast middle, soft landing) rather than a flat ease-out, and the ring springs in from 85%
    // with a slight overshoot while every segment grows from its own start at once and the total counts up.
    // Daily bars rise from the baseline left to right on the same curve (uncovered by an inset clip, so their
    // rounded tops are never stretched); legend rows rise in with a small overshoot. Everything is hidden in the
    // frame it is drawn and starts just after the first rendered frame, so a slow first layout cannot eat into it.
    const double Lead = 40, GrowMs = 520, BarMs = 480, LegendMs = 300;
    static readonly (double X1, double Y1, double X2, double Y2) Grow = (.6, 0, .2, 1);
    void StartEntrance()
    {
        int ticket = ++entranceTicket;
        var compositor = ElementCompositionPreview.GetElementVisual(this).Compositor;
        var clips = new List<(Visual Visual, InsetClip Clip, float Height)>();
        foreach (var bar in bars)
        {
            var visual = ElementCompositionPreview.GetElementVisual(bar); var clip = compositor.CreateInsetClip(0, (float)bar.Height, 0, 0);
            visual.Clip = clip; clips.Add((visual, clip, (float)bar.Height));
        }
        var rising = legend.SelectMany(row => row).Select(e => { ElementCompositionPreview.SetIsTranslationEnabled(e, true); var v = ElementCompositionPreview.GetElementVisual(e); v.Opacity = 0; return v; }).ToList();
        // Ring segments are drawn in chart coordinates, so the ring centre is their common scale centre.
        var rings = sectors.Select(s => { var v = ElementCompositionPreview.GetElementVisual(s.Path); v.CenterPoint = new Vector3((float)cx, (float)cy, 0); v.Scale = new Vector3(.85f, .85f, 1); return v; }).ToList();
        if (sectors.Count > 0) Reveal(0);
        EntrancePlaying = true;
        System.Diagnostics.Stopwatch? clock = null;
        EventHandler<object>? tick = null;
        tick = (_, _) =>
        {
            if (ticket != entranceTicket) { CompositionTarget.Rendering -= tick; return; }
            if (clock == null)
            {
                clock = System.Diagnostics.Stopwatch.StartNew();
                var grow = compositor.CreateCubicBezierEasingFunction(new Vector2((float)Grow.X1, (float)Grow.Y1), new Vector2((float)Grow.X2, (float)Grow.Y2));
                var settle = compositor.CreateCubicBezierEasingFunction(new Vector2(.34f, 1.56f), new Vector2(.64f, 1));
                var soft = compositor.CreateCubicBezierEasingFunction(new Vector2(.22f, 1), new Vector2(.36f, 1));
                TimeSpan Ms(double value) => TimeSpan.FromMilliseconds(value);
                foreach (var ring in rings)
                {
                    var spring = compositor.CreateSpringVector3Animation();
                    spring.InitialValue = new Vector3(.85f, .85f, 1); spring.FinalValue = Vector3.One;
                    spring.DampingRatio = .55f; spring.Period = Ms(55); spring.DelayTime = Ms(Lead); spring.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
                    ring.StartAnimation("Scale", spring);
                }
                for (int i = 0; i < clips.Count; i++)
                {
                    var rise = compositor.CreateScalarKeyFrameAnimation(); rise.InsertKeyFrame(0, clips[i].Height); rise.InsertKeyFrame(1, 0, grow);
                    rise.Duration = Ms(BarMs); rise.DelayTime = Ms(Lead + Math.Min(i * 25, 200)); rise.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
                    clips[i].Clip.StartAnimation("TopInset", rise);
                }
                for (int i = 0; i < rising.Count; i++)
                {
                    double delay = Lead + GrowMs * .35 + Math.Min(i / 3 * 40, 240);
                    var move = compositor.CreateVector3KeyFrameAnimation(); move.InsertKeyFrame(0, new Vector3(0, 10, 0)); move.InsertKeyFrame(1, Vector3.Zero, settle);
                    var fade = compositor.CreateScalarKeyFrameAnimation(); fade.InsertKeyFrame(0, 0); fade.InsertKeyFrame(1, 1, soft);
                    foreach (var a in new KeyFrameAnimation[] { move, fade }) { a.Duration = Ms(LegendMs); a.DelayTime = Ms(delay); a.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay; }
                    rising[i].StartAnimation("Translation", move); rising[i].StartAnimation("Opacity", fade);
                }
            }
            if (sectors.Count == 0) { CompositionTarget.Rendering -= tick; EntrancePlaying = false; return; }
            double t = Math.Clamp((clock.Elapsed.TotalMilliseconds - Lead) / GrowMs, 0, 1);
            Reveal(Motion.Ease(t, Grow.X1, Grow.Y1, Grow.X2, Grow.Y2));
            if (t >= 1) { CompositionTarget.Rendering -= tick; EntrancePlaying = false; }
        };
        CompositionTarget.Rendering += tick;
    }
}
