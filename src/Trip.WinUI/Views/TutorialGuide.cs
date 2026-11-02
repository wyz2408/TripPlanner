using System.ComponentModel;
using System.Collections.Specialized;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Trip.App.ViewModels;
using Trip.Core;

namespace Trip.WinUI.Views;

// A non-modal guide: users work in their real project while progress follows saved changes.
public sealed class TutorialGuide : Grid, IDisposable
{
    readonly MainViewModel vm;
    readonly Action finished;
    readonly Action<int> highlight;
    readonly TextBlock heading = new() { FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock detail = new() { TextWrapping = TextWrapping.Wrap, LineHeight = 22 };
    readonly TextBlock progress = new() { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock target = new() { FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255)) };
    readonly Button useCurrent = new() { Content = "使用当前项目" };
    readonly Button end = new() { Content = "跳过教程" };
    readonly HashSet<string> initialProjects;
    string guidedProject = "";
    int initialDays, initialItems;
    internal int Step { get; private set; }

    public TutorialGuide(MainViewModel vm, Action finished, Action<int> highlight)
    {
        this.vm = vm; this.finished = finished; this.highlight = highlight;
        initialProjects = vm.Projects.Select(project => project.Id).ToHashSet();
        Width = 390; MaxWidth = 390; Padding = new Thickness(22); CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(2);
        var icon = new FontIcon { Glyph = "", FontSize = 19 };
        void Surface() { Background = Palette.Get("ElevatedSurfaceBrush", this); BorderBrush = icon.Foreground = Palette.Get("AccentEmphasisBrush", this); }
        Surface(); Loaded += (_, _) => Surface(); ActualThemeChanged += (_, _) => Surface();
        HorizontalAlignment = HorizontalAlignment.Right; VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(16, 0, 28, 28);
        var content = new StackPanel { Spacing = 12 };
        var banner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        banner.Children.Add(icon);
        banner.Children.Add(progress); content.Children.Add(banner);
        content.Children.Add(heading); content.Children.Add(detail);
        content.Children.Add(new Border { Background = Palette.Get("AccentBannerBrush", ElementTheme.Light), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 10), Child = target });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        useCurrent.Click += (_, _) => { if (Step == 1) UseCurrentDay(); else BeginDay(); }; end.Click += (_, _) => finished();
        actions.Children.Add(useCurrent); actions.Children.Add(end); content.Children.Add(actions); Children.Add(content);
        vm.PropertyChanged += OnChanged; vm.Items.CollectionChanged += OnItemsChanged;
        Render();
    }
    void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Step == 0 && vm.Project != null && !initialProjects.Contains(vm.Project.S("id"))) BeginDay();
        else if (Step == 1 && vm.Project?.S("id") == guidedProject && vm.Project.A("days").Count > initialDays) BeginItem();
    }
    void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (Step == 2 && vm.Project?.S("id") == guidedProject && vm.Project.Entries().Count() > initialItems) { Step = 3; Render(); }
    }
    void BeginDay()
    {
        if (vm.Project == null) return;
        guidedProject = vm.Project.S("id");
        initialDays = vm.Project.A("days").Count;
        Step = 1; vm.View = "itinerary"; Render();
    }
    void BeginItem()
    {
        initialItems = vm.Project?.Entries().Count() ?? 0;
        Step = 2; Render();
    }
    internal void UseCurrentDay() { if (vm.Day != null) BeginItem(); }
    void Render()
    {
        progress.Text = $"新手操作引导  ·  第 {Step + 1} / 4 步";
        (heading.Text, detail.Text) = Step switch
        {
            0 => ("创建旅行项目", "点击左侧“新建项目”，填写项目名称并保存。完成后引导会自动进入下一步。"),
            1 => ("添加行程日", "在每日行程上方点击“＋”，填写日期和城市并保存。"),
            2 => ("添加行程模块", "点击“添加模块”，选择景点、交通或住宿，填写内容并保存。"),
            _ => ("行程已开始", "你可以继续编辑和拖动模块；通过上方的预算、预订和导出 PDF 查看或分享计划。")
        };
        target.Text = Step switch { 0 => "① 点击聚光区域中的“新建项目”", 1 => "② 点击聚光区域中的“＋”", 2 => "③ 点击聚光区域中的“添加模块”", _ => "✓ 已完成基础操作" };
        useCurrent.Visibility = Step == 0 && vm.HasProject || Step == 1 && vm.HasDay ? Visibility.Visible : Visibility.Collapsed;
        useCurrent.Content = Step == 1 ? "使用当前行程日" : "使用当前项目";
        end.Content = Step == 3 ? "完成" : "跳过教程";
        highlight(Step);
        Motion.Fade(this, .85f);
    }
    public void Dispose() { vm.PropertyChanged -= OnChanged; vm.Items.CollectionChanged -= OnItemsChanged; }
}
