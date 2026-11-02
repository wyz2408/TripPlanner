using System.Windows;
using System.Windows.Controls;
using Trip.App.ViewModels;
namespace Trip.App.Views;
public sealed class ResponsiveFormPanel : Panel
{
    const double Gap = 16;
    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 640 : available.Width; bool two = width >= 560; double y = 0, rowHeight = 0, x = 0;
        foreach (UIElement child in InternalChildren) { bool full = (child as FrameworkElement)?.DataContext is Field { Kind: "Multiline" }; double w = two && !full ? (width - Gap) / 2 : width; if (x > 0 && (full || x + w > width + .1)) { y += rowHeight; x = 0; rowHeight = 0; } child.Measure(new Size(w, double.PositiveInfinity)); rowHeight = Math.Max(rowHeight, child.DesiredSize.Height); x += w + Gap; }
        return new Size(width, y + rowHeight);
    }
    protected override Size ArrangeOverride(Size final)
    {
        bool two = final.Width >= 560; double y = 0, rowHeight = 0, x = 0; foreach (UIElement child in InternalChildren) { bool full = (child as FrameworkElement)?.DataContext is Field { Kind: "Multiline" }; double w = two && !full ? (final.Width - Gap) / 2 : final.Width; if (x > 0 && (full || x + w > final.Width + .1)) { y += rowHeight; x = 0; rowHeight = 0; } child.Arrange(new Rect(x, y, w, child.DesiredSize.Height)); rowHeight = Math.Max(rowHeight, child.DesiredSize.Height); x += w + Gap; }
        return final;
    }
}
