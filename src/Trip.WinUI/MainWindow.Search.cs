using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Trip.Core;
using Trip.WinUI.Views;
using Windows.Graphics;
using Windows.System;

namespace Trip.WinUI;

// Title-bar search across all projects, plus the version-history page.
public sealed partial class MainWindow
{
    Microsoft.UI.Dispatching.DispatcherQueueTimer? searchSettle;
    List<SearchHit> searchHits = [];
    public AutoSuggestBox SearchField => SearchBox;

    void InitializeSearch()
    {
        searchSettle = DispatcherQueue.CreateTimer(); searchSettle.Interval = TimeSpan.FromMilliseconds(120); searchSettle.IsRepeating = false;
        searchSettle.Tick += (_, _) => RunSearch();
        // The title bar swallows pointer input; the search box rectangle must be a passthrough region.
        SearchBox.SizeChanged += (_, _) => UpdateTitleBarRegions();
        TitleDrag.SizeChanged += (_, _) => PositionSearch(false);
        TitleBrand.SizeChanged += (_, _) => PositionSearch(false);
        Root.Loaded += (_, _) => { PositionSearch(false); Root.XamlRoot.Changed += (_, _) => UpdateTitleBarRegions(); };
        ViewModel.FocusItemRequested += FocusItem;
        ViewModel.HistoryRequested += () => OpenUtility(new HistoryPage(ViewModel, CloseUtility));
    }

    // Centre over the editing area to the right of the sidebar, as the page content is; keep clear
    // of the app name on the left and the caption buttons (title-bar padding) on the right.
    internal void PositionSearch(bool slide)
    {
        double total = TitleDrag.ActualWidth; if (total <= 0) return;
        double pane = PaneTarget;
        double padLeft = TitleDrag.Padding.Left, minX = padLeft + TitleBrand.ActualWidth + 16, maxRight = total - TitleDrag.Padding.Right - 8;
        double width = Math.Clamp(maxRight - minX, 160, 400);
        double x = Math.Clamp(pane + (total - pane - width) / 2, minX, Math.Max(minX, maxRight - width));
        double previous = SearchBox.Margin.Left, margin = Math.Round(x - padLeft);
        SearchBox.Width = width; SearchBox.Margin = new Thickness(margin, 0, 0, 0);
        // While the sidebar slides, the box glides on the compositor with the same duration and curve.
        if (slide) Motion.SlideX(SearchBox, previous - margin, PaneMs);
        // Registering the region is a call into the window manager; do it once the sidebar has settled.
        if (!PaneMoving) DispatcherQueue.TryEnqueue(UpdateTitleBarRegions);
    }

    void UpdateTitleBarRegions()
    {
        if (SearchBox.XamlRoot == null || SearchBox.ActualWidth <= 0) return;
        double scale = SearchBox.XamlRoot.RasterizationScale;
        var origin = SearchBox.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
        var rect = new RectInt32((int)Math.Round(origin.X * scale), (int)Math.Round(origin.Y * scale), (int)Math.Round(SearchBox.ActualWidth * scale), (int)Math.Round(SearchBox.ActualHeight * scale));
        InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, [rect]);
    }

    void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        searchSettle?.Stop(); searchSettle?.Start();
    }
    internal void RunSearch()
    {
        var query = SearchBox.Text.Trim();
        if (query == "") { searchHits = []; SearchBox.ItemsSource = null; SearchBox.IsSuggestionListOpen = false; return; }
        searchHits = ViewModel.Search(query);
        // An inert row keeps the list open so "no results" is visible rather than silent.
        SearchBox.ItemsSource = searchHits.Count > 0 ? searchHits : new List<SearchHit> { new(SearchKind.Project, "", "", "", $"没有找到“{query}”", "可以搜索城市、景点、车次、备注或确认号；多个词用空格分隔", "", 0) };
        SearchBox.IsSuggestionListOpen = true;
    }
    async void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        searchSettle?.Stop();
        if (args.ChosenSuggestion == null) RunSearch();
        var hit = args.ChosenSuggestion as SearchHit ?? searchHits.FirstOrDefault();
        if (hit == null || hit.ProjectId == "") return;
        await OpenSearchHit(hit);
    }
    internal async Task OpenSearchHit(SearchHit hit)
    {
        SearchBox.IsSuggestionListOpen = false; SearchBox.Text = ""; searchHits = []; SearchBox.ItemsSource = null;
        CloseUtility();
        await ViewModel.Navigate(hit);
        if (hit.ItemId == "") Modules.Focus(FocusState.Programmatic);
    }
    void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || SearchBox.Text == "") return;
        SearchBox.Text = ""; searchHits = []; SearchBox.ItemsSource = null; SearchBox.IsSuggestionListOpen = false; e.Handled = true;
    }
    void FocusSearch() { SearchBox.Focus(FocusState.Keyboard); if (Descendant<TextBox>(SearchBox) is TextBox box) box.SelectAll(); }

    // Scroll the found module into view and pulse it, after the day's list has been rebuilt.
    void FocusItem(string id) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
    {
        var row = ViewModel.Items.FirstOrDefault(r => r.Id == id); if (row == null) return;
        // Select on the list itself: its two-way binding can push an empty selection while rows are realized.
        Modules.SelectedItem = row; ViewModel.SelectedItem = id;
        Modules.ScrollIntoView(row, ScrollIntoViewAlignment.Leading); Modules.UpdateLayout();
        if (Modules.ContainerFromItem(row) is ListViewItem container) { container.Focus(FocusState.Programmatic); Motion.Fade(container, .25f); }
    });
}
