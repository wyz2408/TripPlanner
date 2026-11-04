using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Trip.WinUI.Views;

// One even-odd path keeps a rounded, clickable hole and intercepts shaded input.
public sealed class TutorialSpotlight : Canvas
{
    readonly Microsoft.UI.Xaml.Shapes.Path shade = new() { Fill = Palette.Get("TutorialShadeBrush", ElementTheme.Light) };
    readonly Border ring = new() { IsHitTestVisible = false, BorderBrush = Palette.Get("TutorialHighlightBrush", ElementTheme.Light), BorderThickness = new Thickness(2) };
    readonly Polygon pointer = new() { IsHitTestVisible = false, Fill = Palette.Get("TutorialHighlightBrush", ElementTheme.Light) };
    public TutorialSpotlight() { Children.Add(shade); Children.Add(ring); Children.Add(pointer); }
    // Without the shade the canvas itself must not take input either, so the window stays fully usable.
    public void SetBlocking(bool blocking) { shade.Visibility = blocking ? Visibility.Visible : Visibility.Collapsed; IsHitTestVisible = blocking; }
    public void Place(Rect target, double width, double height, double radius, bool blocking = true)
    {
        Visibility = Visibility.Visible; SetBlocking(blocking);
        double r = Math.Min(radius, Math.Min(target.Width, target.Height) / 2);
        var geometry = new PathGeometry { FillRule = FillRule.EvenOdd };
        var outer = new PathFigure { StartPoint = new Point(0, 0), IsClosed = true };
        foreach (var point in new[] { new Point(width, 0), new Point(width, height), new Point(0, height) }) outer.Segments.Add(new LineSegment { Point = point });
        geometry.Figures.Add(outer);
        var hole = new PathFigure { StartPoint = new Point(target.Left + r, target.Top), IsClosed = true };
        void Line(double x, double y) => hole.Segments.Add(new LineSegment { Point = new Point(x, y) });
        void Arc(double x, double y) => hole.Segments.Add(new ArcSegment { Point = new Point(x, y), Size = new Size(r, r), SweepDirection = SweepDirection.Clockwise });
        Line(target.Right-r,target.Top); Arc(target.Right,target.Top+r);
        Line(target.Right,target.Bottom-r); Arc(target.Right-r,target.Bottom);
        Line(target.Left+r,target.Bottom); Arc(target.Left,target.Bottom-r);
        Line(target.Left,target.Top+r); Arc(target.Left+r,target.Top);
        geometry.Figures.Add(hole); shade.Data = geometry;
        SetLeft(ring, target.Left); SetTop(ring, target.Top); ring.Width = target.Width; ring.Height = target.Height; ring.CornerRadius = new CornerRadius(r);
        pointer.Points = target.Right + 410 <= width - 16
            ? new PointCollection { new(target.Right + 3, target.Top + target.Height / 2), new(target.Right + 16, target.Top + target.Height / 2 - 8), new(target.Right + 16, target.Top + target.Height / 2 + 8) }
            : new PointCollection { new(target.Left + target.Width / 2, target.Bottom + 3), new(target.Left + target.Width / 2 - 8, target.Bottom + 16), new(target.Left + target.Width / 2 + 8, target.Bottom + 16) };
    }
}
