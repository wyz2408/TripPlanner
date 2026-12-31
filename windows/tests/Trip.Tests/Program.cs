using System.Diagnostics;
using System.Text.Json.Nodes;
using Trip.Core;
using Trip.Storage;
using Trip.Pdf;

internal static class Program
{
    static string[] filters = [];
    static bool Selected(string name) => filters.Length == 0 || filters.Any(name.Contains);
    static int passed, failed; static bool pdfOnly; static string root = "", output = "";
    [STAThread]
    static int Main(string[] args)
    {
        filters = args.Where(a => a.StartsWith("--match=")).Select(a => a[8..]).ToArray();
        pdfOnly = args.Contains("--pdf-only");
        root = Path.GetFullPath(args.FirstOrDefault() ?? Directory.GetCurrentDirectory()); output = Path.Combine(root, "windows", "artifacts", "tests"); Directory.CreateDirectory(output);
        try { Run().GetAwaiter().GetResult(); if (!pdfOnly) FeatureTests.Run(Contract.Read(File.ReadAllText(Path.Combine(root, "reference", "handoff", "杭州三日示例.trip"))), output, Test, TestAsync).GetAwaiter().GetResult(); UiTests.Run(root, Test); } catch (Exception e) { Console.WriteLine("FATAL " + e); failed++; }
        Console.WriteLine($"RESULT: {passed} passed, {failed} failed"); return failed == 0 ? 0 : 1;
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference SuspendDocument(EditSession session)
    {
        var reference = new WeakReference(session.Project);
        session.Suspend();
        return reference;
    }
    static void Check(bool value, string message = "断言失败") { if (!value) throw new Exception(message); }
    static void Reject(Action action, string? text = null) { try { action(); } catch (InvalidDataException e) { if (text != null) Check(e.Message.Contains(text), e.Message); return; } throw new Exception("应该拒绝此数据"); }
    static async Task RejectAsync(Func<Task> action, string? text = null) { try { await action(); } catch (Exception e) when (e is InvalidDataException or IOException) { if (text != null) Check(e.Message.Contains(text), e.Message); return; } throw new Exception("应该拒绝此操作"); }
    static void Test(string name, Action test) { if (!Selected(name)) return; if (pdfOnly && !name.Contains("PDF") && !name.StartsWith("长备注")) return; try { test(); passed++; Console.WriteLine("PASS " + name); } catch (Exception e) { failed++; Console.WriteLine("FAIL " + name + " :: " + e); } }
    static async Task TestAsync(string name, Func<Task> test) { if (!Selected(name)) return; if (pdfOnly && !name.Contains("PDF") && !name.StartsWith("长备注")) return; try { await test(); passed++; Console.WriteLine("PASS " + name); } catch (Exception e) { failed++; Console.WriteLine("FAIL " + name + " :: " + e); } }
    static JsonObject Fixture()
    {
        var p = Planner.Create("合同测试"); for (int i = 0; i < 3; i++) p.A("days").Add(Planner.Day($"2026-11-{6 + i:00}", "杭州")); foreach (var type in Contract.Types.Keys) { var b = Planner.Item(type, p, p.A("days")[0]!.S("id")); if (type == "transport") { var leg = b.A("legs")[0]!; leg["from"] = "车站"; leg["to"] = "酒店"; } else b[type == "stay" ? "place" : "name"] = "测试" + type; p.A("days")[0]!.A("items").Add(b); }
        return p;
    }
    static async Task Run()
    {
        var sample = Contract.Read(File.ReadAllText(Path.Combine(root, "reference", "handoff", "杭州三日示例.trip"))); var p = Fixture();
        Test("云端平台三方合并不复活已删平台",()=>{
            JsonObject Body(params string[] names)=>J.Obj(new{platforms=names});
            var merged=CloudLibrary.MergePlatforms(Body("携程","美团"),Body("美团"),Body("携程","美团","铁路12306"));
            Check(JsonNode.DeepEquals(merged,Body("美团","铁路12306")));
        });
        Test("云端独立模块按 ID 合并，冲突排序与删改拒绝",()=>{
            var a=p.Copy();var b=p.Copy();
            var left=a.A("days")[0]!.A("items");var right=b.A("days")[0]!.A("items");
            left[0]!["notes"]="本地";right[1]!["notes"]="远端";
            var merged=CloudLibrary.Merge(p,a,b)!.A("days")[0]!.A("items");
            Check(merged[0]!.S("notes")=="本地"&&merged[1]!.S("notes")=="远端");
            left.RemoveAt(1);Reject(()=>CloudLibrary.Merge(p,a,b));
            right.RemoveAt(2);Reject(()=>CloudLibrary.Merge(p,a,b));
        });
        Test("云端不得按错误项目 ID 或新版格式载入",()=>{
            var bytes=System.Text.Encoding.UTF8.GetBytes(Contract.Write(p));
            Reject(()=>CloudLibrary.Decode("trip/"+CloudData.Key("other"),bytes));
            var path="trip/"+CloudData.Key(p.S("id"));
            var data=JsonNode.Parse(bytes)!;data["version"]=7;
            Reject(()=>CloudLibrary.Decode(path,System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(data)));
        });
        Test("共享差异保留显式空金额并整体替换时间",()=>{
            var old=J.Obj(new{cost=new{amount=1},schedule=new{mode="period",label="早晨"},notes="备注"});
            var changed=old.Copy();changed["cost"]=null;changed["schedule"]=J.Obj(new{mode="none"});
            var patch=SharedBook.Patch(old,changed);
            Check(patch.ContainsKey("cost")&&patch["cost"]==null&&!patch.ContainsKey("notes")&&patch.O("schedule").Count==1);
        });
        if(Environment.GetEnvironmentVariable("TRIP_TEST_CLOUD_DLL") is {} dll)await TestAsync("云端本地联调",()=>CloudChecks.Run(dll,p));
        Test("示例三日11项、预算712及无损往返", () => { Check(sample.A("days").Count == 3 && sample.Entries().Count() == 11); Check(Planner.Sum(sample).Total == 712); Check(JsonNode.DeepEquals(sample, Contract.Read(Contract.Write(sample)))); });
        Test("返程反转路线、分程时长和时区，撤销恢复去程", () =>
        {
            var session = new EditSession(p);
            var dayId = p.A("days")[0]!.S("id");
            var outbound = p.Entries().First(e => e.Item.S("type") == "transport").Item.Copy();
            var first = outbound.A("legs")[0]!.AsObject();
            first["timing"] = J.Obj(new { mode = "period", label = "上午" });
            var last = Planner.Leg(p, dayId, first);
            last["to"] = "机场";
            last["timing"] = J.Obj(new { mode = "duration", minutes = 25 });
            last.O("arrival")["zone"] = "Asia/Tokyo";
            outbound.A("legs").Add(last);
            var before = outbound.ToJsonString();
            var back = Planner.ReturnTransport(outbound, dayId);
            Check(outbound.ToJsonString() == before && back.S("id") != outbound.S("id"));
            Check(Planner.Title(back) == "机场 → 酒店 → 车站");
            Check(back.A("legs")[0]!.O("timing").I("minutes") == 25);
            Check(back.A("legs")[0]!.O("departure").S("zone") == "Asia/Tokyo");
            Check(back.A("legs")[1]!.O("timing").S("mode") == "none");
            Check(session.Apply(q => q.A("days")[0]!.A("items").Add(back)));
            session.History(true);
            Check(JsonNode.DeepEquals(session.Project, p));
            Check(!session.Apply(_ => { }) && session.CanRedo);
        });
        Test("六种模块与UTF8 BOM", () => { Contract.Validate(p); Check(Contract.Read("\uFEFF" + Contract.Write(p)).Entries().Count() == 6); });
        Test("旧版本固定消息", () => { Reject(() => Contract.Read("{\"format\":\"trip-planner\",\"version\":3,\"project\":{}}"), Contract.OldVersion); Reject(() => Contract.Read("{\"format\":\"trip-planner\"}"), Contract.OldVersion); });
        Test("新版本、损坏JSON、重复字段拒绝", () => { Reject(() => Contract.Read("{\"format\":\"trip-planner\",\"version\":7}"), Contract.NewerVersion); Reject(() => Contract.Read("{oops"), "文件内容损坏"); Reject(() => Contract.Read("{\"format\":\"x\",\"format\":\"y\"}"), "重复字段"); });
        Test("额外字段及缺失字段拒绝", () => { var c = p.Copy(); c["expenses"] = new JsonArray(); Reject(() => Contract.Validate(c)); c = p.Copy(); c.Remove("notes"); Reject(() => Contract.Validate(c)); });
        Test("所有层级ID全局唯一", () => { var c = p.Copy(); c.A("days")[0]!["id"] = c.S("id"); Reject(() => Contract.Validate(c), "标识重复"); });
        Test("日期真实性、唯一性、升序", () => { var c = p.Copy(); c.A("days")[0]!["date"] = "2026-02-30"; Reject(() => Contract.Validate(c)); c = p.Copy(); c.A("days")[1]!["date"] = c.A("days")[0]!.S("date"); Reject(() => Contract.Validate(c)); c = p.Copy(); c.A("days")[2]!["date"] = "2026-11-01"; Reject(() => Contract.Validate(c)); });
        Test("非连续日期与Day0编号", () => { var c = p.Copy(); c.Settings()["dayStart"] = 0; c.A("days")[2]!["date"] = "2026-11-10"; Check(Planner.DayNumber(c, c.A("days")[2]!.AsObject()) == 4); });
        Test("计划费用、四舍五入、多人及自定义币种", () => { var c = p.Copy(); c.Money().O("customCurrencies")["THB"] = "泰铢"; c.Money().O("rates")["THB"] = .2m; var b = c.Entries().First().Item; b["cost"] = J.Obj(new { amount = 200m, currency = "THB", basis = "person", count = 2 }); Contract.Validate(c); Check(Planner.Sum(c).Total == 80); Check(Planner.Round(1.005m) == 1.01m); });
        Test("缺失汇率合计为null、零额无需汇率", () => { var c = p.Copy(); var b = c.Entries().First().Item; b["cost"] = J.Obj(new { amount = 2, currency = "JPY", basis = "total" }); Check(Planner.Sum(c).Total == null); b.O("cost")["amount"] = 0; Check(Planner.Sum(c).Total == 0); });
        Test("数值边界、错误类型", () => { var c = p.Copy(); c.Money()["budget"] = "10"; Reject(() => Contract.Validate(c)); c = p.Copy(); c.Money().O("rates")["JPY"] = 0; Reject(() => Contract.Validate(c)); c = p.Copy(); c.Entries().First().Item["cost"] = J.Obj(new { amount = 1, currency = "CNY", basis = "person", count = 1.5 }); Reject(() => Contract.Validate(c)); });
        Test("功能关闭不会丢失金额/币种/人员", () => { var c = sample.Copy(); foreach (var key in c.Features().Select(x => x.Key).ToList()) c.Features()[key] = false; var again = Contract.Read(Contract.Write(c)); Check(Planner.Sum(again).Total == 712); Check(again.Settings().A("participants").Count == 2); });
        Test("退房不得携带金额预订；合计不得携带count", () => { var c = p.Copy(); var b = c.Entries().First(x => x.Item.S("type") == "stay").Item; b["action"] = "退房"; Reject(() => Contract.Validate(c)); b.Remove("cost"); b.Remove("booking"); b.Remove("reservation"); b.Remove("bookingInfo"); Contract.Validate(c); var cost = J.Obj(new { amount = 1, currency = "CNY", basis = "total", count = 1 }); c.Entries().First().Item["cost"] = cost; Reject(() => Contract.Validate(c)); });
        Test("清单无预订但保留费用", () => { var c = p.Copy(); var b = c.Entries().First(x => x.Item.S("type") == "checklist").Item; b.A("checks").Add(J.Obj(new { text = "护照", done = true })); b["cost"] = J.Obj(new { amount = 50, currency = "CNY", basis = "total" }); Contract.Validate(c); b["booking"] = "none"; Reject(() => Contract.Validate(c)); });
        Test("普通模块时间跨天与结束早于开始", () => { var c = p.Copy(); var b = c.Entries().First().Item; b["schedule"] = J.Obj(new { mode = "time", start = "23:30", end = "01:30", endDayOffset = 0 }); Reject(() => Contract.Validate(c), "结束时间"); b.O("schedule")["endDayOffset"] = 1; Contract.Validate(c); });
        Test("跨天交通UTC时长及引用移动", () => { var c = p.Copy(); var b = c.Entries().First(x => x.Item.S("type") == "transport").Item; var l = b.A("legs")[0]!.AsObject(); l["timing"] = J.Obj(new { mode = "time" }); l.O("departure")["time"] = "23:00"; l.O("arrival")["time"] = "01:00"; Reject(() => Contract.Validate(c)); l.O("arrival")["dayId"] = c.A("days")[1]!.S("id"); Contract.Validate(c); Check((Contract.PointUtc(c, l.O("arrival")) - Contract.PointUtc(c, l.O("departure")))!.Value.TotalHours == 2); var a = c.A("days")[0]!.AsObject(); var z = c.A("days")[1]!.AsObject(); Planner.Reanchor(c, b, a, z); a.A("items").Remove(b); z.A("items").Add(b); Contract.Validate(c); Check(l.O("arrival").S("dayId") == c.A("days")[2]!.S("id")); });
        Test("跨日目标不足拒绝且事务不损坏数据", () => { var c = p.Copy(); var b = c.Entries().First(x => x.Item.S("type") == "transport").Item; b.A("legs")[0]!.O("arrival")["dayId"] = c.A("days")[2]!.S("id"); var session = new EditSession(c); var before = Contract.Write(session.Project); Reject(() => session.Apply(q => { var item = q.Entries().First(x => x.Item.S("type") == "transport").Item; Planner.Reanchor(q, item, q.A("days")[0]!.AsObject(), q.A("days")[1]!.AsObject()); })); Check(before == Contract.Write(session.Project)); });
        Test("夏令时不存在及歧义时刻明确拒绝", () => { var c = p.Copy(); var b = c.Entries().First(x => x.Item.S("type") == "transport").Item; var l = b.A("legs")[0]!.AsObject(); c.A("days")[0]!["date"] = "2026-03-08"; l.O("departure")["zone"] = "America/New_York"; l.O("departure")["time"] = "02:30"; Reject(() => Contract.PointUtc(c, l.O("departure")), "不存在"); c.A("days")[0]!["date"] = "2026-11-01"; l.O("departure")["time"] = "01:30"; Reject(() => Contract.PointUtc(c, l.O("departure")), "重复时段"); });
        Test("交通方式限制、时间段清空时刻", () => { var c = p.Copy(); var l = c.Entries().First(x => x.Item.S("type") == "transport").Item.A("legs")[0]!; l["mode"] = "步行"; l["service"] = "非法"; Reject(() => Contract.Validate(c)); l["service"] = ""; l.O("departure")["time"] = "10:00"; Reject(() => Contract.Validate(c)); });
        Test("多程独立费用、跨日币种汇总及文件往返", () =>
        {
            var trip = Planner.Create("交通费用检查");
            var first = Planner.Day("2026-11-01", "杭州"); var next = Planner.Day("2026-11-02", "东京");
            trip.A("days").Add(first); trip.A("days").Add(next); trip.Money().O("rates")["JPY"] = .05m;
            var transport = Planner.Item("transport", trip, first.S("id")); first.A("items").Add(transport);
            var leg = transport.A("legs")[0]!.AsObject(); leg["from"] = "杭州"; leg["to"] = "上海";
            leg["cost"] = J.Obj(new { amount = 10m, currency = "CNY", basis = "person", count = 2 });
            var second = Planner.Leg(trip, next.S("id")); second["from"] = "机场"; second["to"] = "酒店";
            second["cost"] = J.Obj(new { amount = 100m, currency = "JPY", basis = "total" }); transport.A("legs").Add(second);
            Contract.Validate(trip);
            var costs = Planner.Rows(trip); Check(costs.Count == 2 && costs[0].Amount == 20 && costs[1].Amount == 100);
            Check(costs.All(r => r.Name == "杭州 → 酒店")); Check(costs[1].Date == next.S("date") && Planner.Sum(trip).Total == 25);
            var workbook = Path.Combine(output, "multi-leg.xlsx");
            trip.Features()["multiCurrency"] = true;
            trip.Features()["multiPeople"] = true;
            BudgetWorkbook.Save(workbook, trip);
            using (var archive = System.IO.Compression.ZipFile.OpenRead(workbook))
            using (var sheet = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open())
            {
                var xml = System.Xml.Linq.XDocument.Load(sheet);
                var cells = xml.Descendants(xml.Root!.Name.Namespace + "c").ToDictionary(c => (string)c.Attribute("r")!, c => c.Value);
                Check(cells["C2"] == "杭州 → 酒店" && decimal.Parse(cells["E3"], System.Globalization.CultureInfo.InvariantCulture) == 100 && decimal.Parse(cells["F4"], System.Globalization.CultureInfo.InvariantCulture) == 25);
            }
            trip.Features()["multiCurrency"] = false;
            trip.Money()["currency"] = "USD";
            trip.Money().O("rates")["USD"] = 5m;
            BudgetWorkbook.Save(workbook, trip);
            using (var archive = System.IO.Compression.ZipFile.OpenRead(workbook))
            using (var sheet = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open())
            {
                var xml = System.Xml.Linq.XDocument.Load(sheet);
                var cells = xml.Descendants(xml.Root!.Name.Namespace + "c").ToDictionary(c => (string)c.Attribute("r")!, c => c.Value);
                Check(cells["D1"] == "金额（USD）" && cells["E1"] == "计价人数" && !cells.ContainsKey("F1"));
                Check(cells["E2"] == "2" && cells["E3"] == "" && decimal.Parse(cells["D4"]) == 5);
            }
            var file = Path.Combine(output, "multi-leg.trip"); File.WriteAllText(file, Contract.Write(trip));
            var reopened = Contract.Read(File.ReadAllText(file)); Check(Planner.Sum(reopened).Total == 25);
            var layout = ExportService.Layout(trip, new ExportOptions(), first.S("id"));
            Check(layout.Pages.SelectMany(pg => pg.Runs).Any(r => r.Text.Contains("100.00")), "PDF遗漏第二程金额");
            transport["cost"] = J.Obj(new { amount = 1m, currency = "CNY", basis = "total" }); Reject(() => Contract.Validate(trip)); transport["cost"] = null;
            transport.A("legs").RemoveAt(1); Check(Planner.Sum(trip).Total == 20, "删除分程后费用未同步");
        });
        Test("复制项目重建所有ID并重定向引用", () => { var c = Planner.Duplicate(sample); Check(c.S("id") != sample.S("id")); var ids = c.A("days").Objects().Select(d => d.S("id")).ToHashSet(); foreach (var (_, b) in c.Entries().Where(x => x.Item.S("type") == "transport")) foreach (var l in b.A("legs").Objects()) Check(ids.Contains(l.O("arrival").S("dayId"))); Contract.Validate(c); });
        Test("撤销重做40步及新编辑清空重做", () => { var s = new EditSession(p); for (int i = 0; i < 45; i++) { int n = i; s.Apply(c => c["notes"] = "note" + n); } for (int i = 0; i < 40; i++) s.History(true); Check(!s.CanUndo && s.Project.S("notes") == "note4"); s.History(false); Check(s.Project.S("notes") == "note5"); s.Apply(c => c["notes"] = "other"); Check(!s.CanRedo); });
        Test("大于10MiB拒绝", () => Reject(() => Contract.Read(new string(' ', Contract.MaxBytes + 1)), "10 MiB"));
        await TestAsync("首次教程状态持久化及中断恢复", async () =>
        {
            var directory = Path.Combine(output, "tutorial-" + Guid.NewGuid().ToString("N"));
            var store = new WorkspaceStore(directory, Path.Combine(directory, "projects"));
            Check(store.NeedsTutorial, "首次启动未触发教程");
            await store.BeginTutorial();
            await store.PersistWorkspace();
            Check(new WorkspaceStore(directory).NeedsTutorial, "中断后没有恢复教程");
            await store.CompleteTutorial();
            Check(!new WorkspaceStore(directory).NeedsTutorial, "完成后仍重复显示");
            var existing = Path.Combine(output, "existing-" + Guid.NewGuid().ToString("N"));
            var previous = new WorkspaceStore(existing);
            await previous.PersistWorkspace();
            Check(!new WorkspaceStore(existing).NeedsTutorial, "现有用户被误认为首次启动");
        });
        await TestAsync("文件保存重开、修改、外部冲突与另存恢复", async () => { var dir = Path.Combine(output, "storage-" + Guid.NewGuid().ToString("N")); var store = new WorkspaceStore(dir, Path.Combine(dir, "projects")); await store.Save(p); var record = store.State.Records.Single(); var bytes = File.ReadAllBytes(record.Path); Check(bytes[0] != '\u00ef'); var again = new WorkspaceStore(dir, Path.Combine(dir, "projects")); await again.Load(); Check(again.Projects.Count == 1); var c = p.Copy(); c["notes"] = "新备注"; await again.Save(c); await File.AppendAllTextAsync(record.Path, " "); c["notes"] = "未保存"; await RejectAsync(() => again.Save(c), "外部修改"); var external = await File.ReadAllTextAsync(record.Path); var target = Path.Combine(dir, "另存.trip"); await again.Save(c, saveAs: target); Check((await File.ReadAllTextAsync(record.Path)) == external); Check(Contract.Read(await File.ReadAllTextAsync(target)).S("notes") == "未保存"); await again.Delete(c.S("id"), f => File.Move(f, f + ".recycled")); Check(File.Exists(target + ".recycled") && again.State.Records.Count == 0); Check(!Directory.EnumerateFiles(dir, "*.tmp", SearchOption.AllDirectories).Any()); });
        await TestAsync("损坏工作区保持原件并禁止覆盖", async () => { var dir = Path.Combine(output, "broken-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); try { await File.WriteAllTextAsync(Path.Combine(dir, "workspace.json"), "broken"); var store = new WorkspaceStore(dir, dir); await RejectAsync(() => store.Load(), "损坏"); await RejectAsync(() => store.Save(p), "损坏"); Check(await File.ReadAllTextAsync(store.IndexPath) == "broken"); } finally { Directory.Delete(dir, true); } });
        await TestAsync("错误扩展名拒绝及保存覆盖确认", async () => { var dir = Path.Combine(output, "ext-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); var store = new WorkspaceStore(dir, dir); var path = Path.Combine(dir, "bad.txt"); await File.WriteAllTextAsync(path, Contract.Write(p)); await RejectAsync(() => store.Open(path), ".trip"); var existing = Path.Combine(dir, "existing.trip"); await File.WriteAllTextAsync(existing, "原文件"); await RejectAsync(() => store.Save(p, saveAs: existing), "确认覆盖"); Check(await File.ReadAllTextAsync(existing) == "原文件"); });
        Test("挂起项目释放文档并保留修改及撤销历史", () =>
        {
            var session = new EditSession(sample);
            session.Apply(p => p["name"] = "修改后");
            var reference = SuspendDocument(session);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            Check(!reference.IsAlive);
            Check(session.Name == "修改后");
            session.Activate();
            Check(session.Project.S("name") == "修改后");
            session.History(true); Check(session.Name == sample.S("name"));
            session.History(false); Check(session.Name == "修改后");
        });
        Test("三类PDF实际生成及页边界", () => { Check(ExportService.Modes.Keys.ToHashSet().SetEquals(["itinerary", "overview", "budget"])); foreach (var mode in ExportService.Modes.Keys) { var layout = ExportService.Layout(sample, new(mode), sample.A("days")[0]!.S("id")); Check(layout.Pages.Count > 0); Check(mode == "itinerary" ? layout.Height > layout.Width : layout.Width > layout.Height); foreach (var pg in layout.Pages) foreach (var run in pg.Runs) Check(run.X >= 0 && run.Y >= 0 && run.Y + run.Size < layout.Height, "文字越界"); ExportService.Save(layout, Path.Combine(output, mode + ".pdf")); Check(new FileInfo(Path.Combine(output, mode + ".pdf")).Length > 10000); } });
        Test("PDF分页标题与模块内容保留", () =>
        {
            var itinerary = ExportService.Layout(sample, new(), "");
            Check(itinerary.Pages.Count <= 2, "短行程过度分页");
            var all = itinerary.Pages.SelectMany(p => p.Runs).ToList();
            Check(all.Any(r => r.Text.Contains("25 分钟")) && all.Any(r => r.Text.Contains("合计 146.00")), "交通时长或费用合计丢失");
            Check(itinerary.Pages.Skip(1).All(p => p.Runs.Any(r => r.Text.Contains("DAY"))), "跨页缺少行程日上下文");
            var budget = ExportService.Layout(sample, new("budget"), "");
            foreach (var page in budget.Pages)
                if (page.Runs.Any(r => r.Text == "费用明细")) Check(page.Runs.Any(r => r.Text == "原币金额"), "明细标题与表格分离");
            var each = ExportService.Layout(sample, new("itinerary", true, true, true), "");
            Check(each.Pages.Count == 3, "每天单独分页失效");
        });
        Test("PDF单程航班与地铁换乘的路线标题样式一致", () =>
        {
            var trip = sample.Copy();
            var day = trip.A("days")[0]!.AsObject();
            var metro = day.A("items")[0]!.A("legs")[0]!;
            var flight = Planner.Item("transport", trip, day.S("id"));
            var leg = flight.A("legs")[0]!;
            leg["mode"] = "飞机"; leg["from"] = "杭州萧山"; leg["to"] = "北京首都";
            day.A("items").Add(flight);
            var runs = ExportService.Layout(trip, new(), "").Pages.SelectMany(page => page.Runs).ToList();
            var station = runs.First(r => r.Text == metro.S("from") + " → " + metro.S("to"));
            var airport = runs.Single(r => r.Text == "杭州萧山 → 北京首都" && r.Size == station.Size);
            Check(airport.Color == station.Color && !airport.Bold && !station.Bold);
        });
        Test("PDF长标题分程金额与文字宽度", () =>
        {
            var c = sample.Copy();
            c["name"] = "秋日旅行：一份包含跨城交通与详细预订信息的行程安排";
            var transport = c.A("days")[0]!.A("items")[0]!;
            transport["cost"] = null;
            var legs = transport.A("legs").Objects().ToList();
            legs[0]["cost"] = J.Obj(new { amount = 20, currency = "CNY", basis = "person", count = 2 });
            legs[1]["cost"] = J.Obj(new { amount = 8, currency = "CNY", basis = "total" });
            transport["notes"] = "第一段备注。\n第二段保留换行，并验证所有内容能够打印完整。";
            var layout = ExportService.Layout(c, new(), "");
            string text = string.Join("\n", layout.Pages.SelectMany(pg => pg.Runs).Select(r => r.Text));
            Check(text.Contains("合计 40.00") && text.Contains("CNY 8.00") && text.Contains("打印完整"), "分程费用或备注遗漏");
            using var document = new PdfSharp.Pdf.PdfDocument();
            using var gfx = PdfSharp.Drawing.XGraphics.FromPdfPage(document.AddPage());
            var fares = layout.Pages.SelectMany(pg => pg.Runs).Where(r => r.Text.StartsWith("金额：CNY 20.00") || r.Text.StartsWith("金额：CNY 8.00")).Take(2).ToArray();
            Check(fares.Length == 2, "分程金额和标签没有一起输出");
            var transferPage = layout.Pages.Single(pg => pg.Runs.Contains(fares[0]));
            var secondLeg = transferPage.Runs.First(r => r.Text == "第2程");
            Check(fares[0].Y < secondLeg.Y && secondLeg.Y < fares[1].Y, "分程金额应紧跟对应路段");
            string headerColor = transferPage.Boxes.Last(b => b.TopCornersOnly && b.Y < fares[0].Y).Fill!;
            bool LighterThanHeader(string color) => new[] { 1, 3, 5 }.All(i =>
                Convert.ToInt32(color.Substring(i, 2), 16) > Convert.ToInt32(headerColor.Substring(i, 2), 16));
            foreach (var fare in fares)
                Check(transferPage.Boxes.Any(b => b.Height == 1 && b.Fill is string color && LighterThanHeader(color)
                    && b.Width > 100 && b.Y < fare.Y && fare.Y - b.Y < 12), "分程金额上方应有比模块色块更浅的分隔线");
            double RightEdge(PrintRun r) => r.X + gfx.MeasureString(r.Text, new PdfSharp.Drawing.XFont(ExportService.FontFamily, r.Size)).Width;
            Check(Math.Abs(RightEdge(fares[0]) - RightEdge(fares[1])) < .01, "分程金额未按同一右边界对齐");
            foreach (var page in layout.Pages) foreach (var run in page.Runs)
            {
                var font = new PdfSharp.Drawing.XFont(ExportService.FontFamily, run.Size, run.Bold ? PdfSharp.Drawing.XFontStyleEx.Bold : PdfSharp.Drawing.XFontStyleEx.Regular);
                Check(run.X + gfx.MeasureString(run.Text, font).Width <= layout.Width - 30, "文字越过右页边距：" + run.Text);
            }
            ExportService.Save(layout, Path.Combine(output, "pdf-layout-stress.pdf"));
        });
        Test("长备注模块分页及隐藏金额", () => { var c = sample.Copy(); c.A("days")[0]!.A("items")[0]!["notes"] = string.Concat(Enumerable.Repeat("这是一段用于测试中文分页和长文字换行的备注。", 500)); var l = ExportService.Layout(c, new("itinerary", false, true, false), c.A("days")[0]!.S("id")); Check(l.Pages.Count > 2); Check(!l.Pages.SelectMany(x => x.Runs).Any(r => r.Text.Contains("金额："))); ExportService.Save(l, Path.Combine(output, "long-notes.pdf")); });
        Test("PDF长表格跨页完整与页脚保护", () =>
        {
            var c = sample.Copy(); var item = c.A("days")[0]!.A("items")[0]!;
            item["booking"] = "booked";
            item["notes"] = string.Concat(Enumerable.Repeat("预订长备注用于核对跨页排版与内容完整。", 250)) + "末尾校验标记";
            var layout = ExportService.Layout(c, new("overview"), "");
            Check(layout.Pages.Count > 1);
            // Extract the notes column in reading order. Page headings and
            // repeated metadata must not interrupt text split across two pages.
            string notesText = string.Concat(layout.Pages.SelectMany(p => p.Runs)
                .Where(r => !r.Bold && r.X > layout.Width * .39 && r.Y < layout.Height - 37).Select(r => r.Text));
            Check(notesText.Contains("末尾校验标记"), "跨页丢失表格末尾内容");
            foreach (var page in layout.Pages)
            {
                Check(page.Runs.Any(r => r.Text == "时间"), "跨页缺少表头");
                foreach (var box in page.Boxes) Check(box.X >= 0 && box.Width > 0 && box.X + box.Width <= layout.Width && box.Y + box.Height < layout.Height - 30, "表格侵犯页脚");
            }
            ExportService.Save(layout, Path.Combine(output, "long-overview.pdf"));
        });
        Test("Windows v6.1 与当前网页版往返保持全部字段", () =>
        {
            string file = Path.Combine(output, "windows-v6.1.trip");
            var expected = sample.Copy(); expected.Entries().First(e => Contract.HasBooking(e.Item)).Item.O("bookingInfo")["provider"] = "测试平台";
            var stay = expected.Entries().First(e => e.Item.S("type") == "stay" && e.Item.S("action") == "入住").Item;
            stay["place"] = "分摊测试"; stay["cost"] = J.Obj(new { amount = 100.01m, currency = "CNY", basis = "total" });
            stay["stayPeriod"] = J.Obj(new { start = expected.A("days")[0]!.S("id"), end = expected.A("days")[2]!.S("id") });
            var nights = Planner.Rows(expected).Where(r => r.Name == "分摊测试").ToList();
            Check(nights.Count == 2 && nights.Sum(r => r.Amount) == 100.01m && nights[1].Amount == 50.00m && nights[1].Date == expected.A("days")[1]!.S("date"));
            var shifted = stay.Copy();
            var days = expected.A("days").Objects().ToArray();
            Reject(() => Planner.Reanchor(expected, shifted, days[0], days[1]), "住宿区间");
            Check(JsonNode.DeepEquals(shifted, stay), "移动失败不能修改原区间");
            shifted.O("stayPeriod")["end"] = days[1].S("id");
            Planner.Reanchor(expected, shifted, days[0], days[1]);
            Check(shifted.O("stayPeriod").S("start") == days[1].S("id") && shifted.O("stayPeriod").S("end") == days[2].S("id"));
            Contract.Validate(Planner.Duplicate(expected));
            File.WriteAllText(file, Contract.Write(expected));
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            foreach (string arg in new[] { Path.Combine(root, "windows", "tools", "interop.cjs"), root, file, "current" }) start.ArgumentList.Add(arg);
            using var proc = Process.Start(start)!; proc.WaitForExit(); Check(proc.ExitCode == 0);
            expected["notes"] = "JavaScript往返修改";
            Check(JsonNode.DeepEquals(expected, Contract.Read(File.ReadAllText(Path.Combine(output, "javascript.trip")))));
        });
        Test("原JavaScript网页版v4文件可读取并升级为v6.1", () => { var file = Path.Combine(output, "web-v4.trip"); File.Copy(Path.Combine(root, "reference", "handoff", "杭州三日示例.trip"), file, true); var node = new ProcessStartInfo("node") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true }; node.ArgumentList.Add(Path.Combine(root, "windows", "tools", "interop.cjs")); node.ArgumentList.Add(root); node.ArgumentList.Add(file); using var proc = Process.Start(node)!; var stdout = proc.StandardOutput.ReadToEnd(); var stderr = proc.StandardError.ReadToEnd(); proc.WaitForExit(); Check(proc.ExitCode == 0, stderr); var js = Contract.Read(File.ReadAllText(Path.Combine(output, "javascript.trip"))); Check(js.S("notes") == "JavaScript往返修改"); Check(js.Entries().Where(e => Contract.HasBooking(e.Item)).All(e => e.Item["bookingInfo"] is JsonObject), "v4 升级后缺少预订信息字段"); Check(Contract.Write(js).Contains("\"version\": 6.1"), "保存应写为 v6.1"); Console.WriteLine(stdout.Trim()); });
    }
}
