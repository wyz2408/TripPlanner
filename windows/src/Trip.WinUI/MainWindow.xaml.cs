using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Trip.App.ViewModels;
using Trip.Core;
using Trip.WinUI.Views;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.System;

namespace Trip.WinUI;
public sealed partial class MainWindow : Window
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetDpiForWindow(nint hwnd);
    public MainViewModel ViewModel { get; }
    public Grid RootElement => Root;
    bool titleBackdropVisible;
    bool loadingWorkspace, closing, motionQueued, resetTimelineScroll, removalMotionQueued;
    string lastAnimatedView = "", lastAnimatedDay = "";

    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer pdfIdle;
    WeakReference<System.Text.Json.Nodes.JsonObject>? pdfSnapshot;
    PdfPage.WarmPreview? warmPdf;
    PdfPage.PreviewSeed? pdfSeed;
    WeakReference<System.Text.Json.Nodes.JsonObject>? openPdfSource;

#if DEBUG
    internal bool PdfWarmupReady => pdfSeed != null;
#endif

    void QueuePdfWarmup()
    {
        var project = ViewModel.Project;
        if (pdfSnapshot?.TryGetTarget(out var previous) == true && ReferenceEquals(previous, project)) return;
        pdfIdle.Stop();
        warmPdf?.Dispose();
        warmPdf = null;
        pdfSeed = null;
        pdfSnapshot = project == null ? null : new(project);
        if (project != null && UtilityHost.Content is not PdfPage) pdfIdle.Start();
    }

    async void PreparePdfWhenIdle()
    {
        if (closing || warmPdf != null || pdfSeed != null || UtilityHost.Content is PdfPage || ViewModel.Project is not { } project) return;
        PdfPage.WarmPreview? preparing = null;
        try
        {
            preparing = warmPdf = new PdfPage.WarmPreview(project.Copy());
            var seed = await preparing.ReadSeed();
            if (ReferenceEquals(warmPdf, preparing)) pdfSeed = seed;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            // A later click can retry and show any generation error.
        }
        finally
        {
            // A click during pre-generation transfers the process to the PDF page.
            if (preparing != null && ReferenceEquals(warmPdf, preparing))
            {
                warmPdf = null;
                preparing.Dispose();
            }
        }
    }

    public MainWindow(MainViewModel vm)
    {
        ViewModel = vm; InitializeComponent();
        Activated+=(_,args)=>{windowActive=args.WindowActivationState!=WindowActivationState.Deactivated;if(windowActive&&InChat)_=Guard(ReadVisible);};
        themeClock = DispatcherQueue.CreateTimer();
        themeClock.Interval = TimeSpan.FromSeconds(1);
        themeClock.Tick += (_, _) => vm.RefreshTheme();
        Closed += (_, _) =>
        {
            closing = true;
            vm.PropertyChanged -= OnChanged;
            themeClock.Stop();
            StopCloud();
        };
        pdfIdle = DispatcherQueue.CreateTimer();
        pdfIdle.IsRepeating = false;
        pdfIdle.Interval = TimeSpan.FromMilliseconds(250);
        pdfIdle.Tick += (_, _) => PreparePdfWhenIdle();
         Root.DataContext = vm; PaneContent.DataContext = vm; Title = "旅行规划"; AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "icon.ico")); TitleIcon.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "icon.ico"))); SystemBackdrop = new DesktopAcrylicBackdrop(); ExtendsContentIntoTitleBar = true; SetTitleBar(TitleDrag); ConfigureTitleBar(); var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = (int)(area.Width * .88), height = (int)(area.Height * .88);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height)); AppWindow.Closing += OnClosing;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            // Sidebar + timeline stop fitting below this; presenter limits are physical pixels.
            double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96d;
            presenter.PreferredMinimumWidth = Math.Min((int)(880 * scale), area.Width); presenter.PreferredMinimumHeight = Math.Min((int)(580 * scale), area.Height);
        } Root.ActualThemeChanged += (_, _) => UpdateTitleBar(); vm.PropertyChanged += OnChanged; Root.KeyDown += OnKey;
        Root.Loaded += (_, _) => RevealTitleBackdrop();
        InitializeDragging(); InitializeSearch(); Root.AllowDrop = true; Root.Drop += OnFiles; Root.DragOver += (_, e) => { if (e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = DataPackageOperation.Copy; }; UpdateUi();
        Closed += (_, _) => { pdfIdle.Stop(); warmPdf?.Dispose(); (UtilityHost.Content as PdfPage)?.Dispose(); StopTutorialTracking(); tutorialGuide?.Dispose(); };
        vm.Items.CollectionChanged += (_, e) =>
        {
            if (!IsDragging && !removalMotionQueued && lastAnimatedDay == (ViewModel.Day?.S("id") ?? "") && e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove)
            {
                var positions = CaptureModulePositions();
                removalMotionQueued = true;
                string day = lastAnimatedDay;
                DispatcherQueue.TryEnqueue(() =>
                {
                    removalMotionQueued = false;
                    if (!IsDragging && day == (ViewModel.Day?.S("id") ?? "")) AnimateModulePositions(positions);
                });
            }
        };
    }
    bool? budgetNarrow;
    void OnBudgetSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = BudgetCharts.ActualWidth < 920;
        // Only re-lay out the chart grid when it actually crosses the breakpoint.
        if (budgetNarrow == narrow) return; budgetNarrow = narrow;
        var second = (FrameworkElement)BudgetCharts.Children[1]; Grid.SetColumn(second, narrow ? 0 : 1); Grid.SetRow(second, narrow ? 1 : 0);
        BudgetCharts.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
    }
    void OnModuleSizeChanged(object sender, SizeChangedEventArgs e) => SizeModule((Grid)sender);
    void OnModuleLoaded(object sender, RoutedEventArgs e) => SizeModule((Grid)sender);
    void OnModuleDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs e) => SizeModule((Grid)sender);
    // Transport cards take 86% of the card column through star columns (86* | 14*), so resizing needs no
    // second layout pass; only a change of module kind touches the columns.
    static readonly GridLength Full = new(1, GridUnitType.Star), Transport = new(86, GridUnitType.Star), Gap = new(14, GridUnitType.Star), None = new(0);
    static void SizeModule(Grid grid)
    {
        if (grid.DataContext is not ItemRow row) return;
        var card = grid.Children.OfType<Border>().FirstOrDefault(b => Grid.GetColumn(b) == 1);
        if (card == null || grid.ColumnDefinitions.Count < 3) return;
        var (main, rest) = row.IsTransport ? (Transport, Gap) : (Full, None);
        if (grid.ColumnDefinitions[1].Width != main) grid.ColumnDefinitions[1].Width = main;
        if (grid.ColumnDefinitions[2].Width != rest) grid.ColumnDefinitions[2].Width = rest;
        var margin = row.IsTransport ? new Thickness(9, 0, 0, 0) : new Thickness(0);
        if (card.Margin != margin) card.Margin = margin;
        var background = ModuleColor.For(row.Kind);
        if (!ReferenceEquals(card.Background, background)) card.Background = background;
    }
    public void Report(string message) { ViewModel.Notice = message; }
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer themeClock;

    void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.Theme))
        {
            if (ViewModel.Theme == "Scheduled") themeClock.Start();
            else themeClock.Stop();
        }
        if (e.PropertyName is nameof(ViewModel.Title) or nameof(ViewModel.Project)) QueuePdfWarmup();
        if (e.PropertyName == nameof(ViewModel.Notice)) UpdateToast();
        if (e.PropertyName == nameof(ViewModel.DayNotes)) UpdateDayNotes();
        if (e.PropertyName is nameof(ViewModel.View) or nameof(ViewModel.HasProject) or nameof(ViewModel.Title) or nameof(ViewModel.SidebarVisible)) UpdateUi();
        if (e.PropertyName is nameof(ViewModel.View) or nameof(ViewModel.DayTitle)) QueueContentTransition();
    }
    void QueueContentTransition()
    {
        string day = ViewModel.Day?.S("id") ?? "";
        if (loadingWorkspace)
        {
            lastAnimatedView = ViewModel.View;
            lastAnimatedDay = day;
            return;
        }
        if (lastAnimatedView == ViewModel.View && lastAnimatedDay == day) return;
        resetTimelineScroll |= lastAnimatedDay != day;
        lastAnimatedView = ViewModel.View;
        lastAnimatedDay = day;
        if (motionQueued) return;
        motionQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            motionQueued = false;
            if (ViewModel.View == "itinerary")
            {
                Modules.UpdateLayout();
                if (resetTimelineScroll)
                {
                    // The previous/next buttons are in the footer. Move keyboard
                    // focus before resetting so WinUI cannot reveal that footer again.
                    Modules.Focus(FocusState.Programmatic);
                    Descendant<ScrollViewer>(Modules)?.ChangeView(null, 0, null, true);
                    resetTimelineScroll = false;
                }
                foreach (var item in ViewModel.Items)
                    if (Modules.ContainerFromItem(item) is UIElement element) { Motion.Reposition(element, 10); Motion.Fade(element, .75f); }
            }
            else
            {
                UIElement page = ViewModel.View == "budget" ? BudgetPage : BookingsPage;
                Motion.Reposition(page, 10);
                Motion.Fade(page, .75f);
                if (ViewModel.View == "budget") { CategoryChart.PlayEntrance(); DailyChart.PlayEntrance(); }
            }
        });
    }
    bool? sidebarShown;
    void UpdateSidebarGlyph()
    {
        bool open = ViewModel.SidebarVisible;
        if (sidebarShown == open) return;
        bool animate = sidebarShown != null && Motion.Enabled; sidebarShown = open;
        ToolTipService.SetToolTip(SidebarToggle, open ? "\u6536\u8D77\u4FA7\u680F" : "\u5C55\u5F00\u4FA7\u680F");
        AutomationProperties.SetName(SidebarToggle, open ? "\u6536\u8D77\u4FA7\u680F" : "\u5C55\u5F00\u4FA7\u680F");
        Motion.Swap(open ? SidebarExpandGlyph : SidebarCollapseGlyph, open ? SidebarCollapseGlyph : SidebarExpandGlyph, animate);
    }
    // The sidebar width changes step by step, so the editing area keeps its right edge and only its left edge
    // moves with the sidebar. Each step re-lays out the page. Steps are evenly spaced (positions from the Fluent
    // decelerate curve, whole pixels) at an interval matched to the display: the shortest whole number of
    // refreshes that a step actually takes on this page and machine. A light page then moves every refresh;
    // a heavy one moves at an even, slower beat instead of landing some steps a frame late.
    const double PaneOpen = 236, PaneCompact = 56, PaneMs = 250;
    EventHandler<object>? paneTick;
    bool PaneAnimating => paneTick != null;
    void StopPane() { if (paneTick == null) return; Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= paneTick; paneTick = null; }
    void UpdatePane()
    {
        double target = ViewModel.SidebarVisible ? PaneOpen : PaneCompact, from = Shell.OpenPaneLength;
        StopPane(); // an interrupted toggle continues from where the pane is now
        if (Math.Abs(from - target) < .5 || !Motion.Enabled || !Root.IsLoaded) { Shell.OpenPaneLength = target; PositionSearch(); return; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double lastTick = -1, refresh = double.MaxValue, interval = 0, planned = 0, appliedAt = -1; int steps = 0;
        paneTick = (_, _) =>
        {
            double now = clock.Elapsed.TotalMilliseconds;
            if (lastTick >= 0) refresh = Math.Min(refresh, now - lastTick); // shortest gap between frames = display refresh
            lastTick = now;
            // The first tick after a step shows how long that step took; the first step is skipped as it also
            // carries one-off work. The interval only grows, so the beat stays even once settled.
            if (appliedAt >= 0) { if (steps > 1 && refresh < double.MaxValue) interval = Math.Max(interval, Math.Ceiling((now - appliedAt) / refresh - .2) * refresh); appliedAt = -1; }
            if (now < PaneMs && now < planned + interval) return;
            planned = now >= PaneMs ? PaneMs : now >= planned + 2 * interval ? now : planned + interval;
            Shell.OpenPaneLength = Math.Round(from + (target - from) * Motion.Ease(planned / PaneMs, .1, .9, .2, 1));
            appliedAt = now; steps++;
            if (planned >= PaneMs) { StopPane(); Shell.OpenPaneLength = target; PositionSearch(); }
        };
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += paneTick;
    }
    void UpdateUi() { UpdatePane(); UpdateSidebarGlyph(); Title = ViewModel.Title + " · 旅行规划"; EmptyState.Visibility = loadingWorkspace || ViewModel.HasProject ? Visibility.Collapsed : Visibility.Visible; ItineraryPage.Visibility = ViewModel.HasProject && ViewModel.View == "itinerary" ? Visibility.Visible : Visibility.Collapsed; BudgetPage.Visibility = ViewModel.HasProject && ViewModel.View == "budget" ? Visibility.Visible : Visibility.Collapsed; BookingsPage.Visibility = ViewModel.HasProject && ViewModel.View == "bookings" ? Visibility.Visible : Visibility.Collapsed; ItineraryTab.IsChecked = ViewModel.View == "itinerary"; BudgetTab.IsChecked = ViewModel.View == "budget"; BookingsTab.IsChecked = ViewModel.View == "bookings"; }
    void RefreshThemeSurfaces(DependencyObject parent)
    {
        if (parent is BookingBadge badge) badge.RefreshTheme(Root.ActualTheme);
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) RefreshThemeSurfaces(VisualTreeHelper.GetChild(parent, i));
    }
    // Theme the code-painted surfaces once per theme; closing a utility page used to walk the whole tree every time.
    ElementTheme? surfacesTheme;
    void RefreshThemeSurfacesIfChanged()
    {
        if (surfacesTheme == Root.ActualTheme) return;
        surfacesTheme = Root.ActualTheme;
        RefreshThemeSurfaces(Root);
        foreach (var row in ViewModel.Items)
            if (Modules.ContainerFromItem(row) is FrameworkElement container && Descendant<Grid>(container) is Grid grid)
                SizeModule(grid);
    }
    void RevealTitleBackdrop()
    {
        if (titleBackdropVisible || !Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())
            return;
        // Give the system backdrop a frame behind the opaque startup surface first.
        int frames = 0;
        void Rendered(object? sender, object args)
        {
            if (++frames < 2) return;
            CompositionTarget.Rendering -= Rendered;
            Root.Unloaded -= Stop;
            titleBackdropVisible = true;
            TitleDrag.ClearValue(Panel.BackgroundProperty);
            ConfigureTitleBar();
        }
        CompositionTarget.Rendering += Rendered;
        Root.Unloaded += Stop;
        void Stop(object sender, RoutedEventArgs args)
        {
            CompositionTarget.Rendering -= Rendered;
            Root.Unloaded -= Stop;
        }
    }

    void ConfigureTitleBar()
    {
        if (closing || !AppWindowTitleBar.IsCustomizationSupported() || AppWindow?.TitleBar is not { } titleBar) return;
        var background = titleBackdropVisible ? Colors.Transparent : ((SolidColorBrush)Palette.Get("UtilitySurfaceBrush", Root)).Color;
        titleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        titleBar.BackgroundColor = titleBar.InactiveBackgroundColor = background;
        titleBar.ButtonBackgroundColor = titleBar.ButtonInactiveBackgroundColor = background;
        titleBar.ButtonForegroundColor = titleBar.ButtonInactiveForegroundColor =
            Root.ActualTheme == ElementTheme.Dark ? Colors.White : Colors.Black;
    }

    public void UpdateTitleBar()
    {
        if (closing) return;
        ConfigureTitleBar();
        RefreshThemeSurfacesIfChanged();
    }

    internal async Task LoadWorkspace(string? path)
    {
        loadingWorkspace = true;
        Shell.IsEnabled = false;
        SearchBox.IsEnabled = false;
        UpdateUi();
        try { await ViewModel.Initialize(path); StartCloud(); }
        finally
        {
            loadingWorkspace = false;
            Shell.IsEnabled = true;
            SearchBox.IsEnabled = true;
            UpdateUi();
        }
    }
    async void OnAction(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string action }) return;
        if (action == "pdf" && ViewModel.Project is { } project)
        {
            QueuePdfWarmup();
            pdfIdle.Stop();
            var prepared = warmPdf;
            warmPdf = null;
            openPdfSource = new(project);
            OpenUtility(new PdfPage(project.Copy(), ViewModel.Day?.S("id") ?? "", CloseUtility, prepared, pdfSeed));
            return;
        }
        if (action is "new" or "open") CloseUtility();
        await ViewModel.Execute(action);
    }
    int utilityRevision;
    public void OpenUtility(UIElement page) { pdfIdle.Stop(); warmPdf?.Dispose(); warmPdf = null; utilityRevision++; if (UtilityHost.Content is IDisposable old) old.Dispose(); UtilityHost.Content = page; UtilityHost.Visibility = Visibility.Visible; EditorHost.Visibility = Visibility.Collapsed; Motion.Enter(page); tutorialGuide?.PreviewChanged(page is PdfPage); }
    public async void CloseUtility()
    {
        if (UtilityHost.Content == null) return;
        int revision = ++utilityRevision;
        if (UtilityHost.Content is UIElement page) await Motion.Exit(page);
        if (revision != utilityRevision) return;
        if (UtilityHost.Content is PdfPage pdf && tutorialGuide is { Step: TutorialGuide.LastStep } guide)
        {
            pdf.RemoveGuide(guide); Root.Children.Add(guide); guide.PreviewChanged(false);
        }
        if (UtilityHost.Content is PdfPage closedPdf)
        {
            if (openPdfSource?.TryGetTarget(out var source) == true && ReferenceEquals(source, ViewModel.Project))
                pdfSeed = closedPdf.ReusablePreview;
            openPdfSource = null;
        }
        if (UtilityHost.Content is IDisposable disposable) disposable.Dispose();
        UtilityHost.Content = null; UtilityHost.Visibility = Visibility.Collapsed; EditorHost.Visibility = Visibility.Visible; RefreshThemeSurfacesIfChanged(); Motion.Fade(EditorHost);
    }
    int notesRevision;
#if DEBUG
    internal int DayNotesRevision => notesRevision;
#endif
    string? notesDay, requestedNotes;
    async void UpdateDayNotes()
    {
        string day = ViewModel.Day?.S("id") ?? "";
        string text = ViewModel.DayNotes;
        bool changedDay = notesDay != day;
        // RefreshContent also notifies DayNotes after a reorder. Compare the requested
        // text (not the rendered text) so duplicate notifications do not interrupt a fade.
        if (!changedDay && requestedNotes == text) return;
        notesDay = day;
        requestedNotes = text;
        int revision = ++notesRevision;
        bool visible = !string.IsNullOrWhiteSpace(text);
        if (changedDay || !DayNotesHost.IsLoaded || !Motion.Enabled)
        {
            Motion.Reset(DayNotesText);
            DayNotesText.Text = text;
            DayNotesHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        if (!visible && DayNotesHost.Visibility == Visibility.Visible)
        {
            await Motion.FadeOut(DayNotesText);
            if (revision != notesRevision) return;
        }
        var positions = CaptureModulePositions();
        double dividerY = DayDivider.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point()).Y;
        DayNotesText.Text = text;
        DayNotesHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        // One layout pass; native reposition animations move the divider and cards.
        // Animating Height every frame relaid out the entire itinerary while scrolling.
        Modules.UpdateLayout();
        Motion.Reposition(DayDivider, dividerY - DayDivider.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point()).Y);
        AnimateModulePositions(positions);
        if (visible) Motion.Fade(DayNotesText);
    }
    internal void ShowSettings() => OpenUtility(new SettingsPage(ViewModel, CloseUtility, () => ShowTutorial(CloseUtility),AccountButton()));
    void OnHistory(object sender, RoutedEventArgs e) => ShowHistoryProjects();

    void ShowHistoryProjects()
    {
        var page = new Grid { Padding = new Thickness(32, 24, 32, 24), RowSpacing = 28 };
        page.RowDefinitions.Add(new() { Height = GridLength.Auto });
        page.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var back = new Button { Content = "← 返回", HorizontalAlignment = HorizontalAlignment.Left };
        back.Click += (_, _) => CloseUtility();
        page.Children.Add(back);
        page.Children.Add(new TextBlock { Text = "版本历史", FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
        var projects = new StackPanel { Spacing = 10 };
        projects.Children.Add(new TextBlock { Text = "选择项目", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        foreach (var project in ViewModel.Projects.Where(p => !p.Missing))
        {
            var choice = new Button
            {
                Content = new TextBlock { Text = project.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(14, 10, 14, 10)
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(choice, project.Name);
            choice.Click += async (_, _) =>
            {
                if (!projects.IsHitTestVisible) return;
                int revision = utilityRevision;
                projects.IsHitTestVisible = false;
                try
                {
                    if (ViewModel.IsCloud || ViewModel.Project?.S("id") != project.Id)
                        await ViewModel.Execute("project|" + project.Id);
                    else
                        await ViewModel.Flush();
                    if (utilityRevision == revision && ViewModel.Project?.S("id") == project.Id)
                        OpenUtility(new HistoryPage(ViewModel, ShowHistoryProjects));
                }
                finally { projects.IsHitTestVisible = true; }
            };
            projects.Children.Add(choice);
        }
        if (projects.Children.Count == 1) projects.Children.Add(new TextBlock { Text = "暂无可查看的项目。" });
        var scroll = new ScrollViewer
        {
            Content = projects,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MaxWidth = 900
        };
        Grid.SetRow(scroll, 1);
        page.Children.Add(scroll);
        OpenUtility(page);
    }

    void OnAppSettings(object sender, RoutedEventArgs e) => ShowSettings();
    TutorialGuide? tutorialGuide;
    TutorialWelcome? tutorialWelcome;
    TutorialSpotlight? tutorialSpotlight;
    TeachingTip? tutorialDialogTip;
    PlannerDialog? tutorialDialog;
    internal void TutorialDialogOpened(PlannerDialog dialog)
    {
        if (tutorialGuide == null) return;
        tutorialDialog = dialog;
        tutorialGuide.Visibility = Visibility.Collapsed;
        if (tutorialSpotlight != null) tutorialSpotlight.Visibility = Visibility.Collapsed;
        string title = dialog.Title is TextBlock heading ? heading.Text : dialog.Title?.ToString() ?? "";
        var (tipTitle, help) = tutorialGuide.Step switch
        {
            0 => ("给旅行起个名字", "在「项目名称」里写下目的地或旅行名称，然后点击「保存」。"),
            1 => ("这一天在哪里？", "选择日期，填写当天城市，然后点击「保存」。"),
            4 => ("启用预算", "在「规划选项」中打开「启用预算」，保存后点击「预算」标签。"),
            _ when dialog.Content is not FormEditor => ("选一种安排", "例如，游览景点选「景点与活动」，乘车选「交通」。"),
            _ => (title, "先填这项安排的主要信息。时间、金额和备注可以稍后再补，填好后点击「保存」。")
        };
        tutorialDialogTip = new TeachingTip { Title = tipTitle, Subtitle = help, Target = dialog.Part("BackgroundElement") ?? dialog.Part("Container"), PreferredPlacement = TeachingTipPlacementMode.Right, IsLightDismissEnabled = false, ShouldConstrainToRootBounds = true, MaxWidth = 300 };
        Root.Children.Add(tutorialDialogTip); tutorialDialogTip.IsOpen = true;
    }
    internal void TutorialDialogClosed(PlannerDialog dialog)
    {
        if (tutorialDialog != dialog) return;
        tutorialDialog = null;
        if (tutorialDialogTip != null) { tutorialDialogTip.IsOpen = false; Root.Children.Remove(tutorialDialogTip); tutorialDialogTip = null; }
        if (tutorialGuide != null) { tutorialGuide.Visibility = Visibility.Visible; lastTutorialRect = default; PositionTutorial(null, EventArgs.Empty); }
    }
    Windows.Foundation.Rect lastTutorialRect;
    bool tutorialPositionQueued;
    ScrollViewer? tutorialScroll;
    void QueueTutorialPosition()
    {
        if (tutorialGuide == null || tutorialPositionQueued) return;
        tutorialPositionQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            tutorialPositionQueued = false;
            PositionTutorial(null, EventArgs.Empty);
        });
    }
    void OnTutorialSizeChanged(object sender, SizeChangedEventArgs e) => QueueTutorialPosition();
    void OnTutorialTargetLoaded(object sender, RoutedEventArgs e) => QueueTutorialPosition();
    void OnTutorialScroll(object? sender, ScrollViewerViewChangedEventArgs e) => QueueTutorialPosition();
    void StopTutorialTracking()
    {
        Root.SizeChanged -= OnTutorialSizeChanged;
        if (tutorialGuide != null) tutorialGuide.SizeChanged -= OnTutorialSizeChanged;
        if (tutorialScroll != null) tutorialScroll.ViewChanged -= OnTutorialScroll;
        tutorialScroll = null;
        HighlightTutorial(-1);
        if (tutorialDialogTip != null)
        {
            tutorialDialogTip.IsOpen = false;
            tutorialDialogTip.Target = null;
            Root.Children.Remove(tutorialDialogTip);
            tutorialDialogTip = null;
        }
        tutorialDialog = null;
    }
    void PositionTutorial(object? sender, object e)
    {
        if (tutorialGuide == null || tutorialSpotlight == null) return;
        if (tutorialDialog != null) return;
        // Saving rebuilds module cards, so a grip found earlier can be gone; look again (bounded by gripRetries).
        if (tutorialGuide.Step == TutorialGuide.FirstTourStep && !(tutorialTarget is DragGrip grip && IsGuidedGrip(grip)) && gripRetries < 20) { HighlightTutorial(TutorialGuide.FirstTourStep); return; }
        var button = tutorialTarget;
        if (button == null) { if (tutorialSpotlight.Visibility == Visibility.Collapsed) return; tutorialSpotlight.Visibility = Visibility.Collapsed; tutorialGuide.HorizontalAlignment = HorizontalAlignment.Center; tutorialGuide.VerticalAlignment = VerticalAlignment.Center; tutorialGuide.Margin = new Thickness(20); return; }
        if (!(button.IsLoaded || OnScreen(button)) || button.ActualWidth <= 0) return;
        var point = button.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point());
        double x = Math.Clamp(point.X, 0, Root.ActualWidth), y = Math.Clamp(point.Y, 0, Root.ActualHeight);
        var rect = new Windows.Foundation.Rect(x, y, Math.Max(0, Math.Min(button.ActualWidth, Root.ActualWidth - x)), Math.Max(0, Math.Min(button.ActualHeight, Root.ActualHeight - y)));
        // Only target, viewport and guide-size changes request positioning.
        // Hover state changes must never feed back through a global layout observer.
        double cardWidth = Math.Min(390, Math.Max(120, Root.ActualWidth - 32));
        double cardHeight = tutorialGuide.ActualHeight > 0 ? tutorialGuide.ActualHeight : 260;
        double left = rect.Right + 20;
        double top = rect.Top;
        if (left + cardWidth > Root.ActualWidth - 16) { if (rect.Left >= cardWidth + 36) left = rect.Left - cardWidth - 20;
            else { left = rect.Right - cardWidth; top = rect.Bottom + cardHeight + 36 <= Root.ActualHeight ? rect.Bottom + 20 : rect.Top - cardHeight - 20; } }
        left = Math.Clamp(left, 16, Math.Max(16, Root.ActualWidth - cardWidth - 16));
        top = Math.Clamp(top, 16, Math.Max(16, Root.ActualHeight - cardHeight - 16));
        if (tutorialGuide.Step == TutorialGuide.LastStep)
        {
            tutorialSpotlight.Width = Root.ActualWidth; tutorialSpotlight.Height = Root.ActualHeight;
            tutorialSpotlight.Visibility = Visibility.Collapsed;
            return;
        }
        var margin = new Thickness(left, top, 0, 0);
        if (rect == lastTutorialRect && tutorialGuide.Margin == margin && tutorialSpotlight.Width == Root.ActualWidth && tutorialSpotlight.Height == Root.ActualHeight) return;
        lastTutorialRect = rect;
        tutorialSpotlight.Width = Root.ActualWidth; tutorialSpotlight.Height = Root.ActualHeight;
        tutorialSpotlight.Place(rect, Root.ActualWidth, Root.ActualHeight, button.CornerRadius.TopLeft, tutorialBlocking);
        tutorialGuide.Width = cardWidth; tutorialGuide.HorizontalAlignment = HorizontalAlignment.Left; tutorialGuide.VerticalAlignment = VerticalAlignment.Top; tutorialGuide.Margin = margin;
    }
    Control? tutorialTarget;
    // ListView card content can report IsLoaded = false while shown, so judge it by being laid out in the tree.
    static bool OnScreen(FrameworkElement element) => element.ActualWidth > 0 && element.XamlRoot != null && VisualTreeHelper.GetParent(element) != null;
    bool tutorialBlocking;
    int gripRetries;
    string? requestedGripId;
    bool IsGuidedGrip(DragGrip grip) => OnScreen(grip) && grip.DataContext is ItemRow row && row.Id == tutorialGuide?.NewItemId;
    void OnGuideGripLoaded(object sender, RoutedEventArgs args)
    {
        if (tutorialGuide?.Step == TutorialGuide.FirstTourStep && sender is DragGrip grip && IsGuidedGrip(grip))
            HighlightTutorial(TutorialGuide.FirstTourStep);
    }
    void HighlightTutorial(int step)
    {
        if (tutorialTarget != null)
        {
            tutorialTarget.SizeChanged -= OnTutorialSizeChanged;
            tutorialTarget.Loaded -= OnTutorialTargetLoaded;
        }
        // Hands-on steps shade the rest of the window; feature-tour steps only ring the target and leave it usable.
        tutorialBlocking = step < TutorialGuide.FirstTourStep;
        tutorialSpotlight?.SetBlocking(tutorialBlocking);
        tutorialTarget = step switch
        {
            0 => TutorialNewProject, 1 => TutorialAddDay, 2 => TutorialAddItem,
            3 => (Control?)Descendant<DragGrip>(Modules, IsGuidedGrip), // cards also hold a zero-width grip for the hidden layout
            4 => BudgetTab.Visibility == Visibility.Visible ? BudgetTab : ProjectSettingsButton,
            5 => TutorialExport,
            6 => (UtilityHost.Content as PdfPage)?.SaveButton,
            _ => null
        };
        if (step == 6 && UtilityHost.Content is PdfPage pdf && tutorialGuide != null && Root.Children.Contains(tutorialGuide))
        {
            Root.Children.Remove(tutorialGuide); pdf.PlaceGuide(tutorialGuide);
        }
        if (step != 3) requestedGripId = null;
        if (step == 3 && tutorialTarget == null && ViewModel.Items.FirstOrDefault(r => r.Id == tutorialGuide?.NewItemId) is { } row && requestedGripId != row.Id)
        {
            requestedGripId = row.Id;
            DispatcherQueue.TryEnqueue(() => { if (tutorialGuide?.Step == 3 && ViewModel.Items.Contains(row)) Modules.ScrollIntoView(row); });
        }
        // The module just saved may not have its card yet; look for its drag grip again after layout.
        if (step == TutorialGuide.FirstTourStep && tutorialTarget == null && tutorialGuide != null && gripRetries++ < 20)
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { if (tutorialGuide?.Step == TutorialGuide.FirstTourStep && tutorialTarget == null) HighlightTutorial(step); });
        if (step != TutorialGuide.FirstTourStep || tutorialTarget != null) gripRetries = 0;
        if (tutorialTarget != null)
        {
            tutorialTarget.SizeChanged += OnTutorialSizeChanged;
            tutorialTarget.Loaded += OnTutorialTargetLoaded;
            tutorialTarget.StartBringIntoView();
        }
        lastTutorialRect = default;
        QueueTutorialPosition();
    }
    public void ShowTutorial(Action finished)
    {
        CloseUtility();
        StopTutorialTracking();
        if (tutorialSpotlight != null) { Root.Children.Remove(tutorialSpotlight); tutorialSpotlight = null; }
        if (tutorialWelcome != null) Root.Children.Remove(tutorialWelcome);
        if (tutorialGuide != null) { Root.Children.Remove(tutorialGuide); tutorialGuide.Dispose(); }
        tutorialGuide = null; HighlightTutorial(-1);
        var welcome = new TutorialWelcome(() =>
        {
            RemoveWelcome();
            BeginTutorial(finished);
        }, () => { RemoveWelcome(); finished(); });
        tutorialWelcome = welcome;
        Grid.SetRowSpan(welcome, 2); Root.Children.Add(welcome);
    }
    void RemoveWelcome()
    {
        if (tutorialWelcome != null) Root.Children.Remove(tutorialWelcome);
        tutorialWelcome = null;
        TutorialNewProject.Focus(FocusState.Programmatic);
    }
    void BeginTutorial(Action finished)
    {
        ViewModel.SidebarVisible = true;
        tutorialSpotlight = new TutorialSpotlight(); Grid.SetRowSpan(tutorialSpotlight, 2); Root.Children.Add(tutorialSpotlight);
        var guide = new TutorialGuide(ViewModel, completed =>
        {
            StopTutorialTracking();
            if (tutorialSpotlight != null) { Root.Children.Remove(tutorialSpotlight); tutorialSpotlight = null; }
            if (tutorialGuide != null)
            {
                if (UtilityHost.Content is PdfPage pdf) pdf.RemoveGuide(tutorialGuide);
                Root.Children.Remove(tutorialGuide); tutorialGuide.Dispose(); tutorialGuide = null;
            }
            HighlightTutorial(-1);
            if (!completed) { finished(); return; }
            // Close with the same full-window card the tutorial opened with.
            CloseUtility();
            ViewModel.View = "itinerary";
            finished();
        }, HighlightTutorial);
        tutorialGuide = guide;
        Grid.SetRowSpan(guide, 2);
        Root.Children.Add(guide);
        Root.SizeChanged += OnTutorialSizeChanged;
        guide.SizeChanged += OnTutorialSizeChanged;
        tutorialScroll = Descendant<ScrollViewer>(Modules);
        if (tutorialScroll != null) tutorialScroll.ViewChanged += OnTutorialScroll;
        QueueTutorialPosition();
        Motion.Enter(guide);
    }
    void OnSelectDay(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { DataContext: DayLink day }) ViewModel.SelectedDay = day; }
    async void OnItemAction(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { Tag: string action, DataContext: ItemRow row }) { var positions = action is "up" or "down" ? CaptureModulePositions() : null; await ViewModel.Execute(action + "|" + row.Id); if (positions != null) AnimateModulePositions(positions); } }
    async void OnBookingAction(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { Tag: string action, DataContext: BookingRow row }) await ViewModel.Execute(action + "|" + row.Id); }
    async void OnProject(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { DataContext: ProjectLink row }) { CloseUtility(); await ViewModel.Execute("project|" + row.Id); if(connection!=null)RenderCloudLinks(); } }
    void Menu(FrameworkElement target, IEnumerable<(string Label, string Action)> actions, Windows.Foundation.Point? position = null) { var flyout = new MenuFlyout { ShouldConstrainToRootBounds = true }; foreach (var (label, command) in actions) { var item = new MenuFlyoutItem { Text = label }; item.Click += async (_, _) => await ViewModel.Execute(command); flyout.Items.Add(item); } if (position is { } point) flyout.ShowAt(target, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point }); else flyout.ShowAt(target); }
    static IEnumerable<(string Label, string Action)> ModuleActions(ItemRow row)
    {
        if (row.IsTransport) yield return ("添加返程交通", "item-return|" + row.Id);
        yield return ("复制", "item-copy|" + row.Id);
        yield return ("移动到其他日期", "item-move|" + row.Id);
        yield return ("删除", "item-delete|" + row.Id);
    }
    void OnItemMenu(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { DataContext: ItemRow row } target) Menu(target, ModuleActions(row)); }

    void OnProjectMenu(object sender, RightTappedRoutedEventArgs e) { if (sender is FrameworkElement { DataContext: ProjectLink row } target) { e.Handled = true; LocalMenu(target,row); } }

    string shownNotice = "";
    int noticeRevision;
    async void UpdateToast()
    {
        shownNotice = ViewModel.Notice; int ticket = ++noticeRevision;
        ToastText.Text = shownNotice; Toast.Visibility = shownNotice == "" ? Visibility.Collapsed : Visibility.Visible;
        if (shownNotice == "") return;
        Motion.Reset(Toast); Motion.Fade(Toast); await Task.Delay(2500);
        if (ticket != noticeRevision) return; await Motion.Exit(Toast); if (ticket == noticeRevision) ViewModel.Notice = "";
    }
    void OnModuleRightTapped(object sender, RightTappedRoutedEventArgs e) { if (sender is FrameworkElement { DataContext: ItemRow row } target) { e.Handled = true; Menu(target, ModuleActions(row), e.GetPosition(target)); } }
    void OnBlankRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (e.Handled || !ViewModel.HasProject || IsDragging) return;
        // Only the itinerary's empty surface; controls retain their own menus.
        for (var element = e.OriginalSource as DependencyObject; element != null && element != ItineraryPage; element = VisualTreeHelper.GetParent(element))
            if (element is ButtonBase or TextBox or ComboBox or ScrollBar) return;
        var menu = new MenuFlyout { ShouldConstrainToRootBounds = true };
        var add = new MenuFlyoutItem { Text = "添加模块" };
        add.Click += async (_, _) => await ViewModel.Execute("item-new");
        var undo = new MenuFlyoutItem { Text = "撤销", IsEnabled = ViewModel.CanUndo };
        undo.Click += async (_, _) => await ViewModel.Execute("undo");
        menu.Items.Add(add); menu.Items.Add(undo);
        menu.ShowAt(ItineraryPage, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = e.GetPosition(ItineraryPage) });
        e.Handled = true;
    }
    async void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (loadingWorkspace || tutorialWelcome != null) return;
        if (e.Key == VirtualKey.Escape && IsDragging) { CancelModuleDrag(); e.Handled = true; return; }
        bool ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down); bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (ctrl && e.Key is VirtualKey.F or VirtualKey.K) { e.Handled = true; FocusSearch(); return; }
        if (ctrl && e.Key == VirtualKey.S) { e.Handled = true; await ViewModel.Execute(shift ? "save-as" : "save"); return; }
        if (e.OriginalSource is TextBox or ComboBox) return; string? command = ctrl ? e.Key switch { VirtualKey.Z => shift ? "redo" : "undo", VirtualKey.Y => "redo", VirtualKey.O => "open", VirtualKey.N => "new", _ => null } : e.Key switch { VirtualKey.Delete => "item-delete", VirtualKey.Enter => "item-edit", _ => null }; if (command != null) { e.Handled = true; await ViewModel.Execute(command); }
    }
    async void OnFiles(object sender, DragEventArgs e) { if (loadingWorkspace || !e.DataView.Contains(StandardDataFormats.StorageItems)) return; var deferral = e.GetDeferral(); try { var items = await e.DataView.GetStorageItemsAsync(); var path = items.FirstOrDefault()?.Path; if (path != null) await ViewModel.OpenPath(path); } catch (Exception error) { Report(error.Message); } finally { deferral.Complete(); } }
    async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (closing) return; args.Cancel = true;
        string? failure = null;
        try { await ViewModel.Flush(); }
        catch (Exception e) { failure = e.Message; }
        // A persistent save failure (file moved or edited externally) must not trap the user in the window.
        if (failure != null && !await ConfirmDiscard(failure)) return;
        closing = true; Close();
    }
    async Task<bool> ConfirmDiscard(string failure)
    {
        try { return await new Trip.App.Services.Dialogs().Confirm("保存失败", failure + "\n\n可取消后使用“另存为”保存修改。仍要放弃未保存的修改并退出吗？"); }
        catch (Exception) { Report("保存尚未完成，请先关闭当前对话框或另存后再退出。" + failure); return false; }
    }
}
