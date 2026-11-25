using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Trip.WinUI.Views;

// The same restrained status treatment remains readable in both themes.
public sealed class BookingBadge : ContentControl
{
    public static readonly DependencyProperty StatusProperty = DependencyProperty.Register(
        nameof(Status), typeof(string), typeof(BookingBadge), new PropertyMetadata("", Changed));
    public string Status { get => (string)GetValue(StatusProperty); set => SetValue(StatusProperty, value); }
    readonly Border surface = new();
    readonly TextBlock label = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };

    public BookingBadge()
    {
        DefaultStyleKey = typeof(ContentControl);
        IsTabStop = false;
        surface.Child = label;
        surface.CornerRadius = new CornerRadius(5);
        surface.Padding = new Thickness(8, 3, 8, 3);
        Content = surface;
        VerticalAlignment = VerticalAlignment.Top;
        ActualThemeChanged += (_, _) => Paint();
        Loaded += (_, _) => Paint();
    }

    static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args) => ((BookingBadge)sender).Paint();
    void Paint() => RefreshTheme(ActualTheme);
    public void RefreshTheme(ElementTheme theme)
    {
        label.Text = Status;
        Visibility = string.IsNullOrEmpty(Status) ? Visibility.Collapsed : Visibility.Visible;
        bool booked = Status == "已预订";
        label.Foreground = Palette.Get(booked ? "BookedTextBrush" : "PendingTextBrush", theme);
        surface.Background = Palette.Get(booked ? "BookedFillBrush" : "PendingFillBrush", theme);
    }
}
