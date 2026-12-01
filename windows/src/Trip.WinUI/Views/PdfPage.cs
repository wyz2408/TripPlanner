using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Trip.App.Services;
using Trip.App.ViewModels;
using Trip.Core;
using Trip.Pdf;
using Trip.WinUI.Services;
using Windows.Graphics.Imaging;

namespace Trip.WinUI.Views;

public sealed class PdfPage : Grid, IDisposable
{
    JsonObject? project;
    readonly ComboBox mode;
    readonly Button close = new() { Content = "← 返回行程" };
    readonly Border paper = new() { CornerRadius = new CornerRadius(12) };
    readonly Action back;
    readonly CheckBox costs = new() { Content = "显示金额", IsChecked = true };
    readonly CheckBox notes = new() { Content = "显示备注", IsChecked = true };
    readonly CheckBox each = new() { Content = "每天另起一页", IsChecked = false };
    readonly ListView preview = new() { SelectionMode = ListViewSelectionMode.None, HorizontalContentAlignment = HorizontalAlignment.Center };
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Opacity = .75 };
    readonly TextBlock pageCount = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly Button save = new() { Content = "保存 PDF", IsEnabled = false };
    static DataTemplate? sheetTemplate;
    static ItemsPanelTemplate? sheetsPanel;
    readonly HashSet<Image> loadedImages = [];
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer resizeSettle;
    PreviewWorker? worker;
    Task<(int Pages, double Aspect)>? preparing;
    ExportOptions? activeOptions;
    static readonly ExportOptions DefaultOptions = new();
    internal sealed record PreviewSeed(int Pages, double Aspect, byte[] FirstImage, byte[]? Document);
    internal PreviewSeed? ReusablePreview { get; private set; }
    int pages;
    // The page owns an immutable project snapshot. Cache only finished PDF bytes, never renderers
    // or page bitmaps. Bound the total across every combination of display options.
    const int CacheLimit = 4 * 1024 * 1024;
    readonly Dictionary<ExportOptions, byte[]> documents = [];
    readonly Queue<ExportOptions> insertionOrder = new();
    int cachedBytes;
    double pageAspect;
    int revision;
    bool disposed;
    internal int? WorkerId => worker?.Id;
    internal Button SaveButton => save;
    readonly StackPanel options = new() { Spacing = 18 };
    internal void PlaceGuide(TutorialGuide guide)
    {
        save.BorderThickness = new Thickness(2);
        save.BorderBrush = Palette.Get("TutorialHighlightBrush", save);
        ColumnDefinitions[0].Width = new GridLength(320);
        guide.Width = double.NaN; guide.Margin = new Thickness(0);
        guide.HorizontalAlignment = HorizontalAlignment.Stretch;
        options.Children.Insert(options.Children.IndexOf(save) + 1, guide);
    }
    internal void RemoveGuide(TutorialGuide guide)
    {
        save.ClearValue(Control.BorderBrushProperty); save.ClearValue(Control.BorderThicknessProperty);
        options.Children.Remove(guide);
        ColumnDefinitions[0].Width = new GridLength(210);
    }
    public bool IsReady => save.IsEnabled;
    public int PreviewPageCount => preview.Items.Count;
    public sealed record Sheet(uint Index, double Width, double Height);

    internal const int InitialPreviewWidth = 1200;
    internal sealed class WarmPreview : IDisposable
    {
        internal PreviewWorker Worker { get; }
        internal Task<(int Pages, double Aspect)> Prepared { get; }
        internal Task<byte[]?> FirstImage { get; }

        internal WarmPreview(JsonObject snapshot)
        {
            Worker = StartWorker();
            Prepared = Worker.Prepare(snapshot, DefaultOptions);
            FirstImage = RenderFirst();
        }

        async Task<byte[]?> RenderFirst()
        {
            try
            {
                await Prepared;
                return await Worker.Render(0, InitialPreviewWidth, () => true);
            }
            catch (Exception) { return null; } // The normal UI path handles generation failures.
        }
        internal async Task<PreviewSeed?> ReadSeed()
        {
            var image = await FirstImage;
            if (image == null || image.Length > CacheLimit) return null;
            var (pages, aspect) = await Prepared;
            byte[]? document = null;
            try
            {
                using var file = new FileStream(Worker.FilePath, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete, 4096, useAsync: true);
                if (file.Length <= CacheLimit - image.Length)
                {
                    document = new byte[(int)file.Length];
                    await file.ReadExactlyAsync(document);
                }
            }
            catch (IOException) { document = null; }
            return new(pages, aspect, image, document);
        }

        public void Dispose() => Worker.Dispose();
    }

    static PreviewWorker StartWorker()
    {
        var folder = Trip.Storage.WorkspaceStore.TempFolder;
        Directory.CreateDirectory(folder);
        return new PreviewWorker(Path.Combine(folder, $"TripPlanner-{Guid.NewGuid():N}.pdf"));
    }

    WarmPreview? warmPreview;
    public PdfPage(JsonObject project, string day, Action back) : this(project, day, back, null, null) { }

    internal PdfPage(JsonObject project, string day, Action back, WarmPreview? warmPreview, PreviewSeed? seed)
    {
        this.project = project;
        this.warmPreview = warmPreview;
        ReusablePreview = seed;
        this.back = back;
        Padding = new Thickness(28, 20, 28, 20); RowSpacing = 20; ColumnSpacing = 24;
        RowDefinitions.Add(new() { Height = GridLength.Auto }); RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new() { Width = new GridLength(210) }); ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var heading = new Grid(); heading.ColumnDefinitions.Add(new()); heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        close.Click += OnBack; title.Children.Add(close); title.Children.Add(new TextBlock { Text = "导出 PDF", FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.Bold }); heading.Children.Add(title); SetColumn(pageCount, 1); heading.Children.Add(pageCount); SetColumnSpan(heading, 2); Children.Add(heading);
        mode = new ClickComboBox { Header = "文档类型", HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = ExportService.Modes.Where(x => x.Key != "budget" || this.project!.Features().B("budget")).Select(x => new Choice(x.Key, x.Value)).ToList(), DisplayMemberPath = "Label", SelectedValuePath = "Key", SelectedValue = "itinerary" };
        options.Children.Add(mode); options.Children.Add(costs); options.Children.Add(notes); options.Children.Add(each);
        save.Style = (Style)Application.Current.Resources["AccentButtonStyle"]; save.HorizontalAlignment = HorizontalAlignment.Stretch; save.Click += OnSave; options.Children.Add(save); options.Children.Add(status);
        var optionsScroll = new ScrollViewer { Content = options, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; SetRow(optionsScroll, 1); Children.Add(optionsScroll);
        preview.ItemTemplate = sheetTemplate ??= (DataTemplate)XamlReader.Load("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Border Background='White' Margin='12,12,12,20' BorderBrush='{ThemeResource PaperStrokeBrush}' BorderThickness='1' CornerRadius='2'><Image Width='{Binding Width}' Height='{Binding Height}' Stretch='Uniform'/></Border></DataTemplate>");
        preview.ItemsPanel = sheetsPanel ??= (ItemsPanelTemplate)XamlReader.Load(
            "<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><ItemsStackPanel CacheLength='0'/></ItemsPanelTemplate>");
        preview.ContainerContentChanging += OnSheet;
        // Re-laying out the sheets re-renders every visible page, so wait until a window resize settles.
        resizeSettle = DispatcherQueue.CreateTimer(); resizeSettle.Interval = TimeSpan.FromMilliseconds(150); resizeSettle.IsRepeating = false;
        resizeSettle.Tick += OnResizeSettled;
        preview.SizeChanged += OnPreviewSizeChanged;
        ScrollViewer.SetHorizontalScrollBarVisibility(preview, ScrollBarVisibility.Disabled);
        paper.Child = preview;
        ApplyStageTheme();
        ActualThemeChanged += OnThemeChanged;
        SetColumn(paper, 1); SetRow(paper, 1); Children.Add(paper);
        mode.SelectionChanged += OnModeChanged;
        foreach (var box in new[] { costs, notes, each }) { box.Checked += OnOptionsChanged; box.Unchecked += OnOptionsChanged; }
        Loaded += OnLoaded;
        _ = Task.Run(SweepStalePreviews);
    }
    void OnBack(object sender, RoutedEventArgs args) => back();
    async void OnSave(object sender, RoutedEventArgs args) => await Save();
    async void OnLoaded(object sender, RoutedEventArgs args) => await Generate(immediate: true);
    async void OnOptionsChanged(object sender, RoutedEventArgs args) => await Generate();
    async void OnModeChanged(object sender, SelectionChangedEventArgs args) => await Generate();
    void ApplyStageTheme() => paper.Background = Palette.Get("PreviewStageBrush", this);
    void OnThemeChanged(FrameworkElement sender, object args) => ApplyStageTheme();
    void OnResizeSettled(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!disposed && pages > 0) SetSheets();
    }
    void OnPreviewSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (pages == 0) return;
        resizeSettle.Stop();
        resizeSettle.Start();
    }
    void SetSheets()
    {
        if (pages == 0) return;
        double width = Math.Clamp(preview.ActualWidth - 64, 240, 1000);
        var sheets = Enumerable.Range(0, pages).Select(i => new Sheet((uint)i, width, width * pageAspect)).ToList();
        if (preview.ItemsSource is List<Sheet> old && old.Count == sheets.Count && (old.Count == 0 || Math.Abs(old[0].Width - width) < 1)) return;
        preview.ItemsSource = sheets; pageCount.Text = $"{sheets.Count} 页 · A4";
    }
    async void OnSheet(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        var border = args.ItemContainer.ContentTemplateRoot as Border;
        if (border?.Child is not Image image) return;
        ReleaseImage(image);
        if (args.InRecycleQueue || args.Item is not Sheet sheet || pages == 0) return;
        int ticket = revision; image.Tag = sheet;
        var active = worker;
        if (active == null) return;
        bool Current() => !disposed && ticket == revision && ReferenceEquals(image.Tag, sheet);
        try
        {
            int width = (int)Math.Clamp(sheet.Width * (XamlRoot?.RasterizationScale ?? 1.5), 600, 2400);
            bool defaultFirst = sheet.Index == 0 && activeOptions == DefaultOptions;
            byte[]? encoded = defaultFirst ? ReusablePreview?.FirstImage : null;
            if (encoded == null && sheet.Index == 0 && warmPreview is { } warm && ReferenceEquals(warm.Worker, active))
            {
                encoded = await warm.FirstImage;
                if (ReferenceEquals(warmPreview, warm)) warmPreview = null;
            }
            if (encoded == null && Current())
            {
                if (preparing != null) await preparing;
                if (Current()) encoded = await active.Render(sheet.Index, width, Current);
            }
            if (encoded == null || !Current()) return;
            if (defaultFirst && ReusablePreview == null && encoded.Length <= CacheLimit)
            {
                documents.TryGetValue(DefaultOptions, out var document);
                ReusablePreview = new(pages, pageAspect, encoded,
                    document != null && document.Length + encoded.Length <= CacheLimit ? document : null);
            }
            using var buffer = new MemoryStream(encoded, writable: false);
            using var stream = buffer.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            if (!Current()) return;
            var source = new SoftwareBitmapSource();
            try
            {
                await source.SetBitmapAsync(bitmap);
                if (Current())
                {
                    image.Source = source;
                    loadedImages.Add(image);
                    source = null;
                }
            }
            finally { source?.Dispose(); }
        }
        catch (Exception e) { if (Current()) status.Text = "预览失败：" + e.Message; }
    }
    void ReleaseImage(Image image)
    {
        loadedImages.Remove(image);
        var surface = image.Source as SoftwareBitmapSource;
        image.Source = null;
        image.Tag = null;
        surface?.Dispose();
    }
    void ReleasePreview()
    {
        pages = 0;
        preparing = null;
        worker?.Dispose();
        worker = null;
        foreach (var image in loadedImages.ToArray()) ReleaseImage(image);
        preview.ItemsSource = null;
        pageCount.Text = "";
    }
    async Task Generate(bool immediate = false)
    {
        int ticket = ++revision; save.IsEnabled = false;
        var warm = immediate ? warmPreview : null;
        if (!immediate)
        {
            warmPreview?.Dispose();
            warmPreview = null;
        }
        ReleasePreview();
        bool detailed = mode.SelectedValue as string == "itinerary";
        each.Visibility = detailed ? Visibility.Visible : Visibility.Collapsed;
        var options = new ExportOptions(mode.SelectedValue as string ?? "itinerary", costs.IsChecked == true, notes.IsChecked == true, detailed && each.IsChecked == true);
        // Coalesce rapid option changes before starting PDF layout/rendering.
        if (!immediate) await Task.Delay(60);
        if (disposed || ticket != revision) return;
        try
        {
            var active = worker = warm?.Worker ?? StartWorker();
            activeOptions = options;
            var seed = options == DefaultOptions ? ReusablePreview : null;
            documents.TryGetValue(options, out var cached);
            cached ??= seed?.Document;
            preparing = warm?.Prepared ?? active.Prepare(project!, options, cached);
            if (seed != null)
            {
                pages = seed.Pages;
                pageAspect = seed.Aspect;
                SetSheets();
            }
            (int Pages, double Aspect) prepared;
            try { prepared = await preparing; }
            catch when (warm != null && !disposed && ticket == revision)
            {
                warm.Dispose();
                warmPreview = null;
                active = worker = StartWorker();
                preparing = active.Prepare(project!, options, cached);
                prepared = await preparing;
            }
            if (disposed || ticket != revision) return;
            pages = prepared.Pages;
            pageAspect = prepared.Aspect;
            SetSheets();
            status.Text = ""; save.IsEnabled = true;
            if (cached == null) await RememberDocument(active, options, ticket);
        }
        catch (Exception e)
        {
            if (!disposed && ticket == revision) { ReleasePreview(); status.Text = e.Message; }
        }
    }
    async Task RememberDocument(PreviewWorker active, ExportOptions options, int ticket)
    {
        try
        {
            using var file = new FileStream(active.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, true);
            if (file.Length > CacheLimit) return;
            var bytes = new byte[(int)file.Length];
            await file.ReadExactlyAsync(bytes);
            if (disposed || revision != ticket) return;
            while (cachedBytes + bytes.Length > CacheLimit && insertionOrder.TryDequeue(out var oldest))
                if (documents.Remove(oldest, out var evicted)) cachedBytes -= evicted.Length;
            documents.Add(options, bytes);
            insertionOrder.Enqueue(options);
            cachedBytes += bytes.Length;
            if (options == DefaultOptions && ReusablePreview is { Document: null } first &&
                first.FirstImage.Length + bytes.Length <= CacheLimit)
                ReusablePreview = first with { Document = bytes };
        }
        catch (IOException) { /* A replaced preview can already have removed its temporary file. */ }
    }
    async Task Save()
    {
        if (worker == null || project == null || !save.IsEnabled) return;
        try
        {
            using var source = new FileStream(worker.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var file = await new Dialogs().SaveFile(Trip.Storage.WorkspaceStore.SafeName(project.S("name")) + "_" + ExportService.Modes[(string)mode.SelectedValue], "pdf");
            if (file == null) return;
            string staging = Path.Combine(Path.GetDirectoryName(file)!, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var target = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await source.CopyToAsync(target);
                await SafeFile.CommitAsync(staging, file);
                App.Main.Report("PDF 已保存");
            }
            finally { TryDelete(staging); }
        }
        catch (Exception e) { status.Text = e.Message; }
    }
    static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    // Preview documents can still hold their file when the page is disposed; sweep leftovers from earlier sessions.
    static void SweepStalePreviews()
    {
        try { if (!Directory.Exists(Trip.Storage.WorkspaceStore.TempFolder)) return; foreach (var path in Directory.EnumerateFiles(Trip.Storage.WorkspaceStore.TempFolder, "TripPlanner-*.pdf")) if (File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddHours(-1)) TryDelete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Loaded -= OnLoaded;
        mode.SelectionChanged -= OnModeChanged;
        foreach (var box in new[] { costs, notes, each })
        {
            box.Checked -= OnOptionsChanged;
            box.Unchecked -= OnOptionsChanged;
        }
        close.Click -= OnBack;
        save.Click -= OnSave;
        ActualThemeChanged -= OnThemeChanged;
        preview.SizeChanged -= OnPreviewSizeChanged;
        resizeSettle.Tick -= OnResizeSettled;
        revision++;
        resizeSettle.Stop();
        warmPreview?.Dispose();
        warmPreview = null;
        ReleasePreview();
        preview.ContainerContentChanging -= OnSheet;
        documents.Clear(); insertionOrder.Clear(); cachedBytes = 0;
        ReusablePreview = null;
        project = null;
    }
}
