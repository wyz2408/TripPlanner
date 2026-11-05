using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Trip.Core;
using Trip.Storage;

// Search, calendar export, online rates, version history and local booking details.
internal static class FeatureTests
{
    static void Check(bool value, string message = "断言失败") { if (!value) throw new Exception(message); }
    static void Reject(Action action, string? text = null) { try { action(); } catch (InvalidDataException e) { if (text != null) Check(e.Message.Contains(text), e.Message); return; } throw new Exception("应该拒绝此数据"); }

    public static async Task Run(JsonObject sample, string output, Action<string, Action> test, Func<string, Func<Task>, Task> testAsync)
    {
        test("全局搜索：多词、全角、预订信息与排序", () =>
        {
            var other = Planner.Duplicate(sample); other["name"] = "苏州周末";
            var projects = new[] { sample, other };
            var hits = ProjectSearch.Find(projects, "西湖", sample.S("id"));
            Check(hits.Count > 0 && hits[0].Title == "西湖湖滨散步" && hits[0].ProjectId == sample.S("id"), "当前项目的标题匹配应排第一");
            Check(hits.Any(h => h.ProjectId == other.S("id")), "应搜索全部项目");
            Check(ProjectSearch.Find(projects, "湖滨  博物馆").Count == 0, "多词应同时满足");
            Check(ProjectSearch.Find(projects, "大运河 博物馆", sample.S("id"))[0].Title == "京杭大运河博物馆");
            Check(ProjectSearch.Fold("ＡＢＣ　１２") == "abc 12" && ProjectSearch.Find(projects, "ｈｚ").Count == 0, "全角字符应折叠为半角小写");
            Check(ProjectSearch.Find([sample], "核对").Any(h => h.Snippet.StartsWith("预约：")), "预约说明应生成摘要");
            Check(ProjectSearch.Find([sample], "2026-11-07").Any(h => h.Kind == SearchKind.Day), "应能按日期找到行程日");
            var stay = sample.Entries().First(e => e.Item.S("type") == "stay").Item.S("id");
            ProjectSearch.ExtraFields extra = (pid, iid) => iid == stay ? [("确认号", "HZ-88310")] : [];
            var byCode = ProjectSearch.Find([sample], "hz-88310", null, extra);
            Check(byCode.Count == 1 && byCode[0].ItemId == stay && byCode[0].Snippet == "确认号：HZ-88310", "应能按确认号找到模块（不区分大小写）");
            Check(ProjectSearch.Find([sample], "   ").Count == 0);
        });

        test("日历导出：RFC 5545 结构、UTC 时间、折行与转义", () =>
        {
            var now = new DateTime(2026, 11, 5, 8, 0, 0, DateTimeKind.Utc);
            var calendar = CalendarExport.Write(sample, new(true, 30), now, id => "确认号：A,B;C");
            var text = calendar.Text;
            Check(calendar.Events == 15, "应有 3 个每日概览和 12 个模块事件，实际 " + calendar.Events);
            Check(text.StartsWith("BEGIN:VCALENDAR\r\nVERSION:2.0\r\n") && text.EndsWith("END:VCALENDAR\r\n"), "日历头尾");
            Check(!text.Replace("\r\n", "").Contains('\n') && !text.Replace("\r\n", "").Contains('\r'), "只能使用 CRLF 换行");
            foreach (var line in text.Split("\r\n")) Check(Encoding.UTF8.GetByteCount(line) <= 75, "行超过 75 字节：" + line);
            var unfolded = text.Replace("\r\n ", "");
            Check(unfolded.Contains("DTSTART:20261107T003000Z") && unfolded.Contains("DTEND:20261107T011000Z"), "08:30 上海时间应为 00:30 UTC");
            foreach (var (_, item) in sample.Entries()) Check(unfolded.Contains("UID:" + item.S("id")), "模块缺少日历事件：" + Planner.Title(item));
            string Block(string summary) { int at = unfolded.IndexOf("SUMMARY:" + summary, StringComparison.Ordinal); Check(at > 0, "缺少事件：" + summary); int begin = unfolded.LastIndexOf("BEGIN:VEVENT", at, StringComparison.Ordinal); return unfolded[begin..unfolded.IndexOf("END:VEVENT", at, StringComparison.Ordinal)]; }
            var hotel = Block("住宿 · 湖滨小院（2 晚）");
            Check(hotel.Contains("DTSTART:20261106T030000Z") && hotel.Contains("DTEND:20261108T023000Z") && hotel.Contains("TRANSP:TRANSPARENT"), "酒店应从入住 11:00 持续到退房 10:30：" + hotel);
            var back = Block("回酒店 · 湖滨小院"); Check(back.Contains("DTSTART:20261107T120000Z") && back.Contains("DTEND:20261107T130000Z"), "只有开始时间时按 1 小时显示");
            var walk = Block("下午 · 西湖湖滨散步"); Check(walk.Contains("DTSTART;VALUE=DATE:20261106") && walk.Contains("DTEND;VALUE=DATE:20261107"), "时间段模块应为当天全天事件");
            Check(Block("步行 · 凤起路站 → 湖滨小院（12 分钟）").Contains("VALUE=DATE:20261106"), "无具体时间的交通程也要导出");
            Check(Block("返程准备").Contains("☐") || Block("返程准备").Contains("☑"), "清单事项写入描述");
            Check(unfolded.Contains("DTSTART;VALUE=DATE:20261106") && unfolded.Contains("DTEND;VALUE=DATE:20261107"), "全天事件结束日期应为次日");
            Check(unfolded.Contains("确认号：A\\,B\\;C"), "逗号和分号应转义");
            Check(unfolded.Contains("TRIGGER:-PT30M") && unfolded.Contains("TRANSP:TRANSPARENT"), "提醒与全天不占用");
            Check(unfolded.Split("BEGIN:VEVENT").Length - 1 == unfolded.Split("UID:").Length - 1, "每个事件都要有 UID");
            var again = CalendarExport.Write(sample, new(true, 30), now.AddDays(1), id => "");
            var uids = (string s) => s.Replace("\r\n ", "").Split("\r\n").Where(l => l.StartsWith("UID:")).ToList();
            Check(uids(text).SequenceEqual(uids(again.Text)), "重复导出的 UID 应保持不变");
            Check(CalendarExport.Write(sample, new(false, 0), now).Events == 12 && !CalendarExport.Write(sample, new(false, 0), now).Text.Contains("VALARM"));
            var empty = Planner.Create("空"); Check(CalendarExport.Write(empty, new(), now).Events == 0);
            var b = new StringBuilder(); CalendarExport.Fold(b, "SUMMARY:" + new string('汉', 40)); Check(b.ToString().Split("\r\n").All(l => Encoding.UTF8.GetByteCount(l) <= 75), "中文折行不能截断字符");
            Check(CalendarExport.Local(new DateOnly(2026, 3, 8), "02:30", "America/New_York") == new DateTime(2026, 3, 8, 7, 30, 0), "夏令时跳过的时刻顺延");
            Check(CalendarExport.Local(new DateOnly(2026, 11, 1), "01:30", "America/New_York") == new DateTime(2026, 11, 1, 5, 30, 0), "重复时刻取第一次");
        });

        await testAsync("在线汇率：两个来源互补、换算与失败提示", async () =>
        {
            const string frank = """{"amount":1.0,"base":"CNY","date":"2026-11-04","rates":{"EUR":0.13302,"JPY":23.717,"USD":0.14987}}""";
            const string open = """{"result":"success","base_code":"CNY","time_last_update_unix":1793836951,"rates":{"CNY":1,"THB":4.5,"USD":0.15}}""";
            var calls = new List<string>();
            var client = new RateClient((url, _) => { calls.Add(url); return Task.FromResult(url.Contains("frankfurter") ? frank : open); });
            var quote = await client.Fetch(["CNY", "USD", "JPY", "THB", "XYZ"]);
            Check(quote.Rates["USD"] == 6.67245m && quote.Rates["JPY"] == 0.0421638m && quote.Rates["THB"] == 0.222222m, "换算为 1 外币 = 多少人民币，6 位有效数字");
            Check(quote.Missing.SequenceEqual(["XYZ"]) && quote.Source.Contains("Frankfurter") && quote.Source.Contains("ExchangeRate-API") && quote.Date == "2026-11-04", quote.Source + quote.Date);
            calls.Clear(); quote = await client.Fetch(["USD"]); Check(calls.Count == 1, "第一个来源已覆盖时不应再请求");
            var fallback = new RateClient((url, _) => url.Contains("frankfurter") ? throw new HttpRequestException("down") : Task.FromResult(open));
            Check((await fallback.Fetch(["USD"])).Rates["USD"] == 6.66667m, "第一个来源失败时使用备用来源");
            var offline = new RateClient((_, _) => throw new HttpRequestException("offline"));
            try { await offline.Fetch(["USD"]); throw new Exception("离线时应报错"); } catch (InvalidDataException e) { Check(e.Message.Contains("网络"), e.Message); }
            Reject(() => RateClient.ParseFrankfurter("""{"base":"USD","date":"2026-11-04","rates":{}}"""), "基准");
            Reject(() => RateClient.ParseOpen("""{"result":"error","base_code":"CNY"}"""), "错误");
        });

        await testAsync("版本历史：合并窗口、命名、恢复备份与清理", async () =>
        {
            var dir = Path.Combine(output, "history-" + Guid.NewGuid().ToString("N"));
            try
            {
                var local = new LocalData(dir, path => { if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path); });
                var history = local.History; var clock = new DateTime(2026, 11, 1, 2, 0, 0, DateTimeKind.Utc); history.Clock = () => clock;
                var p = sample.Copy(); string id = p.S("id");
                async Task Save(string notes, string kind = "auto", string label = "") { p["notes"] = notes; await history.Record(p, Contract.Write(p), kind, label); }
                await Save("a"); clock = clock.AddMinutes(3); await Save("b");
                var list = await history.List(id); Check(list.Count == 1 && (await history.Read(id, list[0].Id)).S("notes") == "b", "10 分钟内的自动保存应合并");
                clock = clock.AddMinutes(11); await Save("c"); Check((await history.List(id)).Count == 2, "超过合并窗口应新增版本");
                await Save("c"); Check((await history.List(id)).Count == 2, "相同内容不重复记录");
                await history.Record(p, Contract.Write(p), "restore"); clock = clock.AddMinutes(1); await Save("d");
                list = await history.List(id); Check(list.Count == 3 && list[1].Kind == "restore" && (await history.Read(id, list[1].Id)).S("notes") == "c", "恢复前备份不能被下一次保存合并覆盖");
                await history.Rename(id, list[2].Id, "初稿"); list = await history.List(id); Check(list[2].Named && list[2].KindText == "已命名");
                clock = clock.AddDays(40); await Save("e");
                list = await history.List(id); Check(list.Count == 2 && list[1].Label == "初稿" && (await history.Read(id, list[0].Id)).S("notes") == "e", "超过 30 天的自动版本应清理，命名版本保留：" + list.Count);
                await history.Delete(id, list[0].Id); Check((await history.List(id)).Single().Label == "初稿");
                await local.DeleteProject(id); Check((await history.List(id)).Count == 0 && !Directory.Exists(local.Folder(id)), "删除项目时清除本地数据");
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        });

        await testAsync("预订信息与附件：保存、复制、清理孤立文件", async () =>
        {
            var dir = Path.Combine(output, "extras-" + Guid.NewGuid().ToString("N"));
            try
            {
                var local = new LocalData(dir, path => { if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path); });
                var p = sample.Copy(); string pid = p.S("id"); var item = p.Entries().First(e => e.Item.S("booking") == "booked").Item.S("id");
                var source = Path.Combine(dir, "确认单.pdf"); Directory.CreateDirectory(dir); await File.WriteAllTextAsync(source, "%PDF-1.4 test");
                var attachment = await local.Import(pid, source); var stray = await local.Import(pid, source);
                Check(File.Exists(local.AttachmentPath(pid, attachment)) && attachment.Name == "确认单.pdf" && attachment.File.EndsWith(".pdf"));
                var details = new BookingDetails { Provider = "携程", Confirmation = "HZ-88310", Deadline = "2026-11-01", Link = BookingDetails.CheckLink("example.com/order"), Attachments = [attachment] };
                await local.SaveBooking(pid, item, details);
                Check(local.Booking(pid, item)!.Link == "https://example.com/order" && details.Summary(new DateOnly(2026, 11, 2), true).Contains("（已过期）"));
                var reread = new LocalData(dir); Check(reread.Booking(pid, item)!.Confirmation == "HZ-88310" && reread.Booking(pid, item)!.Attachments.Single().Name == "确认单.pdf", "重新读取本地预订信息");
                var copy = Planner.Duplicate(p); var map = p.Entries().Zip(copy.Entries()).ToDictionary(x => x.First.Item.S("id"), x => x.Second.Item.S("id"));
                await local.CopyBookings(pid, copy.S("id"), map);
                var copied = local.Booking(copy.S("id"), map[item])!; Check(copied.Confirmation == "HZ-88310" && copied.Attachments[0].File != attachment.File && File.Exists(local.AttachmentPath(copy.S("id"), copied.Attachments[0])), "复制项目时复制附件文件");
                await local.Prune(p); Check(!File.Exists(local.AttachmentPath(pid, stray)) && File.Exists(local.AttachmentPath(pid, attachment)), "未保存的导入文件应被清理");
                var trimmed = p.Copy(); var e = trimmed.Entries().First(x => x.Item.S("id") == item); e.Day.A("items").Remove(e.Item);
                await local.Prune(trimmed); Check(local.Booking(pid, item) == null && !File.Exists(local.AttachmentPath(pid, attachment)), "模块删除后清理其预订信息");
                await local.SaveBooking(pid, item, new BookingDetails()); Check(local.Booking(pid, item) == null, "空信息不保存");
                Reject(() => BookingDetails.CheckLink("ftp://x"), "网址"); Reject(() => BookingDetails.CheckDate("2026-02-30"), "YYYY-MM-DD");
                Reject(() => new BookingDetails { Confirmation = new string('x', 101) }.Validate());
                await File.WriteAllTextAsync(Path.Combine(local.Folder(pid), "extras.json"), "{broken"); var recovered = new LocalData(dir);
                Check(recovered.Booking(pid, item) == null && Directory.GetFiles(local.Folder(pid), "extras.json.*.bad").Length == 1, "损坏的本地数据应另存为 .bad 而不是覆盖");
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        });

        await testAsync("数据迁移到软件目录：项目、本机数据和教程状态", async () =>
        {
            var dir = Path.Combine(output, "migrate-" + Guid.NewGuid().ToString("N"));
            try
            {
                string legacyData = Path.Combine(dir, "old-data"), legacyProjects = Path.Combine(dir, "old-projects"), elsewhere = Path.Combine(dir, "mine");
                var old = new WorkspaceStore(legacyData, legacyProjects); var a = sample.Copy(); var b = Planner.Duplicate(sample);
                await old.Save(a); await old.Save(b, saveAs: Path.Combine(elsewhere, "自选位置.trip")); await old.CompleteTutorial();
                await old.Local.SaveBooking(a.S("id"), a.Entries().First().Item.S("id"), new BookingDetails { Confirmation = "MIG-1" });
                var recycled = new List<string>();
                var store = new WorkspaceStore(Path.Combine(dir, "app", "data"), Path.Combine(dir, "app", "projects"));
                var notice = store.MigrateLegacy(legacyData, legacyProjects, (path, folder) => recycled.Add(path));
                Check(notice != null && notice.Contains("1 个项目文件"), notice ?? "未迁移");
                await store.Load();
                Check(store.Projects.Count == 2 && !store.NeedsTutorial, "迁移后项目和教程状态应保留");
                var moved = store.State.Records.First(r => r.Id == a.S("id")).Path;
                Check(moved.StartsWith(Path.Combine(dir, "app", "projects")) && File.Exists(moved), "默认位置的项目应移到软件目录");
                Check(store.State.Records.First(r => r.Id == b.S("id")).Path == Path.Combine(elsewhere, "自选位置.trip"), "用户自选位置的项目保持不动");
                Check(store.Local.Booking(a.S("id"), a.Entries().First().Item.S("id"))?.Confirmation == "MIG-1", "本机预订信息应一起迁移");
                Check(recycled.Contains(legacyData) && recycled.Any(p => p.StartsWith(legacyProjects)), "旧文件迁移后移入回收站");
                Check(store.MigrateLegacy(legacyData, legacyProjects, (_, _) => { }) == null, "已有新数据时不重复迁移");
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        });

        test("版本对比：按 ID 统计新增、删除和修改", () =>
        {
            var current = sample.Copy(); var first = current.A("days")[0]!.AsObject();
            first.A("items").RemoveAt(0); current.Entries().First(e => e.Item.S("type") == "meal").Item["name"] = "改名";
            current.A("days")[2]!.A("items").Add(Planner.Item("note", current, current.A("days")[2]!.S("id"))); current["name"] = "新名字";
            var changes = ProjectDiff.Compare(sample, current);
            Check(changes.AddedItems == 1 && changes.RemovedItems == 1 && changes.ChangedItems == 1 && changes.ProjectChanged, changes.Summary);
            Check(changes.Summary.Contains("新增 1 个模块") && changes.Lines.Count == 4, string.Join("|", changes.Lines));
            Check(ProjectDiff.Compare(sample, sample.Copy()).None);
            var reordered = sample.Copy(); var items = reordered.A("days")[1]!.A("items"); var moved = items[0]!; items.RemoveAt(0); items.Add(moved);
            var order = ProjectDiff.Compare(sample, reordered); Check(order.ChangedDays == 1 && order.ChangedItems == 0 && order.Lines.Single().StartsWith("～ 模块顺序"), order.Summary);
        });
    }
}
