using System.Windows;
using Microsoft.Win32;
namespace Trip.App.Services;
public static class ThemeService
{
    public static void Apply(string mode)
    {
        bool dark = mode == "Dark"; if (mode == "System") { using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"); dark = key?.GetValue("AppsUseLightTheme") is int n && n == 0; }
        var dictionaries = Application.Current.Resources.MergedDictionaries; dictionaries[0] = new ResourceDictionary { Source = new Uri($"/TripPlanner;component/Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Relative) };
    }
}
