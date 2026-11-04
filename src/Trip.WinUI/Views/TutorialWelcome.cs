using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Trip.WinUI.Views;

// Covers the entire client area until the user deliberately starts or skips.
public sealed class TutorialWelcome : Grid
{
    public TutorialWelcome(Action start, Action skip)
    {
        Background = new AcrylicBrush
        {
            TintColor = Color.FromArgb(255, 35, 49, 68), TintOpacity = .55,
            FallbackColor = Color.FromArgb(255, 61, 73, 89)
        };
        var body = new StackPanel { Spacing = 18 };
        var icon = new FontIcon { Glyph = "\uE709", FontSize = 38, HorizontalAlignment = HorizontalAlignment.Left };
        body.Children.Add(icon);
        body.Children.Add(new TextBlock { Text = "欢迎使用旅行规划", FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = "把一次旅行的日期、行程、预订和费用放在一处，规划好后一键导出行程单。", FontSize = 16, LineHeight = 26, TextWrapping = TextWrapping.Wrap });
        // What the guide covers, so people can judge whether it is worth two minutes before starting.
        var outline = new StackPanel { Spacing = 10, Margin = new Thickness(0, 4, 0, 0) };
        var glyphs = new List<FontIcon>();
        foreach (var (glyph, title, text) in new[]
        {
            ("", "动手创建", "在实际界面中新建项目、添加行程日和第一个模块，完成一步自动进入下一步"),
            ("", "认识功能", "拖动排序、预算与预订、导出 PDF，按自己的节奏前后翻看"),
            ("", "约 2 分钟", "随时可以跳过，之后也能在设置中重新开始")
        })
        {
            var row = new Grid { ColumnSpacing = 14 };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new());
            var mark = new FontIcon { Glyph = glyph, FontSize = 18, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) }; glyphs.Add(mark);
            var words = new StackPanel { Spacing = 2 };
            words.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.Bold });
            words.Children.Add(new TextBlock { Text = text, FontSize = 13, Opacity = .8, TextWrapping = TextWrapping.Wrap });
            row.Children.Add(mark); Grid.SetColumn(words, 1); row.Children.Add(words); outline.Children.Add(row);
        }
        body.Children.Add(outline);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 12, Margin = new Thickness(0, 10, 0, 0) };
        var skipButton = new Button { Content = "跳过教程", MinHeight = 42, MinWidth = 100 };
        var startButton = new Button { Content = "开始教程", MinHeight = 42, MinWidth = 130, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        bool closing = false;
        async void Choose(Action action)
        {
            if (closing) return;
            closing = true; startButton.IsEnabled = skipButton.IsEnabled = false;
            await Motion.Exit(body);
            action();
        }
        startButton.Click += (_, _) => Choose(start); skipButton.Click += (_, _) => Choose(skip);
        buttons.Children.Add(skipButton); buttons.Children.Add(startButton); body.Children.Add(buttons);
        var card = new Border { Child = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, MaxWidth = 560, Padding = new Thickness(34), CornerRadius = new CornerRadius(18), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24), BorderThickness = new Thickness(1) };
        void Theme()
        {
            card.Background = Palette.Get("ElevatedSurfaceBrush", this);
            card.BorderBrush = Palette.Get("AccentHairlineBrush", this);
            icon.Foreground = Palette.Get("AccentEmphasisBrush", this);
            foreach (var mark in glyphs) mark.Foreground = icon.Foreground;
        }
        ActualThemeChanged += (_, _) => Theme();
        SizeChanged += (_, _) => card.MaxHeight = Math.Max(120, ActualHeight - 48);
        Loaded += (_, _) => { Theme(); startButton.Focus(FocusState.Programmatic); Motion.Enter(card); };
        KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; Choose(skip); } };
        TabFocusNavigation = KeyboardNavigationMode.Cycle;
        Children.Add(card);
    }
}
