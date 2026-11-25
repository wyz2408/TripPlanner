using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trip.Core;

namespace Trip.Storage;

public sealed record PackageAttachment(string ItemId, string Id, string Name, string Entry, long Size, DateTime Added);
public sealed record PackageManifest(string Format, int Version, string App, DateTime Created, string ProjectId, string ProjectName, List<PackageAttachment> Attachments, int HistoryEntries);
public sealed record PackageResult(JsonObject Project, int Attachments, int History, bool Copied);

// Windows package (.trippack): a zip holding project.trip (the plain .trip the web version opens),
// the modules' attachments, the local version history and a manifest. Only this app imports it.
public static class TripPackage
{
    public const string Extension = "trippack";
    public const string Format = "trip-planner-package";
    public const int Version = 1;
    const int MaxEntries = 5000;

    public static async Task Export(JsonObject project, LocalData local, string path)
    {
        string pid = project.S("id"), raw = Contract.Write(project);
        var items = project.Entries().Select(e => e.Item.S("id")).ToHashSet();
        var attachments = new List<PackageAttachment>();
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!; Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                await Text(zip, "project.trip", raw);
                foreach (var (itemId, list) in local.AllAttachments(pid).Where(x => items.Contains(x.Key)))
                    foreach (var a in list)
                    {
                        var source = local.AttachmentPath(pid, a); if (!File.Exists(source)) continue;
                        var entry = "attachments/" + a.File;
                        zip.CreateEntryFromFile(source, entry, CompressionLevel.Optimal);
                        attachments.Add(new(itemId, a.Id, a.Name, entry, a.Size, a.Added));
                    }
                var history = await local.History.List(pid); int written = 0;
                foreach (var h in history)
                {
                    var file2 = local.History.FilePath(pid, h.Id); if (!File.Exists(file2)) continue;
                    zip.CreateEntryFromFile(file2, "history/" + h.Id + ".trip", CompressionLevel.Optimal); written++;
                }
                await Text(zip, "history/index.json", JsonSerializer.Serialize(history.Where(h => File.Exists(local.History.FilePath(pid, h.Id))).ToList(), LocalData.Options));
                var manifest = new PackageManifest(Format, Version, "旅行规划 Windows", DateTime.UtcNow, pid, project.S("name"), attachments, written);
                await Text(zip, "manifest.json", JsonSerializer.Serialize(manifest, LocalData.Options));
            }
            await SafeFile.CommitAsync(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    static async Task Text(ZipArchive zip, string name, string text)
    {
        await using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        await stream.WriteAsync(new UTF8Encoding(false).GetBytes(text));
    }

    // Reads and validates a package; entries are looked up by exact name, so no path in the zip is ever
    // used to build a file path (no "zip slip"), and every entry is size-checked before it is read.
    public sealed class Reader : IDisposable
    {
        readonly ZipArchive zip;
        public PackageManifest Manifest { get; }
        public JsonObject Project { get; }
        public Reader(string path)
        {
            Contract.Require(Path.GetExtension(path).Equals("." + Extension, StringComparison.OrdinalIgnoreCase), "请选择 .trippack 整合包。");
            try { zip = ZipFile.OpenRead(path); }
            catch (InvalidDataException) { throw new InvalidDataException("整合包已损坏，无法读取。"); }
            try
            {
                Contract.Require(zip.Entries.Count <= MaxEntries, "整合包内容过多。");
                Manifest = JsonSerializer.Deserialize<PackageManifest>(ReadText("manifest.json", 4 * 1024 * 1024), LocalData.Options) ?? throw new InvalidDataException();
                Contract.Require(Manifest.Format == Format, "这不是旅行规划整合包。");
                Contract.Require(Manifest.Version <= Version, "该整合包由更新版本的旅行规划创建，请升级软件后再导入。");
                Contract.Require(Manifest.Attachments != null && Manifest.Attachments.All(a => a != null && a.Entry == "attachments/" + Path.GetFileName(a.Entry) && a.Name.Length is > 0 and <= 260), "整合包附件记录无效。");
                Project = Contract.Read(ReadText("project.trip", Contract.MaxBytes));
                Contract.Require(Project.S("id") == Manifest.ProjectId, "整合包内容与清单不一致。");
            }
            catch (JsonException) { zip.Dispose(); throw new InvalidDataException("整合包清单无效。"); }
            catch { zip.Dispose(); throw; }
        }
        ZipArchiveEntry Entry(string name, long max)
        {
            var entry = zip.GetEntry(name) ?? throw new InvalidDataException("整合包缺少 " + name + "。");
            Contract.Require(entry.Length <= max, "整合包中的 " + name + " 过大。"); return entry;
        }
        public string ReadText(string name, long max)
        {
            using var reader = new StreamReader(Entry(name, max).Open(), new UTF8Encoding(false, true));
            return reader.ReadToEnd();
        }
        public Stream? OpenAttachment(PackageAttachment a) => zip.GetEntry(a.Entry) is { } e && e.Length <= BookingInfo.MaxAttachmentBytes ? e.Open() : null;
        public List<(HistoryEntry Entry, string Raw)> History()
        {
            if (zip.GetEntry("history/index.json") == null) return [];
            var list = JsonSerializer.Deserialize<List<HistoryEntry>>(ReadText("history/index.json", 4 * 1024 * 1024), LocalData.Options) ?? [];
            var result = new List<(HistoryEntry, string)>();
            foreach (var h in list.Where(h => h != null && h.Id.All(char.IsAsciiLetterOrDigit)))
            {
                if (zip.GetEntry("history/" + h.Id + ".trip") == null) continue;
                // A damaged history entry is skipped; it must not block importing the project itself.
                try { var raw = ReadText("history/" + h.Id + ".trip", Contract.MaxBytes); if (Contract.Read(raw).S("id") == Project.S("id")) result.Add((h, raw)); }
                catch (InvalidDataException) { }
            }
            return result;
        }
        public void Dispose() => zip.Dispose();
    }
}
