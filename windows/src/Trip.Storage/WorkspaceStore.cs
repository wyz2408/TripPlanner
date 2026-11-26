using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualBasic.FileIO;
using Trip.Core;

namespace Trip.Storage;

public sealed record FolderRecord(string Id, string Name);
public sealed record ProjectRecord(string Id, string Path, string? FolderId);
public sealed class Workspace
{
    public string Format { get; set; } = "trip-native-workspace";
    public int Version { get; set; } = 1;
    public List<FolderRecord> Folders { get; set; } = [];
    public List<ProjectRecord> Records { get; set; } = [];
    public string? ActiveId { get; set; }
    public bool SidebarCollapsed { get; set; }
    public List<string> CollapsedFolders { get; set; } = [];
    public string Theme { get; set; } = "System";
    public List<string> BookingPlatforms { get; set; } = [];
}
public sealed class WorkspaceStore
{
    readonly string dataRoot, projectRoot;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly Dictionary<string, string> fingerprints = [];
    readonly Dictionary<string, JsonObject> projects = [];
    bool blocked;
    public Workspace State { get; private set; } = new();
    bool sessionOwnsProjects;
    public IEnumerable<JsonObject> TakeLoadedProjects()
    {
        sessionOwnsProjects = true;
        var ids = projects.Keys.ToArray();
        foreach (string id in ids)
            if (projects.Remove(id, out var loaded)) yield return loaded;
    }
    public IReadOnlyDictionary<string, JsonObject> Projects => projects;
    public string IndexPath => Path.Combine(dataRoot, "workspace.json");
    public string TutorialMarkerPath => Path.Combine(dataRoot, "tutorial-completed");
    public bool NeedsTutorial => File.Exists(TutorialMarkerPath) ? File.ReadAllText(TutorialMarkerPath).Trim() != "1" : !File.Exists(IndexPath);
    public Task BeginTutorial() => AtomicWrite(TutorialMarkerPath, "0");
    public Task CompleteTutorial() => AtomicWrite(TutorialMarkerPath, "1");
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    // Portable layout: everything lives beside the program in data\ (workspace, history, attachments,
    // temporary previews) and projects\ (new .trip files). Earlier versions used the user profile.
    public static string AppFolder => AppContext.BaseDirectory;
    public static string LegacyDataRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TripPlanner.Native");
    public static string LegacyProjectRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "旅行规划");
    static readonly Lazy<(string Data, string Projects, bool Portable)> Defaults = new(() =>
    {
        string data = Path.Combine(AppFolder, "data"), projects = Path.Combine(AppFolder, "projects");
        try { Directory.CreateDirectory(data); var probe = Path.Combine(data, ".write-test"); File.WriteAllText(probe, ""); File.Delete(probe); return (data, projects, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (LegacyDataRoot, LegacyProjectRoot, false); }
    });
    public static string TempFolder => Path.Combine(Defaults.Value.Data, "temp");
    public string? StartupNotice { get; }
    public WorkspaceStore(string? dataRoot = null, string? projectRoot = null)
    {
        bool defaults = dataRoot == null && projectRoot == null;
        this.dataRoot = Path.GetFullPath(dataRoot ?? Defaults.Value.Data);
        this.projectRoot = Path.GetFullPath(projectRoot ?? Defaults.Value.Projects);
        Local = new LocalData(this.dataRoot);
        if (defaults) StartupNotice = Defaults.Value.Portable ? MigrateLegacy(LegacyDataRoot, LegacyProjectRoot) : "软件目录没有写入权限，数据暂时保存在 " + this.dataRoot + "。请把软件放到可写入的文件夹。";
    }

    // One-time move from the old per-user folders: the workspace index, local data and the project files
    // that sat in the old default projects folder are copied and verified, then the originals are
    // recycled. Projects the user keeps elsewhere stay where they are. Synchronous because it must
    // finish before the first-run tutorial check.
    public string? MigrateLegacy(string legacyData, string legacyProjects, Action<string, bool>? recycle = null)
    {
        recycle ??= Recycle;
        var legacyIndex = Path.Combine(legacyData, "workspace.json");
        if (File.Exists(IndexPath) || !File.Exists(legacyIndex)) return null;
        Workspace state;
        try { state = JsonSerializer.Deserialize<Workspace>(File.ReadAllText(legacyIndex), Options) ?? throw new InvalidDataException(); ValidateWorkspace(state); }
        catch (Exception e) when (e is JsonException or InvalidDataException or IOException or NotSupportedException) { return "旧版数据无法读取，未迁移，原文件仍在 " + legacyData; }
        var moved = new List<string>(); var records = new List<ProjectRecord>();
        try
        {
            string oldRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(legacyProjects)) + Path.DirectorySeparatorChar;
            foreach (var record in state.Records)
            {
                if (!record.Path.StartsWith(oldRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(record.Path)) { records.Add(record); continue; }
                Directory.CreateDirectory(projectRoot);
                var bytes = File.ReadAllBytes(record.Path); var target = Path.Combine(projectRoot, Path.GetFileName(record.Path));
                for (int n = 1; File.Exists(target) && !File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes); n++) target = Path.Combine(projectRoot, Path.GetFileNameWithoutExtension(record.Path) + "-" + n + Path.GetExtension(record.Path));
                if (!File.Exists(target)) File.Copy(record.Path, target);
                Contract.Require(File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes), "项目文件复制校验失败。");
                records.Add(record with { Path = target }); moved.Add(record.Path);
            }
            CopyFolder(Path.Combine(legacyData, "local"), Path.Combine(dataRoot, "local"));
            var marker = Path.Combine(legacyData, "tutorial-completed"); if (File.Exists(marker) && !File.Exists(TutorialMarkerPath)) File.Copy(marker, TutorialMarkerPath);
            state.Records = records; WriteNow(IndexPath, JsonSerializer.Serialize(state, Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Leave the originals untouched; the new index is only written after every copy succeeded.
            return "迁移旧数据失败，原数据仍在 " + legacyData + "：" + e.Message;
        }
        foreach (var path in moved) recycle(path, false);
        recycle(legacyData, true);
        if (Directory.Exists(legacyProjects) && !Directory.EnumerateFileSystemEntries(legacyProjects).Any()) recycle(legacyProjects, true);
        return $"数据已迁移到软件目录（{moved.Count} 个项目文件），原位置的旧文件已移入回收站。";
    }
    static void CopyFolder(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        foreach (var file in Directory.EnumerateFiles(from, "*", System.IO.SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!File.Exists(target)) File.Copy(file, target);
        }
    }
    static void WriteNow(string path, string raw)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, raw, new UTF8Encoding(false)); SafeFile.Commit(temp, path); } finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    static void Recycle(string path, bool folder)
    {
        try { if (folder) FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); else FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { }
    }
    public LocalData Local { get; }
    // History is a convenience copy: failing to write it must never fail the save itself.
    async Task Remember(JsonObject project, string raw, string kind) { try { await Local.History.Record(project, raw, kind); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { } }
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    public static async Task AtomicWrite(string path, string raw)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!; Directory.CreateDirectory(directory); var temp = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try { await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough)) { var bytes = new UTF8Encoding(false, true).GetBytes(raw); await stream.WriteAsync(bytes); stream.Flush(true); } await SafeFile.CommitAsync(temp, path); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    static async Task<(JsonObject Project, string Hash)> ReadFile(string path)
    {
        Contract.Require(Path.GetExtension(path).Equals(".trip", StringComparison.OrdinalIgnoreCase), "请选择 .trip 项目文件。");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Contract.Require(stream.Length <= Contract.MaxBytes, "项目文件超过 10 MiB。"); var bytes = new byte[(int)stream.Length]; await stream.ReadExactlyAsync(bytes); var raw = new UTF8Encoding(false, true).GetString(bytes); return (Contract.Read(raw), Hash(bytes));
    }
    public async Task<List<string>> Load()
    {
        await gate.WaitAsync(); try
        {
            var notices = new List<string>(); if (StartupNotice != null) notices.Add(StartupNotice); if (!File.Exists(IndexPath)) return notices;
            try { State = JsonSerializer.Deserialize<Workspace>(await File.ReadAllTextAsync(IndexPath), Options) ?? throw new InvalidDataException(); ValidateWorkspace(State); }
            catch (Exception e) { blocked = true; throw new InvalidDataException("本机项目目录损坏，已停止自动保存。原文件保持不变。请先备份并修复工作区索引：" + IndexPath, e); }
            foreach (var record in State.Records) { try { var data = await ReadFile(record.Path); Contract.Require(data.Project.S("id") == record.Id, "项目标识与索引不一致。"); projects[record.Id] = data.Project; fingerprints[record.Id] = data.Hash; } catch (Exception e) { notices.Add(Path.GetFileName(record.Path) + "：" + e.Message); } }
            return notices;
        }
        finally { gate.Release(); }
    }
    static void ValidateWorkspace(Workspace w)
    {
        Contract.Require(w.Format == "trip-native-workspace" && w.Version == 1 && w.Folders != null && w.Records != null && w.CollapsedFolders != null, "工作区格式不支持。");
        var folders = w.Folders!.Select(f => f.Id).ToHashSet(); Contract.Require(folders.Count == w.Folders!.Count && w.Folders.All(f => !string.IsNullOrWhiteSpace(f.Id) && !string.IsNullOrWhiteSpace(f.Name) && f.Name.Length <= 100));
        Contract.Require(w.Records!.Select(r => r.Id).Distinct().Count() == w.Records!.Count && w.Records.All(r => !string.IsNullOrWhiteSpace(r.Id) && Path.IsPathFullyQualified(r.Path) && (r.FolderId == null || folders.Contains(r.FolderId))));
        Contract.Require(w.Theme is "System" or "Light" or "Dark");
    }
    Task Persist() { Contract.Require(!blocked, "项目目录无法读取，已暂停保存。"); ValidateWorkspace(State); return AtomicWrite(IndexPath, JsonSerializer.Serialize(State, Options)); }
    public async Task PersistWorkspace() { await gate.WaitAsync(); try { await Persist(); } finally { gate.Release(); } }
    public async Task<JsonObject> Open(string path)
    {
        await gate.WaitAsync(); try { Contract.Require(!blocked, "工作区损坏，请先修复工作区索引。"); path = Path.GetFullPath(path); var data = await ReadFile(path); var id = data.Project.S("id"); var old = State.Records.Find(r => r.Id == id); State.Records.RemoveAll(r => r.Id == id); State.Records.Add(new(id, path, old?.FolderId)); State.ActiveId = id; if (!sessionOwnsProjects) projects[id] = data.Project; fingerprints[id] = data.Hash; await Persist(); await Remember(data.Project, Contract.Write(data.Project), "open"); return data.Project.Copy(); } finally { gate.Release(); }
    }
    // Imports a Windows package: the project gets a new file in the projects folder, plus its attachments and
    // history. A project already in this workspace is imported as a copy with new ids (attachments follow).
    public async Task<PackageResult> ImportPackage(string path)
    {
        Contract.Require(!blocked, "工作区损坏，请先修复工作区索引。");
        using var package = new TripPackage.Reader(path);
        var source = package.Project; bool copied; JsonObject project; Dictionary<string, string> items;
        await gate.WaitAsync(); try { copied = State.Records.Any(r => r.Id == source.S("id")) || projects.ContainsKey(source.S("id")); } finally { gate.Release(); }
        if (copied) { project = Planner.Duplicate(source); items = source.Entries().Zip(project.Entries()).ToDictionary(x => x.First.Item.S("id"), x => x.Second.Item.S("id")); }
        else { project = source.Copy(); items = project.Entries().ToDictionary(e => e.Item.S("id"), e => e.Item.S("id")); }
        string pid = project.S("id"), name = SafeName(project.S("name")) + "-" + pid[..Math.Min(8, pid.Length)];
        var target = Path.Combine(projectRoot, name + ".trip");
        for (int n = 1; File.Exists(target); n++) target = Path.Combine(projectRoot, name + "-" + n + ".trip");
        int attached = 0, history = 0;
        if (!copied) { var entries = package.History(); await Local.History.Import(pid, entries); history = entries.Count; }
        foreach (var group in package.Manifest.Attachments.Where(a => items.ContainsKey(a.ItemId)).GroupBy(a => items[a.ItemId]))
        {
            var files = new List<Attachment>();
            foreach (var a in group.Take(BookingInfo.MaxAttachments))
            {
                await using var stream = package.OpenAttachment(a); if (stream == null) continue;
                files.Add(await Local.Import(pid, stream, a.Name) with { Added = a.Added });
            }
            if (files.Count > 0) { await Local.SaveAttachments(pid, group.Key, files); attached += files.Count; }
        }
        await Save(project, saveAs: target);
        await gate.WaitAsync(); try { State.ActiveId = pid; await Persist(); } finally { gate.Release(); }
        return new(project.Copy(), attached, history, copied);
    }
    public async Task Save(JsonObject project, string? folderId = null, string? saveAs = null, bool overwriteConfirmed = false)
    {
        var snapshot = project.Copy(); var raw = Contract.Write(snapshot); await gate.WaitAsync(); try
        {
            Contract.Require(!blocked, "工作区损坏，不能自动保存。"); var id = snapshot.S("id"); var old = State.Records.Find(r => r.Id == id); var target = saveAs != null ? Path.GetFullPath(saveAs) : old?.Path ?? Path.Combine(projectRoot, SafeName(snapshot.S("name")) + "-" + id[..Math.Min(8, id.Length)] + ".trip");
            Contract.Require(!State.Records.Any(r => r.Id != id && string.Equals(r.Path, target, StringComparison.OrdinalIgnoreCase)), "此文件属于另一个已打开的项目，请选择其他位置。");
            if (saveAs == null && old != null)
            {
                Contract.Require(File.Exists(target), "项目文件已移动或删除，请另存项目。"); Contract.Require(fingerprints.TryGetValue(id, out var hash) && Hash(await File.ReadAllBytesAsync(target)) == hash, "项目文件已被外部修改，请重新打开或另存项目。");
            }
            else if (File.Exists(target)) Contract.Require(overwriteConfirmed, "目标文件已存在，需要确认覆盖。");
            await AtomicWrite(target, raw); if (!sessionOwnsProjects) projects[id] = snapshot; fingerprints[id] = Hash(Encoding.UTF8.GetBytes(raw)); State.Records.RemoveAll(r => r.Id == id); State.Records.Add(new(id, target, old?.FolderId ?? folderId)); State.ActiveId ??= id; await Persist(); await Remember(snapshot, raw, "auto");
        }
        finally { gate.Release(); }
    }
    public async Task Delete(string id, Action<string>? recycle = null)
    {
        await gate.WaitAsync(); try { var r = State.Records.First(x => x.Id == id); if (File.Exists(r.Path)) { if (recycle != null) recycle(r.Path); else FileSystem.DeleteFile(r.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); } State.Records.Remove(r); projects.Remove(id); fingerprints.Remove(id); if (State.ActiveId == id) State.ActiveId = State.Records.FirstOrDefault()?.Id; await Persist(); } finally { gate.Release(); }
        await Local.DeleteProject(id);
    }
    public static string SafeName(string s) { foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_'); s = s.TrimEnd(' ', '.'); return string.IsNullOrWhiteSpace(s) ? "旅行项目" : s[..Math.Min(70, s.Length)]; }
}
