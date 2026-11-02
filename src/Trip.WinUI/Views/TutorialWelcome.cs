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
        var icon = new FontIcon { Glyph = "\uE8AB", FontSize = 38, HorizontalAlignment = HorizontalAlignment.Left };
        body.Children.Add(icon);
        body.Children.Add(new TextBlock { Text = "欢迎使用旅行规划", FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = "从第一天的安排开始，整理你的下一段旅程。", FontSize = 16, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = "接下来，我们会带你在实际界面中创建项目、添加行程日和行程模块。每完成一次操作，引导会自动进入下一步。", FontSize = 14, LineHeight = 24, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = "以后也可以在设置中重新开始教程。", FontSize = 13, Opacity = .75, TextWrapping = TextWrapping.Wrap });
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
        }
        ActualThemeChanged += (_, _) => Theme();
        SizeChanged += (_, _) => card.MaxHeight = Math.Max(120, ActualHeight - 48);
        Loaded += (_, _) => { Theme(); startButton.Focus(FocusState.Programmatic); Motion.Enter(card); };
        KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; Choose(skip); } };
        TabFocusNavigation = KeyboardNavigationMode.Cycle;
        Children.Add(card);
    }
}
