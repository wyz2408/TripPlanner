using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;

namespace Trip.WinUI;

public sealed class ModuleColor : IValueConverter
{
    // Window resizes re-size every card each frame; reuse brushes instead of allocating per call.
    static readonly Dictionary<(string, bool, bool), Brush> Cache = [];
    public static Brush For(string? kind, bool stroke = false)
    {
        bool dark = App.Main?.RootElement.ActualTheme == ElementTheme.Dark;
        var key = (kind ?? "", stroke, dark && !stroke);
        if (!Cache.TryGetValue(key, out var brush)) Cache[key] = brush = Create(kind, stroke, dark);
        return brush;
    }
    public object Convert(object value, Type type, object parameter, string language) => For(value?.ToString(), parameter?.ToString() == "stroke");
    static Brush Create(string? kind, bool stroke, bool dark)
    {
        // HTML category palette, blended a little closer to white. Opaque
        // surfaces keep the drag preview from revealing text underneath it.
        var (fill, edge) = kind switch
        {
            "activity" => (0xF0F7F0, 0x6F9C79), "transport" => (0xEEF4FD, 0x769ACC),
            "stay" => (0xF4F1FA, 0x9B87B7), "meal" => (0xFAF4E9, 0xBA9A67),
            "checklist" => (0xEDF7F5, 0x6E9F95), _ => (0xF0F4F8, 0x7D92AD)
        };
        byte Channel(int color, int position) => (byte)(color >> ((2 - position) * 8));
        if (stroke) return new SolidColorBrush(Windows.UI.Color.FromArgb(130, Channel(edge, 0), Channel(edge, 1), Channel(edge, 2)));
        byte Blend(int position) => dark
            ? (byte)(35 + (Channel(edge, position) - 35) * .10)
            : (byte)(Channel(fill, position) * .85 + 255 * .15);
        return new SolidColorBrush(Windows.UI.Color.FromArgb(255, Blend(0), Blend(1), Blend(2)));
    }
    public object ConvertBack(object value, Type type, object parameter, string language) => throw new NotSupportedException();
}
public sealed class SelectedProjectBrush : IValueConverter
{
    static readonly Brush None = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    public object Convert(object value, Type type, object parameter, string language) => value is true ? (Brush)Application.Current.Resources["SelectionTintBrush"] : None;
    public object ConvertBack(object value, Type type, object parameter, string language) => throw new NotSupportedException();
}

public sealed class BoolVisibility : IValueConverter { public object Convert(object value, Type type, object parameter, string language) => value is true ? Visibility.Visible : Visibility.Collapsed; public object ConvertBack(object value, Type type, object parameter, string language) => throw new NotSupportedException(); }
public sealed class ViewVisibility : IValueConverter { public object Convert(object value, Type type, object parameter, string language) => Equals(value, parameter) ? Visibility.Visible : Visibility.Collapsed; public object ConvertBack(object value, Type type, object parameter, string language) => throw new NotSupportedException(); }
public sealed class BoolOpacity : IValueConverter { public object Convert(object value, Type type, object parameter, string language) => value is true ? 1d : 0d; public object ConvertBack(object value, Type type, object parameter, string language) => throw new NotSupportedException(); }
// Collapses a list with no items, so empty lists inside module cards cost nothing in layout and rendering.
public sealed class CountVisibility : IValueConverter { public object Convert(object value, Type type, object parameter, string language) => value is int n && n > 0 ? Visibility.Visible : Visibility.Collapsed; public object ConvertBack(object value, Type type, object parameter, string language) => throw new NotSupportedException(); }
