using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Trip.App.Services;
using Trip.App.ViewModels;
using Trip.App.Views;
using Trip.Core;
using Trip.Storage;

// Offscreen WPF integration tests. These render the actual XAML control trees
// and exercise view models without injecting input into a user's desktop.
internal static class UiTests
{
    static void Assert(bool v, string message) { if (!v) throw new Exception(message); }
    static void Pump(Task task) { var frame = new DispatcherFrame(); task.ContinueWith(_ => Application.Current.Dispatcher.BeginInvoke(() => frame.Continue = false)); Dispatcher.PushFrame(frame); task.GetAwaiter().GetResult(); }
    public static void Run(string root, Action<string, Action> test)
    {
        var app = new Application(); app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/TripPlanner;component/Themes/Light.xaml", UriKind.Relative) }); app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/TripPlanner;component/Themes/Controls.xaml", UriKind.Relative) });
        var output = Path.Combine(root, "windows", "artifacts", "tests"); var sample = Contract.Read(File.ReadAllText(Path.Combine(root, "reference", "handoff", "杭州三日示例.trip")));
        test("实际模块表单保存六种模块、条件字段切换", () =>
        {
            foreach (var type in Contract.Types.Keys)
            {
                var p = sample.Copy(); var day = p.A("days")[0]!.S("id"); var item = Planner.Item(type, p, day); JsonObject? saved = null; var f = Forms.Item(p, item, day, (b, d) => { saved = b.Copy(); return Task.CompletedTask; });
                Field Field(string label) => f.Sections.SelectMany(s => s.Fields).First(x => x.Label == label);
                if (type == "transport") { Field("出发地点").Value = "测试出发地"; Field("到达地点").Value = "测试目的地"; Field("时间安排").Value = "duration"; Field("小时").Value = "1"; Field("分钟").Value = "30"; }
                else Field(type == "stay" ? "住宿地点" : type == "activity" ? "景点 / 活动名称" : type == "meal" ? "餐厅 / 用餐安排" : "名称").Value = "表单测试";
                Field("金额").Value = "12.50"; Assert(Field("计价人数").Value == "2", "默认人数错误"); Pump(((IAsyncRelayCommand)f.SaveCommand).ExecuteAsync(null)); Assert(f.Error == "", f.Error); Assert(saved != null, "没有提交"); p.A("days")[0]!.A("items").Add(saved); Contract.Validate(p); Assert(Planner.Planned(saved!) == 25, "金额错误");
                Field("计价方式").Value = "total"; Assert(Planner.Costs(item).All(c => !c.ContainsKey("count")), "合计残留count"); if (type == "stay") { Field("行动").Value = "退房"; Assert(!item.ContainsKey("booking") && !item.ContainsKey("reservation") && !item.ContainsKey("cost"), "退房条件字段错误"); }
            }
        });
        test("单人模式隐藏同行人员及计价选项，保留既有费用总额", () =>
        {
            var p = sample.Copy();
            var settings = Forms.Project(p, _ => Task.CompletedTask, false);
            Field Toggle() => settings.Sections.SelectMany(section => section.Fields).Single(field => field.Label == "多人同行");
            Toggle().Flag = false;
            Assert(settings.Sections.All(section => section.Title != "同行人员"), "关闭后仍显示同行人员");
            Toggle().Flag = true;
            Assert(settings.Sections.Any(section => section.Title == "同行人员"), "重新开启后未恢复同行人员");
            Toggle().Flag = false;

            var day = p.A("days")[0]!.S("id");
            var item = Planner.Item("activity", p, day);
            item["cost"] = J.Obj(new { amount = 40m, currency = "CNY", basis = "person", count = 2 });
            var fields = Forms.Item(p, item, day, (_, _) => Task.CompletedTask).Sections.SelectMany(section => section.Fields).ToList();
            Assert(fields.All(field => field.Label is not ("计价方式" or "计价人数")), "单人模式仍显示计价选项");
            var amount = fields.Single(field => field.Label == "金额");
            Assert(decimal.Parse(amount.Value) == 80m && Planner.Planned(item) == 80m, "既有费用总额应保留");
            amount.Value = "95";
            Assert(Planner.Planned(item) == 95m && !item.O("cost").ContainsKey("count"), "单人金额应按合计保存");
        });
        test("常用预约平台跨项目保存和选用", () =>
        {
            var dir = Path.Combine(output, "platforms-" + Guid.NewGuid().ToString("N"));
            var store = new WorkspaceStore(dir, Path.Combine(dir, "projects"));
            var vm = new MainViewModel(store, new Dialogs());
            Pump(vm.SaveBookingPlatforms(" 携程 \n酒店官网\n携程"));
            var reopened = new WorkspaceStore(dir, Path.Combine(dir, "projects"));
            Pump(reopened.Load());
            Assert(reopened.State.BookingPlatforms.SequenceEqual(new[] { "携程", "酒店官网" }), "全局设置未正确保存");
            var trip = sample.Copy();
            var day = trip.A("days")[0]!.S("id");
            var item = Planner.Item("activity", trip, day);
            var booking = new BookingDraft { Platforms = reopened.State.BookingPlatforms };
            var form = Forms.Item(trip, item, day, (_, _) => Task.CompletedTask, booking);
            form.Sections.SelectMany(s => s.Fields).Single(f => f.Label == "常用平台").Value = "酒店官网";
            Assert(item.O("bookingInfo").S("provider") == "酒店官网", "平台名称没有填入模块");
        });
        test("跨天结束日期按实际日期计算，住宿起止同行", () =>
        {
            var p = Planner.Create("跨天测试");
            var start = Planner.Day("2026-11-01", "北京");
            var end = Planner.Day("2026-11-06", "杭州");
            p.A("days").Add(start); p.A("days").Add(end);
            var item = Planner.Item("stay", p, start.S("id"));
            item["place"] = "湖滨酒店"; start.A("items").Add(item);
            var form = Forms.Item(p, item, start.S("id"), (_, _) => Task.CompletedTask);
            Field Get(string label) => form.Sections.SelectMany(s => s.Fields).Single(f => f.Label == label);
            Get("时间安排").Value = "time"; Get("跨天行程").Flag = true;
            Assert(Get("结束日期").Choices.Single().Label.Contains("2026-11-06") && item.O("schedule").I("endDayOffset") == 5, "跨天按序号而非日期计算");
            Contract.Read(Contract.Write(p));
            Get("跨天行程").Flag = false;
            Assert(item.O("schedule").I("endDayOffset") == 0 && !form.Sections.SelectMany(s => s.Fields).Any(f => f.Label == "结束日期"), "取消跨天未清理");
            Get("住宿计价").Value = "total";
            Assert(Get("入住行程日").RowGroup == "stayDates" && Get("离店行程日").RowGroup == "stayDates", "住宿日期未分配到同一行");
            p.Features()["multiPeople"] = true;
            var settings = Forms.Project(p, _ => Task.CompletedTask, false);
            var zones = settings.Sections.SelectMany(s => s.Fields).Single(f => f.Label == "默认时区").Choices;
            Assert(zones.Select(z => z.Key).ToHashSet().SetEquals(Contract.Zones) && zones.Single(z => z.Key == "Asia/Shanghai").Label.Contains("北京"), "默认时区选项不完整");
        });
        test("货币设置隐藏与恢复、自定义货币添加与删除", () =>
        {
            var p = Planner.Create("测试");
            var form = Forms.Project(p, _ => Task.CompletedTask, false);
            FormViewModel? child = null;
            form.ChildRequested += editor => child = editor;
            Field Get(FormViewModel f, string name) => f.Sections.SelectMany(s => s.Fields).Single(a => a.Label == name);
            void Open(string action) => form.Sections.SelectMany(s => s.Actions).Single(a => a.Label == action).Command.Execute(null);
            Get(form, "多货币").Flag = true;
            Open("添加货币");
            Get(child!, "中文货币名称").Value = "测试币";
            Get(child!, "货币代码").Value = "abc";
            Get(child!, "汇率（1 单位外币兑人民币）").Value = "2.5";
            Pump(((IAsyncRelayCommand)child!.SaveCommand).ExecuteAsync(null));
            Assert(p.Money().O("rates").N("ABC") == 2.5m, "自定义汇率未保存");
            Get(form, "多货币").Flag = false;
            var budget = Forms.Project(p, _ => Task.CompletedTask, false, budgetOnly: true);
            foreach (var settings in new[] { form, budget })
                Assert(!settings.Sections.Any(s => s.Title == "自定义货币" || s.Fields.Any(f => f.Label.StartsWith("1 "))), "关闭后仍展示汇率");
            Get(form, "多货币").Flag = true;
            Assert(Get(form, "1 测试币 ABC = 人民币").Value == "2.5", "恢复多货币时数据丢失");
            Get(form, "默认币种").Value = "ABC";
            Open("删除已添加的货币");
            Pump(((IAsyncRelayCommand)child!.SaveCommand).ExecuteAsync(null));
            Assert(child.Error.Length > 0 && p.Money().O("customCurrencies").ContainsKey("ABC"), "删除了使用中的货币");
            Get(form, "默认币种").Value = "CNY";
            Open("删除已添加的货币");
            Pump(((IAsyncRelayCommand)child!.SaveCommand).ExecuteAsync(null));
            Assert(!p.Money().O("customCurrencies").ContainsKey("ABC") && !p.Money().O("rates").ContainsKey("ABC"), "删除货币后残留汇率");
        });
        test("无需预订隐藏相关字段并保留再次选择的资料", () =>
        {
            var p = sample.Copy(); var day = p.A("days")[0]!.S("id"); var b = Planner.Item("activity", p, day);
            var form = Forms.Item(p, b, day, (_, _) => Task.CompletedTask);
            var fields = () => form.Sections.SelectMany(s => s.Fields);
            fields().Single(f => f.Label == "联系方式").Value = "前台电话";
            fields().Single(f => f.Label == "预订状态").Value = "none";
            Assert(fields().All(f => f.Label != "联系方式" && f.Label != "取消 / 付款截止"), "无需预订时仍显示详情");
            fields().Single(f => f.Label == "预订状态").Value = "booked";
            Assert(fields().Single(f => f.Label == "联系方式").Value == "前台电话", "重新启用时详情丢失");
        });
        test("交通总价与分程切换不重复计费", () =>
        {
            var p = sample.Copy(); var day = p.A("days")[0]!.AsObject();
            var item = Planner.Item("transport", p, day.S("id")); item.A("legs").Add(Planner.Leg(p, day.S("id")));
            foreach (var leg in item.A("legs").Objects()) { leg["from"] = "甲"; leg["to"] = "乙"; leg["cost"] = J.Obj(new { amount = 2, currency = "CNY", basis = "total" }); }
            item.A("legs")[1]!["to"] = "终点";
            day.A("items").Add(item);
            var form = Forms.Item(p, item, day.S("id"), (_, _) => Task.CompletedTask);
            Field Field(string name) => form.Sections.SelectMany(s => s.Fields).First(f => f.Label == name);
            var origins = form.Sections.SelectMany(s => s.Fields).Where(f => f.Label == "出发地点").ToArray();
            Assert(!origins[0].ReadOnly && origins[1].ReadOnly && origins[1].Value == "乙", "换乘起点未绑定上一程终点");
            Field("到达地点").Value = "换乘站";
            Assert(origins[1].Value == "换乘站" && item.A("legs")[1]!.S("from") == "换乘站", "上一程终点未实时同步");
            Field("交通费用").Value = "whole"; Field("计价方式").Value = "total"; Field("金额").Value = "6";
            Contract.Validate(p); Assert(Planner.Planned(item) == 6 && Planner.Costs(item).Count() == 1, "重复收取分程金额");
            Assert(Planner.Rows(p).Any(r => r.Name == "甲 → 终点" && r.Amount == 6), "整程总价应显示首末站");
            Field("交通费用").Value = "legs"; Assert(Planner.Planned(item) == 4, "分程费用未恢复");
            Field("多程交通").Flag = false;
            Assert(form.Sections[0].Fields.Select(f => f.Label).SequenceEqual(new[] { "多程交通", "跨天交通" }), "单程仍显示费用选择");
            Assert(Planner.Planned(item) == 6 && form.Sections.Any(s => s.Title == "全程总价"), "单程未使用全程总价");
            Field("多程交通").Flag = true;
            Assert(Field("交通费用").Value == "legs" && Planner.Planned(item) == 4, "重新启用多程时未恢复分程费用");
            Field("交通费用").Value = "whole"; Contract.Validate(p); Assert(Planner.Planned(item) == 6, "总价未恢复");
            var copy = Contract.Read(Contract.Write(p)); Assert(Planner.Planned(copy.Entries().Single(e => e.Item.S("id") == item.S("id")).Item) == 6, "重新打开总价错误");
        });
        test("金额留空无费用、零金额有效、清空移除费用", () => {
            var day = sample.A("days")[0]!.S("id"); var item = Planner.Item("meal", sample, day);
            var f = Forms.Item(sample, item, day, (_, _) => Task.CompletedTask);
            var amount = f.Sections.SelectMany(x => x.Fields).First(x => x.Label == "金额");
            Assert(item["cost"] == null && amount.Value == "", "空金额错误建立费用"); amount.Value = "0"; Assert(item["cost"] != null, "零金额丢失"); amount.Value = ""; Assert(item["cost"] == null, "清空金额未移除费用");
        });
        test("表单数字错误阻止提交、错误文本可见", () => { var item = Planner.Item("meal", sample, sample.A("days")[0]!.S("id")); bool saved = false; var f = Forms.Item(sample, item, sample.A("days")[0]!.S("id"), (b, d) => { saved = true; return Task.CompletedTask; }); var fields = f.Sections.SelectMany(s => s.Fields); f.Sections.SelectMany(s => s.Fields).First(x => x.Label == "金额").Value = "不是数字"; Pump(((IAsyncRelayCommand)f.SaveCommand).ExecuteAsync(null)); Assert(!saved && f.Error.Contains("数字"), "错误未阻止提交"); });
        test("交通时长小时分钟、灰显班次和行式日期元数据", () =>
        {
            var p = sample.Copy(); p.Features()["multiTimezone"] = true;
            var item = Planner.Item("transport", p, p.A("days")[0]!.S("id"));
            var f = Forms.Item(p, item, p.A("days")[0]!.S("id"), (_, _) => Task.CompletedTask);
            Field Field(string label) => f.Sections.SelectMany(x => x.Fields).First(x => x.Label == label);
            Field("交通方式").Value = "步行";
            Assert(Field("线路 / 航班 / 车次").ReadOnly, "步行班次未禁用");
            Field("时间安排").Value = "duration"; Field("小时").Value = "2"; Field("分钟").Value = "15";
            Assert(item.A("legs")[0]!.O("timing").I("minutes") == 135, "小时分钟合并错误");
            Field("分钟").Value = "61"; Field("时间安排").Value = "time";
            Assert(Field("时间安排").Value == "duration", "切换丢失未修正的错误输入");
            Field("分钟").Value = "20"; Field("时间安排").Value = "time";
            Assert(f.Sections.SelectMany(x => x.Fields).All(x => x.Label != "出发行程日"), "未勾选跨天时不应显示出发行程日");
            Assert(Field("出发时间").RowGroup == Field("到达时间").RowGroup &&
                Field("出发时区").RowGroup != Field("出发时间").RowGroup, "同日交通的时间应同行，时区另起一行");
            Field("出发时间").Value = "09:30";
            Field("时间安排").Value = "period"; Field("时间段").Value = "上午";
            Assert(Field("时间安排").RowGroup != Field("时间段").RowGroup, "时间安排和时间段应独占各自一行");
            Field("时间安排").Value = "time";
            Assert((string)Field("出发时间").Value == "09:30", "切回具体时间时应恢复草稿");
            Field("跨天交通").Flag = true;
            Assert(f.Sections.SelectMany(x => x.Fields).Count(x => x.RowGroup == "departure") == 3, "出发日期、时间、时区未归为一行");
            Field("时间安排").Value = "none";
            Assert(f.Sections.SelectMany(x => x.Fields).All(x => !x.Label.EndsWith("行程日")), "未安排时无需选择交通日期");
        });
        test("预算关闭保留金额表单、分类展示保持原始数据", () =>
        {
            var p = sample.Copy(); p.Features()["budget"] = false;
            var item = p.Entries().First(x => x.Item["cost"] != null).Item;
            var f = Forms.Item(p, item.Copy(), p.A("days")[0]!.S("id"), (_, _) => Task.CompletedTask);
            Assert(f.Sections.SelectMany(x => x.Fields).Any(x => x.Label == "金额"), "预算错误控制金额");
            Assert(ModulePresentation.Facts(p, item).Any(x => x.Label == "金额"), "展示遗漏金额");
            p.Features()["multiPeople"] = true;
            var settings = Forms.Project(p, _ => Task.CompletedTask, false);
            Assert(!settings.Sections.SelectMany(x => x.Fields).Any(x => x.Label == "预算上限（人民币）"), "关闭预算仍显示预算输入");
            Assert(settings.Sections.Where(x => x.Title != "").Select(x => x.Title).Take(4).SequenceEqual(new[] { "基本信息", "规划选项", "同行人员", "预算及汇率" }), "项目设置分组顺序错误");
        });
        MainViewModel? vm = null; MainWindow? window = null;
        test("WPF主窗口XAML加载与样例页面渲染", () =>
        {
            var dir = Path.Combine(output, "ui-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); var file = Path.Combine(dir, "sample.trip"); File.WriteAllText(file, Contract.Write(sample)); var store = new WorkspaceStore(dir, Path.Combine(dir, "projects")); vm = new(store, new Dialogs()); Pump(vm.Initialize(file)); Assert(vm.HasProject && vm.Days.Count == 3, vm.Notice); window = new MainWindow { DataContext = vm }; app.MainWindow = window; Render(window, "ui-itinerary", 1380, 900, 96, output); Assert(vm.Items.Count == 3, "样例模块缺失");
        });
        if (vm == null || window == null) return;
        test("WPF预算预订导航和数据同步", () => { vm.View = "budget"; Render(window, "ui-budget", 1380, 900, 96, output); Assert(vm.BudgetTotal.Contains("712"), "预算合计错误"); vm.View = "bookings"; Render(window, "ui-bookings", 1100, 780, 96, output); Assert(vm.Bookings.Count == 3, "预订数量错误"); vm.FilterStatus = "pending"; Assert(vm.Bookings.Count == 1, "预订筛选无效"); vm.FilterStatus = ""; });
        test("VM排序、复制、删除、撤销重做及持久化", () => { vm.View = "itinerary"; var original = vm.Items.Select(x => x.Id).ToArray(); vm.Reorder(original[0], null); Assert(vm.Items.Last().Id == original[0], "排序失败"); Pump(vm.Execute("undo")); Assert(vm.Items.Select(x => x.Id).SequenceEqual(original), "撤销失败"); Pump(vm.Execute("redo")); Assert(vm.Items.Last().Id == original[0], "重做失败"); Pump(vm.Execute("item-copy|" + original[1])); Assert(vm.Items.Count == 4, "复制失败"); var copied = vm.Items.First(x => !original.Contains(x.Id)).Id; Pump(vm.Execute("item-delete|" + copied)); Assert(vm.Items.Count == 3, "删除失败"); Pump(vm.Execute("undo")); Assert(vm.Items.Count == 4, "删除撤销失败"); Pump(vm.Flush()); Assert(vm.Status == "已保存", vm.Status); });
        test("无选中时快捷删除无操作、空重做不标记未保存", () => { var count = vm.Items.Count; vm.SelectedItem = null!; Assert(vm.SelectedItem == "", "选中值未归一"); Pump(vm.Execute("item-delete")); Assert(vm.Items.Count == count, "无选中时删除了模块"); while (vm.CanRedo) Pump(vm.Execute("redo")); Pump(vm.Flush()); Pump(vm.Execute("redo")); Assert(vm.Status == "已保存", "空重做标记为未保存：" + vm.Status); });
        test("模块编辑保持行实例避免重建位移动画", () => { var original = vm.Items[0]; Pump(vm.Execute("booking-toggle|" + original.Id)); Assert(ReferenceEquals(vm.Items.First(x => x.Id == original.Id), original), "编辑重建了模块行"); });
        test("浅深色与900宽布局、125%及150%离屏渲染", () => { vm.View = "itinerary"; app.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri("/TripPlanner;component/Themes/Dark.xaml", UriKind.Relative) }; Render(window, "ui-dark-125", 1100, 800, 120, output); vm.SidebarVisible = false; Render(window, "ui-narrow-150", 900, 700, 144, output); var form = new FormWindow { DataContext = Forms.Item(sample, sample.A("days")[0]!.A("items")[0]!.AsObject().Copy(), sample.A("days")[0]!.S("id"), (b, d) => Task.CompletedTask) }; Render(form, "ui-form-dark", 740, 780, 96, output); });
    }
    static void Render(Window window, string name, double width, double height, double dpi, string output)
    {
        window.Width = width; window.Height = height; var content = (FrameworkElement)window.Content; content.Measure(new Size(width, height)); content.Arrange(new Rect(0, 0, width, height)); content.UpdateLayout(); var frame = new DispatcherFrame(); Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false); Dispatcher.PushFrame(frame); content.UpdateLayout(); var image = new RenderTargetBitmap((int)(width * dpi / 96), (int)(height * dpi / 96), dpi, dpi, PixelFormats.Pbgra32); image.Render(content); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); using var file = File.Create(Path.Combine(output, name + ".png")); encoder.Save(file);
    }
}
