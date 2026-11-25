using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Trip.Core;
using Trip.Storage;

// Search, calendar export, online rates, version history and local booking details.
internal static class FeatureTests
{
    static void Check(bool value, string message = "断言失败") { if (!value) throw new Exception(message); }
    static async Task RejectAsync(Func<Task> action, string text) { try { await action(); } catch (InvalidDataException e) { Check(e.Message.Contains(text), e.Message); return; } throw new Exception("应该拒绝此操作"); }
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
            Check(!ProjectSearch.Find([sample], "核对").Any(h => h.Snippet.StartsWith("预约：")), "不应搜索废弃的预约说明");
            Check(ProjectSearch.Find([sample], "2026-11-07").Any(h => h.Kind == SearchKind.Day), "应能按日期找到行程日");
            var booked = sample.Copy(); var stay = booked.Entries().First(e => e.Item.S("type") == "stay").Item; stay.O("bookingInfo")["contact"] = "HZ-88310";
            var byCode = ProjectSearch.Find([booked], "hz-88310");
            Check(byCode.Count == 1 && byCode[0].ItemId == stay.S("id") && byCode[0].Snippet == "联系方式：HZ-88310", "应能按联系方式找到模块（不区分大小写）");
            ProjectSearch.ExtraFields files = (pid, iid) => iid == stay.S("id") ? [("附件", "酒店确认单.pdf")] : [];
            Check(ProjectSearch.Find([sample], "确认单", null, files).Single().ItemId == stay.S("id"), "应能按附件名找到模块");
            Check(ProjectSearch.Find([sample], "   ").Count == 0);
        });

        test("日历导出：仅在全部模块有时间时导出，酒店行动各自独立", () =>
        {
            var now = new DateTime(2026, 11, 5, 8, 0, 0, DateTimeKind.Utc);
            Check(CalendarExport.Untimed(sample).Count == 5, "示例中应有 5 个模块没有具体时间：" + CalendarExport.Untimed(sample).Count);
            // Give every untimed module a time, as the "fill in times" prompt asks the user to.
            var timed = sample.Copy();
            foreach (var (_, b) in CalendarExport.Untimed(timed))
            {
                if (b.S("type") == "transport") foreach (var l in b.A("legs").Objects()) { l["timing"] = J.Obj(new { mode = "time" }); l.O("departure")["time"] = "15:00"; l.O("arrival")["time"] = ""; }
                else b["schedule"] = J.Obj(new { mode = "time", start = "14:00", end = "", endDayOffset = 0 });
            }
            Contract.Validate(timed); Check(CalendarExport.Untimed(timed).Count == 0);
            var calendar = CalendarExport.Write(timed, new(true, 30), now);
            var text = calendar.Text;
            Check(calendar.Events == 15, "应有 3 个每日概览和 12 个模块事件，实际 " + calendar.Events);
            Check(text.StartsWith("BEGIN:VCALENDAR\r\nVERSION:2.0\r\n") && text.EndsWith("END:VCALENDAR\r\n"), "日历头尾");
            Check(!text.Replace("\r\n", "").Contains('\n') && !text.Replace("\r\n", "").Contains('\r'), "只能使用 CRLF 换行");
            foreach (var line in text.Split("\r\n")) Check(Encoding.UTF8.GetByteCount(line) <= 75, "行超过 75 字节：" + line);
            var unfolded = text.Replace("\r\n ", "");
            foreach (var (_, item) in timed.Entries()) Check(unfolded.Contains("UID:" + item.S("id")), "模块缺少日历事件：" + Planner.Title(item));
            string Block(string summary) { int at = unfolded.IndexOf("SUMMARY:" + summary + "\r\n", StringComparison.Ordinal); Check(at > 0, "缺少事件：" + summary); int begin = unfolded.LastIndexOf("BEGIN:VEVENT", at, StringComparison.Ordinal); return unfolded[begin..unfolded.IndexOf("END:VEVENT", at, StringComparison.Ordinal)]; }
            Check(unfolded.Contains("DTSTART:20261107T003000Z") && unfolded.Contains("DTEND:20261107T011000Z"), "08:30 上海时间应为 00:30 UTC");
            var checkIn = Block("入住 · 湖滨小院"); Check(checkIn.Contains("DTSTART:20261106T030000Z") && checkIn.Contains("DTEND:20261106T040000Z"), "入住应为 11:00 的独立日程：" + checkIn);
            var checkOut = Block("退房 · 湖滨小院"); Check(checkOut.Contains("DTSTART:20261108T023000Z") && checkOut.Contains("DTEND:20261108T033000Z"), "退房应为 10:30 的独立日程");
            Check(Block("回酒店 · 湖滨小院").Contains("DTSTART:20261107T120000Z"), "回酒店为独立日程");
            Check(!unfolded.Contains("住宿 · "), "不应再生成跨天住宿日程");
            Check(Block("返程准备").Contains("☐") || Block("返程准备").Contains("☑"), "清单事项写入描述");
            Check(unfolded.Contains("TRIGGER:-PT30M") && unfolded.Contains("DTSTART;VALUE=DATE:20261106") && unfolded.Contains("TRANSP:TRANSPARENT"), "提醒与每日概览");
            var withInfo = timed.Copy(); withInfo.Entries().First(e => e.Item.S("type") == "stay").Item.O("bookingInfo")["contact"] = "A,B;C";
            Check(CalendarExport.Write(withInfo, new(), now).Text.Replace("\r\n ", "").Contains("联系方式：A\\,B\\;C"), "预订信息写入描述，逗号和分号应转义");
            var again = CalendarExport.Write(timed, new(true, 30), now.AddDays(1));
            var uids = (string s) => s.Replace("\r\n ", "").Split("\r\n").Where(l => l.StartsWith("UID:")).ToList();
            Check(uids(text).SequenceEqual(uids(again.Text)), "重复导出的 UID 应保持不变");
            var plain = CalendarExport.Write(timed, new(false, 0), now); Check(plain.Events == 12 && !plain.Text.Contains("VALARM"));
            Check(CalendarExport.Write(sample, new(false, 0), now).Events == 6, "未定时模块不导出");
            var b2 = new StringBuilder(); CalendarExport.Fold(b2, "SUMMARY:" + new string('汉', 40)); Check(b2.ToString().Split("\r\n").All(l => Encoding.UTF8.GetByteCount(l) <= 75), "中文折行不能截断字符");
            Check(CalendarExport.Local(new DateOnly(2026, 3, 8), "02:30", "America/New_York") == new DateTime(2026, 3, 8, 7, 30, 0), "夏令时跳过的时刻顺延");
            Check(CalendarExport.Local(new DateOnly(2026, 11, 1), "01:30", "America/New_York") == new DateTime(2026, 11, 1, 5, 30, 0) && CalendarExport.Local(new DateOnly(2026, 11, 1), "01:30", "America/New_York").Kind == DateTimeKind.Utc, "重复时刻取第一次且为 UTC");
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

        test(".trip v5：预订信息字段、v4 升级与校验", () =>
        {
            Check(sample.Entries().Where(e => Contract.HasBooking(e.Item)).All(e => JsonNode.DeepEquals(e.Item["bookingInfo"], BookingInfo.Empty())), "v4 文件读取后应补齐空预订信息");
            Check(sample.Entries().Where(e => !Contract.HasBooking(e.Item)).All(e => !e.Item.ContainsKey("bookingInfo")), "无需预订的模块不应有预订信息");
            var p = sample.Copy(); var info = p.Entries().First(e => Contract.HasBooking(e.Item)).Item.O("bookingInfo");
            info["provider"] = "携程"; info["deadline"] = "2026-11-01";
            var envelope = JsonNode.Parse(Contract.Write(p))!.AsObject(); envelope["version"] = 5;
            foreach (var (_, item) in envelope.O("project").Entries().Where(e => Contract.HasBooking(e.Item)))
            {
                item["reservation"] = "旧备注"; item.O("bookingInfo")["confirmation"] = "OLD"; item.O("bookingInfo")["link"] = "https://example.com";
            }
            Check(JsonNode.DeepEquals(Contract.Read(envelope.ToJsonString()), p), "v5 转换应只删除废弃字段");
            info["deadline"] = "2026-02-30"; Reject(() => Contract.Validate(p), "截止");
            info["deadline"] = ""; info.Remove("contact"); Reject(() => Contract.Validate(p));
            var c = sample.Copy(); c.Entries().First(e => !Contract.HasBooking(e.Item)).Item["bookingInfo"] = BookingInfo.Empty(); Reject(() => Contract.Validate(c));
            Reject(() => BookingInfo.CheckDate("2026-13-01"), "YYYY-MM-DD");
        });

        await testAsync("附件：保存、复制、清理孤立文件与旧版本地数据", async () =>
        {
            var dir = Path.Combine(output, "extras-" + Guid.NewGuid().ToString("N"));
            try
            {
                var local = new LocalData(dir, path => { if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path); });
                var p = sample.Copy(); string pid = p.S("id"); var item = p.Entries().First(e => e.Item.S("booking") == "booked").Item.S("id");
                var source = Path.Combine(dir, "确认单.pdf"); Directory.CreateDirectory(dir); await File.WriteAllTextAsync(source, "%PDF-1.4 test");
                var attachment = await local.Import(pid, source); var stray = await local.Import(pid, source);
                Check(File.Exists(local.AttachmentPath(pid, attachment)) && attachment.Name == "确认单.pdf" && attachment.File.EndsWith(".pdf") && attachment.Size == 13);
                await local.SaveAttachments(pid, item, [attachment]);
                Check(new LocalData(dir).Attachments(pid, item).Single().Name == "确认单.pdf", "重新读取本地附件记录");
                var copy = Planner.Duplicate(p); var map = p.Entries().Zip(copy.Entries()).ToDictionary(x => x.First.Item.S("id"), x => x.Second.Item.S("id"));
                await local.CopyAttachments(pid, copy.S("id"), map);
                var copied = local.Attachments(copy.S("id"), map[item]).Single(); Check(copied.File != attachment.File && File.Exists(local.AttachmentPath(copy.S("id"), copied)), "复制项目时复制附件文件");
                await local.Prune(p); Check(!File.Exists(local.AttachmentPath(pid, stray)) && File.Exists(local.AttachmentPath(pid, attachment)), "未保存的导入文件应被清理");
                var trimmed = p.Copy(); var e = trimmed.Entries().First(x => x.Item.S("id") == item); e.Day.A("items").Remove(e.Item);
                await local.Prune(trimmed); Check(local.Attachments(pid, item).Count == 0 && !File.Exists(local.AttachmentPath(pid, attachment)), "模块删除后清理其附件");
                await using (var big = new MemoryStream(new byte[BookingInfo.MaxAttachmentBytes + 1])) { try { await local.Import(pid, big, "big.bin"); throw new Exception("超过 50 MB 应拒绝"); } catch (InvalidDataException) { } }
                // Version 1 local data kept booking text; it must still load and offer that text for moving into the .trip.
                var old = "otherproject"; Directory.CreateDirectory(local.Folder(old));
                await File.WriteAllTextAsync(Path.Combine(local.Folder(old), "extras.json"), """{"format":"trip-planner-extras","version":1,"bookings":{"item1":{"provider":"携程","confirmation":"OLD-1","contact":"","link":"","deadline":"","attachments":[{"id":"a1","name":"单.pdf","file":"a1.pdf","size":3,"added":"2026-11-01T00:00:00Z"}]}}}""");
                var reloaded = new LocalData(dir);
                Check(reloaded.LegacyBookings(old)["item1"].Confirmation == "OLD-1" && reloaded.Attachments(old, "item1").Single().File == "a1.pdf", "旧版本地数据应可读取");
                await reloaded.ClearLegacyBookings(old); Check(new LocalData(dir).LegacyBookings(old).Count == 0 && new LocalData(dir).Attachments(old, "item1").Count == 1, "迁移后清除旧文字并保留附件");
                await File.WriteAllTextAsync(Path.Combine(local.Folder(pid), "extras.json"), "{broken"); var recovered = new LocalData(dir);
                Check(recovered.Attachments(pid, item).Count == 0 && Directory.GetFiles(local.Folder(pid), "extras.json.*.bad").Length == 1, "损坏的本地数据应另存为 .bad 而不是覆盖");
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        });

        await testAsync("整合包：导出、导入、附件与历史、重复导入为副本、损坏拒绝", async () =>
        {
            var dir = Path.Combine(output, "package-" + Guid.NewGuid().ToString("N"));
            try
            {
                var a = new WorkspaceStore(Path.Combine(dir, "a", "data"), Path.Combine(dir, "a", "projects"));
                var p = sample.Copy(); var item = p.Entries().First(e => e.Item.S("booking") == "booked").Item; item.O("bookingInfo")["contact"] = "PKG-1";
                var stay = p.Entries().First(e => e.Item.S("type") == "stay" && e.Item.S("action") == "入住").Item;
                stay["stayPeriod"] = J.Obj(new { start = p.A("days")[0]!.S("id"), end = p.A("days")[2]!.S("id") });
                stay["cost"] = J.Obj(new { amount = 88.01m, basis = "total", currency = "CNY" });
                await a.Save(p); p["notes"] = "第二版"; await a.Save(p);
                var source = Path.Combine(dir, "票.pdf"); await File.WriteAllTextAsync(source, "ticket");
                var file = await a.Local.Import(p.S("id"), source); await a.Local.SaveAttachments(p.S("id"), item.S("id"), [file]);
                var package = Path.Combine(dir, "杭州.trippack"); await TripPackage.Export(p, a.Local, package);
                using (var zip = System.IO.Compression.ZipFile.OpenRead(package))
                    Check(zip.GetEntry("project.trip") != null && zip.GetEntry("manifest.json") != null && zip.GetEntry("attachments/" + file.File) != null && zip.GetEntry("history/index.json") != null, "整合包结构");

                var b = new WorkspaceStore(Path.Combine(dir, "b", "data"), Path.Combine(dir, "b", "projects"));
                var result = await b.ImportPackage(package);
                Check(!result.Copied && result.Project.S("id") == p.S("id") && result.Attachments == 1 && result.History >= 1, $"导入结果 {result.Attachments}/{result.History}");
                var imported = b.Local.Attachments(p.S("id"), item.S("id")).Single();
                Check(File.ReadAllText(b.Local.AttachmentPath(p.S("id"), imported)) == "ticket" && imported.Name == "票.pdf", "附件内容应一致");
                Check(b.State.Records.Single().Path.StartsWith(Path.Combine(dir, "b", "projects")) && b.Projects[p.S("id")].Entries().Any(e => e.Item["bookingInfo"]?["contact"]?.GetValue<string>() == "PKG-1"), "项目文件放入软件目录且保留预订信息");
                Check((await b.Local.History.List(p.S("id"))).Count == result.History, "历史版本随整合包导入");

                var again = await b.ImportPackage(package);
                Check(again.Copied && again.Project.S("id") != p.S("id") && again.Attachments == 1 && b.State.Records.Count == 2, "重复导入应作为副本");
                Check(Planner.Rows(again.Project).SequenceEqual(Planner.Rows(p)), "整合包复制后住宿分摊的日期和金额应一致");
                Check(again.Project.Entries().Single(e => e.Item.ContainsKey("stayPeriod")).Item.O("stayPeriod").S("end") == again.Project.A("days")[2]!.S("id"), "副本离店日必须引用副本的行程日");
                var copyItem = again.Project.Entries().First(e => e.Item["bookingInfo"]?["contact"]?.GetValue<string>() == "PKG-1").Item;
                Check(b.Local.Attachments(again.Project.S("id"), copyItem.S("id")).Count == 1, "副本的附件按新 ID 关联");

                var broken = Path.Combine(dir, "broken.trippack"); await File.WriteAllTextAsync(broken, "not a zip");
                await RejectAsync(() => b.ImportPackage(broken), "损坏");
                var foreign = Path.Combine(dir, "foreign.trippack");
                using (var zip = System.IO.Compression.ZipFile.Open(foreign, System.IO.Compression.ZipArchiveMode.Create))
                {
                    using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open())) w.Write("""{"format":"other","version":1,"app":"x","created":"2026-11-01T00:00:00Z","projectId":"x","projectName":"x","attachments":[],"historyEntries":0}""");
                    using (var w = new StreamWriter(zip.CreateEntry("../evil.txt").Open())) w.Write("x");
                }
                await RejectAsync(() => b.ImportPackage(foreign), "不是旅行规划整合包");
                Check(!File.Exists(Path.Combine(dir, "b", "evil.txt")) && !File.Exists(Path.Combine(dir, "evil.txt")), "不得写出包外路径");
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
                var attachment = Path.Combine(dir, "单.pdf"); await File.WriteAllTextAsync(attachment, "x");
                var item = a.Entries().First().Item.S("id"); await old.Local.SaveAttachments(a.S("id"), item, [await old.Local.Import(a.S("id"), attachment)]);
                var recycled = new List<string>();
                var store = new WorkspaceStore(Path.Combine(dir, "app", "data"), Path.Combine(dir, "app", "projects"));
                var notice = store.MigrateLegacy(legacyData, legacyProjects, (path, folder) => recycled.Add(path));
                Check(notice != null && notice.Contains("1 个项目文件"), notice ?? "未迁移");
                await store.Load();
                Check(store.Projects.Count == 2 && !store.NeedsTutorial, "迁移后项目和教程状态应保留");
                var moved = store.State.Records.First(r => r.Id == a.S("id")).Path;
                Check(moved.StartsWith(Path.Combine(dir, "app", "projects")) && File.Exists(moved), "默认位置的项目应移到软件目录");
                Check(store.State.Records.First(r => r.Id == b.S("id")).Path == Path.Combine(elsewhere, "自选位置.trip"), "用户自选位置的项目保持不动");
                var migrated = store.Local.Attachments(a.S("id"), item).Single(); Check(File.Exists(store.Local.AttachmentPath(a.S("id"), migrated)), "本机附件应一起迁移");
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
