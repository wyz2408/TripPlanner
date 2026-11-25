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
using Windows.Storage;
using Windows.Storage.Streams;

namespace Trip.WinUI.Views;

public sealed class PdfPage : Grid, IDisposable
{
    readonly JsonObject project;
    readonly ComboBox mode;
    readonly CheckBox costs = new() { Content = "显示金额", IsChecked = true };
    readonly CheckBox notes = new() { Content = "显示备注", IsChecked = true };
    readonly CheckBox each = new() { Content = "每天另起一页", IsChecked = false };
    readonly ListView preview = new() { SelectionMode = ListViewSelectionMode.None, HorizontalContentAlignment = HorizontalAlignment.Center };
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Opacity = .75 };
    readonly TextBlock pageCount = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly Button save = new() { Content = "保存 PDF", IsEnabled = false };
    readonly SemaphoreSlim generateGate = new(1, 1);
    readonly SemaphoreSlim renderGate = new(2, 2);
    readonly List<string> temporary = [];
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer resizeSettle;
    Windows.Data.Pdf.PdfDocument? document;
    PrintLayout? layout;
    int revision;
    bool disposed;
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

    public PdfPage(JsonObject project, string day, Action back)
    {
        this.project = project;
        Padding = new Thickness(28, 20, 28, 20); RowSpacing = 20; ColumnSpacing = 24;
        RowDefinitions.Add(new() { Height = GridLength.Auto }); RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new() { Width = new GridLength(210) }); ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var heading = new Grid(); heading.ColumnDefinitions.Add(new()); heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        var close = new Button { Content = "← 返回行程" }; close.Click += (_, _) => back(); title.Children.Add(close); title.Children.Add(new TextBlock { Text = "导出 PDF", FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.Bold }); heading.Children.Add(title); SetColumn(pageCount, 1); heading.Children.Add(pageCount); SetColumnSpan(heading, 2); Children.Add(heading);
        mode = new ClickComboBox { Header = "文档类型", HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = ExportService.Modes.Where(x => x.Key != "budget" || project.Features().B("budget")).Select(x => new Choice(x.Key, x.Value)).ToList(), DisplayMemberPath = "Label", SelectedValuePath = "Key", SelectedValue = "itinerary" };
        options.Children.Add(mode); options.Children.Add(costs); options.Children.Add(notes); options.Children.Add(each);
        save.Style = (Style)Application.Current.Resources["AccentButtonStyle"]; save.HorizontalAlignment = HorizontalAlignment.Stretch; save.Click += async (_, _) => await Save(); options.Children.Add(save); options.Children.Add(status);
        var optionsScroll = new ScrollViewer { Content = options, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; SetRow(optionsScroll, 1); Children.Add(optionsScroll);
        preview.ItemTemplate = (DataTemplate)XamlReader.Load("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Border Background='White' Margin='12,12,12,20' BorderBrush='{ThemeResource PaperStrokeBrush}' BorderThickness='1' CornerRadius='2'><Image Width='{Binding Width}' Height='{Binding Height}' Stretch='Uniform'/></Border></DataTemplate>");
        preview.ContainerContentChanging += OnSheet;
        // Re-laying out the sheets re-renders every visible page, so wait until a window resize settles.
        resizeSettle = DispatcherQueue.CreateTimer(); resizeSettle.Interval = TimeSpan.FromMilliseconds(150); resizeSettle.IsRepeating = false;
        resizeSettle.Tick += (_, _) => { if (!disposed && document != null) SetSheets(); };
        preview.SizeChanged += (_, _) => { if (document != null) { resizeSettle.Stop(); resizeSettle.Start(); } };
        ScrollViewer.SetHorizontalScrollBarVisibility(preview, ScrollBarVisibility.Disabled);
        var paper = new Border { CornerRadius = new CornerRadius(12), Child = preview };
        void Stage() => paper.Background = Palette.Get("PreviewStageBrush", this);
        Stage(); ActualThemeChanged += (_, _) => Stage();
        SetColumn(paper, 1); SetRow(paper, 1); Children.Add(paper);
        mode.SelectionChanged += async (_, _) => await Generate();
        foreach (var box in new[] { costs, notes, each }) { box.Checked += async (_, _) => await Generate(); box.Unchecked += async (_, _) => await Generate(); }
        Loaded += async (_, _) => await Generate();
        _ = Task.Run(SweepStalePreviews);
    }
    void SetSheets()
    {
        if (document == null || layout == null) return;
        double width = Math.Clamp(preview.ActualWidth - 64, 240, 1000);
        var sheets = Enumerable.Range(0, (int)document.PageCount).Select(i => new Sheet((uint)i, width, width * layout.Height / layout.Width)).ToList();
        if (preview.ItemsSource is List<Sheet> old && old.Count == sheets.Count && (old.Count == 0 || Math.Abs(old[0].Width - width) < 1)) return;
        preview.ItemsSource = sheets; pageCount.Text = $"{sheets.Count} 页 · A4";
    }
    async void OnSheet(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        var border = args.ItemContainer.ContentTemplateRoot as Border;
        if (border?.Child is not Image image) return;
        image.Source = null; image.Tag = null;
        if (args.InRecycleQueue || args.Item is not Sheet sheet || document == null) return;
        var source = document; int ticket = revision; image.Tag = sheet;
        await renderGate.WaitAsync();
        try
        {
            if (disposed || ticket != revision || !ReferenceEquals(image.Tag, sheet)) return;
            using var page = source.GetPage(sheet.Index); using var stream = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(stream, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = (uint)Math.Clamp(sheet.Width * (XamlRoot?.RasterizationScale ?? 1.5), 600, 2400) });
            var bitmap = new BitmapImage(); await bitmap.SetSourceAsync(stream);
            if (!disposed && ticket == revision && ReferenceEquals(image.Tag, sheet)) image.Source = bitmap;
        }
        catch (Exception e) { if (!disposed && ticket == revision) status.Text = "预览失败：" + e.Message; }
        finally { renderGate.Release(); }
    }
    async Task Generate()
    {
        int ticket = ++revision; save.IsEnabled = false;
        bool detailed = mode.SelectedValue as string == "itinerary";
        each.Visibility = detailed ? Visibility.Visible : Visibility.Collapsed;
        var options = new ExportOptions(mode.SelectedValue as string ?? "itinerary", costs.IsChecked == true, notes.IsChecked == true, detailed && each.IsChecked == true);
        // Coalesce rapid option changes before starting PDF layout/rendering.
        await Task.Delay(100);
        if (disposed || ticket != revision) return;
        await generateGate.WaitAsync();
        Directory.CreateDirectory(Trip.Storage.WorkspaceStore.TempFolder);
        string temp = Path.Combine(Trip.Storage.WorkspaceStore.TempFolder, "TripPlanner-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            if (disposed || ticket != revision) return;
            var prepared = await Task.Run(() => { var result = ExportService.Layout(project, options, ""); ExportService.Save(result, temp); return result; });
            if (disposed || ticket != revision) return;
            var loaded = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(temp));
            if (disposed || ticket != revision) return;
            temporary.Add(temp); document = loaded; layout = prepared; preview.ItemsSource = null; SetSheets();
            foreach (var old in temporary.Where(x => x != temp).ToList()) { TryDelete(old); if (!File.Exists(old)) temporary.Remove(old); }
            status.Text = ""; save.IsEnabled = true; // clears an earlier preview error
        }
        catch (Exception e) { if (!disposed && ticket == revision) status.Text = e.Message; }
        finally { generateGate.Release(); if (!temporary.Contains(temp)) TryDelete(temp); }
    }
    async Task Save()
    {
        if (layout == null) return;
        try
        {
            var file = await new Dialogs().SaveFile(Trip.Storage.WorkspaceStore.SafeName(project.S("name")) + "_" + ExportService.Modes[(string)mode.SelectedValue], "pdf");
            if (file == null) return;
            var prepared = layout;
            await Task.Run(() => ExportService.Save(prepared, file)); App.Main.Report("PDF 已保存");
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
    public void Dispose() { disposed = true; revision++; resizeSettle.Stop(); preview.ItemsSource = null; document = null; foreach (var path in temporary) TryDelete(path); }
}
