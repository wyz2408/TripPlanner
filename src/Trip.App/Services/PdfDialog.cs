using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Trip.App.ViewModels;
using Trip.Core;
using Trip.Pdf;
namespace Trip.App.Services;
public static class PdfDialog
{
    public static void Show(JsonObject p, string currentDay, Dialogs dialogs)
    {
        var options = new ExportOptions(); var f = new FormViewModel("PDF 导出", () => { Preview(p, options, currentDay, dialogs); return Task.CompletedTask; }) { SubmitLabel = "预览" }; var s = f.Section("打印选项"); s.Fields.Add(new Field("文档类型", "itinerary", v => options = options with { Mode = v }, "Choice", ExportService.Modes.Where(x => x.Key != "budget" || p.Features().B("budget")).Select(x => new Choice(x.Key, x.Value)).ToList())); s.Fields.Add(new Field("显示金额", true, v => options = options with { Costs = v })); s.Fields.Add(new Field("显示备注", true, v => options = options with { Notes = v })); s.Fields.Add(new Field("详细行程每天另起页", true, v => options = options with { EachDay = v })); dialogs.Show(f);
    }
    static void Preview(JsonObject p, ExportOptions options, string currentDay, Dialogs dialogs)
    {
        var layout = ExportService.Layout(p, options, currentDay); var document = new FixedDocument(); double scale = 96d / 72;
        foreach (var pg in layout.Pages) { var page = new FixedPage { Width = layout.Width * scale, Height = layout.Height * scale, Background = Brushes.White }; foreach (var run in pg.Runs) { var text = new TextBlock { Text = run.Text, FontFamily = new FontFamily(ExportService.FontFamily), FontSize = run.Size * scale, FontWeight = run.Bold ? FontWeights.Bold : FontWeights.Normal, Foreground = (Brush)new BrushConverter().ConvertFromString(run.Color)! }; FixedPage.SetLeft(text, run.X * scale); FixedPage.SetTop(text, run.Y * scale); page.Children.Add(text); } var content = new PageContent(); ((System.Windows.Markup.IAddChild)content).AddChild(page); document.Pages.Add(content); }
        var viewer = new DocumentViewer { Document = document }; var root = new DockPanel(); var commands = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10) }; var save = new Button { Content = "保存 PDF" }; var close = new Button { Content = "关闭预览" }; commands.Children.Add(save); commands.Children.Add(close); DockPanel.SetDock(commands, Dock.Top); root.Children.Add(commands); root.Children.Add(viewer); var window = new Window { Title = p.S("name") + " · " + ExportService.Modes[options.Mode], Content = root, Width = 1050, Height = 800, Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? dialogs.Owner, WindowStartupLocation = WindowStartupLocation.CenterOwner, MaxHeight = SystemParameters.WorkArea.Height - 25 }; close.Click += (_, _) => window.Close(); save.Click += async (_, _) => { try { var path = await dialogs.SaveFile(WorkspaceStoreName(p.S("name")) + "_" + ExportService.Modes[options.Mode], "pdf"); if (path != null) { ExportService.Save(layout, path); MessageBox.Show(window, "PDF 已保存。", "旅行规划"); } } catch (Exception e) { MessageBox.Show(window, e.Message, "导出失败"); } }; window.ShowDialog();
    }
    static string WorkspaceStoreName(string name) => Trip.Storage.WorkspaceStore.SafeName(name);
}


