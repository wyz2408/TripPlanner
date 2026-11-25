using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Trip.WinUI.Views;

// Covers the entire client area until the user deliberately chooses; opens and closes the tutorial.
public sealed class TutorialWelcome : Grid
{
    public TutorialWelcome(Action start, Action skip) : this("", "欢迎使用旅行规划",
        "把一次旅行的日期、行程、预订和费用放在一处，规划好后一键导出行程单。",
        // What the guide covers, so people can judge whether it is worth two minutes before starting.
        new[]
        {
            ("", "动手创建", "在实际界面中新建项目、添加行程日和第一个模块，完成一步自动进入下一步"),
            ("", "认识功能", "找到模块的拖动把手，查看费用，再预览一份 PDF 行程单"),
            ("", "约 2 分钟", "随时可以跳过，之后也能在设置中重新开始")
        }, ("开始教程", start), ("跳过教程", skip)) { }
    // The closing card mirrors the welcome, recapping what the guide covered.
    public static TutorialWelcome Finish(Action done) => new("", "一切就绪",
        "基础操作已经掌握，现在就可以开始规划自己的旅行了。",
        new[]
        {
            ("", "项目与行程日", "一个项目对应一次旅行，每个行程日记录日期和城市"),
            ("", "模块与排序", "景点、交通、住宿、餐饮都是模块，拖动即可调整顺序"),
            ("", "预算、预订与导出", "费用自动汇总，预订集中确认，完成后导出 PDF 行程单"),
            ("", "随时回顾", "修改会自动保存，可在“设置”中重新打开本教程")
        }, ("开始规划", done), null);
    TutorialWelcome(string glyph, string title, string subtitle, (string Glyph, string Title, string Text)[] rows, (string Label, Action Act) primary, (string Label, Action Act)? secondary)
    {
        Background = new AcrylicBrush
        {
            TintColor = Color.FromArgb(255, 35, 49, 68), TintOpacity = .55,
            FallbackColor = Color.FromArgb(255, 61, 73, 89)
        };
        var body = new StackPanel { Spacing = 18 };
        var icon = new FontIcon { Glyph = glyph, FontSize = 38, HorizontalAlignment = HorizontalAlignment.Left };
        body.Children.Add(icon);
        body.Children.Add(new TextBlock { Text = title, FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = subtitle, FontSize = 16, LineHeight = 26, TextWrapping = TextWrapping.Wrap });
        var outline = new StackPanel { Spacing = 10, Margin = new Thickness(0, 4, 0, 0) };
        var glyphs = new List<FontIcon>();
        foreach (var (markGlyph, heading, text) in rows)
        {
            var row = new Grid { ColumnSpacing = 14 };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new());
            var mark = new FontIcon { Glyph = markGlyph, FontSize = 18, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) }; glyphs.Add(mark);
            var words = new StackPanel { Spacing = 2 };
            words.Children.Add(new TextBlock { Text = heading, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.Bold });
            words.Children.Add(new TextBlock { Text = text, FontSize = 13, Opacity = .8, TextWrapping = TextWrapping.Wrap });
            row.Children.Add(mark); Grid.SetColumn(words, 1); row.Children.Add(words); outline.Children.Add(row);
        }
        body.Children.Add(outline);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 12, Margin = new Thickness(0, 10, 0, 0) };
        var startButton = new Button { Content = primary.Label, MinHeight = 42, MinWidth = 130, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var skipButton = secondary is { } other ? new Button { Content = other.Label, MinHeight = 42, MinWidth = 100 } : null;
        var dismiss = secondary?.Act ?? primary.Act;
        bool closing = false;
        async void Choose(Action action)
        {
            if (closing) return;
            closing = true; startButton.IsEnabled = false; if (skipButton != null) skipButton.IsEnabled = false;
            await Motion.Exit(body);
            action();
        }
        startButton.Click += (_, _) => Choose(primary.Act);
        if (skipButton != null) { skipButton.Click += (_, _) => Choose(dismiss); buttons.Children.Add(skipButton); }
        buttons.Children.Add(startButton); body.Children.Add(buttons);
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
        KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; Choose(dismiss); } };
        TabFocusNavigation = KeyboardNavigationMode.Cycle;
        Children.Add(card);
    }
}
