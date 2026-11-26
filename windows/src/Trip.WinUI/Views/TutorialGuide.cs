using System.ComponentModel;
using System.Collections.Specialized;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Trip.App.ViewModels;
using Trip.Core;

namespace Trip.WinUI.Views;

// A non-modal guide: users work in their real project while progress follows saved changes.
// The first three steps are hands-on (each completes when the change is saved); the rest point
// out features in place without blocking the window, and can be stepped back and forth. The last of
// the TotalSteps is the full-window summary card the host shows when the tour completes.
public sealed class TutorialGuide : Grid, IDisposable
{
    public const int FirstTourStep = 3, LastStep = 6, TotalSteps = 7;
    readonly MainViewModel vm;
    readonly Action<bool> finished;
    readonly Action<int> highlight;
    readonly TextBlock heading = new() { FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock detail = new() { TextWrapping = TextWrapping.Wrap, LineHeight = 22 };
    readonly TextBlock progress = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock target = new() { FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255)) };
    readonly StackPanel dots = new() { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
    readonly Button useCurrent = new() { Content = "使用当前项目" };
    readonly Button back = new() { Content = "上一步" };
    readonly Button next = new() { Content = "下一步" };
    readonly HyperlinkButton end = new() { Content = "跳过教程", Padding = new Thickness(6, 4, 6, 4) };
    readonly HashSet<string> initialProjects;
    string guidedProject = "";
    int initialDays;
    HashSet<string> existingItems = [];
    internal string NewItemId { get; private set; } = "";
    internal void PreviewChanged(bool open)
    {
        if (open && Step == 5) Go(6);
        else if (!open && Step == 6) Go(5);
    }
    internal int Step { get; private set; }

    public TutorialGuide(MainViewModel vm, Action<bool> finished, Action<int> highlight)
    {
        this.vm = vm; this.finished = finished; this.highlight = highlight;
        initialProjects = vm.Projects.Select(project => project.Id).ToHashSet();
        Width = 390; MaxWidth = 390; Padding = new Thickness(20, 18, 20, 16); CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        var icon = new FontIcon { Glyph = "", FontSize = 16 };
        next.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        void Surface()
        {
            Background = Palette.Get("ElevatedSurfaceBrush", this); BorderBrush = Palette.Get("AccentHairlineBrush", this);
            icon.Foreground = progress.Foreground = Palette.Get("AccentEmphasisBrush", this);
            RenderDots();
        }
        Surface(); Loaded += (_, _) => Surface(); ActualThemeChanged += (_, _) => Surface();
        HorizontalAlignment = HorizontalAlignment.Right; VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(16, 0, 28, 28);
        var content = new StackPanel { Spacing = 12 };
        var banner = new Grid { ColumnSpacing = 8 };
        banner.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); banner.ColumnDefinitions.Add(new()); banner.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        banner.Children.Add(icon); SetColumn(progress, 1); banner.Children.Add(progress); SetColumn(dots, 2); banner.Children.Add(dots);
        content.Children.Add(banner);
        content.Children.Add(heading); content.Children.Add(detail);
        content.Children.Add(new Border { Background = Palette.Get("AccentBannerBrush", ElementTheme.Light), CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 9, 12, 9), Child = target });
        var actions = new Grid { ColumnSpacing = 8 };
        actions.ColumnDefinitions.Add(new()); actions.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); actions.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); actions.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        end.VerticalAlignment = VerticalAlignment.Center; actions.Children.Add(end);
        SetColumn(useCurrent, 1); actions.Children.Add(useCurrent);
        SetColumn(back, 2); actions.Children.Add(back);
        SetColumn(next, 3); actions.Children.Add(next);
        useCurrent.Click += (_, _) => { if (Step == 1) UseCurrentDay(); else BeginDay(); };
        back.Click += (_, _) => { if (Step > FirstTourStep) Go(Step - 1); };
        next.Click += (_, _) => { if (Step >= LastStep) finished(true); else if (Step == FirstTourStep) Go(4); };
        end.Click += (_, _) => finished(false);
        content.Children.Add(actions); Children.Add(content);
        vm.PropertyChanged += OnChanged; vm.Items.CollectionChanged += OnItemsChanged;
        Render();
    }
    void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Step == 4 && e.PropertyName == nameof(vm.BudgetEnabled)) Render();
        if (Step == 4 && vm.BudgetEnabled && e.PropertyName == nameof(vm.View) && vm.View == "budget") Go(5);
        if (Step == 0 && vm.Project != null && !initialProjects.Contains(vm.Project.S("id"))) BeginDay();
        else if (Step == 1 && vm.Project?.S("id") == guidedProject && vm.Project.A("days").Count > initialDays) BeginItem();
    }
    void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (Step != 2 || vm.Project?.S("id") != guidedProject) return;
        var added = vm.Project.Entries().FirstOrDefault(e => !existingItems.Contains(e.Item.S("id")));
        if (added.Item == null) return;
        NewItemId = added.Item.S("id");
        Go(FirstTourStep);
    }
    void BeginDay()
    {
        if (vm.Project == null) return;
        guidedProject = vm.Project.S("id");
        initialDays = vm.Project.A("days").Count;
        vm.View = "itinerary"; Go(1);
    }
    void BeginItem()
    {
        existingItems = vm.Project!.Entries().Select(e => e.Item.S("id")).ToHashSet();
        Go(2);
    }
    internal void UseCurrentDay() { if (vm.Day != null) BeginItem(); }
    void Go(int step)
    {
        Step = step;
        // The drag step points at a module card, which only exists on the itinerary page.
        if (step is FirstTourStep or 4 && vm.HasProject) vm.View = "itinerary";
        Render();
    }
    void RenderDots()
    {
        dots.Children.Clear();
        var accent = Palette.Get("AccentEmphasisBrush", this); var pending = Palette.Get("AccentHairlineBrush", this);
        for (int i = 0; i < TotalSteps; i++)
            dots.Children.Add(new Rectangle { Width = i == Step ? 16 : 6, Height = 6, RadiusX = 3, RadiusY = 3, Fill = i <= Step ? accent : pending });
    }
    void Render()
    {
        bool budget = vm.BudgetEnabled;
        progress.Text = $"{(Step < FirstTourStep ? "动手操作" : "认识功能")}  ·  {Step + 1} / {TotalSteps}";
        (heading.Text, detail.Text, target.Text) = Step switch
        {
            0 => ("这次旅行去哪儿？", "先建一个项目，把这次旅行的安排放在一起。已有项目也可以接着用。", "点击「新建项目」"),
            1 => ("安排第一天", "选好日期，写下当天所在的城市。一天去几个城市也可以写在一起。", "点击日期栏右侧的「＋」"),
            2 => ("记下第一项安排", "从一个景点、一段车程或一晚住宿开始。没有确定的时间和费用可以留空。", "点击顶栏的「添加模块」"),
            3 => ("调整当天的顺序", "同一天有多项安排时，按住「拖动」就能上下换位。这里只标出你刚添加的那一项。", "找到拖动把手后，点击「下一步」"),
            4 => budget ? ("看看这趟旅行要花多少", "每项安排中填写的金额会汇总到这里，可以按类别和日期查看。", "点击「预算」")
                        : ("打开项目预算", "这个项目的预算已关闭。在项目设置中打开「启用预算」并保存，就能查看费用。", "点击「项目设置」"),
            5 => ("预览行程单", "打开预览，看看行程在纸上是什么样子。", "打开右上角的「导出」菜单，再选择「导出PDF行程单」"),
            _ => ("保存这份行程单", "选好文档类型后，点击「保存 PDF」选择保存位置。也可以直接结束教程。", "需要文件时，点击上方的「保存 PDF」"),
        };
        useCurrent.Visibility = Step == 0 && vm.HasProject || Step == 1 && vm.HasDay ? Visibility.Visible : Visibility.Collapsed;
        useCurrent.Content = Step == 1 ? "使用当前行程日" : "使用当前项目";
        back.Visibility = Step is 4 or 5 ? Visibility.Visible : Visibility.Collapsed;
        next.Content = Step == LastStep ? "完成教程" : "下一步";
        next.Visibility = Step is FirstTourStep or LastStep ? Visibility.Visible : Visibility.Collapsed;
        RenderDots();
        highlight(Step);
        Motion.Fade(this, .85f);
    }
    public void Dispose() { vm.PropertyChanged -= OnChanged; vm.Items.CollectionChanged -= OnItemsChanged; }
}
