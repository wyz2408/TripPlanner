using System.Text.Json.Nodes;
using Trip.Core;
using Trip.Storage;

namespace Trip.App.ViewModels;

public sealed partial class MainViewModel
{
    public CloudLibrary? Cloud { get; set; }
    public string? CloudPath { get; private set; }
    public SharedBook? Book { get; private set; }
    public void SharedStatus(string label) => Status = SaveStatusText = label;
    public bool IsCloud => CloudPath != null || Book != null;
    public JsonObject LocalProject(string id) => sessions[id].Project.Copy();
    public IReadOnlyList<string> LocalPlatforms => store.State.BookingPlatforms;
    JsonObject? appliedCloudValue;
    Task cloudWrite = Task.CompletedTask;
    public void LeaveCloud()
    {
        appliedCloudValue = null;
        cloudHits.Clear();
        if (IsCloud) SelectProject(store.State.ActiveId);
    }
    public void OpenCloud(string? path, SharedBook? book, bool update = false)
    {
        var value = book?.Project ?? (path == null ? null : Cloud?.Docs[path]["value"]?.AsObject());
        if (value == null) { LeaveCloud(); return; }
        CloudPath = path; Book = book;
        if (!update || !ReferenceEquals(appliedCloudValue, value) && !JsonNode.DeepEquals(Project, value))
        {
            session = new EditSession(value.Copy());
            if (!update) { activeDay = ""; selectedItem = ""; view = "itinerary"; }
            Refresh();
        }
        appliedCloudValue = value;
        Status = SaveStatusText = book != null ? "双人共享" : Cloud!.Docs[path!].Yes("conflict") ? "同步冲突" : Cloud.Docs[path!].S("operation") == "" ? "已同步" : "已保存 · 待同步";
    }
    void CheckWritable()
    {
        Contract.Require(Book == null, "共享行程需要在线编辑");
        if (CloudPath is { } key) Contract.Require(Cloud!.Index["unsupported"]?[key] == null && !Cloud.Shared(key) && !Cloud.Docs[key].Yes("conflict") && Cloud.Docs[key].L("recycled") == 0, "请先在账户与云服务中解决同步冲突");
    }
    void SaveCloud()
    {
        var lib = Cloud!; var path = CloudPath!;
        CheckWritable();
        SaveStatusText = "正在保存";
        cloudWrite = lib.Edit(path, Project);
        _ = Watch(cloudWrite);
        async Task Watch(Task write)
        {
            try { await write; if (write == cloudWrite && path == CloudPath) SaveStatusText = "已保存 · 待同步"; }
            catch (Exception e) { Notice = "本机保存失败：" + e.Message; }
        }
    }
    async Task<bool> HandleShared(string action, string arg)
    {
        var b = Book!;
        switch (action)
        {
            case "settings":
            case "budget-settings":
                await SharedForm(b, "settings", Project!.S("id"), null, action == "budget-settings"); break;
            case "day-edit": if (Day != null) await SharedForm(b, "day", activeDay, null); break;
            case "day-new":
                var date = Days.Count == 0 ? DateTime.Today : DateTime.Parse(Days.Last().Date).AddDays(1);
                var day = Planner.Day(date.ToString("yyyy-MM-dd"), "");
                await SharedForm(b, "day", day.S("id"), day); break;
            case "item-new":
                if (Day == null) { await Execute("day-new"); break; }
                dialogs.Show(Forms.Choose("添加行程模块", "模块类型", Contract.Types.Select(t => new Choice(t.Key, t.Value)).ToList(), "activity", async type =>
                {
                    var item = Planner.Item(type, Project!, activeDay);
                    await SharedForm(b, "item", item.S("id"), item);
                })); break;
            case "booking-toggle": case "item-edit": await SharedForm(b, "item", arg, null, false, action == "booking-toggle"); break;
            case "item-move":
                dialogs.Show(Forms.Choose("移动模块", "目标行程日", Days.Select(d => new Choice(d.Id, d.Date + " · " + d.City)).ToList(), activeDay,
                    target => SharedShortcut("move", arg, null, destination: target))); break;
            case "undo":
            case "redo":
            case "day-delete":
            case "item-delete":
            case "item-return":
            case "item-copy":
            case "up":
            case "down":
                await SharedShortcut(action, arg, null); break;
            case "save": await b.Refresh(); if (Book == b) OpenCloud(null, b, true); break;
            default: return false;
        }
        return true;
    }
    public Task ResumeCreation(SharedBook book, JsonObject draft) => SharedForm(book, draft.S("kind"), draft.S("target"), draft.O("value").Copy());
    async Task SharedForm(SharedBook book, string kind, string target, JsonObject? seed, bool budget = false, bool toggle = false)
    {
        var lease = await book.Acquire(kind, target, seed != null);
        try
        {
            Contract.Require(Book == book);
            var value = seed ?? lease.Data.O("value").Copy();
            var day = seed == null ? lease.Data.S("dayId") : activeDay;
            if (book.Draft is { } draft && draft.S("target") == target && draft.S("kind") == kind &&
                await dialogs.Confirm("恢复上次未提交的草稿？", draft.L("version") == lease.Data.L("version") ? "恢复后仍需手动保存。" : "对方已更新此内容。恢复后请先核对差异，再决定是否保存。", "恢复草稿"))
            {
                value = draft.O("value").Copy();
                if (draft.S("day") != "") day = draft.S("day");
            }
            async Task Submit(JsonObject v, string? to)
            {
                Contract.Require(Book == book && book.Active, "行程已切换");
                await lease.Save(v, to);
                if (Book != book) return;
                if (to != null) activeDay = to; else if (kind == "day") activeDay = target;
                OpenCloud(null, book, true);
            }
            FormViewModel form;
            if (kind == "settings")
            {
                var p = Project!.Copy();
                foreach (var (key, v) in value) p[key] = v?.DeepClone();
                form = Forms.Project(p, v => Submit(v, null), false, new RateUpdater(codes => Rates.Fetch(codes), ""), budget);
            }
            else if (kind == "day")
            {
                value["id"] = target; value["items"] ??= new JsonArray();
                form = Forms.Day(value, v => Submit(v, null), seed == null ? "编辑行程日" : "新增行程日");
            }
            else
            {
                if (toggle) { value["booking"] = value.S("booking") == "booked" ? "pending" : "booked"; await Submit(value, day); return; }
                form = Forms.Item(Project!, value, day, (v, to) => Submit(v, to), new BookingDraft { Platforms = BookingPlatforms });
            }
            form.Closed = () => _ = lease.DisposeAsync();
            dialogs.Show(form);
        }
        catch { await lease.DisposeAsync(); throw; }
    }
    async Task SharedShortcut(string action, string id, string? before, int index = 0, bool done = false, string? destination = null)
    {
        var b = Book!;
        try
        {
            JsonObject op;
            if (action is "undo" or "redo")
            {
                if (b.Last == null || b.Redo != (action == "redo")) return;
                op = b.Op("undo", b.Last.S("kind"), b.Last.S("target"));
                op["version"] = b.Last.L("version"); op["undoOf"] = b.Last.S("operationId");
            }
            else if (action == "day-delete") op = b.Op("delete", "day", activeDay);
            else
            {
                var (day, item) = FindEntry(Project!, id);
                var items = day.A("items"); var i = items.IndexOf(item);
                string? At(int n) => n < 0 || n >= items.Count ? null : items[n]!.S("id");
                bool copy = action is "item-copy" or "item-return";
                op = b.Op(action switch { "item-copy" => "copy", "item-return" => "return", "item-delete" => "delete", "check" => "check", _ => "move" }, "item", copy ? J.Id() : id);
                op["fromDayId"] = day.S("id");
                if (copy) { op["sourceId"] = id; op["sourceVersion"] = b.Version("item", id); op["version"] = 0; before = At(i + 1); }
                if (action == "check") { op["index"] = index; op["checkText"] = item.A("checks")[index]!.S("text"); op["done"] = done; }
                if (copy || op.S("action") == "move")
                {
                    op["dayId"] = destination ?? day.S("id");
                    op["beforeId"] = action == "up" ? At(i - 1) : action == "down" ? At(i + 2) : before;
                }
            }
            if (op.S("kind") == "day" && Project!.A("days").Objects().FirstOrDefault(d => d.S("id") == op.S("target")) is { } d)
            {
                op["children"] = J.Obj(d.A("items").Objects().ToDictionary(i => i.S("id"), i => b.Version("item", i.S("id"))));
                if (!await dialogs.Confirm("删除行程日", $"同时删除 {d.S("date")} 的 {d.A("items").Count} 项安排？")) return;
            }
            if (Book != b) return;
            await b.Commit(op);
            if (Book == b) { if (destination != null) activeDay = destination; OpenCloud(null, b, true); }
        }
        catch (Exception e) { Notice = e.Message; if (Book == b) Refresh(); }
    }
}
