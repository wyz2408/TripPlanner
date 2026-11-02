using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Trip.WinUI.Views;

// Code-built views resolve colours from App.xaml instead of hard-coding them, so the
// whole palette lives in one place. Theme-specific keys come from ThemeDictionaries.
public static class Palette
{
    public static Brush Get(string key, ElementTheme theme)
    {
        var resources = Application.Current.Resources;
        if (resources.ThemeDictionaries.TryGetValue(theme == ElementTheme.Dark ? "Dark" : "Light", out var themed) && ((ResourceDictionary)themed).TryGetValue(key, out var brush)) return (Brush)brush;
        return (Brush)resources[key];
    }
    public static Brush Get(string key, FrameworkElement element) => Get(key, element.ActualTheme);
}
