using System.Collections.Specialized;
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
    (double Width, double Height, ElementTheme Theme, string Mode)? renderedSurface;
    BudgetGroup[] renderedRows = [];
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
    void Draw()
    {
        if (ActualWidth < 10) return;
        var rows = (Data as IEnumerable<BudgetGroup>)?.ToList() ?? [];
        var surface = (ActualWidth, ActualHeight, ActualTheme, Mode);
        if (renderedSurface == surface && renderedRows.SequenceEqual(rows)) return;
        renderedSurface = surface;
        renderedRows = rows.ToArray();
        Children.Clear();
        Ink = Palette.Get("ChartInkBrush", this);
        var hover = Palette.Get("ChartHoverBrush", this);
        if (rows.Count == 0) { Label("暂无费用", 20, 80); return; }
        if (rows.Any(r => r.Total == null)) { Label("补全汇率后显示图表", 20, 80); return; }
        double width = ActualWidth, height = ActualHeight;

        if (Mode == "Categories")
        {
            double total = (double)rows.Sum(x => x.Total ?? 0); if (total <= 0) { Label("添加行程金额后显示费用占比", 20, 80); return; }
            double radius = Math.Clamp(width * .16, 34, 74), cx = radius + 14, cy = 105, angle = -Math.PI / 2; foreach (var r in rows.Where(r => r.Total > 0)) { double sweep = (double)r.Total! / total * 2 * Math.PI; double end = angle + Math.Min(sweep, 2 * Math.PI - .0001); var path = new Microsoft.UI.Xaml.Shapes.Path { Stroke = Color(r.Color), StrokeThickness = 25 }; var geometry = new PathGeometry(); var figure = new PathFigure { StartPoint = new Point(cx + radius * Math.Cos(angle), cy + radius * Math.Sin(angle)), IsClosed = false }; figure.Segments.Add(new ArcSegment { Point = new Point(cx + radius * Math.Cos(end), cy + radius * Math.Sin(end)), Size = new Size(radius, radius), SweepDirection = SweepDirection.Clockwise, IsLargeArc = sweep > Math.PI }); geometry.Figures.Add(figure); path.Data = geometry; AttachHover(path, r); Children.Add(path); angle += sweep; }
            Label("合计 · 人民币", cx - radius + 12, cy - 24, 10, (radius - 12) * 2); Label("¥ " + total.ToString("N0"), cx - radius + 10, cy - 3, 14, (radius - 10) * 2); for (int i = 0; i < rows.Count; i++) { var r = rows[i]; double y = 14 + i * 32; var dot = new Ellipse { Width = 8, Height = 8, Fill = Color(r.Color) }; SetLeft(dot, width * .47); SetTop(dot, y + 5); Children.Add(dot); Label($"{r.Label}", width * .47 + 15, y); Label($"RMB {r.Total:N2}", width - 108, y);
                var legendHit = new Rectangle { Width = Math.Max(1, width * .53), Height = 32, Fill = Clear };
                SetLeft(legendHit, width * .47 - 6); SetTop(legendHit, y - 6);
                AttachHover(legendHit, r); Children.Add(legendHit); }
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
            var bar = new Rectangle { Width = w, Height = Math.Max(1, h), RadiusX = Math.Min(3, w / 3), RadiusY = 3, Fill = Color(r.Color), IsHitTestVisible = false }; SetLeft(bar, 59 + step * i + (step - w) / 2); SetTop(bar, 8 + plotHeight - h); Children.Add(bar); if (i % Math.Max(1, (int)Math.Ceiling(rows.Count / 12d)) == 0) Label(r.Label.Substring(5, 5), 54 + step * i, plotHeight + 18, 10); }
    }
}
