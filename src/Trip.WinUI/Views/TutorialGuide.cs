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
// out features in place without blocking the window, and can be stepped back and forth.
public sealed class TutorialGuide : Grid, IDisposable
{
    public const int FirstTourStep = 3, LastStep = 6;
    readonly MainViewModel vm;
    readonly Action finished;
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
    int initialDays, initialItems;
    internal int Step { get; private set; }

    public TutorialGuide(MainViewModel vm, Action finished, Action<int> highlight)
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
        next.Click += (_, _) => { if (Step >= LastStep) finished(); else if (Step >= FirstTourStep) Go(Step + 1); };
        end.Click += (_, _) => finished();
        content.Children.Add(actions); Children.Add(content);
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
        if (Step == 2 && vm.Project?.S("id") == guidedProject && vm.Project.Entries().Count() > initialItems) Go(FirstTourStep);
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
        initialItems = vm.Project?.Entries().Count() ?? 0;
        Go(2);
    }
    internal void UseCurrentDay() { if (vm.Day != null) BeginItem(); }
    void Go(int step)
    {
        Step = step;
        // The drag step points at a module card, which only exists on the itinerary page.
        if (step == FirstTourStep && vm.HasProject) vm.View = "itinerary";
        Render();
    }
    void RenderDots()
    {
        dots.Children.Clear();
        var accent = Palette.Get("AccentEmphasisBrush", this); var pending = Palette.Get("AccentHairlineBrush", this);
        for (int i = 0; i <= LastStep; i++)
            dots.Children.Add(new Rectangle { Width = i == Step ? 16 : 6, Height = 6, RadiusX = 3, RadiusY = 3, Fill = i <= Step ? accent : pending });
    }
    void Render()
    {
        bool budget = vm.BudgetEnabled;
        progress.Text = Step < FirstTourStep ? $"动手操作  ·  {Step + 1} / {LastStep + 1}" : Step < LastStep ? $"认识功能  ·  {Step + 1} / {LastStep + 1}" : "教程完成";
        (heading.Text, detail.Text, target.Text) = Step switch
        {
            0 => ("创建旅行项目", "一个项目保存一次旅行的全部安排。点击“新建项目”，填写名称后保存，其他选项可以先保持默认。", "① 点击高亮的“新建项目”"),
            1 => ("添加第一天", "每个行程日对应一个日期和城市。点击“＋”，选好日期、填写城市后保存。", "② 点击高亮的“＋”"),
            2 => ("添加行程模块", "景点、交通、住宿、餐饮都是行程模块。点击“添加模块”，选择类型并填写内容。", "③ 点击高亮的“添加模块”"),
            3 => ("拖动调整顺序", "按住模块右下角的“拖动”上下移动，就能调整当天的先后顺序；拖到列表边缘时页面会自动滚动。", "可以现在试试，或点击“下一步”"),
            4 => (budget ? "预算与预订" : "预订清单",
                  budget ? "顶部标签可切换页面：“预算”按分类和日期汇总费用，“预订”集中列出需要预约或购票的项目。" : "顶部的“预订”标签集中列出需要预约或购票的项目，方便逐一确认。",
                  "可以点击标签看看，再回来继续"),
            5 => ("导出与分享", "规划完成后点击“导出 PDF”，可以生成行程单等文档。所有修改都会自动保存，按 Ctrl+Z 可撤销。", "随时点击高亮的“导出 PDF”"),
            _ => ("一切就绪", "你已经掌握了基础操作：项目、行程日、模块、排序和导出。之后可以在“设置”中重新打开本教程。", "✓ 已完成全部引导")
        };
        useCurrent.Visibility = Step == 0 && vm.HasProject || Step == 1 && vm.HasDay ? Visibility.Visible : Visibility.Collapsed;
        useCurrent.Content = Step == 1 ? "使用当前行程日" : "使用当前项目";
        back.Visibility = Step > FirstTourStep ? Visibility.Visible : Visibility.Collapsed;
        next.Visibility = Step >= FirstTourStep ? Visibility.Visible : Visibility.Collapsed;
        next.Content = Step >= LastStep ? "完成" : "下一步";
        end.Visibility = Step >= LastStep ? Visibility.Collapsed : Visibility.Visible;
        RenderDots();
        highlight(Step);
        Motion.Fade(this, .85f);
    }
    public void Dispose() { vm.PropertyChanged -= OnChanged; vm.Items.CollectionChanged -= OnItemsChanged; }
}
