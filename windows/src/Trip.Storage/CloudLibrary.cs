using System.Text;
using System.Text.Json.Nodes;
using Trip.Core;
using static Trip.Storage.CloudData;

namespace Trip.Storage;

public sealed class CloudLibrary(CloudApi api, string folder)
{
    public const string Platforms = "settings/platforms";
    public JsonObject Index { get; private set; } = new();
    public Dictionary<string, JsonObject> Docs { get; } = [];
    public Dictionary<string, SharedBook> Books { get; } = [];
    public event Action? Changed;
    public event Action? Edited;
    readonly SemaphoreSlim shareGate = new(1), syncGate = new(1);
    public bool Busy { get; private set; }
    readonly SemaphoreSlim disk = new(1);
    string FileFor(string key) => Path.Combine(folder, Key(key) + ".bin");
    public async Task Load()
    {
        var loaded = await Task.Run(() =>
        {
            var index = Read(FileFor("index"));
            var docs = new Dictionary<string, JsonObject>();
            foreach (var path in Directory.EnumerateFiles(Directory.CreateDirectory(folder).FullName, "*.resource"))
            {
                var row = Read(path);
                docs.Add(row.S("path"), row);
            }
            return (index, docs);
        });
        Index = loaded.index;
        foreach (var pair in loaded.docs) Docs.Add(pair.Key, pair.Value);
    }
    async Task Store(string path, JsonObject row)
    {
        await disk.WaitAsync();
        try { await Write(path, row); } finally { disk.Release(); }
    }
    public Task SaveIndex() => Store(FileFor("index"), Index);
    Task Persist(JsonObject doc) => Store(FileFor(doc.S("path")) + ".resource", doc);
    public bool Shared(string path) => path.StartsWith("trip/") && (Index["protected"]?[path] != null || OwnerActive(path));
    bool OwnerActive(string path) => Books.Values.Any(b => path == "trip/" + b.Info.S("ownerKey"));
    public async Task Shares()
    {
        await shareGate.WaitAsync();
        try
        {
            var list = (await api.Call("chat/shares")).A("items").Objects().ToArray();
            api.Lifetime.ThrowIfCancellationRequested();
            foreach (var id in Books.Keys.Except(list.Select(s => s.S("membershipId"))).ToArray())
            {
                var old = Books[id]; old.Revoke(); Books.Remove(id);
            }
            Index["protected"] ??= new JsonObject();
            foreach (var s in list)
            {
                if (s.S("ownerKey") != "") Index.O("protected")["trip/" + s.S("ownerKey")] = true;
                var id = s.S("membershipId");
                if (!Books.ContainsKey(id))
                {
                    var book = new SharedBook(api, s.Copy(), FileFor("book/" + id));
                    await Task.Run(book.Restore);
                    Books[id] = book;
                }
            }
            var permitted = Books.Keys.Select(id => FileFor("book/" + id)).ToHashSet();
            foreach (var path in Directory.EnumerateFiles(folder, "*.bin.snapshot"))
            {
                var original = path[..^9];
                if (permitted.Contains(original)) continue;
                File.Delete(path); File.Delete(original); File.Delete(original + ".draft");
            }
            await SaveIndex();
            Changed?.Invoke();
        }
        finally { shareGate.Release(); }
    }
    public async Task Edit(string path, JsonObject? value, long recycled = 0, bool delete = false)
    {
        Contract.Require(Index["unsupported"]?[path] == null, "云端文件包含暂不支持的字段，已保留原件");
        Contract.Require(!Shared(path), "共享期间不能覆盖原件");
        if (!Docs.TryGetValue(path, out var row)) Docs[path] = row = new() { ["path"] = path };
        Contract.Require(!row.Yes("conflict"), "请先解决同步冲突");
        row["value"] = value?.Copy(); row["operation"] = J.Id(); row["recycled"] = recycled; row["delete"] = delete;
        if (recycled == 0 && !delete && !row.Yes("bin")) row["editedAt"] = Now;
        await Persist(row);
        Changed?.Invoke(); Edited?.Invoke();
    }
    public static JsonObject Decode(string path, byte[] data)
    {
        var obj = JsonNode.Parse(data)!.AsObject();
        if (path.StartsWith("trip/"))
        {
            Contract.Require(obj.Count == 3 && data.Length <= Contract.MaxBytes && obj.N("version") == 6.1m && obj.S("format") == "trip-planner", "云端行程版本不支持");
            var p = obj.O("project");
            Contract.Require(path == "trip/" + Key(p.S("id")), "项目标识不匹配");
            Contract.Validate(p);
            return p.Copy();
        }
        if (path == Platforms) Contract.Require(obj.S("format") == "trip-planner.booking-platforms" && obj.I("version") == 1 && obj["platforms"] is JsonArray);
        return obj;
    }
    public static JsonObject MergePlatforms(JsonObject? basis, JsonObject local, JsonObject remote)
    {
        static string[] Names(JsonObject? row) => row == null ? [] : row.A("platforms").Select(x => x!.GetValue<string>()).ToArray();
        var before = Names(basis); var left = Names(local); var right = Names(remote);
        var cmp = StringComparer.OrdinalIgnoreCase;
        var common = before.Intersect(left, cmp).Intersect(right, cmp).ToHashSet(cmp);
        var origin = before.Where(common.Contains).ToArray();
        var a = left.Where(common.Contains).ToArray();
        var b = right.Where(common.Contains).ToArray();
        Contract.Require(a.SequenceEqual(origin, cmp) || b.SequenceEqual(origin, cmp) || a.SequenceEqual(b, cmp), "两端同时调整了平台顺序");
        var ordered = (a.SequenceEqual(origin, cmp) ? right.Concat(left) : left.Concat(right))
            .Where(n => !before.Contains(n, cmp) || common.Contains(n)).Distinct(cmp).ToArray();
        var result = remote.Copy();
        result["platforms"] = System.Text.Json.JsonSerializer.SerializeToNode(ordered);
        return result;
    }
    public static JsonNode? Merge(JsonNode? basis, JsonNode? local, JsonNode? remote)
    {
        if (JsonNode.DeepEquals(local, basis)) return remote?.DeepClone();
        if (JsonNode.DeepEquals(remote, basis) || JsonNode.DeepEquals(local, remote)) return local?.DeepClone();
        if (basis is JsonObject b && local is JsonObject l && remote is JsonObject r)
        {
            var result = new JsonObject();
            foreach (var k in b.Select(x => x.Key).Union(l.Select(x => x.Key)).Union(r.Select(x => x.Key)))
            {
                var merged = Merge(b[k], l[k], r[k]);
                if (merged != null || l.ContainsKey(k) && r.ContainsKey(k) || !b.ContainsKey(k)) result[k] = merged;
            }
            return result;
        }
        if (basis is JsonArray a && local is JsonArray x && remote is JsonArray y)
        {
            static string[] Ids(JsonArray items) => items.Objects().Select(i => i.S("id") != "" ? i.S("id") : throw new InvalidDataException()).ToArray();
            var before = Ids(a); var left = Ids(x); var right = Ids(y);
            var order = left.SequenceEqual(before) ? right : right.SequenceEqual(before) || left.SequenceEqual(right) ? left : throw new InvalidDataException();
            var maps = new[] { a, x, y }.Select(items => items.Objects().ToDictionary(i => i.S("id"))).ToArray();
            var result = new JsonArray();
            foreach (var id in order.Union(before))
            {
                var m = Merge(maps[0].GetValueOrDefault(id), maps[1].GetValueOrDefault(id), maps[2].GetValueOrDefault(id));
                if (m != null) result.Add(m);
            }
            return result;
        }
        throw new InvalidDataException("两端修改了同一内容");
    }
    async Task Pull()
    {
        while (true)
        {
            long cursor = Index.L("next");
            var page = await api.Call($"sync?after={cursor}");
            foreach (var change in page.A("changes").Objects())
            {
                var path = change.S("kind") + "/" + change.S("key");
                if (path == "profile/avatar" || change.S("kind") is not ("trip" or "settings")) continue;
                long revision = change.L("revision");
                if (Docs.TryGetValue(path, out var known) && known.L("revision") >= revision)
                {
                    if (known.L("revision") == revision && known.S("operation") == "" && known.L("editedAt") != change.L("editedAt"))
                    {
                        known["editedAt"] = change["editedAt"]?.DeepClone(); await Persist(known);
                    }
                    continue;
                }
                JsonObject? remote = null;
                if (!change.Yes("deleted"))
                {
                    var data = await api.Send("sync/" + path, revision: revision);
                    try { remote = await Task.Run(() => Decode(path, data)); }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        await Store(FileFor(path + ".unreadable"), J.Obj(new { revision, raw = Convert.ToBase64String(data) }));
                        Index["unsupported"] ??= new JsonObject(); Index.O("unsupported")[path] = revision;
                        continue;
                    }
                }
                api.Lifetime.ThrowIfCancellationRequested();
                if (!Docs.TryGetValue(path, out var row)) Docs[path] = row = new() { ["path"] = path };
                (Index["unsupported"] as JsonObject)?.Remove(path);
                bool bin = change["expires"] != null;
                if (row.S("operation") == "" || row.S("operation") == change.S("operation") || JsonNode.DeepEquals(row["value"], remote) && bin == (row.L("recycled") > 0))
                {
                    row["value"] = remote?.Copy(); row["operation"] = ""; row["conflict"] = false;
                    row["recycled"] = bin ? change.L("expires") - 2592000 : 0;
                    row["editedAt"] = change["editedAt"]?.DeepClone();
                }
                else
                {
                    try
                    {
                        if (bin || remote == null || row.L("recycled") > 0 || row.Yes("delete") || row.Yes("conflict") || Shared(path)) throw new InvalidDataException();
                        var merged = path == Platforms ? MergePlatforms(row["base"] as JsonObject, row.O("value"), remote) : Merge(row["base"], row["value"], remote)!.AsObject();
                        if (path.StartsWith("trip/")) Contract.Validate(merged);
                        row["value"] = merged; row["operation"] = J.Id();
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { row["conflict"] = true; }
                }
                row["base"] = remote?.Copy(); row["revision"] = revision; row["bin"] = bin;
                row["remoteTime"] = change["editedAt"]?.DeepClone();
                await Persist(row);
            }
            if (page.L("next") <= cursor) break;
            Index["next"] = page.L("next"); await SaveIndex();
            if (page.A("changes").Count < 100) break;
        }
    }
    public async Task AcceptRemote(JsonObject row)
    {
        row["value"] = row["base"]?.DeepClone(); row["operation"] = ""; row["conflict"] = false;
        row["editedAt"] = row["remoteTime"]?.DeepClone(); row["delete"] = false;
        row["recycled"] = row.Yes("bin") ? 1L : 0L;
        await Persist(row); Changed?.Invoke();
    }
    public async Task Sync()
    {
        await syncGate.WaitAsync(api.Lifetime);
        Busy = true;
        try
        {
            await Shares();
            await Pull();
            foreach (var key in Index.O("protected").Select(x => x.Key).ToList())
            {
                if (OwnerActive(key) || !Docs.TryGetValue(key, out var doc)) continue;
                if (doc["base"] != null)
                {
                    var data = await api.Send("sync/" + key, revision: doc.L("revision"));
                    var p = await Task.Run(() => Decode(key, data));
                    if (doc.S("operation") != "") doc["conflict"] = true;
                    else doc["value"] = p;
                    await Persist(doc);
                }
                Index.O("protected").Remove(key);
            }
            foreach (var row in Docs.Values.ToArray())
            {
                var path = row.S("path"); var op = row.S("operation");
                if (op == "" || Shared(path) || row.Yes("conflict") || Index["unsupported"]?[path] != null) continue;
                await Persist(row);
                if (op != row.S("operation") || Shared(path)) continue;
                var snap = row.Copy();
                var query = $"sync/{path}?baseRevision={snap.L("revision")}&operation={op}";
                if (snap.L("recycled") > 0) query += "&recycledAt=" + snap.L("recycled");
                if (path.StartsWith("trip/")) query += "&editedAt=" + snap.L("editedAt");
                bool remove = snap.Yes("delete");
                byte[]? data = remove ? null : await Task.Run(() => Encoding.UTF8.GetBytes(path.StartsWith("trip/") ? Contract.Write(snap.O("value")) : snap.O("value").ToJsonString()));
                JsonNode result;
                try { result = JsonNode.Parse(await api.Send(query, remove ? "DELETE" : "PUT", data))!; }
                catch (CloudError e) when (e.Code is "shared_active" or "revision_conflict")
                {
                    await Shares(); await Pull(); throw;
                }
                row["revision"] = result.L("revision"); row["base"] = snap["value"]?.DeepClone(); row["bin"] = snap.L("recycled") > 0 && !remove;
                if (row.S("operation") == op) row["operation"] = "";
                await Persist(row);
            }
            await Pull();
            if (Docs.GetValueOrDefault("settings/appearance")?["value"] is JsonObject styles)
            {
                foreach (var d in Docs.Values.Where(r => r.S("path").StartsWith("trip/") && r.L("editedAt") == 0 && r.S("operation") == "" && r["value"] != null))
                {
                    if (styles[d.O("value").S("id")] is JsonObject tile && tile.L("tripRevision") == d.L("revision") && tile.L("editedAtMs") > 0)
                    {
                        d["editedAt"] = tile.L("editedAtMs") / 1000;
                        await Persist(d);
                    }
                }
            }
            Index["last"] = Now; await SaveIndex();
        }
        finally { Busy = false; syncGate.Release(); Changed?.Invoke(); }
    }
}
