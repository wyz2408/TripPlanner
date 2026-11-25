using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Trip.App.ViewModels;
namespace Trip.App.Views;
public sealed class BudgetChart : FrameworkElement
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(IEnumerable<BudgetGroup>), typeof(BudgetChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, Changed));
    public IEnumerable<BudgetGroup>? Data { get => (IEnumerable<BudgetGroup>?)GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(nameof(Mode), typeof(string), typeof(BudgetChart), new FrameworkPropertyMetadata("Days", FrameworkPropertyMetadataOptions.AffectsRender));
    public string Mode { get => (string)GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    readonly List<(Rect Area, BudgetGroup Group)> hits = [];
    static void Changed(DependencyObject o, DependencyPropertyChangedEventArgs e) { var chart = (BudgetChart)o; if (e.OldValue is INotifyCollectionChanged old) old.CollectionChanged -= chart.CollectionChanged; if (e.NewValue is INotifyCollectionChanged next) next.CollectionChanged += chart.CollectionChanged; }
    void CollectionChanged(object? s, NotifyCollectionChangedEventArgs e) => InvalidateVisual();
    public BudgetChart() { MouseMove += (_, e) => { var p = e.GetPosition(this); var hit = hits.FirstOrDefault(h => h.Area.Contains(p)); ToolTip = hit.Group == null ? null : $"{hit.Group.Label}\n{(hit.Group.Total == null ? "汇率待填写" : $"人民币 {hit.Group.Total:N2}")}\n{hit.Group.Original}"; }; }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc); hits.Clear(); var rows = Data?.ToList() ?? []; var ink = (Brush)FindResource("Muted"); void Text(string text, double x, double y, double size = 12) => dc.DrawText(new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), size, ink, VisualTreeHelper.GetDpi(this).PixelsPerDip), new Point(x, y));
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); if (rows.Count == 0) { Text("暂无费用", 20, 90); return; }
        if (rows.Any(r => r.Total == null)) { Text("补全汇率后显示图表", 20, 90); return; }
        var max = (double)Math.Max(1, rows.Max(r => r.Total ?? 0)); double width = Math.Max(1, ActualWidth - 75), height = ActualHeight - 55;
        if (Mode == "Categories")
        {
            var total = (double)rows.Sum(r => r.Total ?? 0); if (total <= 0) { Text("添加行程金额后显示分类占比", 20, 90); return; }
            double left = 0; foreach (var r in rows) { double w = (double)(r.Total ?? 0) / total * width; var rect = new Rect(30 + left, 55, w, 50); dc.DrawRectangle((Brush)new BrushConverter().ConvertFromString(r.Color)!, null, rect); hits.Add((rect, r)); left += w; }
            double y = 127; for (int i = 0; i < rows.Count; i++) { var r = rows[i]; double x = 30 + (i % 3) * width / 3; double yy = y + (i / 3) * 40; Text($"{r.Label}  {(double)(r.Total ?? 0) / total:P1}", x, yy); Text($"¥ {r.Total:N2}", x, yy + 18, 11); }
            return;
        }
        for (int i = 0; i <= 4; i++) { double y = 10 + i * height / 4; dc.DrawLine(new Pen((Brush)FindResource("Line"), 1), new Point(60, y), new Point(ActualWidth - 10, y)); Text((max * (4 - i) / 4).ToString("N0"), 0, y - 7, 11); }
        double step = width / rows.Count; for (int i = 0; i < rows.Count; i++) { var r = rows[i]; double h = (double)(r.Total ?? 0) / max * height; double w = Math.Max(.5, Math.Min(34, step * .65)); double x = 65 + i * step + (step - w) / 2; dc.DrawRoundedRectangle((Brush)new BrushConverter().ConvertFromString(r.Color)!, null, new Rect(x, 10 + height - h, w, Math.Max(1, h)), Math.Min(3, w / 3), 3); hits.Add((new Rect(65 + i * step, 0, step, ActualHeight), r)); if (i % Math.Max(1, (int)Math.Ceiling(rows.Count / 12d)) == 0) Text(r.Label.Length >= 10 ? r.Label.Substring(5, 5) : r.Label, x - 6, 20 + height, 10); }
    }
}
