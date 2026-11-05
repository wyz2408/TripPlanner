using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualBasic.FileIO;
using Trip.Core;

namespace Trip.Storage;

public sealed record RateInfo(string Source, string Date, DateTime Fetched);
public sealed class ProjectExtras
{
    public string Format { get; set; } = "trip-planner-extras";
    public int Version { get; set; } = 1;
    public Dictionary<string, BookingDetails> Bookings { get; set; } = [];
    public RateInfo? Rates { get; set; }
}

// Per-project data that stays on this computer, beside the shared .trip v4 file:
// <data>/local/<hash of project id>/extras.json, attachments/ and history/.
public sealed class LocalData
{
    readonly string root;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly Dictionary<string, ProjectExtras> cache = [];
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
                Contract.Require(extras.Format == "trip-planner-extras" && extras.Version == 1 && extras.Bookings != null);
                foreach (var details in extras.Bookings!.Values) { Contract.Require(details != null); details!.Attachments ??= []; details.Validate(); }
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or NotSupportedException)
            {
                // Keep the unreadable file for recovery instead of overwriting it on the next save.
                File.Move(path, path + "." + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + ".bad", true); extras = new();
            }
        }
        cache[projectId] = extras; return extras;
    }
    Task Persist(string projectId) => WorkspaceStore.AtomicWrite(ExtrasPath(projectId), JsonSerializer.Serialize(Load(projectId), Options));

    // Synchronous snapshot for UI refreshes; the cache is only replaced under the gate.
    public BookingDetails? Booking(string projectId, string itemId) { lock (cache) { return Load(projectId).Bookings.TryGetValue(itemId, out var d) ? d : null; } }
    public RateInfo? Rates(string projectId) { lock (cache) return Load(projectId).Rates; }

    async Task Change(string projectId, Action<ProjectExtras> change)
    {
        await gate.WaitAsync(); try { lock (cache) change(Load(projectId)); await Persist(projectId); } finally { gate.Release(); }
    }
    public Task SaveRates(string projectId, RateInfo info) => Change(projectId, e => e.Rates = info);

    // Saves one module's details and recycles attachment files the new details no longer reference.
    public async Task SaveBooking(string projectId, string itemId, BookingDetails? details)
    {
        details?.Validate(); string[] dropped = [];
        await Change(projectId, e =>
        {
            var keep = details?.Attachments.Select(a => a.File).ToHashSet() ?? [];
            dropped = e.Bookings.TryGetValue(itemId, out var old) ? old.Attachments.Where(a => !keep.Contains(a.File)).Select(a => a.File).ToArray() : [];
            if (details == null || details.IsEmpty) e.Bookings.Remove(itemId); else e.Bookings[itemId] = details.Copy();
        });
        foreach (var file in dropped) Recycle(Path.Combine(AttachmentFolder(projectId), file));
    }

    // Copies a file in; it stays unreferenced (and is cleaned up at the next start) until SaveBooking.
    public async Task<Attachment> Import(string projectId, string source)
    {
        var info = new FileInfo(source);
        Contract.Require(info.Exists, "找不到所选文件。");
        Contract.Require(info.Length <= BookingDetails.MaxAttachmentBytes, "单个附件不能超过 50 MB。");
        string id = Guid.NewGuid().ToString("N"), extension = Path.GetExtension(info.Name);
        if (extension.Length > 16 || extension.Any(c => Path.GetInvalidFileNameChars().Contains(c))) extension = "";
        var folder = AttachmentFolder(projectId); Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, id + extension);
        await using (var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
        await using (var to = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true)) await from.CopyToAsync(to);
        return new(id, info.Name.Length > 260 ? info.Name[..260] : info.Name, id + extension, info.Length, DateTime.UtcNow);
    }

    // Booking details of a copied module or project: attachment files are copied, never shared.
    public async Task CopyBookings(string fromProject, string toProject, IReadOnlyDictionary<string, string> itemIds)
    {
        var copies = new List<(string ItemId, BookingDetails Details)>();
        foreach (var (from, to) in itemIds)
        {
            var source = Booking(fromProject, from); if (source == null) continue;
            var copy = source.Copy(); copy.Attachments = [];
            foreach (var a in source.Attachments)
            {
                var path = AttachmentPath(fromProject, a); if (!File.Exists(path)) continue;
                var imported = await Import(toProject, path); copy.Attachments.Add(imported with { Name = a.Name, Added = a.Added });
            }
            copies.Add((to, copy));
        }
        if (copies.Count > 0) await Change(toProject, e => { foreach (var (id, d) in copies) e.Bookings[id] = d; });
    }

    // At startup no undo history exists, so details of deleted modules and files never saved are orphans.
    public async Task Prune(JsonObject project)
    {
        string projectId = project.S("id"); var items = project.Entries().Select(e => e.Item.S("id")).ToHashSet();
        if (!Directory.Exists(Folder(projectId))) return;
        HashSet<string> referenced = [];
        await Change(projectId, e =>
        {
            foreach (var id in e.Bookings.Keys.Where(id => !items.Contains(id)).ToList()) e.Bookings.Remove(id);
            referenced = e.Bookings.Values.SelectMany(d => d.Attachments).Select(a => a.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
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
    string FilePath(string projectId, string entryId) => Path.Combine(Folder(projectId), entryId + ".trip");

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
