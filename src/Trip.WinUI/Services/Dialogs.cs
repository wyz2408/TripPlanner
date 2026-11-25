using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Trip.App.ViewModels;
using Trip.WinUI;
using Trip.WinUI.Views;
using Windows.Storage.Pickers;
using Trip.Core;
using NativeApp = Trip.WinUI.App;

namespace Trip.App.Services;
public sealed class Dialogs
{
    readonly Queue<Action> afterDialog = [];
    bool showing;
    public bool Editing => showing;
    public void Defer(Action action) { if (showing) afterDialog.Enqueue(action); else NativeApp.Main.DispatcherQueue.TryEnqueue(() => action()); }
    public async void Show(FormViewModel form)
    {
        if (showing) { afterDialog.Enqueue(() => Show(form)); return; }
        showing = true;
        try
        {
            if (form.Title is "添加行程模块")
            {
                await ShowModulePicker(form);
                return;
            }
            using var editor = new FormEditor(form);
            var dialog = new PlannerDialog { Title = new TextBlock { Text = form.Title, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.Bold }, Content = editor, CloseButtonText = "取消", PrimaryButtonText = form.SubmitLabel, DefaultButton = ContentDialogButton.Primary, XamlRoot = NativeApp.Main.RootElement.XamlRoot, RequestedTheme = NativeApp.Main.RootElement.RequestedTheme };
            dialog.Resources["ContentDialogMaxWidth"] = 760d; bool saved = false;
            form.Saved += () => saved = true;
            dialog.PrimaryButtonClick += async (_, e) => { var deferral = e.GetDeferral(); e.Cancel = true; try { await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)form.SaveCommand).ExecuteAsync(null); if (saved) { e.Cancel = false; } } finally { deferral.Complete(); } };
            await dialog.ShowAsync();
        }
        catch (Exception e) { NativeApp.Main.Report(e.Message); }
        finally { showing = false; if (afterDialog.TryDequeue(out var next)) NativeApp.Main.DispatcherQueue.TryEnqueue(() => next()); }
    }
    async Task ShowModulePicker(FormViewModel form)
    {
        var field = form.Sections.SelectMany(s => s.Fields).Single();
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10, MinWidth = 460 };
        grid.ColumnDefinitions.Add(new()); grid.ColumnDefinitions.Add(new());
        var dialog = new PlannerDialog { Content = grid, XamlRoot = NativeApp.Main.RootElement.XamlRoot, RequestedTheme = NativeApp.Main.RootElement.RequestedTheme };
        var heading = new Grid { Width = 460, HorizontalAlignment = HorizontalAlignment.Stretch }; heading.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        heading.Children.Add(new TextBlock { Text = form.Title, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        var close = new Button { Content = new FontIcon { Glyph = "\uE8BB", FontSize = 17 }, Width = 40, Height = 40, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(8, 2, 8, 2) }; Grid.SetColumn(close, 1); close.Click += (_, _) => dialog.Hide(); heading.Children.Add(close); dialog.Title = heading;
        dialog.Resources["ContentDialogMaxWidth"] = 620d;
        int index = 0;
        foreach (var choice in field.Choices)
        {
            if (index % 2 == 0) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var descriptions = new Dictionary<string, (string Icon, string Text)> { ["activity"] = ("🏞️", "游览、拍摄、预约"), ["transport"] = ("🚆", "航班、铁路、换乘"), ["stay"] = ("🏨", "入住、退房、回酒店"), ["meal"] = ("🍽️", "餐厅与用餐安排"), ["note"] = ("📝", "备注、资料、安排"), ["checklist"] = ("✅", "准备、携带、核对") };
            var description = descriptions[choice.Key];
            var content = new Grid { ColumnSpacing = 14 }; content.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); content.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            content.Children.Add(new TextBlock { Text = description.Icon, FontSize = 27, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe UI Emoji"), VerticalAlignment = VerticalAlignment.Center });
            var labels = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center }; labels.Children.Add(new TextBlock { Text = choice.Label, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }); labels.Children.Add(new TextBlock { Text = description.Text, FontSize = 12, Opacity = .7 }); Grid.SetColumn(labels, 1); content.Children.Add(labels);
            var button = new Button { Content = content, Height = 78, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(16, 10, 16, 10) };
            Grid.SetColumn(button, index % 2); Grid.SetRow(button, index / 2); grid.Children.Add(button); index++;
            button.Click += async (_, _) => { field.Value = choice.Key; await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)form.SaveCommand).ExecuteAsync(null); if (form.Error == "") dialog.Hide(); else NativeApp.Main.Report(form.Error); };
        }
        await dialog.ShowAsync();
    }
    public async Task<bool> Confirm(string title, string text, string primary = "确定")
    {
        var d = new PlannerDialog { ConfirmOnRight = true, Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, PrimaryButtonText = primary, CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary, XamlRoot = NativeApp.Main.RootElement.XamlRoot, RequestedTheme = NativeApp.Main.RootElement.RequestedTheme }; return await d.ShowAsync() == ContentDialogResult.Primary;
    }
    public void Error(string text) => NativeApp.Main.Report(text);
    public async Task<string?> OpenFile()
    {
        var picker = new FileOpenPicker(); picker.FileTypeFilter.Add(".trip"); picker.FileTypeFilter.Add("." + Trip.Storage.TripPackage.Extension); WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(NativeApp.Main)); return (await picker.PickSingleFileAsync())?.Path;
    }
    public async Task<string?> OpenAnyFile()
    {
        var picker = new FileOpenPicker(); picker.FileTypeFilter.Add("*"); WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(NativeApp.Main)); return (await picker.PickSingleFileAsync())?.Path;
    }
    static string FileTypeName(string extension) => extension switch { "trip" => "旅行项目", "xlsx" => "Excel 工作簿", "ics" => "iCalendar 日历", "trippack" => "旅行整合包（Windows）", _ => "PDF 文档" };
    public async Task<string?> SaveFile(string name, string extension = "trip")
    {
        var picker = new FileSavePicker { SuggestedFileName = name, DefaultFileExtension = "." + extension }; picker.FileTypeChoices.Add(FileTypeName(extension), new List<string> { "." + extension }); WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(NativeApp.Main)); return (await picker.PickSaveFileAsync())?.Path;
    }
}
public static class ThemeService
{
    public static void Apply(string mode) { NativeApp.Main.RootElement.RequestedTheme = mode switch { "Light" => ElementTheme.Light, "Dark" => ElementTheme.Dark, _ => ElementTheme.Default }; NativeApp.Main.UpdateTitleBar(); }
}
public static class PdfDialog
{
    public static void Show(JsonObject p, string currentDay, Dialogs dialogs) => NativeApp.Main.OpenUtility(new PdfPage(p.Copy(), currentDay, NativeApp.Main.CloseUtility));
}
