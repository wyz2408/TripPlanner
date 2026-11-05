using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Trip.App.ViewModels;

namespace Trip.WinUI.Views;

public sealed class SettingsPage : Grid
{
    public SettingsPage(MainViewModel vm, Action back, Action? startTutorial = null)
    {
        Padding = new Thickness(32, 24, 32, 24); RowSpacing = 28;
        RowDefinitions.Add(new() { Height = GridLength.Auto }); RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        var goBack = new Button { Content = "← 返回" }; goBack.Click += (_, _) => back(); header.Children.Add(goBack);
        Children.Add(header);
        Children.Add(new TextBlock { Text = "设置", FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
        var body = new StackPanel { Spacing = 22, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Stretch };
        body.Children.Add(new TextBlock { Text = "外观", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.Bold });
        var theme = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
        foreach (var (mode, label, glyph) in new[] { ("System", "跟随系统", "\uE770"), ("Light", "浅色", "\uE706"), ("Dark", "深色", "\uE708") })
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 17, VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var radio = new RadioButton { Content = content, GroupName = "Appearance", Width = 158, IsChecked = vm.Theme == mode, Height = 32, MinHeight = 32, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(10, 0, 0, 0), Margin = new Thickness(0) };
            radio.Checked += async (_, _) => await vm.SetTheme(mode);
            theme.Children.Add(radio);
        }
        body.Children.Add(Panel(theme));
        body.SizeChanged += (_, _) => theme.Orientation = body.ActualWidth < 560 ? Orientation.Vertical : Orientation.Horizontal;
        body.Children.Add(new TextBlock { Text = "使用教程", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Margin = new Thickness(0, 12, 0, 0) });
        var tutorial = new Button { Content = "重新开始教程", MinHeight = 40 };
        tutorial.Click += (_, _) => startTutorial?.Invoke();
        body.Children.Add(Panel(tutorial));
        body.Children.Add(new TextBlock { Text = "关于", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Margin = new Thickness(0, 24, 0, 0) });
        var about = new StackPanel { Spacing = 20 };
        foreach (var (label, value) in new[] { ("软件名称", "旅行规划"), ("软件版本", "1.0.0"), ("项目格式", ".trip v5 · 整合包 .trippack") })
        {
            var row = new Grid { ColumnSpacing = 24 }; row.ColumnDefinitions.Add(new() { Width = new GridLength(100) }); row.ColumnDefinitions.Add(new());
            row.Children.Add(new TextBlock { Text = label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var text = new TextBlock { Text = value }; SetColumn(text, 1); row.Children.Add(text); about.Children.Add(row);
        }
        body.Children.Add(Panel(about));
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        body.HorizontalAlignment = HorizontalAlignment.Center;
        scroll.SizeChanged += (_,_) => body.Width = Math.Min(900,Math.Max(0,scroll.ActualWidth-24));
        SetRow(scroll, 1); Children.Add(scroll);
        void Surface() => Background = Palette.Get("UtilitySurfaceBrush", this);
        CornerRadius = new CornerRadius(12); Loaded += (_,_) => Surface(); ActualThemeChanged += (_,_) => Surface();
    }
    static Border Panel(UIElement content)
    {
        var panel = new Border { Child = content, Padding = new Thickness(24), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        void Theme()
        {
            panel.Background = Palette.Get("GlassPanelBrush", panel);
            panel.BorderBrush = Palette.Get("HairlineBrush", panel);
        }
        panel.ActualThemeChanged += (_,_) => Theme(); panel.Loaded += (_,_) => Theme(); return panel;
    }
}
