using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Trip.App.ViewModels;
using Trip.Core;
using Trip.Storage;

namespace Trip.WinUI.Views;

// Version history: local snapshots on the left; the selected version's changes and content on the
// right. Restoring keeps a backup of the current state and stays undoable (Ctrl+Z).
public sealed class HistoryPage : Grid
{
    static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-CN");
    readonly MainViewModel vm;
    readonly Action back;
    readonly ListView list = new() { SelectionMode = ListViewSelectionMode.Single };
    readonly TextBlock empty = new() { Text = "还没有历史版本。项目每次保存后会自动记录。", TextWrapping = TextWrapping.Wrap, Opacity = .7, Margin = new Thickness(12) };
    readonly StackPanel preview = new() { Spacing = 14 };
    readonly Button restore = new() { Content = "恢复此版本", MinHeight = 36 };
    readonly Button copy = new() { Content = "另存为新项目", MinHeight = 36 };
    readonly Button rename = new() { Content = "命名", MinHeight = 36 };
    readonly Button delete = new() { Content = "删除", MinHeight = 36 };
    List<HistoryEntry> entries = [];
    HistoryEntry? selected;
    int revision;
    public IReadOnlyList<HistoryEntry> Entries => entries;
    public HistoryEntry? Selected => selected;

    public HistoryPage(MainViewModel vm, Action back)
    {
        this.vm = vm; this.back = back;
        Padding = new Thickness(28, 20, 28, 20); RowSpacing = 18; ColumnSpacing = 24;
        RowDefinitions.Add(new() { Height = GridLength.Auto }); RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new() { Width = new GridLength(320) }); ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });

        var heading = new Grid { ColumnSpacing = 16 }; heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); heading.ColumnDefinitions.Add(new()); heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var close = new Button { Content = "← 返回行程", VerticalAlignment = VerticalAlignment.Center }; close.Click += (_, _) => back(); heading.Children.Add(close);
        var titles = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = "版本历史", FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.Bold });
        titles.Children.Add(new TextBlock { Text = "每次保存自动记录（10 分钟内合并为一个版本），自动版本保留 30 天，命名的版本会一直保留。历史只保存在本机。", TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = .72 });
        SetColumn(titles, 1); heading.Children.Add(titles);
        var snapshot = new Button { Content = "保存当前版本", MinHeight = 36, VerticalAlignment = VerticalAlignment.Center }; snapshot.Click += async (_, _) => await SaveCurrent();
        SetColumn(snapshot, 2); heading.Children.Add(snapshot);
        SetColumnSpan(heading, 2); Children.Add(heading);

        var left = new Grid(); left.Children.Add(list); left.Children.Add(empty);
        var listCard = Card(left); SetRow(listCard, 1); Children.Add(listCard);
        list.SelectionChanged += async (_, _) => { if (list.SelectedIndex >= 0 && list.SelectedIndex < entries.Count) await Show(entries[list.SelectedIndex]); };

        restore.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        restore.Click += async (_, _) => await Restore();
        copy.Click += async (_, _) => await Run(async () => { if (selected != null) { await vm.CopyVersion(selected); back(); } });
        rename.Click += async (_, _) => await Rename();
        delete.Click += async (_, _) => await Delete();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var b in new[] { restore, copy, rename, delete }) actions.Children.Add(b);
        var right = new Grid { RowSpacing = 14 }; right.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) }); right.RowDefinitions.Add(new() { Height = GridLength.Auto });
        right.Children.Add(new ScrollViewer { Content = preview, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 12, 0) });
        SetRow(actions, 1); right.Children.Add(actions);
        var previewCard = Card(right); SetRow(previewCard, 1); SetColumn(previewCard, 1); Children.Add(previewCard);
        SetEnabled(false);

        void Surface() => Background = Palette.Get("UtilitySurfaceBrush", this);
        CornerRadius = new CornerRadius(12); Loaded += async (_, _) => { Surface(); await Reload(); }; ActualThemeChanged += (_, _) => Surface();
    }

    static Border Card(UIElement content)
    {
        var card = new Border { Child = content, Padding = new Thickness(16), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        void Theme() { card.Background = Palette.Get("GlassPanelBrush", card); card.BorderBrush = Palette.Get("HairlineBrush", card); }
        card.Loaded += (_, _) => Theme(); card.ActualThemeChanged += (_, _) => Theme(); return card;
    }
    void SetEnabled(bool on) { foreach (var b in new[] { restore, copy, rename, delete }) b.IsEnabled = on; }
    static string Hash(JsonObject p) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Contract.Write(p))));
    static string When(DateTime utc) { var local = utc.ToLocalTime(); return local.ToString(local.Year == DateTime.Now.Year ? "M月d日 dddd HH:mm" : "yyyy年M月d日 HH:mm", Chinese); }

    public async Task Reload(string? keep = null)
    {
        await Run(async () =>
        {
            entries = await vm.HistoryEntries(); string current = vm.Project == null ? "" : Hash(vm.Project);
            list.Items.Clear();
            foreach (var e in entries) list.Items.Add(Row(e, e.Hash == current));
            empty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            int index = keep == null ? -1 : entries.FindIndex(e => e.Id == keep);
            if (entries.Count == 0) { selected = null; preview.Children.Clear(); SetEnabled(false); }
            else list.SelectedIndex = index >= 0 ? index : 0;
        });
    }

    UIElement Row(HistoryEntry e, bool current)
    {
        var row = new StackPanel { Spacing = 3, Padding = new Thickness(4, 8, 4, 8) };
        row.Children.Add(new TextBlock { Text = When(e.Time), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var tags = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (current) tags.Children.Add(Badge("当前内容", true));
        tags.Children.Add(Badge(e.KindText, false));
        if (e.Named) tags.Children.Add(new TextBlock { Text = e.Label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 160 });
        row.Children.Add(tags);
        row.Children.Add(new TextBlock { Text = $"{e.Days} 天 · {e.Items} 个模块", FontSize = 12, Opacity = .7 });
        return row;
    }
    static Border Badge(string text, bool accent)
    {
        var tag = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2), Child = new TextBlock { Text = text, FontSize = 11 } };
        void Theme() { tag.Background = Palette.Get(accent ? "AccentTintStrongBrush" : "AccentTintSubtleBrush", tag); }
        tag.Loaded += (_, _) => Theme(); tag.ActualThemeChanged += (_, _) => Theme(); return tag;
    }

    async Task Show(HistoryEntry entry)
    {
        selected = entry; int ticket = ++revision;
        await Run(async () =>
        {
            var version = await vm.HistoryVersion(entry); if (ticket != revision || vm.Project == null) return;
            var changes = ProjectDiff.Compare(version, vm.Project);
            preview.Children.Clear();
            preview.Children.Add(new TextBlock { Text = When(entry.Time) + (entry.Named ? " · " + entry.Label : ""), FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
            preview.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = changes.None ? InfoBarSeverity.Success : InfoBarSeverity.Informational, Title = changes.None ? "与当前内容相同" : "恢复此版本将：", Message = changes.None ? "" : changes.Summary });
            if (!changes.None)
            {
                var lines = new StackPanel { Spacing = 4 };
                foreach (var line in changes.Lines) lines.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, FontSize = 13 });
                preview.Children.Add(Section("变化明细", lines));
            }
            var outline = new StackPanel { Spacing = 10 };
            foreach (var d in version.A("days").Objects())
            {
                var day = new StackPanel { Spacing = 3 };
                day.Children.Add(new TextBlock { Text = $"DAY {Planner.DayNumber(version, d)} · {d.S("date")} · {d.S("city")}", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                foreach (var b in d.A("items").Objects())
                {
                    var time = Planner.Schedule(b); var title = Planner.Title(b);
                    day.Children.Add(new TextBlock { Text = (time == "" ? "" : time + "   ") + (string.IsNullOrWhiteSpace(title) ? Contract.Types[b.S("type")] : title) + "（" + Contract.Types[b.S("type")] + "）", FontSize = 13, Opacity = .85, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 0, 0) });
                }
                outline.Children.Add(day);
            }
            if (version.A("days").Count == 0) outline.Children.Add(new TextBlock { Text = "（没有行程日）", Opacity = .7 });
            preview.Children.Add(Section($"版本内容 · {version.S("name")}", outline));
            SetEnabled(true); restore.IsEnabled = !changes.None;
        });
    }
    static StackPanel Section(string title, UIElement content)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.Bold });
        panel.Children.Add(content); return panel;
    }

    async Task Restore()
    {
        if (selected == null) return; var entry = selected;
        if (!await Confirm("恢复此版本", $"将项目恢复到 {When(entry.Time)} 的版本？当前内容会先保存为“恢复前备份”，恢复后也可以按 Ctrl+Z 撤销。", "恢复")) return;
        await Run(async () => { await vm.RestoreVersion(entry); back(); });
    }
    async Task Rename()
    {
        if (selected == null) return; var entry = selected;
        var name = await Prompt("命名版本", "命名后的版本不会被自动清理。留空则取消命名。", entry.Label);
        if (name == null) return;
        await Run(async () => { await vm.RenameVersion(entry, name); await Reload(entry.Id); });
    }
    async Task Delete()
    {
        if (selected == null) return; var entry = selected;
        if (!await Confirm("删除版本", $"删除 {When(entry.Time)} 的版本？此操作不能撤销。", "删除")) return;
        await Run(async () => { await vm.DeleteVersion(entry); await Reload(); });
    }
    async Task SaveCurrent()
    {
        var name = await Prompt("保存当前版本", "为当前内容命名，方便以后找到。命名的版本不会被自动清理。", "");
        if (name == null) return;
        await Run(async () => { await vm.SaveVersion(name); await Reload(); });
    }

    PlannerDialog Dialog(string title, object content, string primary) => new() { ConfirmOnRight = true, Title = title, Content = content, PrimaryButtonText = primary, CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot, RequestedTheme = App.Main.RootElement.RequestedTheme };
    async Task<bool> Confirm(string title, string text, string primary) => await Dialog(title, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, primary).ShowAsync() == ContentDialogResult.Primary;
    async Task<string?> Prompt(string title, string text, string initial)
    {
        var box = new TextBox { Text = initial, MaxLength = 100, PlaceholderText = "例如：出发前定稿", MinWidth = 360 };
        var content = new StackPanel { Spacing = 10 }; content.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = .8 }); content.Children.Add(box);
        var dialog = Dialog(title, content, "保存"); box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }
    static async Task Run(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException) { App.Main.Report(e.Message); }
    }
}
