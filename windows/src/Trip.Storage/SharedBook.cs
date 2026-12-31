using System.Text.Json.Nodes;
using Trip.Core;
namespace Trip.Storage;

public sealed class SharedBook(CloudApi api, JsonObject info, string file)
{
    public JsonObject Info { get; private set; } = info;
    public JsonObject? Project { get; private set; }
    public JsonObject? Last { get; private set; }
    public bool Redo { get; private set; }
    public bool Active { get; private set; } = true;
    public string Route => "chat/shares/" + Info.S("sharedId") + "/members/" + Info.S("membershipId");
    readonly SemaphoreSlim gate = new(1);
    public void Revoke()
    {
        Active = false; Project = null; Last = null;
        File.Delete(file); File.Delete(file + ".draft"); File.Delete(file + ".snapshot");
    }
    string DraftFile => file + ".draft";
    public JsonObject? Draft => File.Exists(file + ".draft") ? CloudData.Read(file + ".draft") : null;
    public long Revision => Info.L("revision");
    public JsonArray Locks { get; private set; } = new();
    public async Task UpdateLocks()
    {
        var result = await api.Call(Route + "/locks"); Check(); Locks = result.A("items");
    }
    public void Restore()
    {
        if (!File.Exists(file + ".snapshot")) return;
        try
        {
            var cached = CloudData.Read(file + ".snapshot");
            if (cached.S("membership") != Info.S("membershipId") || cached.L("revision") != Revision) return;
            var p = cached.O("project"); Contract.Validate(p);
            versions = cached.A("versions").Objects().ToDictionary(v => (v.S("kind"), v.S("target")), v => v.L("version"));
            Project = p;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Project = null; }
    }
    void Check() { api.Lifetime.ThrowIfCancellationRequested(); Contract.Require(Active, "共享已结束"); }
    Dictionary<(string, string), long> versions = [];
    public long Version(string kind, string target) => versions.GetValueOrDefault((kind, target), Info.L("baseline"));
    public async Task Refresh()
    {
        await gate.WaitAsync();
        try { await Pull(); } finally { gate.Release(); }
    }
    async Task Pull()
    {
        Check();
        JsonObject snapshot;
        var old = Project;
        try { snapshot = await api.Call(Route + "/snapshot" + (old == null ? "" : "?after=" + Info.L("revision"))); }
        catch (CloudError e) when (e.Code == "snapshot_reset") { snapshot = await api.Call(Route + "/snapshot"); }
        JsonObject p;
        try { p = await Task.Run(() => Apply(old, snapshot)); }
        catch (Exception e) when (snapshot["file"] == null && e is not OutOfMemoryException)
        {
            snapshot = await api.Call(Route + "/snapshot");
            p = await Task.Run(() => Apply(null, snapshot));
        }
        Check();
        if (snapshot["file"] != null) versions.Clear();
        foreach (var v in snapshot.A("changes").Objects()) versions[(v.S("kind"), v.S("target"))] = v.L("version");
        Info = snapshot.O("share").Copy(); Locks = snapshot.A("locks"); Project = p;
        if (!ReferenceEquals(old, p))
        {
            await CloudData.Write(file + ".snapshot", J.Obj(new { membership = Info.S("membershipId"), revision = Revision, project = p, versions = versions.Select(kv => new { kind = kv.Key.Item1, target = kv.Key.Item2, version = kv.Value }) }));
            if (!Active) File.Delete(file + ".snapshot");
        }
    }
    static JsonObject Apply(JsonObject? current, JsonObject snapshot)
    {
        if (snapshot["file"] is JsonObject file)
        {
            Contract.Require(file.N("version") == 6.1m && file.S("format") == "trip-planner");
            var full = file.O("project").Copy(); Contract.Validate(full); return full;
        }
        if (snapshot["order"] == null) return current!;
        var next = current!.Copy();
        var days = next.A("days").Objects().ToDictionary(d => d.S("id"));
        var items = next.Entries().ToDictionary(x => x.Item.S("id"), x => x.Item);
        foreach (var v in snapshot.A("changes").Objects())
        {
            var id = v.S("target");
            if (v.Yes("deleted")) continue;
            var part = v.O("value");
            switch (v.S("kind"))
            {
                case "settings": foreach (var (key, value) in part) next[key] = value?.DeepClone(); break;
                case "day": days[id] = part.Copy(); days[id]["id"] = id; break;
                case "item": items[id] = part; break;
                default: throw new InvalidDataException();
            }
        }
        var ordered = new JsonArray();
        foreach (var row in snapshot.A("order").Objects())
        {
            var d = days[row.S("dayId")].Copy();
            d["items"] = new JsonArray(row.A("itemIds").Select(id => items[id!.GetValue<string>()].DeepClone()).ToArray());
            ordered.Add(d);
        }
        next["days"] = ordered;
        Contract.Validate(next); return next;
    }
    public JsonObject Op(string action, string kind, string target) => J.Obj(new { action, kind, target, operationId = J.Id(), version = Version(kind, target) });
    public async Task Commit(JsonObject operation)
    {
        await gate.WaitAsync();
        try
        {
            Check();
            Contract.Require(!File.Exists(file), "请先核对上一次提交");
            var durable = operation.Copy(); durable.Remove("lockToken");
            await CloudData.Write(file, durable);
            Check();
            JsonObject result;
            try { result = await api.Call(Route + "/ops", operation); }
            catch (CloudError e) when (e.Status is >= 400 and < 500) { File.Delete(file); throw; }
            catch (HttpRequestException) { result = await api.Call(Route + "/ops/" + operation.S("operationId")); }
            await Finish(result, operation);
        }
        finally { gate.Release(); }
    }
    async Task Finish(JsonObject receipt, JsonObject op)
    {
        Check();
        await Pull();
        Last = receipt; Redo = op.S("action") == "undo" && !Redo;
        File.Delete(file);
        if (op.S("action") is "create" or "save") File.Delete(DraftFile);
    }
    public async Task Recover()
    {
        if (!File.Exists(file)) return;
        await gate.WaitAsync();
        try
        {
            Check(); if (!File.Exists(file)) return;
            var pending = CloudData.Read(file);
            try { await Finish(await api.Call(Route + "/ops/" + pending.S("operationId")), pending); }
            catch (CloudError e) when (e.Status == 404)
            {
                await Pull();
                throw new InvalidOperationException("未查到上次操作回执，请核对最新内容后决定是否放弃未确认的提交");
            }
        }
        finally { gate.Release(); }
    }
    public void DiscardPending() { Check(); File.Delete(file); }
    public bool Pending => File.Exists(file);
    public async Task<Lease> Acquire(string kind, string target, bool create)
    {
        Check();
        var instanceId = J.Id();
        var result = await api.Call(Route + "/locks", new { action = "acquire", kind, target, instanceId, create });
        Check();
        return new Lease(this, api, kind, target, instanceId, result, create);
    }
    public static JsonObject Patch(JsonObject original, JsonObject edited)
    {
        var patch = new JsonObject();
        foreach (var (key, value) in edited)
        {
            if (key == "id" || JsonNode.DeepEquals(original[key], value)) continue;
            patch[key] = value is JsonObject v && original[key] is JsonObject old && key is not ("cost" or "schedule" or "stayPeriod" or "rates" or "customCurrencies")
                ? Patch(old, v) : value?.DeepClone();
        }
        foreach (var key in new[] { "cost", "stayPeriod" }) if (original[key] != null && !edited.ContainsKey(key)) patch[key] = null;
        return patch;
    }
    public sealed class Lease : IAsyncDisposable
    {
        readonly SharedBook book;
        readonly CloudApi client;
        readonly JsonObject credentials;
        readonly CancellationTokenSource stop = new();
        readonly string route;
        long until;
        public JsonObject Data { get; }
        readonly JsonObject op;
        public Lease(SharedBook b, CloudApi api, string kind, string target, string instanceId, JsonObject data, bool create)
        {
            book = b; client = api; Data = data; route = b.Route + "/locks";
            credentials = J.Obj(new { kind, target, instanceId, lockToken = data.S("lockToken") });
            op = b.Op(create ? "create" : "save", kind, target); op["version"] = data.L("version");
            foreach (var k in new[] { "instanceId", "lockToken" }) op[k] = credentials.S(k);
            Update(data); _ = Renew();
        }
        void Update(JsonObject data) => until = Environment.TickCount64 + 1000 * (data.L("expires") - data.L("serverTime") - 2);
        async Task Renew()
        {
            try
            {
                while (book.Active)
                {
                    await Task.Delay(20000, stop.Token);
                    book.Check(); credentials["action"] = "renew";
                    Update(await client.Call(route, credentials, ct: stop.Token));
                }
            }
            catch (Exception) { until = 0; }
        }
        public async Task Save(JsonObject edited, string? day = null)
        {
            book.Check();
            await CloudData.Write(book.DraftFile, J.Obj(new { kind = op.S("kind"), target = op.S("target"), version = op.L("version"), day, value = edited }));
            Contract.Require(Environment.TickCount64 < until, "编辑授权已失效，请保留草稿并重新打开");
            var value = edited.Copy(); value.Remove("id");
            if (op.S("kind") == "day") value.Remove("items");
            if (op.S("kind") == "settings") value.Remove("days");
            if (day != null)
            {
                if (Data.S("dayId") != "") op["fromDayId"] = Data.S("dayId");
                if (day != Data.S("dayId")) op["dayId"] = day;
            }
            op["value"] = Data["value"] is JsonObject old ? Patch(old, value) : value;
            if (op.O("value").Count == 0 && op["dayId"] == null) { File.Delete(book.DraftFile); return; }
            if (op.O("value").Count == 0 && op["dayId"] != null) op.O("value")["notes"] = value.S("notes");
            if (op.O("value").ContainsKey("type")) op["value"] = value;
            await book.Commit(op);
            File.Delete(book.DraftFile); stop.Cancel();
        }
        public async ValueTask DisposeAsync()
        {
            if (stop.IsCancellationRequested) return;
            stop.Cancel();
            try { credentials["action"] = "release"; await client.Call(route, credentials); } catch (Exception) {/* Server expires an abandoned lease after 60 seconds. */}
        }
    }
}
