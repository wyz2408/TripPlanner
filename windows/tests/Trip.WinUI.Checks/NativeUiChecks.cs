using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Trip.App.Services;
using Trip.App.ViewModels;
using Trip.Core;
using Trip.Pdf;
using Trip.Storage;
using Trip.WinUI.Views;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace Trip.WinUI.Checks;

// Runs inside the actual WinUI UI thread against an explicitly supplied test workspace.
// This mode is compiled only in Debug; it never loads the normal user's workspace.
public static class NativeUiChecks
{
    public static async Task RunCloud(string output)
    {
        var main=App.Main;
        var root=main.RootElement;
        try{
            await Task.Delay(350);
            main.ShowSettings();
            await Task.Delay(500);
            var account=All<Button>(root).First(b=>All<TextBlock>(b).Any(t=>t.Text=="账户与云服务"));
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(account).GetPattern(PatternInterface.Invoke)).Invoke();
            await Task.Delay(500);
            if(!All<PasswordBox>(root).Any())throw new Exception("未进入登录界面");
            await Capture(root,output,"cloud-login");
            var register=All<Button>(root).First(b=>b.Content as string=="注册账户");
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(register).GetPattern(PatternInterface.Invoke)).Invoke();
            await Task.Delay(250);
            if(!All<TextBox>(root).Any(t=>t.Text.StartsWith("trip_")&&t.ActualHeight>0))throw new Exception("未显示 TripID");
            await Capture(root,output,"cloud-register");
            if(int.TryParse(Environment.GetEnvironmentVariable("TRIP_UI_LOOPBACK"),out int port))
                await main.VerifyCloudWindow(port,name=>Capture(root,output,name));
            main.CloseUtility();
            await Task.Delay(350);
            if(main.ViewModel.Items.Count==0)throw new Exception("本地项目恢复失败");
            File.WriteAllText(Path.Combine(output,"cloud-check.txt"),"PASS");
        }catch(Exception e){File.WriteAllText(Path.Combine(output,"cloud-check.txt"),e.ToString());}
    }

    public static async Task RunStartup(string output)
    {
        var root = App.Main.RootElement;
        var vm = App.Main.ViewModel;
        try
        {
            if (vm.Projects.Count != 2 || vm.Projects.Any(p => p.Missing) || vm.Items.Count == 0)
                throw new Exception("启动未恢复两个示例项目和当前时间线");
            await Task.Delay(200);
            var title = (Grid)root.FindName("TitleDrag");
            if (Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported() && title.Background != null)
                throw new Exception("启动后标题栏仍被实色底遮挡");
            await Capture(root, output, "startup");
            await File.WriteAllTextAsync(Path.Combine(output, "startup.txt"), $"PASS 两个示例均已载入，当前时间线 {vm.Items.Count} 项");
        }
        catch (Exception error) { await File.WriteAllTextAsync(Path.Combine(output, "startup.txt"), "FAIL " + error); }
    }

    public static async Task RunPdfTiming(string output)
    {
        var main = App.Main;
        var root = main.RootElement;
        var results = new List<string>();
        var menu = (MenuFlyout)((Button)root.FindName("TutorialExport")).Flyout;
        var export = menu.Items.OfType<MenuFlyoutItem>().Single(i => Equals(i.Tag, "pdf"));
        void Sample(string stage)
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            results.Add($"{stage}: private={process.PrivateMemorySize64 / 1048576} MiB working={process.WorkingSet64 / 1048576} MiB managed={GC.GetTotalMemory(false) / 1048576} MiB");
        }
        async Task Measure(string stage)
        {
            menu.ShowAt((Button)root.FindName("TutorialExport"));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(export).GetPattern(PatternInterface.Invoke)).Invoke();
            PdfPage? page = null;
            long prepared = -1;
            while (clock.ElapsedMilliseconds < 12000)
            {
                page ??= ((ContentControl)root.FindName("UtilityHost")).Content as PdfPage;
                if (prepared < 0 && page?.IsReady == true) prepared = clock.ElapsedMilliseconds;
                if (page != null && All<Image>(page).Any(i => i.Source != null)) break;
                await Task.Delay(8);
            }
            if (page == null || !All<Image>(page).Any(i => i.Source != null))
                throw new Exception(stage + " 未显示首页");
            long firstImage = clock.ElapsedMilliseconds;
            while (!page.IsReady && clock.ElapsedMilliseconds < 12000) await Task.Delay(8);
            if (!page.IsReady) throw new Exception(stage + " 未完成导出准备");
            if (prepared < 0) prepared = clock.ElapsedMilliseconds;
            results.Add($"{stage}: document={prepared} ms, first-image={firstImage} ms");
            int pid = page.WorkerId!.Value;
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            Sample(stage + " open");
            results.Add($"{stage} renderer: private={process.PrivateMemorySize64 / 1048576} MiB");
            main.CloseUtility();
            await Task.Delay(450);
            if (!process.HasExited) throw new Exception(stage + " 关闭后预览进程仍在运行");
            Sample(stage + " closed");
        }
        try
        {
            for (int i = 0; i < 300 && !main.PdfWarmupReady; i++) await Task.Delay(20);
            if (!main.PdfWarmupReady) throw new Exception("预生成失败");
            Sample("baseline");
            await Measure("warm");
            for (int i = 1; i <= 6; i++) await Measure("reopen " + i);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            Sample("after diagnostic GC");
            results.Add("PASS");
        }
        catch (Exception e) { results.Add("FAIL " + e); }
        await File.WriteAllLinesAsync(Path.Combine(output, "pdf-timing.txt"), results);
    }

    public static async Task RunPreviewLifetime(string output)
    {
        var vm = App.Main.ViewModel;
        var results = new List<string>();
        var retired = new List<WeakReference>();
        var retiredWorkers = new List<System.Diagnostics.Process>();
        void Sample(string stage)
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            results.Add($"{stage}: private={process.PrivateMemorySize64 / 1048576} MiB working={process.WorkingSet64 / 1048576} MiB managed={GC.GetTotalMemory(false) / 1048576} MiB");
        }
        async Task PreviewOnce(int round)
        {
            var snapshot = vm.Project!.Copy();
            var page = new PdfPage(snapshot, vm.Day!.S("id"), App.Main.CloseUtility);
            retired.Add(new WeakReference(snapshot)); retired.Add(new WeakReference(page));
            App.Main.OpenUtility(page);
            for (int i = 0; i < 150 && !page.IsReady; i++) await Task.Delay(100);
            var mode = All<ClickComboBox>(page).Single();
            foreach (var key in new[] { "itinerary", "overview", "budget", "itinerary" })
            {
                mode.SelectedValue = key;
                for (int i = 0; i < 150 && !page.IsReady; i++) await Task.Delay(100);
                if (!page.IsReady || page.PreviewPageCount == 0) throw new Exception("预览未就绪");
                for (int i = 0; i < 100 && !All<Image>(page).Any(image => image.Source is SoftwareBitmapSource); i++) await Task.Delay(50);
                if (!All<Image>(page).Any(image => image.Source is SoftwareBitmapSource)) throw new Exception("预览页图像未显示");
                if (retiredWorkers.Any(p => !p.HasExited)) throw new Exception("上一文档的渲染进程仍在运行");
                var renderer = System.Diagnostics.Process.GetProcessById(page.WorkerId!.Value);
                results.Add($"renderer private={renderer.PrivateMemorySize64 / 1048576} MiB");
                retiredWorkers.Add(renderer);
                Sample($"preview {round} {key}");
            }
            App.Main.CloseUtility();
        }
        async Task InterruptPreview()
        {
            var page = new PdfPage(vm.Project!.Copy(), vm.Day!.S("id"), App.Main.CloseUtility);
            retired.Add(new WeakReference(page));
            App.Main.OpenUtility(page);
            for (int i = 0; i < 200 && page.WorkerId == null; i++) await Task.Delay(10);
            using var first = System.Diagnostics.Process.GetProcessById(page.WorkerId ?? throw new Exception("预览进程未启动"));
            var mode = All<ClickComboBox>(page).Single();
            mode.SelectedValue = "overview";
            mode.SelectedValue = "budget";
            for (int i = 0; i < 200 && page.WorkerId == null; i++) await Task.Delay(10);
            using var last = System.Diagnostics.Process.GetProcessById(page.WorkerId ?? throw new Exception("切换后未启动预览"));
            App.Main.CloseUtility();
            await Task.Delay(700);
            if (!first.HasExited || !last.HasExited) throw new Exception("中断生成后仍有渲染进程运行");
            results.Add("PASS 快速切换类型并在生成中退出");
        }
        try
        {
            for (int i = 0; i < 300 && !App.Main.PdfWarmupReady; i++) await Task.Delay(20);
            if (!App.Main.PdfWarmupReady) throw new Exception("默认首页未预生成");
            var exportButton = (Button)App.Main.RootElement.FindName("TutorialExport");
            var exportMenu = (MenuFlyout)exportButton.Flyout;
            exportMenu.ShowAt(exportButton);
            var export = exportMenu.Items.OfType<MenuFlyoutItem>().Single(i => Equals(i.Tag, "pdf"));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(export).GetPattern(PatternInterface.Invoke)).Invoke();
            PdfPage? warmed = null;
            for (int i = 0; i < 200; i++)
            {
                warmed = All<PdfPage>(App.Main.RootElement).FirstOrDefault();
                if (warmed != null && All<Image>(warmed).Any(image => image.Source is SoftwareBitmapSource)) break;
                await Task.Delay(10);
            }
            if (warmed == null || !All<Image>(warmed).Any(image => image.Source is SoftwareBitmapSource))
                throw new Exception("预生成首页未显示");
            results.Add($"PASS 预生成首页点击到图像 {clock.ElapsedMilliseconds} ms");
            retiredWorkers.Add(System.Diagnostics.Process.GetProcessById(warmed.WorkerId!.Value));
            App.Main.CloseUtility();
            await Task.Delay(500);
            if (!retiredWorkers[0].HasExited) throw new Exception("预生成的渲染进程未退出");

            var first = vm.Project!.S("id");
            await vm.Execute("project-copy|" + first);
            var second = vm.Project!.S("id");
            if (second == first) throw new Exception("测试副本未创建");
            for (int i = 0; i < 100; i++)
            {
                await vm.Execute("project|" + (i % 2 == 0 ? first : second));
                await Task.Delay(80);
                if (i % 5 == 4) Sample($"project {i+1}");
            }
            for (int i = 1; i <= 10; i++)
            {
                await PreviewOnce(i);
                await Task.Delay(500);
                if (retiredWorkers.Any(p => !p.HasExited)) throw new Exception("关闭预览后渲染进程仍在运行");
                Sample($"closed {i}");
            }
            await InterruptPreview();
            await Task.Delay(150);
            // Measure normal operation first. Only the separate reachability check forces a collection.
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            if (retired.Any(r => r.IsAlive)) throw new Exception("关闭后仍保留预览页或项目快照");
            Sample("PASS");
        }
        catch (Exception e) { results.Add("FAIL " + e); }
        finally { foreach (var renderer in retiredWorkers) renderer.Dispose(); }
        await File.WriteAllLinesAsync(Path.Combine(output, "preview-memory.txt"), results);
    }
    public static async Task RunBudgetRevision(string output)
    {
        var results = new List<string>();
        try
        {
            var root = App.Main.RootElement; var vm = App.Main.ViewModel;
            vm.View = "budget"; await Task.Delay(300);
            await vm.Execute("budget-settings");
            PlannerDialog? dialog = null;
            for (int i = 0; i < 40 && dialog == null; i++) { await Task.Delay(50); dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Select(p => Find<PlannerDialog>(p.Child)).FirstOrDefault(d => d != null && Find<FormEditor>(d) != null); }
            var form = Find<FormEditor>(dialog ?? throw new Exception("预算设置未打开"))!.Model;
            if (!form.Sections.Select(s => s.Title).SequenceEqual((vm.Project!.Features().B("multiCurrency") ? new[] { "预算及汇率", "自定义货币" } : new[] { "预算及汇率" }))) throw new Exception("独立预算设置分区不正确");
            if (vm.Project!.Features().B("multiCurrency"))
            {
                var action = form.Sections.SelectMany(s => s.Actions).Single(a => a.Label == "添加货币");
                action.Command.Execute(null);
                FormEditor? child = null;
                for (int i = 0; i < 40 && child == null; i++)
                {
                    await Task.Delay(50);
                    child = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                        .SelectMany(p => All<FormEditor>(p.Child)).FirstOrDefault(f => f.Model.Title == "添加货币");
                }
                if (child == null) throw new Exception("货币编辑窗口未显示");
                var inputs = child.Model.Sections.SelectMany(s => s.Fields).ToArray();
                inputs[0].Value = "测试币"; inputs[1].Value = "ZZZ"; inputs[2].Value = "1.2";
                await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)child.Model.SaveCommand).ExecuteAsync(null);
                await Task.Delay(200);
                if (!form.Sections.SelectMany(s => s.Fields).Any(f => f.Label.StartsWith("1 测试币 ZZZ"))) throw new Exception("货币未写回预算设置");
                results.Add("PASS 自定义货币小窗口打开、保存并返回预算设置");
            }
            form.Sections.SelectMany(s => s.Fields).First(f => f.Label.StartsWith("预算上限")).Value = "1234";
            await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)form.SaveCommand).ExecuteAsync(null);
            if (vm.Project!.Money().N("budget") != 1234) throw new Exception("预算上限未写回项目");
            dialog.Hide(); await Task.Delay(250); results.Add("PASS 独立预算设置打开、修改并写回项目");
            var page = new PdfPage(vm.Project!.Copy(), vm.Day!.S("id"), App.Main.CloseUtility); App.Main.OpenUtility(page);
            await Task.Delay(300);
            var type = All<ClickComboBox>(page).Single();
            var each = All<CheckBox>(page).First(b => b.Content as string == "每天另起一页");
            each.IsChecked = true;
            foreach (var mode in new[] { "overview", "budget", "itinerary" })
            {
                type.SelectedValue = mode;
                for (int i = 0; i < 100 && !page.IsReady; i++) await Task.Delay(100);
                if (each.Visibility != (mode == "itinerary" ? Visibility.Visible : Visibility.Collapsed) || !page.IsReady || page.PreviewPageCount == 0)
                    throw new Exception("分页选项或 PDF 预览错误：" + mode);
            }
            results.Add("PASS 三种 PDF 模式、分页开关及实际预览"); App.Main.CloseUtility();
        }
        catch (Exception e) { results.Add("FAIL " + e); }
        await File.WriteAllLinesAsync(Path.Combine(output, "budget-revision.txt"), results);
    }
    public static async Task RunPdfHover(string output)
    {
        var results = new List<string>();
        try
        {
            var root = App.Main.RootElement; var vm = App.Main.ViewModel;
            vm.View = "budget"; await Task.Delay(300);
            var targets = All<FrameworkElement>(root).Where(e => InstantTip.GetFollowPointer(e) && !string.IsNullOrWhiteSpace(InstantTip.GetText(e))).ToArray();
            if (targets.Length < 6) throw new Exception("缺少跟随鼠标的分类及明细区域");
            foreach (var target in targets.Take(10))
            {
                InstantTip.ShowAt(target, new(360, 260));
                var before = InstantTip.Bounds(target);
                if (!InstantTip.IsOpen(target) || Math.Abs(before.X - 374) > 1 || Math.Abs(before.Y - 278) > 1) throw new Exception("提示没有紧邻指针");
                InstantTip.ShowAt(target, new(420, 280));
                var after = InstantTip.Bounds(target);
                if (Math.Abs(after.X - before.X - 60) > 1 || Math.Abs(after.Y - before.Y - 20) > 1) throw new Exception("提示没有跟随位置更新");
                InstantTip.ShowAt(target, new(root.XamlRoot.Size.Width - 3, root.XamlRoot.Size.Height - 3));
                var edge = InstantTip.Bounds(target);
                if (edge.Right > root.XamlRoot.Size.Width - 7 || edge.Bottom > root.XamlRoot.Size.Height - 7) throw new Exception("提示越出窗口");
                InstantTip.Hide(target);
                if (InstantTip.IsOpen(target)) throw new Exception("提示关闭失败");
            }
            var daily = All<BudgetChart>(root).First(c => c.Mode != "Categories");
            foreach (var target in daily.Children.OfType<FrameworkElement>().Where(e => !string.IsNullOrWhiteSpace(InstantTip.GetText(e))))
                if (InstantTip.GetFollowPointer(target) || ToolTipService.GetToolTip(target) is not ToolTip) throw new Exception("柱状图方案被改变");
            results.Add("PASS 指针旁提示、跟随位置、边界避让、关闭；柱状图保留原方案");
            var page = new PdfPage(vm.Project!.Copy(), vm.Day!.S("id"), App.Main.CloseUtility);
            App.Main.OpenUtility(page);
            for (int i = 0; i < 100 && !page.IsReady; i++) await Task.Delay(100);
            if (!page.IsReady || page.PreviewPageCount == 0) throw new Exception("PDF连续预览生成失败");
            results.Add("PASS PDF连续预览生成 " + page.PreviewPageCount + " 页");
            App.Main.CloseUtility(); vm.View = "budget";
        }
        catch (Exception e) { results.Add("FAIL " + e); }
        await File.WriteAllLinesAsync(Path.Combine(output, "pdf-hover-results.txt"), results);
    }
    public static async Task RunPolish(string output)
    {
        var results = new List<string>();
        try
        {
            var root = App.Main.RootElement; var vm = App.Main.ViewModel;
            await Task.Delay(200);
            int notesRevision = App.Main.DayNotesRevision;
            await App.Main.VerifyStableDragPreview();
            if (App.Main.DayNotesRevision != notesRevision)
                throw new Exception("拖放或撤销触发了未变化的日备注布局");
            results.Add("PASS 拖动预览、实际排序及撤销均未刷新日备注分隔线");
            string saved = vm.SaveStatusText;
            if (saved != "已保存") throw new Exception("打开已保存的项目应显示已保存");
            foreach (string state in new[] { "未保存 · 正在准备保存", "正在保存…", "已保存" })
            { vm.Status = state; if (vm.SaveStatusText != saved) throw new Exception("保存指示闪变"); }
            vm.Status = "保存失败 · 修改尚未保存";
            if (!vm.SaveStatusText.Contains("保存失败")) throw new Exception("保存错误被隐藏");
            vm.Status = "正在保存…";
            if (!vm.SaveStatusText.Contains("保存失败")) throw new Exception("重试完成前应保留失败提示");
            await vm.Flush();
            if (vm.Status != "已保存" || vm.SaveStatusText != saved) throw new Exception("保存成功未恢复状态");
            results.Add("PASS 保存指示稳定，失败仍可见，成功后恢复");
            if (!All<Button>(root).Any(b => b.Tag as string == "day-delete" && b.Content as string == "删除行程日")) throw new Exception("删除行程日文案错误");
            var buttons = All<Button>((ScrollViewer)root.FindName("DayScroll")).ToArray();
            if (buttons.Any(button => string.IsNullOrWhiteSpace(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button))))
                throw new Exception("行程日按钮缺少辅助名称");
            var template = buttons[0].Template;
            var ordinary = (Button)root.FindName("TutorialNewProject");
            if (!ReferenceEquals(template, ordinary.Template)) throw new Exception("日期按钮未使用标准原生模板");
            for (int i = 0; i < 30; i++)
            {
                var button = buttons[i % buttons.Length];
                VisualStateManager.GoToState(button, "PointerOver", true);
                if (CommonState(button) != "PointerOver") throw new Exception("原生悬浮未立即生效");
                VisualStateManager.GoToState(button, "Normal", true);
            }
            results.Add("PASS 原生按钮模板、连续状态切换及删除文案");
            vm.View = "budget"; await Task.Delay(250);
            var chart = All<BudgetChart>(root).First(c => c.Mode == "Categories");
            var legend = chart.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().Where(e => !string.IsNullOrWhiteSpace(InstantTip.GetText(e))).ToArray();
            if (legend.Length != vm.Categories.Count(row => row.MixedCurrencies.Length > 0) || legend.Any(e => e.Height < 32 || e.Width < 100)) throw new Exception("分类金额悬浮区域过小");
            foreach (var hit in legend)
            {
                InstantTip.ShowAt(hit, new Windows.Foundation.Point());
                if (!InstantTip.IsOpen(hit)) throw new Exception("扩大后的金额区域未显示提示");
                InstantTip.Hide(hit);
            }
            var rowHits = All<Grid>(root).Where(e => e.DataContext is BudgetGroup group && vm.DailyCosts.Contains(group) && e.Padding.Top == 12).ToArray();
            if (rowHits.Length == 0 || rowHits.Any(e => e.Background == null || InstantTip.GetText(e) != ((BudgetGroup)e.DataContext).MixedCurrencies)) throw new Exception("预算明细缺少整行命中背景");
            results.Add("PASS 分类图例32像素行区域及预算整行悬浮");
            await Task.Delay(450);
            await Capture(root, output, "release-budget");
            vm.View = "itinerary"; await Task.Delay(300);
            await Capture(root, output, "release-itinerary");
            vm.View = "budget"; await Task.Delay(100);
            if (Motion.Enabled && !chart.EntrancePlaying) throw new Exception("再次打开预算时未播放入场动画");
            vm.View = "itinerary";
        }
        catch (Exception error) { results.Add("FAIL " + error); }
        await File.WriteAllLinesAsync(Path.Combine(output, "polish-results.txt"), results);
    }
    static string? CommonState(Button button) => All<FrameworkElement>(button)
        .SelectMany(VisualStateManager.GetVisualStateGroups).FirstOrDefault(g => g.Name == "CommonStates")?.CurrentState?.Name;

    public static async Task RunHoverRegression(string output)
    {
        var results = new List<string>();
        try
        {
            // Run the changed tutorial lifecycle before testing normal hover again.
            await RunTutorial(output);
            if (File.ReadAllText(Path.Combine(output, "tutorial-results.txt")).Contains("FAIL")) throw new Exception("教程回归失败");
            var root = App.Main.RootElement; var vm = App.Main.ViewModel;
            vm.View = "budget"; await Task.Delay(300);
            int children = root.Children.Count;
            var targets = All<FrameworkElement>(root).Where(e => !string.IsNullOrWhiteSpace(InstantTip.GetText(e))).ToArray();
            for (int i = 0; i < Math.Min(targets.Length, 12); i++)
            {
                var target = targets[i];
                bool follows = InstantTip.GetFollowPointer(target);
                var tip = ToolTipService.GetToolTip(target) as ToolTip;
                if (!follows && tip == null) throw new Exception("柱状图未使用原生提示控件");
                InstantTip.ShowAt(target, new Windows.Foundation.Point(500, 300));
                if (!InstantTip.IsOpen(target) || tip?.IsHitTestVisible == true) throw new Exception("提示未即时打开或会遮挡鼠标");
                await Task.Delay(120);
                if (!InstantTip.IsOpen(target) || !VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Any(p => follows ? p.IsHitTestVisible == false : Find<ToolTip>(p.Child) == tip)) throw new Exception("提示未渲染或意外关闭");
                InstantTip.Hide(target); await Task.Delay(80);
                if (InstantTip.IsOpen(target)) throw new Exception("提示未关闭");
            }
            if (root.Children.Count != children) throw new Exception("悬浮修改了窗口布局层");
            results.Add("PASS 教程完成后原生预算提示连续显示、停留、关闭，无窗口浮层新增");
            vm.View = "itinerary"; await Task.Delay(250);
            var day = All<Button>((ScrollViewer)root.FindName("DayScroll")).First();
            var days = vm.Days.ToArray();
            for (int i = 0; i < 10; i++)
            {
                VisualStateManager.GoToState(day, "PointerOver", true); await Task.Delay(100);
                if (CommonState(day) != "PointerOver") throw new Exception("日期悬浮状态回退");
                VisualStateManager.GoToState(day, "Normal", true);
            }
            if (!days.SequenceEqual(vm.Days)) throw new Exception("悬浮重建日期数据");
            results.Add("PASS 教程完成后日期悬浮保持，未重建日期");
        }
        catch (Exception error) { results.Add("FAIL " + error); }
        await File.WriteAllLinesAsync(Path.Combine(output, "hover-results.txt"), results);
    }
    // Observe real routed pointer events, not simulated visual-state transitions.
    // This is opt-in and compiled only into the isolated Debug test host.
    public static void StartHoverProbe(string output)
    {
        var root = App.Main.RootElement;
        var lines = new List<string>();
        int layouts = 0, ticks = 0;
        long previous = Environment.TickCount64, worst = 0;
        string Describe(object source) => source is FrameworkElement e ? $"{e.GetType().Name}:{e.Name}:{(e is Button b ? b.Tag ?? b.Content : e.DataContext?.GetType().Name)}" : source.GetType().Name;
        root.LayoutUpdated += (_, _) => layouts++;
        root.AddHandler(UIElement.PointerEnteredEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => lines.Add($"{Environment.TickCount64} ENTER {Describe(e.OriginalSource)}")), true);
        root.AddHandler(UIElement.PointerExitedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => lines.Add($"{Environment.TickCount64} EXIT {Describe(e.OriginalSource)}")), true);
        var timer = root.DispatcherQueue.CreateTimer(); timer.Interval = TimeSpan.FromMilliseconds(16);
        timer.Tick += (_, _) =>
        {
            long now = Environment.TickCount64; worst = Math.Max(worst, now - previous); previous = now;
            if (++ticks < 120) return;
            lines.Add($"HEARTBEAT maxGap={worst}ms layouts={layouts} popups={VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Count}");
            File.AppendAllLines(Path.Combine(output, "hover-events.txt"), lines);
            lines.Clear(); layouts = ticks = 0; worst = 0;
        };
        timer.Start(); App.Main.Closed += (_, _) => timer.Stop();
    }
    public static async Task RunInteractions(string output)
    {
        var results = new List<string>();
        try
        {
            var root = App.Main.RootElement; var vm = App.Main.ViewModel;
            await Task.Delay(200);
            var fixture = Planner.Duplicate(vm.Project!);
            var fixtureDay = fixture.A("days")[0]!.AsObject();
            var checklist = Planner.Item("checklist", fixture, fixtureDay.S("id")); checklist["name"] = "出行准备";
            checklist["checks"] = new System.Text.Json.Nodes.JsonArray(J.Obj(new { text = "证件", done = false }), J.Obj(new { text = "充电器", done = false }));
            fixtureDay.A("items").Add(checklist);
            string fixturePath = Path.Combine(output, "checklist-" + Guid.NewGuid().ToString("N") + ".trip");
            await File.WriteAllTextAsync(fixturePath, Contract.Write(fixture)); await vm.OpenPath(fixturePath); await Task.Delay(100);
            var checklistRow = vm.Items.First(r => r.Id == checklist.S("id"));
            var unchanged = checklistRow.Checks[1]; var daysBefore = vm.Days.ToArray(); var projectsBefore = vm.Projects.ToArray();
            int changes = 0; checklistRow.Checks.CollectionChanged += (_, _) => changes++;
            checklistRow.Checks[0].Done = true;
            if (changes != 0 || !ReferenceEquals(unchanged, checklistRow.Checks[1]) || unchanged.Done || !vm.Days.SequenceEqual(daysBefore) || !vm.Projects.SequenceEqual(projectsBefore)) throw new Exception("清单勾选重建了无关控件");
            await vm.Flush();
            var stored = Contract.Read(await File.ReadAllTextAsync(fixturePath)).Entries().First(e => e.Item.S("id") == checklist.S("id")).Item;
            if (!stored.A("checks")[0]!.B("done") || stored.A("checks")[1]!.B("done")) throw new Exception("清单状态保存错误");
            results.Add("PASS 单项勾选保留其他项、侧栏及日期实例并持久化");
            using (var editor = new FormEditor(Forms.Item(vm.Project!, stored.Copy(), fixtureDay.S("id"), (_, _) => Task.CompletedTask)))
            {
                var formDialog = new PlannerDialog { Title = "事项清单", Content = editor, CloseButtonText = "取消", XamlRoot = root.XamlRoot };
                formDialog.Resources["ContentDialogMaxWidth"] = 760d;
                var shown = formDialog.ShowAsync(); await Task.Delay(150);
                try
                {
                    var remove = All<Button>(editor).Where(b => b.Content as string == "删除事项").ToArray();
                    if (remove.Length != 2 || All<TextBlock>(editor).Count(t => t.Text == "清单事项") != 1) throw new Exception("清单标题或行数量错误");
                    foreach (var button in remove)
                        if (VisualTreeHelper.GetParent(button) is not Grid line || !All<TextBox>(line).Any() || !All<CheckBox>(line).Any()) throw new Exception("清单删除按钮未与输入框同排");
                    await Capture(formDialog, output, "compact-checklist-form");
                }
                finally { formDialog.Hide(); await shown; }
            }
            results.Add("PASS 紧凑清单单行编辑、勾选及删除布局");
            var confirmation = new Dialogs().Confirm("删除项目", "测试删除确认；不会执行删除。");
            await Task.Delay(200);
            var dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Select(p => Find<PlannerDialog>(p.Child)).First(d => d != null)!;
            var yes = (Button)dialog.Part("PrimaryButton")!; var no = (Button)dialog.Part("CloseButton")!;
            if (Grid.GetColumn(yes) <= Grid.GetColumn(no) || dialog.DefaultButton != ContentDialogButton.Primary) throw new Exception("确认顺序或默认强调色不正确");
            await Capture(dialog, output, "delete-confirm");
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(no).GetPattern(PatternInterface.Invoke)).Invoke();
            if (await confirmation) throw new Exception("取消被识别为确认");
            results.Add("PASS 删除确认位于右侧、默认强调及取消结果");
            var strip = (ScrollViewer)root.FindName("DayScroll");
            var day = All<Button>(strip).First();
            for (int i = 0; i < 8; i++)
            {
                VisualStateManager.GoToState(day, "PointerOver", false); await Task.Delay(35);
                if (CommonState(day) != "PointerOver") throw new Exception("Day悬浮状态未保持");
                VisualStateManager.GoToState(day, "Normal", false);
            }
            results.Add("PASS Day反复悬浮状态保持");
            var projectButtons = All<Button>((FrameworkElement)root.FindName("PaneContent")).Where(b => b.DataContext is ProjectLink).ToArray();
            foreach (var projectButton in projectButtons)
            {
                var selectedBackground = projectButton.Background;
                VisualStateManager.GoToState(projectButton, "PointerOver", false);
                if (CommonState(projectButton) != "PointerOver") throw new Exception("侧栏项目悬浮未保持");
                VisualStateManager.GoToState(projectButton, "Normal", false);
                if (!ReferenceEquals(selectedBackground, projectButton.Background)) throw new Exception("侧栏悬浮覆盖了选中状态");
            }
            results.Add("PASS 侧栏项目悬浮与选中状态独立");
            // The sidebar sits on the transparent window backdrop, where in-app acrylic menus turn see-through.
            var projectMenu = new MenuFlyout { ShouldConstrainToRootBounds = true }; projectMenu.Items.Add(new MenuFlyoutItem { Text = "打开" });
            projectMenu.ShowAt(projectButtons[0]);
            MenuFlyoutPresenter? menuPresenter = null;
            for (int i = 0; i < 40 && menuPresenter?.Background == null; i++) { await Task.Delay(50); menuPresenter = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Select(p => Find<MenuFlyoutPresenter>(p.Child)).FirstOrDefault(p => p != null); }
            bool menuOpaque = menuPresenter?.Background is SolidColorBrush { Color.A: 255 };
            projectMenu.Hide(); await Task.Delay(100);
            if (!menuOpaque) throw new Exception("侧栏右键菜单背景透明：" + (menuPresenter == null ? "未找到菜单" : menuPresenter.Background?.GetType().Name + " " + (menuPresenter.Background as SolidColorBrush)?.Color + " popups=" + VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Count));
            results.Add("PASS 侧栏右键菜单背景不透明");
            vm.View = "budget"; await Task.Delay(150);
            var target = All<FrameworkElement>(root).First(e => !string.IsNullOrWhiteSpace(InstantTip.GetText(e)));
            InstantTip.ShowAt(target, new Windows.Foundation.Point(500, 300));
            int children = root.Children.Count;
            var hoverTargets = All<FrameworkElement>(root).Where(e => !string.IsNullOrWhiteSpace(InstantTip.GetText(e))).ToArray();
            var hoverTimer = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 100; i++) { var nextTarget = hoverTargets[i % hoverTargets.Length]; InstantTip.ShowAt(nextTarget, new Windows.Foundation.Point(500 + i, 300)); InstantTip.Hide(nextTarget); }
            hoverTimer.Stop();
            if (root.Children.Count != children) throw new Exception("费用悬浮反复创建界面元素");
            InstantTip.ShowAt(target, new Windows.Foundation.Point(500, 300));
            await Capture(root, output, "budget-instant-hover"); InstantTip.Hide(target); vm.View = "itinerary";
            results.Add("PASS 预算提示即时显示及复用稳定");
            results.Add("PASS 100次跨目标悬浮更新耗时 " + hoverTimer.ElapsedMilliseconds + " ms（界面内调用）");
        }
        catch (Exception e) { results.Add("FAIL " + e); }
        await File.WriteAllLinesAsync(Path.Combine(output, "interaction-results.txt"), results);
        await RunTutorial(output);
    }
    public static async Task RunTutorial(string output)
    {
        var results = new List<string>();
        try
        {
            var root = App.Main.RootElement; var vm = App.Main.ViewModel;
            for (int i = 0; root.XamlRoot == null && i < 30; i++) await Task.Delay(50);
            void Invoke(Button button)
            {
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button) ?? throw new Exception("按钮缺少自动化支持");
                ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            }
            App.Main.ShowSettings(); await Task.Delay(100);
            var host = (ContentControl)root.FindName("UtilityHost");
            var settings = host.Content as SettingsPage ?? throw new Exception("设置页面未显示");
            Invoke(All<Button>(settings).First(b => b.Content as string == "重新开始教程"));
            await Task.Delay(300);
            var welcome = All<TutorialWelcome>(root).FirstOrDefault() ?? throw new Exception("教程欢迎界面未显示");
            if (welcome.Background is not AcrylicBrush) throw new Exception("欢迎背景未使用模糊材质");
            await Capture(root, output, "tutorial-welcome");
            Invoke(All<Button>(welcome).First(b => b.Content as string == "开始教程"));
            await Task.Delay(350);
            var guide = All<TutorialGuide>(root).FirstOrDefault() ?? throw new Exception("设置未打开操作引导");
            if (!All<TutorialSpotlight>(root).Any()) throw new Exception("缺少目标聚光遮罩");
            if (guide.Step != 0) throw new Exception("教程未从创建项目开始");
            void ClickTarget(string name)
            {
                var button = (Button)root.FindName(name);
                var center = button.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(button.ActualWidth / 2, button.ActualHeight / 2));
                if (!VisualTreeHelper.FindElementsInHostCoordinates(center, root, false).Contains(button)) throw new Exception("教程遮挡目标按钮：" + name);
                var card = guide.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
                if (card.X < 0 || card.Y < 0 || card.X + guide.ActualWidth > root.ActualWidth + 1 || card.Y + guide.ActualHeight > root.ActualHeight + 1) throw new Exception("引导提示超出窗口");
                Invoke(button);
            }
            var shadePoint = new Windows.Foundation.Point(root.ActualWidth - 30, 60);
            var shadeHits = VisualTreeHelper.FindElementsInHostCoordinates(shadePoint, root, false);
            if (!shadeHits.OfType<Microsoft.UI.Xaml.Shapes.Path>().Any()) throw new Exception("遮罩未拦截阴影区域鼠标");
            await Capture(root, output, "tutorial-guide");
            async Task<PlannerDialog> WaitDialog()
            {
                for (int i = 0; i < 40; i++)
                {
                    var dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Select(p => Find<PlannerDialog>(p.Child)).FirstOrDefault(d => d != null);
                    if (dialog != null) return dialog;
                    await Task.Delay(50);
                }
                throw new Exception("引导操作的对话框未打开");
            }
            async Task SaveDialog(PlannerDialog dialog)
            {
                Invoke((Button)dialog.Part("PrimaryButton")!);
                for (int i = 0; i < 40 && dialog.IsLoaded; i++) await Task.Delay(50);
                await Task.Delay(100);
            }
            ClickTarget("TutorialNewProject");
            var createDialog = await WaitDialog();
            await Task.Delay(200);
            if (guide.Visibility != Visibility.Collapsed) throw new Exception("表单打开时未隐藏原教程面板");
            var companion = All<TeachingTip>(root).FirstOrDefault(t => t.IsOpen);
            if (companion == null || !companion.Subtitle.Contains("项目名称")) throw new Exception("新建表单缺少针对性提示");
            var tipPopup = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).FirstOrDefault(p => All<TextBlock>(p.Child).Any(t => t.Text == companion.Title));
            if (tipPopup?.Child is not FrameworkElement tipSurface) throw new Exception("表单提示未实际渲染");
            var tipBody = All<FrameworkElement>(tipSurface).First(e => e.Name == "ContentRootGrid");
            await Capture(tipBody, output, "tutorial-form-companion");
            var formBody = createDialog.Part("BackgroundElement")!;
            var tipPoint = tipBody.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
            var formPoint = formBody.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
            if (tipPoint.X < formPoint.X + formBody.ActualWidth && tipPoint.X + tipBody.ActualWidth > formPoint.X && tipPoint.Y < formPoint.Y + formBody.ActualHeight && tipPoint.Y + tipBody.ActualHeight > formPoint.Y) throw new Exception("教程提示与表单正文重叠");
            All<TextBox>(createDialog).First().Text = "教程操作测试";
            await SaveDialog(createDialog);
            if (guide.Step != 1) throw new Exception("保存新项目后未进入行程日引导");
            await Capture(root, output, "tutorial-day-spotlight");
            ClickTarget("TutorialAddDay");
            var dayDialogForGuide = await WaitDialog();
            All<TextBox>(dayDialogForGuide).First().Text = "杭州";
            await SaveDialog(dayDialogForGuide);
            if (guide.Step != 2) throw new Exception("保存行程日后未进入模块引导");
            await Capture(root, output, "tutorial-item-spotlight");
            ClickTarget("TutorialAddItem");
            var pickerForGuide = await WaitDialog();
            Invoke(All<Button>(pickerForGuide).First(b => All<TextBlock>(b).Any(t => t.Text == "景点与活动")));
            PlannerDialog? itemDialog = null;
            for (int i = 0; i < 60; i++)
            {
                itemDialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Select(p => Find<PlannerDialog>(p.Child)).FirstOrDefault(d => d != null && Find<FormEditor>(d) != null);
                if (itemDialog != null) break;
                await Task.Delay(50);
            }
            if (itemDialog == null) throw new Exception("模块编辑窗口未打开");
            All<TextBox>(itemDialog).First().Text = "西湖";
            await SaveDialog(itemDialog);
            if (guide.Step != TutorialGuide.FirstTourStep) throw new Exception("保存模块后未进入功能介绍");
            await Task.Delay(200); await Capture(root, output, "tutorial-tour-drag");
            // Feature-tour steps ring their target but leave the whole window usable.
            var tourSpot = All<TutorialSpotlight>(root).First();
            if (tourSpot.IsHitTestVisible || VisualTreeHelper.FindElementsInHostCoordinates(shadePoint, root, false).OfType<Microsoft.UI.Xaml.Shapes.Path>().Any()) throw new Exception("功能介绍步骤仍遮挡窗口");
            Button GuideButton(string text) => All<Button>(guide).First(b => b.Content as string == text && b.Visibility == Visibility.Visible);
            Invoke(GuideButton("下一步")); Invoke(GuideButton("上一步"));
            if (guide.Step != TutorialGuide.FirstTourStep) throw new Exception("功能介绍无法返回上一步");
            Invoke(GuideButton("下一步"));
            await Task.Delay(150);
            if (guide.Step != 4 || All<Button>(guide).Any(b => Equals(b.Content, "下一步") && b.Visibility == Visibility.Visible)) throw new Exception("预算步骤允许绕过");
            var budgetTab = (Microsoft.UI.Xaml.Controls.Primitives.ToggleButton)root.FindName("BudgetTab");
            ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(budgetTab).GetPattern(PatternInterface.Toggle)).Toggle();
            await Task.Delay(200);
            if (vm.View != "budget" || guide.Step != 5) throw new Exception("打开预算页未进入导出步骤");
            ClickTarget("TutorialExport");
            await Task.Delay(150);
            var exportMenu = (MenuFlyout)((Button)root.FindName("TutorialExport")).Flyout;
            var pdfItem = exportMenu.Items.OfType<MenuFlyoutItem>().Single(i => Equals(i.Tag, "pdf"));
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(pdfItem).GetPattern(PatternInterface.Invoke)).Invoke();
            await Task.Delay(400);
            if (host.Content is not PdfPage preview || !All<TutorialGuide>(preview).Contains(guide) || guide.Step != 6) throw new Exception("引导卡未进入 PDF 预览");
            Invoke(GuideButton("完成教程"));
            await Task.Delay(300);
            if (vm.View != "itinerary" || host.Content != null || All<TutorialGuide>(root).Any())
                throw new Exception("完成教程未返回每日行程");
            App.Main.CloseUtility(); await Task.Delay(250);
            await vm.OpenPath(Path.Combine(output, "sample.trip"));
            // Use an existing day with multiple modules, where the first visible handle is not the new one.
            App.Main.ShowTutorial(() => { });
            await Task.Delay(250);
            Invoke(All<Button>(All<TutorialWelcome>(root).Single()).Single(b => Equals(b.Content, "开始教程")));
            await Task.Delay(350);
            var again = All<TutorialGuide>(root).Single();
            Invoke(All<Button>(again).Single(b => Equals(b.Content, "使用当前项目")));
            await Task.Delay(80);
            Invoke(All<Button>(again).Single(b => Equals(b.Content, "使用当前行程日")));
            await Task.Delay(150);
            var oldIds = vm.Items.Select(r => r.Id).ToHashSet();
            await vm.Execute("item-copy|" + vm.Items.Last().Id);
            await Task.Delay(450);
            var added = vm.Items.Single(row => !oldIds.Contains(row.Id));
            var grip = All<DragGrip>(root).First(g => g.DataContext is ItemRow r && r.Id == added.Id && g.ActualWidth > 0);
            var spot = All<TutorialSpotlight>(root).Single();
            var ring = spot.Children.OfType<Border>().Single();
            var at = grip.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
            var marked = ring.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
            if (again.NewItemId != added.Id || Math.Abs(at.X - marked.X) > 2 || Math.Abs(at.Y - marked.Y) > 2)
                throw new Exception("聚光框未对齐刚添加模块的拖动把手");
            var guideAt = again.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
            if (new Windows.Foundation.Rect(guideAt.X, guideAt.Y, again.ActualWidth, again.ActualHeight)
                .Contains(new Windows.Foundation.Point(at.X + grip.ActualWidth / 2, at.Y + grip.ActualHeight / 2)))
                throw new Exception("教程卡遮挡了拖动把手");
            var skip = All<HyperlinkButton>(again).Single(b => Equals(b.Content, "跳过教程"));
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(skip).GetPattern(PatternInterface.Invoke)).Invoke();
            var firstRunPath = Path.Combine(output, "first-run-" + Guid.NewGuid().ToString("N"));
            var firstRunStore = new WorkspaceStore(firstRunPath, Path.Combine(firstRunPath, "projects"));
            var firstRunWindow = new MainWindow(new MainViewModel(firstRunStore, new Dialogs()));
            try
            {
                firstRunWindow.Activate();
                await App.InitializeWindow(firstRunWindow, firstRunStore, null);
                await Task.Delay(250);
                var firstGuide = All<TutorialWelcome>(firstRunWindow.RootElement).FirstOrDefault() ?? throw new Exception("首次启动未打开欢迎界面");
                if (!firstRunStore.NeedsTutorial) throw new Exception("首次教程提前标记完成");
                Invoke(All<Button>(firstGuide).First(b => b.Content as string == "跳过教程"));
                for (int attempt = 0; attempt < 40 && firstRunStore.NeedsTutorial; attempt++) await Task.Delay(50);
                if (firstRunStore.NeedsTutorial) throw new Exception("跳过教程后未保存完成状态");
            }
            finally { firstRunWindow.Close(); }
            results.Add("PASS 首次启动、操作引导及设置重新开始");
        }
        catch (Exception e) { results.Add("FAIL " + e); }
        await File.WriteAllLinesAsync(Path.Combine(output, "tutorial-results.txt"), results);
    }
    public static async Task RunForms(string output)
    {
        var results = new List<string>();
        try
        {
            var root = App.Main.RootElement; var vm = App.Main.ViewModel;
            for (int attempt = 0; root.XamlRoot == null && attempt < 30; attempt++) await Task.Delay(50);
            foreach (string kind in Contract.Types.Keys)
            {
                var item = Planner.Item(kind, vm.Project!, vm.Day!.S("id"));
                var form = Forms.Item(vm.Project!, item, vm.Day!.S("id"), (_, _) => Task.CompletedTask);
                using var editor = new FormEditor(form);
                var dialog = new PlannerDialog { Title = new TextBlock { Text = form.Title, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }, Content = editor, PrimaryButtonText = "保存", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary, RequestedTheme = ElementTheme.Light, XamlRoot = root.XamlRoot };
                dialog.Resources["ContentDialogMaxWidth"] = 760d;
                var showing = dialog.ShowAsync();
                try
                {
                    await Task.Delay(300);
                    async Task Select(string label, string value)
                    {
                        var field = form.Sections.SelectMany(s => s.Fields).First(f => f.Label == label);
                        var control = All<ClickComboBox>(editor).First(c => c.ItemsSource is IEnumerable<Choice> choices && choices.SequenceEqual(field.Choices));
                        control.SelectedValue = value;
                        await Task.Delay(80);
                        if (field.Value != value) throw new Exception(label + " 未写入选择");
                    }
                    var originalTimeChoice = All<ClickComboBox>(editor).First(c => c.ItemsSource is IEnumerable<Choice> choices && choices.Any(x => x.Key == "period"));
                    var originalCostChoice = All<ClickComboBox>(editor).First(c => c.ItemsSource is IEnumerable<Choice> choices && choices.Any(x => x.Key == "person"));
                    if (kind == "activity")
                    {
                        originalTimeChoice.IsDropDownOpen = true;
                        await Task.Delay(100);
                        if (originalTimeChoice.ContainerFromIndex(0) is not ArrowComboBoxItem) throw new Exception("选择框弹出项未使用普通光标容器");
                        originalTimeChoice.IsDropDownOpen = false;
                        results.Add("PASS 选择框弹出及选项容器");
                    }
                    var originalText = All<TextBox>(editor).First();
                    await Select("时间安排", "period");
                    if (!All<ClickComboBox>(editor).Contains(originalTimeChoice) || !All<ClickComboBox>(editor).Contains(originalCostChoice) || !All<TextBox>(editor).Contains(originalText))
                        throw new Exception("切换时间安排重建了无关控件");
                    if (All<TimeInput>(editor).Any()) throw new Exception("时间段残留具体时间控件");
                    await Select("时间安排", "time");
                    if (All<TimeInput>(editor).Count() != 2) throw new Exception(kind + " 时间控件未实时刷新");
                    var timeInput = All<TimeInput>(editor).First();
                    var clockParts = All<TextBox>(timeInput).ToArray();
                    clockParts[0].Text = "09"; clockParts[1].Text = "35";
                    await Task.Delay(50);
                    await Select("计价方式", "total");
                    if (!All<TimeInput>(editor).Contains(timeInput)) throw new Exception("切换金额重建了时间输入框");
                    clockParts[1].Text = "40";
                    await Task.Delay(50);
                    string stored = kind == "transport" ? item.A("legs")[0]!.O("departure").S("time") : item.O("schedule").S("start");
                    if (stored != "09:40") throw new Exception(kind + " 复用时间控件未写入当前数据：" + stored);
                    await Select("时间安排", "none");
                    if (All<TimeInput>(editor).Any()) throw new Exception("未安排残留时间控件");
                    await Select("计价方式", "total");
                    if (All<TextBlock>(editor).Any(t => t.Text == "计价人数")) throw new Exception("合计残留人数输入");
                    await Select("计价方式", "person");
                    if (!All<ClickComboBox>(editor).Contains(originalCostChoice)) throw new Exception("切换计价方式重建了选择框");
                    if (All<TimeInput>(editor).Any()) throw new Exception("切换计价意外恢复时间控件");
                    if (!All<TextBlock>(editor).Any(t => t.Text == "计价人数")) throw new Exception("每人计价缺少人数输入");
                    if (kind != "checklist")
                    {
                        var sectionList = form.Sections.ToList();
                        int bookingIndex = sectionList.FindIndex(s => s.Title == "预订与预约");
                        int amountIndex = sectionList.FindLastIndex(s => s.Fields.Any(f => f.Label == "金额"));
                        if (bookingIndex <= amountIndex) throw new Exception("预订与预约未放在金额之后");
                    }
                    if (kind == "stay")
                    {
                        var action = form.Sections.SelectMany(s => s.Fields).First(f => f.Kind == "Choice" && f.Choices.Any(c => c.Label == "退房"));
                        await Select(action.Label, action.Choices.First(c => c.Label == "退房").Key);
                        if (All<TextBlock>(editor).Any(t => t.Text == "计价方式")) throw new Exception("退房仍显示金额");
                    }
                    if (kind == "transport")
                    {
                        var sections = form.Sections.First(s => s.Title == "第 1 程").Fields.Select(f => f.GroupHeading).Where(h => h != "").ToArray();
                        if (!sections.SequenceEqual(new[] { "交通信息", "时间", "金额" })) throw new Exception("交通表单小节缺失");
                        await Select("时间安排", "period");
                        var timingFields = form.Sections.First(s => s.Title == "第 1 程").Fields.Select(f => f.Label).ToList();
                        if (timingFields.IndexOf("出发行程日") < timingFields.IndexOf("时间段")) throw new Exception("行程日未移到时间段下方");
                        await Select("时间安排", "none");
                        form.Sections.SelectMany(s => s.Actions).First(a => a.Label == "添加下一程").Command.Execute(null);
                        await Task.Delay(100);
                        var amounts = form.Sections.SelectMany(s => s.Fields).Where(f => f.Label == "金额").ToArray();
                        if (amounts.Length != 2) throw new Exception("多程缺少独立金额");
                        amounts[0].Value = "8"; amounts[1].Value = "12";
                        if (Planner.Planned(item) != 40) throw new Exception("分程金额计算错误");
                        await Capture(dialog, output, "transport-form");
                        var scroll = All<ScrollViewer>(editor).First();
                        scroll.UpdateLayout(); scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
                        await Task.Delay(80);
                        if (scroll.VerticalOffset <= 0) throw new Exception("交通分程检查未滚到表单底部");
                        form.Sections.First(s => s.Title == "第 2 程").Actions.First(a => a.Label == "删除此程").Command.Execute(null);
                        await Task.Delay(160);
                        if (scroll.VerticalOffset > 1 || form.Sections.Any(s => s.Title == "第 2 程")) throw new Exception("删除分程后未回到表单顶部");
                        if (Planner.Planned(item) != 16) throw new Exception("删除第二程未同步费用");
                        results.Add("PASS 多程金额及日期顺序、删除分程费用同步");
                    }
                    var save = (Button)dialog.Part("PrimaryButton")!;
                    var point = save.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(save.ActualWidth / 2, save.ActualHeight / 2));
                    if (!VisualTreeHelper.FindElementsInHostCoordinates(point, save, false).Contains(save)) throw new Exception("原生弹窗按钮命中失败");
                    if (kind == "activity")
                    {
                        await Capture(dialog, output, "form-light");
                        dialog.RequestedTheme = ElementTheme.Dark;
                        await Task.Delay(100);
                        if (editor.ActualTheme != ElementTheme.Dark) throw new Exception("编辑弹窗未切换深色主题");
                        await Capture(dialog, output, "form-dark");
                        dialog.RequestedTheme = ElementTheme.Light;
                    }
                    results.Add("PASS " + kind + " 控件复用、时间写入、金额联动及原生弹窗命中");
                }
                finally { dialog.Hide(); await showing; }
            }
            var projectForm = Forms.Project(vm.Project!.Copy(), _ => Task.CompletedTask, false);
            using (var projectEditor = new FormEditor(projectForm))
            {
                var projectDialog = new PlannerDialog { Title = "项目设置", Content = projectEditor, CloseButtonText = "取消", XamlRoot = root.XamlRoot };
                projectDialog.Resources["ContentDialogMaxWidth"] = 760d;
                var shown = projectDialog.ShowAsync();
                try
                {
                    await Task.Delay(180);
                    var remove = All<Button>(projectEditor).First(b => b.Content as string == "移除同行人");
                    if (VisualTreeHelper.GetParent(remove) is not Grid row || !All<TextBox>(row).Any()) throw new Exception("移除按钮与姓名不在同一排");
                    var nameBox = All<TextBox>(row).First();
                    double nameY = nameBox.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(0, nameBox.ActualHeight / 2)).Y;
                    double buttonY = remove.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(0, remove.ActualHeight / 2)).Y;
                    if (Math.Abs(nameY - buttonY) > 1) throw new Exception("姓名和移除按钮未垂直居中：" + (nameY-buttonY));
                    await Capture(projectDialog, output, "project-form");
                    results.Add("PASS 同行人员同排及控件对齐");
                }
                finally { projectDialog.Hide(); await shown; }
            }
            await vm.Execute("save"); await Task.Delay(80);
            int saveNotices = 0;
            System.ComponentModel.PropertyChangedEventHandler onNotice = (_, e) => { if (e.PropertyName == nameof(vm.Notice)) saveNotices++; };
            vm.PropertyChanged += onNotice;
            try { await vm.Execute("save"); await vm.Execute("save"); await Task.Delay(100); }
            finally { vm.PropertyChanged -= onNotice; }
            if (saveNotices != 2 || ((Border)root.FindName("Toast")).Visibility != Visibility.Visible) throw new Exception("重复保存未重新显示提示");
            vm.Notice = "";
            App.Main.OpenUtility(new SettingsPage(vm, App.Main.CloseUtility));
            await vm.SetTheme("Dark"); await Task.Delay(100);
            App.Main.CloseUtility(); await Task.Delay(300);
            var badge = All<BookingBadge>(root).FirstOrDefault(b => b.Status == "已预订");
            if (badge == null || All<TextBlock>(badge).First().Foreground is not SolidColorBrush badgeInk || badgeInk.Color.R != 0xAD)
                throw new Exception("主题切换返回行程后预订颜色未刷新");
            var pageSurface = (Grid)root.FindName("PageHost");
            if (pageSurface.Background is not SolidColorBrush darkSurface || darkSurface.Color.A != 238) throw new Exception("深色页面透明资源未生效");
            await vm.SetTheme("Light");
            if (pageSurface.Background is not SolidColorBrush lightSurface || lightSurface.Color.A != 238) throw new Exception("浅色页面透明资源未生效");
            if (App.Main.SystemBackdrop is not Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop) throw new Exception("桌面亚克力背景未启用");
            results.Add("PASS 浅深色透明资源及亚克力背景");
            vm.View = "budget"; await Task.Delay(120);
            var chart = All<BudgetChart>(root).First(c => c.Mode == "Days");
            var targets = chart.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().Where(r => !string.IsNullOrEmpty(InstantTip.GetText(r))).ToList();
            if (targets.Count != vm.DailyCosts.Count || targets.Any(r => r.Height < chart.ActualHeight - 46 || InstantTip.GetText(r).Contains("合计")))
                throw new Exception("每日费用悬浮区域或原币提示不正确");
            results.Add("PASS 每日费用整列悬浮范围及原币提示");
            await Capture(root, output, "budget-details"); vm.View = "itinerary";
            results.Add("PASS 重复保存提示及主题返回刷新");
            foreach (var (view, name) in new[] { ("budget", "BudgetPage"), ("bookings", "BookingsPage") })
            {
                vm.View = view;
                await Task.Delay(35);
                var page = (FrameworkElement)root.FindName(name);
                var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(page);
                if (page.Visibility != Visibility.Visible || visual.Opacity < .5f) throw new Exception(view + " 切换时页面不可见");
                await Task.Delay(300);
                if (visual.Opacity < .99f) throw new Exception(view + " 动画未正常结束");
            }
            vm.View = "itinerary";
            await Task.Delay(180);
            results.Add("PASS 预算及预订切换动画可见并结束");
            await RunTutorial(output);
            var surface = new Border { Width = 40, Height = 40 }; root.Children.Add(surface);
            try { Motion.Enter(surface); await Task.Delay(200); await Motion.Exit(surface); Motion.Reset(surface); }
            finally { root.Children.Remove(surface); }
            await Capture(root, output, "itinerary-polish");
            var category = vm.Categories.FirstOrDefault();
            var booking = vm.Bookings.FirstOrDefault();
            App.Main.AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 640));
            await Task.Delay(150);
            var modules = (ListView)root.FindName("Modules");
            var timeline = All<ScrollViewer>(modules).First();
            timeline.ChangeView(null, timeline.ScrollableHeight, null, true);
            await Task.Delay(80);
            if (timeline.VerticalOffset <= 0) throw new Exception("切日检查未滚到行程底部");
            await vm.Execute("next"); await Task.Delay(200);
            if (timeline.VerticalOffset > 1) throw new Exception("下一天未回到行程顶部");
            results.Add("PASS 下一天回到时间线顶部");
            if (!ReferenceEquals(category, vm.Categories.FirstOrDefault()) || !ReferenceEquals(booking, vm.Bookings.FirstOrDefault()))
                throw new Exception("切换行程日重建了全项目费用或预订汇总");
            results.Add("PASS 切换行程日保留项目汇总");
            if (vm.Notice != "") throw new Exception(vm.Notice);
            results.Add("PASS 原生主题动画加载与结束");
        }
        catch (Exception e) { results.Add("FAIL " + e); }
        await File.WriteAllLinesAsync(Path.Combine(output, "form-results.txt"), results);
    }
    public static async Task Run(string output)
    {
        var results = new List<string>();
        try
        {
            var root = App.Main.RootElement; var vm = App.Main.ViewModel;
            await Task.Delay(500);
            if (!vm.HasProject || vm.Days.Count != 3) throw new Exception("隔离样例未打开：" + vm.Notice);
            await Capture(root, output, "01-itinerary"); results.Add("PASS WinUI 样例载入与每日行程渲染");
            await App.Main.VerifyStableDragPreview(); results.Add("PASS 固定落点跨动画周期保持稳定，预览不改变数据顺序");
            int collectionChanges = 0;
            System.Collections.Specialized.NotifyCollectionChangedEventHandler changed = (_,_) => collectionChanges++;
            vm.Items.CollectionChanged += changed; vm.Categories.CollectionChanged += changed; vm.Bookings.CollectionChanged += changed;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (int repeat = 0; repeat < 30; repeat++) { vm.View = "budget"; vm.View = "bookings"; vm.View = "itinerary"; }
            vm.Items.CollectionChanged -= changed; vm.Categories.CollectionChanged -= changed; vm.Bookings.CollectionChanged -= changed;
            if (collectionChanges != 0) throw new Exception("切页重复生成数据：" + collectionChanges);
            await Task.Delay(350);
            results.Add("PASS 连续90次切页保持数据集合，提交耗时 " + timer.ElapsedMilliseconds + " ms（含350ms动画等待）");
            foreach (var view in new[] { "budget", "bookings" })
            {
                vm.View = view; await Task.Delay(350); await Capture(root, output, "02-" + view);
                if (vm.Notice != "") throw new Exception(vm.Notice);
                results.Add("PASS WinUI " + view + " 页面渲染");
            }
            vm.View = "itinerary"; ThemeService.Apply("Dark"); await Task.Delay(350);
            vm.View = "budget"; await Task.Delay(150); await Capture(root, output, "03-dark-budget"); vm.View = "itinerary"; await Capture(root, output, "03-dark"); results.Add("PASS WinUI 深色主题渲染");
            ThemeService.Apply("Light");
            foreach (var kind in Contract.Types.Keys)
            {
                var item = Planner.Item(kind, vm.Project!, vm.Day!.S("id"));
                var form = Forms.Item(vm.Project!, item, vm.Day!.S("id"), (_, _) => Task.CompletedTask);
                if (kind == "transport") form.Sections.SelectMany(s => s.Fields).First(f => f.Label == "时间安排").Value = "time";
                var editor = new FormEditor(form);
                var dialog = new PlannerDialog { Title = new TextBlock { Text = form.Title, FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.Bold }, Content = editor, PrimaryButtonText = "保存", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary, XamlRoot = root.XamlRoot, RequestedTheme = ElementTheme.Light };
                dialog.Resources["ContentDialogMaxWidth"] = 760d;
                var operation = dialog.ShowAsync(); await Task.Delay(350);
                await Capture(dialog, output, "04-form-" + kind);
                if (editor.ActualWidth < 280 || editor.ActualHeight < 100) throw new Exception(kind + " 表单尺寸异常");
                var save = (Button)(dialog.Part("PrimaryButton") ?? throw new Exception("缺少保存按钮"));
                var cancel = (Button)(dialog.Part("CloseButton") ?? throw new Exception("缺少取消按钮"));
                if (dialog.Part("BackgroundElement") is not FrameworkElement { ActualWidth: > 0 }) throw new Exception("弹窗动画没有连接当前窗口");
                var saveAt = save.TransformToVisual(dialog).TransformPoint(new Windows.Foundation.Point());
                var cancelAt = cancel.TransformToVisual(dialog).TransformPoint(new Windows.Foundation.Point());
                if (save.ActualWidth < 60 || cancel.ActualWidth < 60 || save.ActualWidth > 180 || cancel.ActualWidth > 180 ||
                    !(saveAt.X + save.ActualWidth <= cancelAt.X || cancelAt.X + cancel.ActualWidth <= saveAt.X) ||
                    Math.Abs(saveAt.Y - cancelAt.Y) > 1)
                    throw new Exception($"{kind} 保存/取消按钮重叠或未对齐: save={saveAt.X},{saveAt.Y},{save.ActualWidth}; cancel={cancelAt.X},{cancelAt.Y},{cancel.ActualWidth}; commands={dialog.Part("CommandSpace")?.ActualWidth}/{dialog.Part("CommandSpace")?.MaxWidth}");
                foreach (var target in new FrameworkElement[] { save, cancel, All<TextBox>(editor).First(t => t.IsEnabled && t.ActualWidth > 0) })
                {
                    var hitPoint = target.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(target.ActualWidth / 2, target.ActualHeight / 2));
                    if (!VisualTreeHelper.FindElementsInHostCoordinates(hitPoint, target, false).Contains(target))
                        throw new Exception(kind + " 弹窗控件中心无法命中：" + target.GetType().Name);
                }
                foreach (var number in All<NumberBox>(editor)) if (number.SpinButtonPlacementMode != NumberBoxSpinButtonPlacementMode.Hidden) throw new Exception("数字输入仍显示增减按钮");
                dialog.Hide(); await operation;
                results.Add("PASS WinUI " + kind + " 表单布局及输入框/保存/取消中心命中");
            }
            App.Main.OpenUtility(new SettingsPage(vm, App.Main.CloseUtility)); await Task.Delay(250);
            await Capture(root, output, "05-settings"); App.Main.CloseUtility(); results.Add("PASS 独立设置页面");
            var pdfPage = new PdfPage(vm.Project!.Copy(), vm.Day!.S("id"), App.Main.CloseUtility); App.Main.OpenUtility(pdfPage); for (int attempt = 0; attempt < 100 && !pdfPage.IsReady; attempt++) await Task.Delay(100); if (!pdfPage.IsReady) throw new Exception("PDF预览没有生成");
            await Task.Delay(800);
            int expectedPages = ExportService.Layout(vm.Project!, new ExportOptions(), vm.Day!.S("id")).Pages.Count;
            if (pdfPage.PreviewPageCount != expectedPages) throw new Exception("连续预览缺少全程页面");
            await Capture(root, output, "06-pdf-page"); App.Main.CloseUtility(); results.Add("PASS 独立PDF页面与预览渲染");
            await vm.Execute("item-new"); await Task.Delay(300);
            var popups = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot);
            var picker = popups.Select(p => Find<ContentDialog>(p.Child)).FirstOrDefault(p => p != null);
            if (picker == null) throw new Exception("模块选择器没有打开");
            await Capture(picker, output, "07-module-picker"); picker.Hide(); await Task.Delay(250); results.Add("PASS 六类模块图文选择器");
            var dayForm = new FormEditor(Forms.Day(vm.Day!.Copy(), _ => Task.CompletedTask, "编辑行程日"));
            var dayDialog = new PlannerDialog { Title = "编辑行程日", Content = dayForm, CloseButtonText = "取消", XamlRoot = root.XamlRoot };
            var dayOperation = dayDialog.ShowAsync(); await Task.Delay(300);
            if (Find<CalendarDatePicker>(dayForm) == null) throw new Exception("缺少原生日期选择器");
            await Capture(dayDialog, output, "09-day-form"); dayDialog.Hide(); await dayOperation;
            results.Add("PASS 原生日期选择器渲染");
            var longProject = Planner.Duplicate(vm.Project!);
            var last = J.Date(longProject.A("days").Last()!.S("date"));
            for (int i = 1; i <= 21; i++) longProject.A("days").Add(Planner.Day(last.AddDays(i).ToString("yyyy-MM-dd"), "长行程城市" + i));
            string longPath = Path.Combine(output, "many-days.trip"); await File.WriteAllTextAsync(longPath, Contract.Write(longProject)); await vm.OpenPath(longPath); await Task.Delay(300);
            var strip = (ScrollViewer)root.FindName("DayScroll");
            if (strip.ScrollableWidth <= 0 || strip.ViewportWidth <= 0) throw new Exception("多日期水平滚动布局异常");
            strip.ChangeView(strip.ScrollableWidth, null, null, true); await Task.Delay(200); await Capture(root, output, "08-many-days");
            results.Add("PASS 24个行程日独立横向滚动布局");
            await vm.OpenPath(Path.Combine(output, "sample.trip"));
            // Sidebar icons must keep their height when the pane opens or closes.
            var sidebar = (FrameworkElement)root.FindName("PaneContent");
            List<double> IconRows() => All<FontIcon>(sidebar).Where(i => i.ActualWidth > 0 && Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(i).Opacity > .5f && !All<ScrollViewer>(sidebar).Any(s => All<FontIcon>(s).Contains(i))).Select(i => Math.Round(i.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point()).Y, 1)).ToList();
            vm.SidebarVisible = true; await Task.Delay(400); var openRows = IconRows();
            vm.SidebarVisible = false; await Task.Delay(400); var closedRows = IconRows();
            if (openRows.Count < 3 || !openRows.SequenceEqual(closedRows)) throw new Exception("侧栏开合前后图标高度变化：" + string.Join(",", openRows) + " / " + string.Join(",", closedRows));
            results.Add("PASS 侧栏开合前后图标位置不变");
            App.Main.AppWindow.Resize(new Windows.Graphics.SizeInt32(980, 760)); await Task.Delay(350);
            var pane = (FrameworkElement)root.FindName("PaneContent"); var toggle = (FrameworkElement)root.FindName("SidebarToggle");
            var point = toggle.TransformToVisual(pane).TransformPoint(new Windows.Foundation.Point());
            if (pane.ActualWidth > 57 || point.X < 0 || point.X + toggle.ActualWidth > 57) throw new Exception("侧栏收起后展开按钮不在可见范围");
            vm.SidebarVisible = true; await Task.Delay(400); if (pane.ActualWidth < 230) throw new Exception("侧栏无法展开"); vm.SidebarVisible = false;
            await Capture(root, output, "05-narrow"); results.Add("PASS WinUI 收起侧栏与窗口缩放渲染");
        }
        catch (Exception e) { results.Add("FAIL " + e); }
        await File.WriteAllLinesAsync(Path.Combine(output, "native-results.txt"), results);
    }
    // Search, booking details, the "more" menu and version history, driven without the mouse.
    public static async Task RunFeatures(string output)
    {
        var results = new List<string>();
        try
        {
            var main = App.Main; var root = main.RootElement; var vm = main.ViewModel;
            for (int attempt = 0; root.XamlRoot == null && attempt < 30; attempt++) await Task.Delay(50);
            var search = main.SearchField;
            if (Grid.GetRow((FrameworkElement)VisualTreeHelper.GetParent(search)) != 0 || search.ActualWidth < 300) throw new Exception("搜索框不在标题栏");
            var lastDay = vm.Days[^1].Id; vm.SelectedDay = vm.Days[0]; await Task.Delay(100);
            search.Text = "上海虹桥"; main.RunSearch();
            var hits = (search.ItemsSource as IEnumerable<SearchHit>)?.ToList() ?? throw new Exception("搜索没有结果列表");
            if (hits.Count == 0 || hits[0].ItemId == "" || hits[0].DayId != lastDay) throw new Exception("搜索结果错误：" + string.Join("|", hits.Select(h => h.Title)));
            await main.OpenSearchHit(hits[0]); await Task.Delay(300);
            if (vm.Day?.S("id") != lastDay || vm.SelectedItem != hits[0].ItemId || search.Text != "") throw new Exception("选择结果后未跳转到对应行程日和模块");
            search.Text = "不存在的关键词"; main.RunSearch();
            if ((search.ItemsSource as IEnumerable<SearchHit>)?.Single().ProjectId != "") throw new Exception("无结果时未提示");
            search.Text = ""; main.RunSearch();
            results.Add("PASS 标题栏全局搜索、跳转与无结果提示");
            var editorHost = (FrameworkElement)root.FindName("EditorHost");
            foreach (bool open in new[] { true, false, true })
            {
                vm.SidebarVisible = open; await Task.Delay(450);
                double boxCenter = search.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point()).X + search.ActualWidth / 2;
                double areaCenter = editorHost.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point()).X + editorHost.ActualWidth / 2;
                if (Math.Abs(boxCenter - areaCenter) > 2) throw new Exception($"搜索框未与编辑区域居中（侧栏{(open ? "展开" : "收起")}）：{boxCenter:0} / {areaCenter:0}");
            }
            await Capture(root, output, "features-search-aligned");
            results.Add("PASS 搜索框随侧栏展开收起与编辑区域居中");

            var draft = vm.Project!.Copy(); draft.Features()["multiCurrency"] = true;
            var settings = Forms.Project(draft, _ => Task.CompletedTask, false, new RateUpdater(_ => Task.FromResult(new RateQuote([], "", "", [])), ""));
            using (var settingsEditor = new FormEditor(settings))
            {
                var settingsDialog = new PlannerDialog { Title = "项目设置", Content = settingsEditor, CloseButtonText = "取消", XamlRoot = root.XamlRoot, RequestedTheme = root.RequestedTheme };
                settingsDialog.Resources["ContentDialogMaxWidth"] = 760d; var settingsShowing = settingsDialog.ShowAsync(); await Task.Delay(400);
                Grid RowOf(string label) => (Grid)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(All<TextBlock>(settingsEditor).First(t => t.Text == label)));
                var budgetRow = RowOf("预算上限（人民币）"); var currencyRow = RowOf("默认币种");
                if (budgetRow.ColumnDefinitions.Count != 1) throw new Exception("预算上限未独占一行");
                if (currencyRow != RowOf("在线汇率") || currencyRow.ColumnDefinitions.Count != 2) throw new Exception("默认币种与在线汇率不在同一行");
                if (RowOf("1 日元 JPY = 人民币") != RowOf("1 英镑 GBP = 人民币") || RowOf("1 美元 USD = 人民币") != RowOf("1 欧元 EUR = 人民币") || RowOf("1 港币 HKD = 人民币") != RowOf("1 新西兰元 NZD = 人民币")) throw new Exception("汇率未两两成行");
                budgetRow.StartBringIntoView(); await Task.Delay(300); await Capture(settingsEditor, output, "features-settings");
                settingsDialog.Hide(); await settingsShowing;
            }
            results.Add("PASS 项目设置：预算独占一行、币种与在线汇率同行、汇率两两成对");

            var more = (Button)root.FindName("TutorialExport");
            var tags = ((MenuFlyout)more.Flyout).Items.OfType<MenuFlyoutItem>().Select(i => i.Tag as string).ToList();
            if (!tags.SequenceEqual(["pdf", "ics", "export-trip"])) throw new Exception("导出菜单选项不正确：" + string.Join(",", tags));
            results.Add("PASS 导出菜单包含 PDF、.trip 和日历");

            // Calendar export with untimed modules: prompt, then jump to and open the first one.
            var firstUntimed = CalendarExport.Untimed(vm.Project!)[0];
            var exporting = vm.Execute("ics");
            Button? fill = null;
            for (int i = 0; i < 40 && fill == null; i++) { await Task.Delay(50); fill = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).SelectMany(p => All<Button>(p.Child)).FirstOrDefault(b => b.Content as string == "填写时间"); }
            if (fill == null) throw new Exception("有未填写时间的模块时没有提示");
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(fill).GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            await exporting;
            PlannerDialog? timeDialog = null;
            for (int i = 0; i < 40 && timeDialog == null; i++) { await Task.Delay(50); timeDialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Select(p => Find<PlannerDialog>(p.Child)).FirstOrDefault(d => d != null && Find<FormEditor>(d) != null); }
            if (timeDialog == null || vm.SelectedItem != firstUntimed.Item.S("id") || vm.Day?.S("id") != firstUntimed.Day.S("id")) throw new Exception($"点击填写时间后未跳转并打开对应模块：dialog={timeDialog != null} selected={vm.SelectedItem == firstUntimed.Item.S("id")} day={vm.Day?.S("id") == firstUntimed.Day.S("id")} notice={vm.Notice} value=[{vm.SelectedItem}] want=[{firstUntimed.Item.S("id")}] items={string.Join(",", vm.Items.Select(r => r.Id[..4]))}");
            await Capture(root, output, "features-fill-time");
            timeDialog.Hide(); await Task.Delay(300);
            results.Add("PASS 日历导出前检查时间，填写时间跳转并打开首个未填写模块");

            // Booking details through the real module dialog and save path.
            var booked = vm.Project!.Entries().First(e => e.Item.S("booking") == "booked" && e.Item.S("type") == "stay");
            vm.SelectedDay = vm.Days.First(d => d.Id == booked.Day.S("id")); await Task.Delay(100);
            await vm.Execute("item-edit|" + booked.Item.S("id"));
            PlannerDialog? dialog = null;
            for (int i = 0; i < 40 && dialog == null; i++) { await Task.Delay(50); dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Select(p => Find<PlannerDialog>(p.Child)).FirstOrDefault(d => d != null && Find<FormEditor>(d) != null); }
            if (dialog == null) throw new Exception("模块编辑窗口未打开");
            var editor = Find<FormEditor>(dialog)!; var form = editor.Model; await Task.Delay(250);
            Field FieldOf(string label) => form.Sections.SelectMany(s => s.Fields).First(f => f.Label == label);
            FieldOf("取消 / 付款截止").Value = "2026-13-01"; if (FieldOf("取消 / 付款截止").Error == "") throw new Exception("截止日期未校验");
            FieldOf("取消 / 付款截止").Value = "2026-11-01";
            FieldOf("联系方式").Value = "HZ-88310"; FieldOf("预订平台 / 商家").Value = "携程";
            await Capture(editor, output, "features-booking-form");
            await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)form.SaveCommand).ExecuteAsync(null);
            if (form.Error != "") throw new Exception("保存预订信息失败：" + form.Error);
            dialog.Hide(); await Task.Delay(300);
            var row = vm.Items.First(r => r.Id == booked.Item.S("id"));
            if (!row.Facts.Any(f => f.Label == "预订" && f.Text.Contains("携程"))) throw new Exception("模块卡片未显示预订信息");
            vm.View = "bookings"; await Task.Delay(200);
            if (!vm.Bookings.Any(b => b.Id == booked.Item.S("id") && b.Details.Contains("携程"))) throw new Exception("预订列表未显示预订信息");
            await Capture(root, output, "features-bookings");
            if (vm.Search("hz-88310").FirstOrDefault()?.ItemId != booked.Item.S("id")) throw new Exception("联系方式无法搜索");
            vm.View = "itinerary"; results.Add("PASS 预订信息编辑、校验、卡片与预订列表显示、联系方式搜索");

            // History: delete a module, then restore the version opened at start.
            var victim = vm.Items[0].Id;
            await vm.Execute("item-delete|" + victim); await vm.Flush();
            var historyNavigation = (Button)root.FindName("HistoryNavigation");
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(historyNavigation).GetPattern(PatternInterface.Invoke)).Invoke();
            await Task.Delay(250);
            var host = (ContentControl)root.FindName("UtilityHost");
            var scroll = All<ScrollViewer>(host).First();
            var choice = All<Button>(scroll).First();
            var left = choice.TransformToVisual(host).TransformPoint(new Windows.Foundation.Point()).X;
            if (left < 0 || left + choice.ActualWidth > host.ActualWidth)
                throw new Exception("版本历史项目按钮超出可视范围");
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(choice).GetPattern(PatternInterface.Invoke)).Invoke();
            await Task.Delay(400);
            var page = host.Content as HistoryPage ?? throw new Exception("版本历史页面未打开");
            for (int i = 0; i < 40 && page.Entries.Count < 2; i++) await Task.Delay(50);
            if (page.Entries.Count < 2) throw new Exception("版本历史缺少打开时及修改后的版本：" + page.Entries.Count);
            var opened = page.Entries.Last(e => e.Kind == "open");
            ((ListView)All<ListView>(page).First()).SelectedIndex = page.Entries.ToList().IndexOf(opened); await Task.Delay(400);
            if (!All<InfoBar>(page).Any(b => b.Message.Contains("新增 1 个模块"))) throw new Exception("版本预览未说明恢复后的变化");
            await Capture(page, output, "features-history");
            await vm.RestoreVersion(opened); main.CloseUtility(); await Task.Delay(300);
            if (!vm.Items.Any(r => r.Id == victim)) throw new Exception("恢复版本后模块未回来");
            await vm.Flush();
            if (!(await vm.HistoryEntries()).Any(e => e.Kind == "restore")) throw new Exception("恢复前未保留备份");
            await vm.Execute("undo"); if (vm.Items.Any(r => r.Id == victim)) throw new Exception("恢复不能撤销");
            await vm.Execute("redo");
            results.Add("PASS 版本历史列表、变化预览、恢复备份与撤销");

            var exportDir = Path.Combine(output, "exports"); Directory.CreateDirectory(exportDir);
            var tripFile = Path.Combine(exportDir, "plain.trip"); await WorkspaceStore.AtomicWrite(tripFile, Contract.Write(vm.Project!));
            if (!Contract.Write(Contract.Read(File.ReadAllText(tripFile))).Contains("\"version\": 6.1")) throw new Exception(".trip 导出格式错误");
            results.Add("PASS 导出 .trip");

            // Budget charts play their entrance every time the budget page opens.
            vm.View = "itinerary"; await Task.Delay(300);
            await vm.OpenPath(Path.Combine(output, "sample.trip")); await Task.Delay(300);
            var category = (BudgetChart)root.FindName("CategoryChart"); var daily = (BudgetChart)root.FindName("DailyChart");
            for (int round = 0; round < 2; round++)
            {
                vm.View = "budget";
                for (int i = 0; i < 40 && !category.EntrancePlaying; i++) await Task.Delay(10);
                if (!category.EntrancePlaying) throw new Exception("打开预算页时没有播放图表动画");
                string final = "¥ " + vm.BudgetTotal.Replace("¥ ", "").Split('.')[0]; bool partial = false;
                var arcs = All<Microsoft.UI.Xaml.Shapes.Path>(category).ToList();
                for (int i = 0; i < 120 && category.EntrancePlaying && !partial; i++)
                {
                    await Task.Delay(10);
                    partial = arcs.Any(x => x.Visibility == Visibility.Collapsed) || All<TextBlock>(category).First(t => t.Text.StartsWith("¥ ")).Text != final;
                }
                if (round == 0) await Capture(root, output, "features-budget-entrance");
                for (int i = 0; i < 300 && category.EntrancePlaying; i++) await Task.Delay(10);
                await Task.Delay(1200); // bars and legend finish on the compositor after the sweep
                var finalText = All<TextBlock>(category).First(t => t.Text.StartsWith("¥ ")).Text;
                if (category.EntrancePlaying || All<Microsoft.UI.Xaml.Shapes.Path>(category).Any(x => x.Visibility != Visibility.Visible) || finalText != final) throw new Exception("图表动画结束后未完整显示：" + finalText + " / " + vm.BudgetTotal);
                if (!partial) throw new Exception("动画进行中图表已是最终状态，未见环形展开或数字递增");
                if (All<Microsoft.UI.Xaml.Shapes.Rectangle>(daily).Count(r => r.IsHitTestVisible == false) == 0) throw new Exception("每日费用图没有柱形");
                if (round == 0) await Capture(root, output, "features-budget-final");
                vm.View = "itinerary"; await Task.Delay(300);
            }
            results.Add("PASS 每次打开预算页播放图表载入动画（环形展开、合计递增、柱形生长），结束后完整显示");
        }
        catch (Exception e) { results.Add("FAIL " + e); }
        await File.WriteAllLinesAsync(Path.Combine(output, "features-results.txt"), results);
    }
    static T? Find<T>(DependencyObject item) where T : DependencyObject
    {
        if (item is T match) return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(item); i++) { var result = Find<T>(VisualTreeHelper.GetChild(item, i)); if (result != null) return result; }
        return null;
    }
    static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T value) yield return value;
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach (var child in All<T>(VisualTreeHelper.GetChild(root,i))) yield return child;
    }
    static async Task Capture(FrameworkElement element, string directory, string name)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap(); await bitmap.RenderAsync(element);
        if (bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0) throw new Exception("空白渲染：" + name);
        var pixels = await bitmap.GetPixelsAsync();
        var file = await StorageFile.GetFileFromPathAsync(CreateFile(Path.Combine(directory, name + ".png")));
        using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        var reader = Windows.Storage.Streams.DataReader.FromBuffer(pixels); var data = new byte[pixels.Length]; reader.ReadBytes(data);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, data);
        await encoder.FlushAsync();
    }
    static string CreateFile(string path) { using (File.Create(path)) { } return path; }
}

