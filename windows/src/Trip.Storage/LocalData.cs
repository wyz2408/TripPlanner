using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualBasic.FileIO;
using Trip.Core;

namespace Trip.Storage;

public sealed record RateInfo(string Source, string Date, DateTime Fetched);
// Booking text kept locally by version 1 of this file, before .trip v5 held it; read once for migration.
public sealed record LegacyBooking(string Provider = "", string Confirmation = "", string Contact = "", string Link = "", string Deadline = "", List<Attachment>? Attachments = null);
public sealed class ProjectExtras
{
    public string Format { get; set; } = "trip-planner-extras";
    public int Version { get; set; } = 2;
    public Dictionary<string, List<Attachment>> Attachments { get; set; } = [];
    public RateInfo? Rates { get; set; }
    public Dictionary<string, LegacyBooking>? Bookings { get; set; }
}

// Per-project data that stays on this computer, beside the .trip file:
// <data>/local/<hash of project id>/extras.json (attachment records, rate source), attachments/ and history/.
public sealed class LocalData
{
    readonly string root;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly Dictionary<string, ProjectExtras> cache = [];
    string? writing;
    const int CacheLimit = 4;
    readonly Action<string> recycle;
    internal static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public LocalData(string dataRoot, Action<string>? recycle = null)
    {
        root = Path.Combine(dataRoot, "local");
        // Removed local files go to the Recycle Bin, like deleted project files.
        this.recycle = recycle ?? (path => { if (Directory.Exists(path)) FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); else if (File.Exists(path)) FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); });
        History = new ProjectHistory(this);
    }
    public ProjectHistory History { get; }
    // Project ids come from files and may hold any characters, so folders use a hash.
    public string Folder(string projectId) => Path.Combine(root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(projectId)))[..32].ToLowerInvariant());
    string ExtrasPath(string projectId) => Path.Combine(Folder(projectId), "extras.json");
    string AttachmentFolder(string projectId) => Path.Combine(Folder(projectId), "attachments");
    public string AttachmentPath(string projectId, Attachment attachment) => Path.Combine(AttachmentFolder(projectId), attachment.File);
    static bool ValidRecord(Attachment a) => a != null && a.Name.Length is > 0 and <= 260 && a.File != "" && Path.GetFileName(a.File) == a.File;

    ProjectExtras Load(string projectId)
    {
        if (cache.TryGetValue(projectId, out var extras)) return extras;
        extras = new();
        var path = ExtrasPath(projectId);
        if (File.Exists(path))
        {
            try
            {
                extras = JsonSerializer.Deserialize<ProjectExtras>(File.ReadAllText(path), Options) ?? throw new InvalidDataException();
                Contract.Require(extras.Format == "trip-planner-extras" && extras.Version is 1 or 2);
                extras.Attachments ??= [];
                // Version 1 kept attachments inside each booking record.
                if (extras.Version == 1) foreach (var (item, booking) in extras.Bookings ?? []) if (booking?.Attachments is { Count: > 0 } files) extras.Attachments[item] = files;
                foreach (var list in extras.Attachments.Values) Contract.Require(list != null && list.All(ValidRecord), "附件记录无效。");
                extras.Version = 2;
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or NotSupportedException)
            {
                // Keep the unreadable file for recovery instead of overwriting it on the next save.
                File.Move(path, path + "." + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + ".bad", true); extras = new();
            }
        }
        if (cache.Count >= CacheLimit)
            cache.Remove(cache.Keys.First(id => id != writing));
        cache[projectId] = extras;
        return extras;
    }

    // Synchronous snapshots for UI refreshes; the cache is only changed under the gate.
    public IReadOnlyList<Attachment> Attachments(string projectId, string itemId) { lock (cache) return Load(projectId).Attachments.TryGetValue(itemId, out var list) ? [.. list] : []; }
    public IReadOnlyDictionary<string, List<Attachment>> AllAttachments(string projectId) { lock (cache) return Load(projectId).Attachments.ToDictionary(x => x.Key, x => x.Value.ToList()); }
    public RateInfo? Rates(string projectId) { lock (cache) return Load(projectId).Rates; }

    async Task Change(string projectId, Action<ProjectExtras> change)
    {
        await gate.WaitAsync();
        try
        {
            string raw;
            lock (cache)
            {
                writing = projectId;
                var extras = Load(projectId);
                change(extras);
                raw = JsonSerializer.Serialize(extras, Options);
            }
            await WorkspaceStore.AtomicWrite(ExtrasPath(projectId), raw);
        }
        catch
        {
            lock (cache) cache.Remove(projectId);
            throw;
        }
        finally
        {
            lock (cache) writing = null;
            gate.Release();
        }
    }
    public Task SaveRates(string projectId, RateInfo info) => Change(projectId, e => e.Rates = info);

    // Booking text from version 1 local data, to move into the .trip file; cleared once moved.
    public IReadOnlyDictionary<string, LegacyBooking> LegacyBookings(string projectId) { lock (cache) return (Load(projectId).Bookings ?? []).Where(x => x.Value != null).ToDictionary(x => x.Key, x => x.Value); }
    public Task ClearLegacyBookings(string projectId) => Change(projectId, e => e.Bookings = null);

    // Saves one module's attachment list and recycles files it no longer references.
    public async Task SaveAttachments(string projectId, string itemId, IReadOnlyList<Attachment> attachments)
    {
        Contract.Require(attachments.Count <= BookingInfo.MaxAttachments && attachments.All(ValidRecord) && attachments.Select(a => a.Id).Distinct().Count() == attachments.Count, "附件记录无效。");
        string[] dropped = [];
        await Change(projectId, e =>
        {
            var keep = attachments.Select(a => a.File).ToHashSet();
            dropped = e.Attachments.TryGetValue(itemId, out var old) ? old.Where(a => !keep.Contains(a.File)).Select(a => a.File).ToArray() : [];
            if (attachments.Count == 0) e.Attachments.Remove(itemId); else e.Attachments[itemId] = [.. attachments];
        });
        foreach (var file in dropped) Recycle(Path.Combine(AttachmentFolder(projectId), file));
    }

    // Copies a file in; it stays unreferenced (and is cleaned up at the next start) until SaveAttachments.
    public async Task<Attachment> Import(string projectId, string source, string? name = null)
    {
        var info = new FileInfo(source);
        Contract.Require(info.Exists, "找不到所选文件。");
        Contract.Require(info.Length <= BookingInfo.MaxAttachmentBytes, "单个附件不能超过 50 MB。");
        await using var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        return await Import(projectId, from, name ?? info.Name);
    }
    public async Task<Attachment> Import(string projectId, Stream content, string name)
    {
        name = Path.GetFileName(name); if (name.Length > 260) name = name[..260]; if (name == "") name = "附件";
        string id = Guid.NewGuid().ToString("N"), extension = Path.GetExtension(name);
        if (extension.Length > 16 || extension.Any(c => Path.GetInvalidFileNameChars().Contains(c))) extension = "";
        var folder = AttachmentFolder(projectId); Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, id + extension); long size = 0;
        try
        {
            await using var to = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            var buffer = new byte[81920]; int read;
            while ((read = await content.ReadAsync(buffer)) > 0) { size += read; Contract.Require(size <= BookingInfo.MaxAttachmentBytes, "单个附件不能超过 50 MB。"); await to.WriteAsync(buffer.AsMemory(0, read)); }
        }
        catch { File.Delete(target); throw; }
        return new(id, name, id + extension, size, DateTime.UtcNow);
    }

    // Attachments of a copied module or project: files are copied, never shared.
    public async Task CopyAttachments(string fromProject, string toProject, IReadOnlyDictionary<string, string> itemIds)
    {
        var copies = new List<(string ItemId, List<Attachment> Files)>();
        foreach (var (from, to) in itemIds)
        {
            var files = new List<Attachment>();
            foreach (var a in Attachments(fromProject, from))
            {
                var path = AttachmentPath(fromProject, a); if (!File.Exists(path)) continue;
                var imported = await Import(toProject, path, a.Name); files.Add(imported with { Added = a.Added });
            }
            if (files.Count > 0) copies.Add((to, files));
        }
        if (copies.Count > 0) await Change(toProject, e => { foreach (var (id, files) in copies) e.Attachments[id] = files; });
    }

    // At startup no undo history exists, so records of deleted modules and files never saved are orphans.
    public async Task Prune(JsonObject project)
    {
        string projectId = project.S("id"); var items = project.Entries().Select(e => e.Item.S("id")).ToHashSet();
        if (!Directory.Exists(Folder(projectId))) return;
        HashSet<string> referenced = [];
        await Change(projectId, e =>
        {
            foreach (var id in e.Attachments.Keys.Where(id => !items.Contains(id)).ToList()) e.Attachments.Remove(id);
            referenced = e.Attachments.Values.SelectMany(x => x).Select(a => a.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        });
        var folder = AttachmentFolder(projectId);
        if (Directory.Exists(folder)) foreach (var file in Directory.GetFiles(folder)) if (!referenced.Contains(Path.GetFileName(file))) Recycle(file);
    }

    public async Task DeleteProject(string projectId)
    {
        await gate.WaitAsync();
        try { lock (cache) cache.Remove(projectId); var folder = Folder(projectId); if (Directory.Exists(folder)) Recycle(folder); }
        finally { gate.Release(); }
    }
    void Recycle(string path) { try { recycle(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { } }
}

public sealed record HistoryEntry(string Id, DateTime Time, string Kind, string Label, int Days, int Items, long Bytes, string Hash)
{
    [System.Text.Json.Serialization.JsonIgnore] public bool Named => Label != "";
    [System.Text.Json.Serialization.JsonIgnore] public string KindText => Kind switch { "restore" => "恢复前备份", "open" => "打开时", _ => Named ? "已命名" : "自动保存" };
}

// Local version history, modelled on VS Code's Local History and Google Docs' version history:
// saves within a 10-minute window collapse into one entry, named versions are never pruned,
// automatic ones are kept for 30 days (all from the last day, then the last of each day).
public sealed class ProjectHistory
{
    public static readonly TimeSpan MergeWindow = TimeSpan.FromMinutes(10);
    public const int MaxAutoDays = 30;
    public const long MaxBytes = 200L * 1024 * 1024;
    readonly LocalData data;
    readonly SemaphoreSlim gate = new(1, 1);
    internal ProjectHistory(LocalData data) { this.data = data; }
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;
    string Folder(string projectId) => Path.Combine(data.Folder(projectId), "history");
    string IndexPath(string projectId) => Path.Combine(Folder(projectId), "index.json");
    public string FilePath(string projectId, string entryId) => Path.Combine(Folder(projectId), entryId + ".trip");

    List<HistoryEntry> Index(string projectId)
    {
        var path = IndexPath(projectId); if (!File.Exists(path)) return [];
        try { var list = JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(path), LocalData.Options) ?? []; return list.Where(e => File.Exists(FilePath(projectId, e.Id))).OrderBy(e => e.Time).ToList(); }
        catch (JsonException) { File.Move(path, path + "." + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + ".bad", true); return []; }
    }
    Task WriteIndex(string projectId, List<HistoryEntry> list) => WorkspaceStore.AtomicWrite(IndexPath(projectId), JsonSerializer.Serialize(list, LocalData.Options));

    public async Task<List<HistoryEntry>> List(string projectId) { await gate.WaitAsync(); try { var list = Index(projectId); list.Reverse(); return list; } finally { gate.Release(); } }
    public async Task<JsonObject> Read(string projectId, string entryId)
    {
        await gate.WaitAsync(); try { Contract.Require(File.Exists(FilePath(projectId, entryId)), "该版本文件已不存在。"); return Contract.Read(await File.ReadAllTextAsync(FilePath(projectId, entryId))); } finally { gate.Release(); }
    }

    public async Task Record(JsonObject project, string raw, string kind = "auto", string label = "")
    {
        string projectId = project.S("id"), hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
        await gate.WaitAsync();
        try
        {
            var list = Index(projectId); var now = Clock(); var last = list.LastOrDefault();
            var entry = new HistoryEntry(now.ToString("yyyyMMddHHmmssfff") + Guid.NewGuid().ToString("N")[..6], now, kind, label.Trim(), project.A("days").Count, project.Entries().Count(), Encoding.UTF8.GetByteCount(raw), hash);
            if (last != null && last.Hash == hash)
            {
                // Same content: an explicit version relabels the latest entry, which also stops later saves merging into it.
                if (kind != "auto") { list[^1] = last with { Kind = last.Named && kind != "named" ? last.Kind : kind, Label = label.Trim() != "" ? label.Trim() : last.Label }; await WriteIndex(projectId, list); }
                return;
            }
            if (kind == "auto" && last is { Kind: "auto", Named: false } && now - last.Time < MergeWindow)
            {
                await WorkspaceStore.AtomicWrite(FilePath(projectId, last.Id), raw);
                list[^1] = entry with { Id = last.Id };
            }
            else { await WorkspaceStore.AtomicWrite(FilePath(projectId, entry.Id), raw); list.Add(entry); }
            foreach (var old in Prune(list, now)) { list.Remove(old); TryDelete(FilePath(projectId, old.Id)); }
            await WriteIndex(projectId, list);
        }
        finally { gate.Release(); }
    }

    static IEnumerable<HistoryEntry> Prune(List<HistoryEntry> list, DateTime now)
    {
        var drop = new List<HistoryEntry>(); var latest = list.LastOrDefault();
        var auto = list.Where(e => !e.Named && e != latest).ToList();
        drop.AddRange(auto.Where(e => now - e.Time > TimeSpan.FromDays(MaxAutoDays)));
        // Older than a day: keep only the last automatic entry of each calendar day.
        drop.AddRange(auto.Where(e => now - e.Time > TimeSpan.FromDays(1) && !drop.Contains(e)).GroupBy(e => e.Time.ToLocalTime().Date).SelectMany(g => g.OrderBy(e => e.Time).SkipLast(1)));
        long total = list.Except(drop).Sum(e => e.Bytes);
        foreach (var e in auto.Except(drop).OrderBy(e => e.Time)) { if (total <= MaxBytes) break; drop.Add(e); total -= e.Bytes; }
        return drop;
    }

    // Restores history brought in by a package; only into a project that has no history yet.
    public async Task Import(string projectId, IReadOnlyList<(HistoryEntry Entry, string Raw)> entries)
    {
        await gate.WaitAsync();
        try
        {
            if (entries.Count == 0 || Index(projectId).Count > 0) return;
            foreach (var (entry, raw) in entries) await WorkspaceStore.AtomicWrite(FilePath(projectId, entry.Id), raw);
            await WriteIndex(projectId, entries.Select(e => e.Entry).OrderBy(e => e.Time).ToList());
        }
        finally { gate.Release(); }
    }
    public async Task Rename(string projectId, string entryId, string label)
    {
        await gate.WaitAsync();
        try
        {
            Contract.Require(label.Length <= 100, "版本名称不能超过 100 个字符。");
            var list = Index(projectId); int i = list.FindIndex(e => e.Id == entryId); Contract.Require(i >= 0, "该版本已不存在。");
            string name = label.Trim();
            list[i] = list[i] with { Label = name, Kind = name != "" ? "named" : list[i].Kind == "named" ? "auto" : list[i].Kind };
            await WriteIndex(projectId, list);
        }
        finally { gate.Release(); }
    }
    public async Task Delete(string projectId, string entryId)
    {
        await gate.WaitAsync();
        try { var list = Index(projectId); list.RemoveAll(e => e.Id == entryId); TryDelete(FilePath(projectId, entryId)); await WriteIndex(projectId, list); }
        finally { gate.Release(); }
    }
    static void TryDelete(string path) { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
