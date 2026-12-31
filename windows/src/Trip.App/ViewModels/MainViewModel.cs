using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json.Nodes;

using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Trip.App.Services;
using Trip.Core;
using Trip.Storage;

namespace Trip.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    readonly WorkspaceStore store; readonly Dialogs dialogs;
    readonly Dictionary<string, EditSession> sessions = [];
    readonly Dictionary<string, JsonObject> pending = [];
    readonly SemaphoreSlim saveGate = new(1, 1);
    CancellationTokenSource? debounce;
    EditSession? session;
    string activeDay = "", selectedItem = "", view = "itinerary", status = "就绪", notice = "", filterType = "", filterStatus = "";
    bool sidebar = true, loading;
    public JsonObject? Project => session?.Project;
    public string Title => Project?.S("name") ?? "旅行规划";
    public string Description => Project?.S("description") ?? "离线规划 · 本地保存";
    public string ProjectNotes => Project?.S("notes") ?? "";
    public bool HasProject => Project != null;
    public bool HasDay => Day != null; public bool CanPreviousDay => Days.Count > 0 && Days[0].Id != activeDay; public bool CanNextDay => Days.Count > 0 && Days[^1].Id != activeDay;
    public JsonObject? Day => Project?.A("days").Objects().FirstOrDefault(d => d.S("id") == activeDay);
    public string DayTitle => Day?.S("city") ?? "开始规划行程";
    public string DayCaption => Day == null ? "先添加行程日，再安排活动与交通" : $"DAY {Planner.DayNumber(Project!, Day)} · {Day.S("date")}";
    public string DayNotes => Day?.S("notes") ?? "";
    public bool BudgetEnabled => Project?.Features().B("budget") ?? false;
    public bool CanUndo => Book is null ? session?.CanUndo ?? false : Book.Last!=null&&!Book.Redo; public bool CanRedo => Book?.Redo ?? session?.CanRedo ?? false;
    bool budgetDirty = true;
    public string View
    {
        get => view;
        set
        {
            if (value == "budget" && budgetDirty) RefreshBudget();
            SetProperty(ref view, value);
        }
    }
    string saveStatusText = "已保存";
    public string SaveStatusText { get => saveStatusText; private set => SetProperty(ref saveStatusText, value); }
    public string Status
    {
        get => status;
        set
        {
            SetProperty(ref status, value);
            if (value == "已保存") SaveStatusText = value;
            else if (value.StartsWith("保存失败")) SaveStatusText = "保存失败 · 请重试保存";
        }
    }
    public string Notice { get => notice; set { if (!SetProperty(ref notice, value)) OnPropertyChanged(); } }
    public bool SidebarVisible { get => sidebar; set => SetProperty(ref sidebar, value); }
    // ListView pushes null when the selected row disappears; keep "" as the only "no selection" value.
    public string SelectedItem { get => selectedItem; set => SetProperty(ref selectedItem, value ?? ""); }
    DayLink? selectedDay; public DayLink? SelectedDay { get => selectedDay; set { if (SetProperty(ref selectedDay, value) && value != null && !loading) { activeDay = value.Id; RefreshContent(refreshSummaries: false); } } }
    public string FilterType { get => filterType; set { if (SetProperty(ref filterType, value ?? "")) RefreshBookings(); } }
    public string FilterStatus { get => filterStatus; set { if (SetProperty(ref filterStatus, value ?? "")) RefreshBookings(); } }
    public IReadOnlyList<Choice> TypeFilters { get; } = new[] { new Choice("", "全部类别") }.Concat(Contract.Types.Select(x => new Choice(x.Key, x.Value))).ToList();
    public IReadOnlyList<Choice> StatusFilters { get; } = [new("", "全部状态"), new("pending", "待预订"), new("booked", "已预订")];
    public ObservableCollection<ProjectLink> Projects { get; } = [];
    public IReadOnlyList<string> BookingPlatforms => Cloud?.Docs.GetValueOrDefault(CloudLibrary.Platforms)?["value"]?["platforms"]?.AsArray().Select(x=>x!.GetValue<string>()).ToArray() ?? (IReadOnlyList<string>)store.State.BookingPlatforms;
    public async Task SaveBookingPlatforms(string text)
    {
        var names = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        Contract.Require(names.All(name => name.Length <= 200), "每个平台名称最多 200 字。");
        if(Cloud!=null){await Cloud.Edit(CloudLibrary.Platforms,J.Obj(new{format="trip-planner.booking-platforms",version=1,platforms=names}));return;}
        var previous = store.State.BookingPlatforms;
        store.State.BookingPlatforms = names;
        try { await store.PersistWorkspace(); }
        catch { store.State.BookingPlatforms = previous; throw; }
    }
    public string Theme => store.State.Theme;
    public TimeSpan LightAt => TimeSpan.FromMinutes(store.State.LightAt);
    public TimeSpan DarkAt => TimeSpan.FromMinutes(store.State.DarkAt);
    string? appliedTheme;
    public void RefreshTheme()
    {
        var now = DateTime.Now.TimeOfDay;
        var theme = Theme == "Scheduled"
            ? (LightAt < DarkAt ? now >= LightAt && now < DarkAt : now >= LightAt || now < DarkAt) ? "Light" : "Dark"
            : Theme;
        if (appliedTheme == theme) return;
        ThemeService.Apply(theme);
        appliedTheme = theme;
    }
    public async Task SetTheme(string theme)
    {
        Contract.Require(theme is "System" or "Light" or "Dark" or "Scheduled");
        store.State.Theme = theme;
        RefreshTheme();
        OnPropertyChanged(nameof(Theme));
        await PersistUi();
    }
    public async Task SetThemeTimes(TimeSpan light, TimeSpan dark)
    {
        Contract.Require(light != dark, "浅色与深色的切换时间须不同。");
        var previous = (store.State.LightAt, store.State.DarkAt);
        store.State.LightAt = (int)light.TotalMinutes;
        store.State.DarkAt = (int)dark.TotalMinutes;
        try { await store.PersistWorkspace(); }
        catch
        {
            (store.State.LightAt, store.State.DarkAt) = previous;
            throw;
        }
        RefreshTheme();
    }
    public ObservableCollection<FolderGroup> Groups { get; } = [];
    public ObservableCollection<DayLink> Days { get; } = [];
    public ObservableCollection<ItemRow> Items { get; } = [];
    public ObservableCollection<BookingRow> Bookings { get; } = [];
    public ObservableCollection<BudgetGroup> Categories { get; } = [];
    public ObservableCollection<BudgetGroup> DailyCosts { get; } = [];
    public ObservableCollection<BudgetCategory> BudgetDetails { get; } = [];
    public ObservableCollection<CostRow> CostRows { get; } = [];
    public string BudgetLimit { get; private set; } = ""; public string BudgetTotal { get; private set; } = ""; public string BudgetRemaining { get; private set; } = ""; public string CurrencyTotals { get; private set; } = ""; public string RateWarning { get; private set; } = "";
    public ICommand ActionCommand { get; }
    public RateClient Rates { get; set; } = new();
    internal WorkspaceStore Store => store;
    // Raised for the native window: scroll to a module found by search, and open version history.
    public event Action<string>? FocusItemRequested;
    public MainViewModel(WorkspaceStore store, Dialogs dialogs) { this.store = store; this.dialogs = dialogs; ActionCommand = new AsyncRelayCommand<string>(Execute); }
    public async Task Initialize(string? path)
    {
        try
        {
            var (loaded, notices) = await Task.Run(async () =>
            {
                var messages = await store.Load();
                var prepared = new Dictionary<string, EditSession>();
                foreach (var loadedProject in store.TakeLoadedProjects())
                {
                    var project = await MoveLegacyBookings(loadedProject, messages);
                    var id = project.S("id");
                    var state = new EditSession(project);
                    if (path != null || id != store.State.ActiveId) state.Suspend();
                    prepared.Add(id, state);
                }
                return (prepared, messages);
            });
            foreach (var (id, state) in loaded) sessions[id] = state;
            SidebarVisible = !store.State.SidebarCollapsed;
            RefreshTheme();
            OnPropertyChanged(nameof(Theme));
            if (path != null) await OpenPath(path);
            else SelectProject(store.State.ActiveId ?? sessions.Keys.FirstOrDefault());
            Notice = string.Join("\n", notices);
        }
        catch (Exception error) { Notice = error.Message; Refresh(); }
    }
    void SelectProject(string? id)
    {
        CloudPath=null; Book=null;appliedCloudValue=null;
        var next = id != null ? sessions.GetValueOrDefault(id) : null;
        if (!ReferenceEquals(session, next)) session?.Suspend();
        session = next;
        session?.Activate();
        activeDay = Project?.A("days").FirstOrDefault()?.S("id") ?? "";
        selectedItem = "";
        view = "itinerary";
        store.State.ActiveId = id;
        Refresh();
    }
    // Booking text that the previous version kept locally moves into the project file (.trip v5).
    async Task<JsonObject> MoveLegacyBookings(JsonObject project, List<string> notices)
    {
        var legacy = store.Local.LegacyBookings(project.S("id")); if (legacy.Count == 0) return project;
        var p = project.Copy();
        static string Fit(string value, int max) => value.Length <= max ? value : value[..max];
        foreach (var (_, b) in p.Entries())
            if (legacy.TryGetValue(b.S("id"), out var old) && b["bookingInfo"] is JsonObject info && BookingInfo.Keys.All(k => info.S(k) == ""))
            {
                info["provider"] = Fit(old.Provider, 200); info["contact"] = Fit(old.Contact, 200);
                info["deadline"] = Fit(old.Deadline ?? "", 1000);
            }
        try { Contract.Validate(p); await store.Save(p); await store.Local.ClearLegacyBookings(p.S("id")); return p; }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { notices.Add(e.Message); return project; }
    }
    public async Task OpenPath(string path)
    {
        await Flush();
        var p = await store.Open(path); sessions[p.S("id")] = new(p); SelectProject(p.S("id")); Notice = "";
    }
    void Refresh()
    {
        loading = true;
        // Every edit calls Refresh; rebuild the sidebar and day strip only when their rows actually change,
        // so ordinary edits do not recreate (and re-template) every sidebar container.
        var links = store.State.Records.Select(r =>
        {
            bool exists = sessions.TryGetValue(r.Id, out var state);
            return new ProjectLink(r.Id, exists ? state!.Name : Path.GetFileNameWithoutExtension(r.Path) + "（无法读取）", !IsCloud && Project?.S("id") == r.Id, !exists);
        }).ToList();
        if (Groups.Count == 0 || Projects.Count != links.Count ||
            Projects.Where((row, i) => row.Id != links[i].Id || row.Name != links[i].Name || row.Missing != links[i].Missing).Any())
        {
            Groups.Clear(); Projects.Clear(); var flat = new FolderGroup { Name = "项目" };
            foreach (var link in links) { Projects.Add(link); flat.Projects.Add(link); }
            Groups.Add(flat);
        }
        else
            for (int i = 0; i < links.Count; i++) Projects[i].Active = links[i].Active;
        var days = Project?.A("days").Objects().Select(d => new DayLink(d.S("id"), d.S("date"), d.S("city"), $"DAY {Planner.DayNumber(Project, d)} · {d.S("date")[5..]}")).ToList() ?? [];
        for (int i = 0; i < days.Count; i++)
        {
            if (i < Days.Count) Days[i].Update(days[i]);
            else Days.Add(days[i]);
        }
        while (Days.Count > days.Count) Days.RemoveAt(Days.Count - 1);
        if (!Days.Any(d => d.Id == activeDay)) activeDay = Days.FirstOrDefault()?.Id ?? ""; SelectedDay = Days.FirstOrDefault(d => d.Id == activeDay); loading = false; if (!BudgetEnabled && view == "budget") view = "itinerary";
        foreach (var name in new[] { nameof(Title), nameof(Description), nameof(HasProject), nameof(ProjectNotes), nameof(BudgetEnabled), nameof(CanUndo), nameof(CanRedo), nameof(View) }) OnPropertyChanged(name); RefreshContent();
    }
    void RefreshContent(bool refreshSummaries = true)
    {
        foreach (var day in Days) day.Active = day.Id == activeDay;
        // Resolve the day once; Day is a linear search and was evaluated once per module.
        var current = Day; int count = current?.A("items").Count ?? 0;
        var nextItems = new List<ItemRow>(count); if (current != null) foreach (var (b, i) in current.A("items").Objects().Select((b, i) => (b, i)))
            {
                var id = b.S("id"); var facts = ModulePresentation.Facts(Project!, b); var booking = BookingSummary(b);
                if (booking != "") { int at = facts.FindIndex(x => x.Label is "金额" or "备注"); facts.Insert(at < 0 ? facts.Count : at, new("预订", booking)); }
                var row = new ItemRow { ContentKey = b.ToJsonString() + "|" + booking + "|" + Project!.Features().B("multiPeople"), Id = id, Kind = b.S("type"), Title = Planner.Title(b), Type = Contract.Types[b.S("type")], Time = Planner.Schedule(b).Replace(" — ", "\n"), Facts = facts, Legs = ModulePresentation.Legs(Project!, b), Details = Planner.Details(Project!, b), Booking = b.S("booking") is "pending" or "booked" ? Contract.Bookings[b.S("booking")] : "", CanUp = i > 0, CanDown = i < count - 1 };
                if (b.S("type") == "checklist") foreach (var (c, index) in b.A("checks").Objects().Select((c, i) => (c, i))) { var check = new CheckRow(c.S("text")) { Done = c.B("done"), Change = v => SetCheck(id, index, v) }; row.Checks.Add(check); }
                nextItems.Add(row);
            }
        // Preserve existing containers during reorder; avoid clearing the list and replaying every animation.
        var nextIds = nextItems.Select(n => n.Id).ToHashSet();
        foreach (var old in Items.Where(x => !nextIds.Contains(x.Id)).ToList()) Items.Remove(old);
        for (int i = 0; i < nextItems.Count; i++)
        {
            var row = nextItems[i]; int index = IndexOf(row.Id, i);
            if (index < 0) Items.Insert(i, row);
            else { if (index != i) Items.Move(index, i); if (Items[i].ContentKey != row.ContentKey || Items[i].Details != row.Details) Items[i].Update(row); else { Items[i].CanUp = row.CanUp; Items[i].CanDown = row.CanDown; } }
        }
        foreach (var n in new[] { nameof(CanPreviousDay), nameof(CanNextDay), nameof(HasDay), nameof(DayTitle), nameof(DayCaption), nameof(DayNotes) }) OnPropertyChanged(n);
        // Selecting a day changes only its timeline. Project-wide summaries are
        // recalculated after mutations, imports or switching projects instead.
        if (refreshSummaries)
        {
            RefreshBookings();
            if (view == "budget") RefreshBudget();
            else if (!budgetDirty)
            {
                ClearBudgetRows();
                budgetDirty = true;
            }
        }
    }
    // Rows before i are already in final order, so the match can only be at i or later.
    int IndexOf(string id, int from) { for (int k = from; k < Items.Count; k++) if (Items[k].Id == id) return k; return -1; }
    void RefreshBookings() { Bookings.Clear(); if (Project == null) return; foreach (var (d, b) in Project.Entries().Where(x => x.Item.S("booking") is "pending" or "booked").Where(x => (filterType == "" || x.Item.S("type") == filterType) && (filterStatus == "" || x.Item.S("booking") == filterStatus))) Bookings.Add(new(b.S("id"), d.S("id"), d.S("date"), Contract.Types[b.S("type")], Planner.Title(b), Contract.Bookings[b.S("booking")], BookingSummary(b))); }
    string BookingSummary(JsonObject b) => Project != null && Contract.HasBooking(b) ? BookingInfo.Summary(b, DateOnly.FromDateTime(DateTime.Today)) : "";
    void ClearBudgetRows()
    {
        Categories.Clear(); DailyCosts.Clear(); CostRows.Clear(); BudgetDetails.Clear();
    }
    void RefreshBudget()
    {
        budgetDirty = false; ClearBudgetRows(); if (Project == null) return; var p = Project; var rows = Planner.Rows(p); foreach (var r in rows) CostRows.Add(r); var sum = Planner.Sum(p, rows); string Money(decimal? n) => n.HasValue ? $"¥ {n:N2}" : "汇率待填写"; BudgetTotal = Money(sum.Total); BudgetLimit = p.Money()["budget"] == null ? "未设置" : Money(p.Money().N("budget")); BudgetRemaining = p.Money()["budget"] == null || sum.Total == null ? "—" : Money(p.Money().N("budget") - sum.Total); CurrencyTotals = string.Join("     ", sum.Currencies.Select(x => $"{x.Key} {x.Value:N2}")); RateWarning = sum.Missing.Length == 0 ? "" : "缺少 " + string.Join("、", sum.Missing) + " 兑人民币汇率，合计与图表待填写。";
        // Same hue per category as the timeline cards (activity, transport, stay, meal, note, checklist).
        var byCategory = rows.ToLookup(r => r.Category);
        var byDate = rows.ToLookup(r => r.Date);
        string[] colors = ["#5E9A6E", "#3A78BE", "#8C72B3", "#C0924A", "#7489A6", "#4F978A"]; int i = 0; foreach (var c in Contract.Types.Values) { var t = Planner.Sum(p, byCategory[c]); Categories.Add(new(c, t.Total, string.Join("\n", t.Currencies.Select(x => $"{x.Key} {x.Value:N2}")), colors[i++])); }
        foreach (var d in p.A("days").Objects()) { var t = Planner.Sum(p, byDate[d.S("date")]); DailyCosts.Add(new(d.S("date") + " · " + d.S("city"), t.Total, string.Join("\n", t.Currencies.Select(x => $"{x.Key} {x.Value:N2}")), "#3A78BE")); }
        foreach (var category in byCategory)
        {
            string Rmb(decimal? amount) => amount.HasValue ? $"RMB {amount:N2}" : "汇率待填写";
            BudgetDetails.Add(new(category.Key,
                category.Select(r => new BudgetDetail(r.Date, r.Name, Rmb(Planner.Sum(p, new[] { r }).Total), $"{r.Currency} {r.Amount:N2}")).ToList()));
        }
        foreach (var n in new[] { nameof(BudgetTotal), nameof(BudgetLimit), nameof(BudgetRemaining), nameof(CurrencyTotals), nameof(RateWarning) }) OnPropertyChanged(n);
    }
    static (JsonObject Day, JsonObject Item) FindEntry(JsonObject p, string id) { foreach (var entry in p.Entries()) if (entry.Item.S("id") == id) return entry; throw new InvalidDataException("找不到该模块，可能已被删除。"); }
    static JsonObject FindItem(JsonObject p, string id) => FindEntry(p, id).Item;
    void Mutate(Action<JsonObject> change, Action? afterApply = null)
    {
        CheckWritable();
        bool changed = session!.Apply(change);
        afterApply?.Invoke();
        if (changed) Changed();
        else if (afterApply != null) Refresh();
    }
    void SetCheck(string id, int index, bool value)
    {
        try
        {
            if(Book!=null){_ = SharedShortcut("check",id,null,index,value);return;}
            CheckWritable();
            if (!session!.Apply(p => FindItem(p, id).A("checks")[index]!["done"] = value)) return;
            if(CloudPath!=null){Changed();return;}
            var project = Project!; pending[project.S("id")] = project.Copy(); Status = "未保存 · 正在准备保存";
            RefreshContent(refreshSummaries: false);
            OnPropertyChanged(nameof(Project));
            OnPropertyChanged(nameof(CanUndo)); OnPropertyChanged(nameof(CanRedo)); ScheduleSave();
        }
        catch (Exception e) { Notice = e.Message; RefreshContent(refreshSummaries: false); }
    }
    void Changed() {
        if(CloudPath!=null){SaveCloud();Refresh();return;}
        pending[Project!.S("id")] = Project!.Copy(); Status = "未保存 · 正在准备保存"; Refresh(); ScheduleSave(); }
    void ScheduleSave() { debounce?.Cancel(); debounce = new(); var token = debounce.Token; _ = DebounceSave(token); }
    async Task DebounceSave(CancellationToken token) { try { await Task.Delay(300, token); await Flush(); } catch (OperationCanceledException) { } catch (Exception e) { Notice = e.Message; } }
    public async Task Flush()
    {
        await cloudWrite;
        debounce?.Cancel();
        await saveGate.WaitAsync();
        try
        {
            using var timer = new CancellationTokenSource();
            var slow = pending.Count > 0 ? Task.Delay(1000, timer.Token) : Task.CompletedTask;
            try
            {
                while (pending.Count > 0)
                {
                    var pair = pending.First();
                    Status = "正在保存…";
                    var write = store.Save(pair.Value);
                    if (await Task.WhenAny(write, slow) == slow && !write.IsCompleted && !SaveStatusText.StartsWith("保存失败"))
                        SaveStatusText = Status;
                    await write;
                    if (pending.TryGetValue(pair.Key, out var current) && ReferenceEquals(current, pair.Value))
                        pending.Remove(pair.Key);
                }
                if(!IsCloud)Status = "已保存";
            }
            catch { Status = "保存失败 · 修改尚未保存"; throw; }
            finally { timer.Cancel(); }
        }
        finally { saveGate.Release(); }
    }
    async Task PersistUi() { try { await store.PersistWorkspace(); } catch (Exception e) { Notice = e.Message; } }
    async Task SaveAs(string? id = null)
    {
        var p = id != null ? sessions[id].Project : Project; if (p == null) return; debounce?.Cancel(); var file = await dialogs.SaveFile(WorkspaceStore.SafeName(p.S("name"))); if (file == null) { if (pending.Count > 0) ScheduleSave(); return; }
        var projectId = p.S("id");
        await saveGate.WaitAsync();
        try
        {
            var pendingAtStart = pending.GetValueOrDefault(projectId);
            var snapshot = pendingAtStart ?? sessions[projectId].Project;
            await store.Save(snapshot, saveAs: file, overwriteConfirmed: true);
            if (pendingAtStart != null && ReferenceEquals(pending.GetValueOrDefault(projectId), pendingAtStart))
                pending.Remove(projectId);
            if (pending.Count == 0) Status = "已保存";
            Notice = "";
            Refresh();
        }
        finally
        {
            saveGate.Release();
            if (pending.Count > 0) ScheduleSave();
        }
    }
    void EditItem(string id) { if(Book!=null){_ = Execute("item-edit|"+id);return;} var entry = FindEntry(Project!, id); dialogs.Show(Forms.Item(Project!, entry.Item.Copy(), entry.Day.S("id"), SaveItem, new BookingDraft { Platforms = BookingPlatforms })); }
    static void ReplaceWith(JsonObject target, JsonObject source) { foreach (var key in target.Select(x => x.Key).ToList()) target.Remove(key); foreach (var prop in source) target[prop.Key] = prop.Value?.DeepClone(); }

    readonly Dictionary<SearchHit,(CloudLibrary Library,string? Path,SharedBook? Book)> cloudHits=new(ReferenceEqualityComparer.Instance);
    public List<SearchHit> Search(string query)
    {
        cloudHits.Clear();
        var result=ProjectSearch.Find(sessions.Values.Select(s=>s.Project),query,Project?.S("id"));
        if(Cloud is not {} lib)return result;
        void Add(JsonObject project,string? path,SharedBook? book)
        {
            foreach(var hit in ProjectSearch.Find([project],query)){
                var tagged=hit with{Context=(book==null?"云端 · ":"共享 · ")+hit.Context};
                cloudHits[tagged]=(lib,path,book);result.Add(tagged);
            }
        }
        foreach(var (key,row) in lib.Docs)
            if(key.StartsWith("trip/")&&row["value"] is JsonObject p&&row.L("recycled")==0&&!lib.Shared(key))Add(p,key,null);
        foreach(var book in lib.Books.Values)if(book.Project!=null)Add(book.Project,null,book);
        return result.OrderByDescending(hit=>hit.Score).Take(40).ToList();
    }
    public async Task Navigate(SearchHit hit)
    {
        try
        {
            if(cloudHits.TryGetValue(hit,out var target)){
                await Flush();
                Contract.Require(Cloud==target.Library&&target.Book?.Active!=false,"该行程已不可用");
                if(target.Book!=null)await target.Book.Refresh();
                OpenCloud(target.Path,target.Book);
            }
            else if (IsCloud || Project?.S("id") != hit.ProjectId) { await Flush(); Contract.Require(sessions.ContainsKey(hit.ProjectId), "此项目已无法读取。"); SelectProject(hit.ProjectId); await PersistUi(); }
            if (hit.DayId != "" && Project!.A("days").Objects().Any(d => d.S("id") == hit.DayId)) activeDay = hit.DayId;
            View = "itinerary"; Refresh(); selectedItem = hit.ItemId; OnPropertyChanged(nameof(SelectedItem));
            if (hit.ItemId != "") FocusItemRequested?.Invoke(hit.ItemId);
        }
        catch (Exception e) { Notice = e.Message; }
    }

    // Version history of the current project (local snapshots, see ProjectHistory).
    string CurrentId => IsCloud ? throw new InvalidOperationException("版本历史仅适用于本地行程") : Project?.S("id") ?? throw new InvalidOperationException("没有打开的项目。");
    public Task<List<HistoryEntry>> HistoryEntries() => store.Local.History.List(CurrentId);
    public Task<JsonObject> HistoryVersion(HistoryEntry entry) => store.Local.History.Read(CurrentId, entry.Id);
    public async Task SaveVersion(string label) { await Flush(); await store.Local.History.Record(Project!, Contract.Write(Project!), "named", label.Trim() == "" ? "手动保存" : label); }
    public Task RenameVersion(HistoryEntry entry, string label) => store.Local.History.Rename(CurrentId, entry.Id, label);
    public Task DeleteVersion(HistoryEntry entry) => store.Local.History.Delete(CurrentId, entry.Id);
    public async Task RestoreVersion(HistoryEntry entry)
    {
        var version = await HistoryVersion(entry); Contract.Require(version.S("id") == CurrentId, "该版本不属于当前项目。");
        // Keep the state being replaced as its own entry so it is never merged away by the next save.
        await Flush(); await store.Local.History.Record(Project!, Contract.Write(Project!), "restore");
        Mutate(current => ReplaceWith(current, version));
        Notice = $"已恢复到 {entry.Time.ToLocalTime():M月d日 HH:mm} 的版本，可按 Ctrl+Z 撤销";
    }
    public async Task CopyVersion(HistoryEntry entry)
    {
        var version = await HistoryVersion(entry); var copy = Planner.Duplicate(version);
        copy["name"] = version.S("name")[..Math.Min(180, version.S("name").Length)] + $"（{entry.Time.ToLocalTime():M月d日 HH:mm} 版本）";
        await Flush(); await store.Save(copy, store.State.Records.FirstOrDefault(r => r.Id == CurrentId)?.FolderId); sessions[copy.S("id")] = new(copy); SelectProject(copy.S("id")); Notice = "已将该版本另存为新项目";
    }

    // Shows a module on its day, selected and scrolled into view, optionally opening its editor.
    public void GoToModule(string dayId, string itemId, bool edit)
    {
        View = "itinerary"; activeDay = dayId; Refresh();
        // After Refresh: rebuilding the day's list pushes an empty selection back through the binding.
        selectedItem = itemId; OnPropertyChanged(nameof(SelectedItem));
        FocusItemRequested?.Invoke(itemId);
        if (edit) EditItem(itemId);
    }
    // Plain .trip copy for the web version; the project keeps its own file.
    async Task ExportTrip()
    {
        await Flush(); var p = Project!.Copy();
        var path = await dialogs.SaveFile(WorkspaceStore.SafeName(p.S("name")), "trip"); if (path == null) return;
        var own = store.State.Records.FirstOrDefault(r => r.Id == p.S("id"))?.Path;
        if (own != null && string.Equals(Path.GetFullPath(path), own, StringComparison.OrdinalIgnoreCase)) { Notice = "这是项目当前使用的文件，已是最新内容"; return; }
        await WorkspaceStore.AtomicWrite(path, Contract.Write(p)); Notice = "已导出 .trip 文件，可在网页版打开";
    }

    async Task ExportCalendar(JsonObject p, CalendarOptions options)
    {
        try
        {
            var calendar = CalendarExport.Write(p, options, DateTime.UtcNow);
            Contract.Require(calendar.Events > 0, "没有可导出的日程：请先添加模块并设置具体时间。");
            var path = await dialogs.SaveFile(WorkspaceStore.SafeName(p.S("name")), "ics"); if (path == null) return;
            await File.WriteAllTextAsync(path, calendar.Text, new UTF8Encoding(false));
            Notice = $"已导出 {calendar.Events} 个日历事件，可导入 Outlook、Google 或 Apple 日历";
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { Notice = e.Message; dialogs.Error(e.Message); }
    }
    Task SaveItem(JsonObject b, string targetId)
    {
        Mutate(p => { var target = p.A("days").Objects().First(d => d.S("id") == targetId); var existing = p.Entries().FirstOrDefault(x => x.Item.S("id") == b.S("id")); int index = existing.Item == null ? -1 : existing.Day.A("items").IndexOf(existing.Item); existing.Day?.A("items").Remove(existing.Item); if (existing.Day == target && index >= 0) target.A("items").Insert(index, b.DeepClone()); else target.A("items").Add(b.DeepClone()); }, () => { activeDay = targetId; selectedItem = b.S("id"); }); return Task.CompletedTask;
    }
    public void Reorder(string id, string? before)
    {
        if (id == before) return;
        if(Book!=null){_=SharedShortcut("move",id,before);return;}
        try
        {
            CheckWritable();
            int destination = -1;
            session!.Apply(p =>
            {
                var (day, item) = FindEntry(p, id);
                var items = day.A("items");
                items.Remove(item);
                var target = items.Objects().FirstOrDefault(x => x.S("id") == before);
                int next = target == null ? items.Count : items.IndexOf(target);
                items.Insert(next, item);
                if (day.S("id") == activeDay) destination = next;
            });
            // Publish the dragged row's single move before refreshing its button states.
            // Moving each intervening row separately lets a virtualized list re-anchor repeatedly.
            int source = IndexOf(id, 0);
            if (source >= 0 && destination >= 0)
            {
                if (source == destination) return;
                Items.Move(source, destination);
            }
            Changed();
        }
        catch (Exception error) { Notice = error.Message; Refresh(); }
    }
    public async Task Execute(string? raw)
    {
        try
        {
            var parts = (raw ?? "").Split('|', 2); var action = parts[0]; var arg = parts.Length > 1 ? parts[1] : selectedItem ?? "";
            if(Book!=null && await HandleShared(action,arg)) return;
            if(CloudPath!=null&&action is "undo" or "redo")CheckWritable();
            if(IsCloud && action=="reload")return;
            if(IsCloud && action=="save-as"){await ExportTrip();return;}
            switch (action)
            {
                case "new": dialogs.Show(Forms.Project(Planner.Create(""), async p => { Contract.Validate(p); await store.Save(p); sessions[p.S("id")] = new(p); SelectProject(p.S("id")); }, true)); break;
                case "open": var file = await dialogs.OpenFile(); if (file != null) await OpenPath(file); break;
                case "project": await Flush(); Contract.Require(sessions.ContainsKey(arg), "此项目无法读取，可重新打开原文件或从工作区移除。"); SelectProject(arg); await PersistUi(); break;
                case "budget-settings":
                case "settings":
                    if (Project != null)
                    {
                        var pid = Project.S("id"); RateQuote? fetched = null; var last = IsCloud?null:store.Local.Rates(pid);
                        var updater = new RateUpdater(async codes => fetched = await Rates.Fetch(codes), last == null ? "" : $"{last.Date} · {last.Source}");
                        dialogs.Show(Forms.Project(Project.Copy(), async p => { Mutate(current => ReplaceWith(current, p)); if (!IsCloud && fetched != null) await store.Local.SaveRates(pid, new(fetched.Source, fetched.Date, DateTime.UtcNow)); }, false, updater, budgetOnly: action == "budget-settings"));
                    }
                    break;
                case "save": await Flush(); Notice = "项目已保存"; break;
                case "save-as": await SaveAs(); break;
                case "reload": if (Project != null && await dialogs.Confirm("重新打开", "重新读取磁盘文件将放弃当前未保存修改，是否继续？")) { var id = Project.S("id"); debounce?.Cancel(); await saveGate.WaitAsync(); try { pending.Remove(id); var p = await store.Open(store.State.Records.First(r => r.Id == id).Path); sessions[id] = new(p); SelectProject(id); Status = "已保存"; Notice = ""; } finally { saveGate.Release(); } } break;
                case "sidebar": SidebarVisible = !SidebarVisible; store.State.SidebarCollapsed = !SidebarVisible; await PersistUi(); break;
                case "theme": await SetTheme(Theme switch { "System" => "Light", "Light" => "Dark", _ => "System" }); Notice = "主题：" + store.State.Theme; break;
                case "project-copy": await Flush(); var copy = Planner.Duplicate(sessions[arg].Project); await store.Save(copy, store.State.Records.First(r => r.Id == arg).FolderId);
                    // Duplicate keeps module order, so ids pair up by position.
                    sessions[copy.S("id")] = new(copy); SelectProject(copy.S("id")); break;
                case "project-save-as": await SaveAs(arg); break;
                case "project-delete": if (await dialogs.Confirm("删除项目", "项目文件将移入系统回收站，是否继续？")) { await Flush(); await store.Delete(arg); sessions.Remove(arg); if (Project?.S("id") == arg) SelectProject(store.State.ActiveId); else Refresh(); } break;
                case "tab": View = arg; break;
                // An empty history must not mark the project dirty or rewrite its file.
                case "undo": if (CanUndo) { session!.History(true); Changed(); } break;
                case "redo": if (CanRedo) { session!.History(false); Changed(); } break;
                case "day-new": if (Project != null) { var date = Project.A("days").Count == 0 ? DateOnly.FromDateTime(DateTime.Today) : J.Date(Project.A("days").Last()!.S("date")).AddDays(1); var d = Planner.Day(date.ToString("yyyy-MM-dd"), ""); dialogs.Show(Forms.Day(d, x => { Mutate(p => p.A("days").Add(x.DeepClone()), () => activeDay = x.S("id")); return Task.CompletedTask; }, "新增行程日")); } break;
                case "day-edit": if (Day != null) dialogs.Show(Forms.Day(Day.Copy(), x => { Mutate(p => { var ds = p.A("days"); var old = ds.Objects().First(d => d.S("id") == x.S("id")); ds[ds.IndexOf(old)] = x.DeepClone(); }); return Task.CompletedTask; }, "编辑行程日")); break;
                case "day-delete": if (Day != null && await dialogs.Confirm("删除行程日", $"删除 {Day.S("date")} · {Day.S("city")} 及当天全部安排？有关联交通时将拒绝删除。")) Mutate(p => { var ds = p.A("days"); ds.Remove(ds.Objects().First(d => d.S("id") == activeDay)); }); break;
                case "previous": case "next": var index = Days.ToList().FindIndex(d => d.Id == activeDay) + (action == "next" ? 1 : -1); if (index >= 0 && index < Days.Count) SelectedDay = Days[index]; break;
                case "item-new": if (Day == null) { await Execute("day-new"); break; } dialogs.Show(Forms.Choose("添加行程模块", "模块类型", Contract.Types.Select(x => new Choice(x.Key, x.Value)).ToList(), "activity", type => { var item = Planner.Item(type, Project!, activeDay); dialogs.Defer(() => dialogs.Show(Forms.Item(Project!, item, activeDay, SaveItem, new BookingDraft { Platforms = BookingPlatforms }))); return Task.CompletedTask; })); break;
                case "item-edit": if (arg != "") EditItem(arg); break;
                case "up": case "down": if (arg != "") Mutate(p => { var entries = FindEntry(p, arg); var items = entries.Day.A("items"); var i = items.IndexOf(entries.Item); var target = i + (action == "up" ? -1 : 1); if (target >= 0 && target < items.Count) { items.RemoveAt(i); items.Insert(target, entries.Item); } }); break;
                case "item-delete": if (arg != "") { Mutate(p => { var e = FindEntry(p, arg); e.Day.A("items").Remove(e.Item); }); Notice = "模块已删除，可按 Ctrl+Z 撤销"; } break;
                case "item-return":
                    Mutate(p =>
                    {
                        var entry = FindEntry(p, arg);
                        var items = entry.Day.A("items");
                        items.Insert(items.IndexOf(entry.Item) + 1, Planner.ReturnTransport(entry.Item, entry.Day.S("id")));
                    });
                    break;
                case "item-copy": if (arg != "") { var copyId = J.Id(); Mutate(p => { var e = FindEntry(p, arg); var b = e.Item.Copy(); b["id"] = copyId; e.Day.A("items").Insert(e.Day.A("items").IndexOf(e.Item) + 1, b); }); } break;
                case "item-move": if (arg != "") dialogs.Show(Forms.Choose("移动模块", "目标行程日", Days.Select(d => new Choice(d.Id, d.Date + " · " + d.City)).ToList(), activeDay, target => { Mutate(p => { var e = FindEntry(p, arg); var d = p.A("days").Objects().First(x => x.S("id") == target); Planner.Reanchor(p, e.Item, e.Day, d); e.Day.A("items").Remove(e.Item); d.A("items").Add(e.Item); }, () => activeDay = target); return Task.CompletedTask; })); break;
                case "booking-toggle": Mutate(p => { var b = FindItem(p, arg); b["booking"] = b.S("booking") == "booked" ? "pending" : "booked"; }); break;
                case "pdf": if (Project != null) PdfDialog.Show(Project.Copy(), activeDay, dialogs); break;
                case "ics":
                    if (Project != null)
                    {
                        // Every module must have a time; otherwise offer to jump straight to the first one without.
                        var untimed = CalendarExport.Untimed(Project);
                        if (untimed.Count > 0)
                        {
                            var (day, item) = untimed[0];
                            string name = Planner.Title(item) is { Length: > 0 } t ? t : Contract.Types[item.S("type")];
                            if (await dialogs.Confirm("还有模块没有填写时间", $"导出日历需要每个模块都有具体时间，还有 {untimed.Count} 个模块未填写（首个：{day.S("date")} · {name}）。交通需要每一程都填写出发时间。", "填写时间")) GoToModule(day.S("id"), item.S("id"), true);
                            break;
                        }
                        var p = Project.Copy(); dialogs.Show(Forms.Calendar(options => { dialogs.Defer(async () => await ExportCalendar(p, options)); return Task.CompletedTask; }));
                    }
                    break;
                case "budget-excel":
                    if (Project is { } budgetProject)
                    {
                        var path = await dialogs.SaveFile(WorkspaceStore.SafeName(budgetProject.S("name")) + "-预算明细", "xlsx");
                        if (path != null) { var snapshot = budgetProject.Copy(); await Task.Run(() => BudgetWorkbook.Save(path, snapshot)); Notice = "已导出预算明细"; }
                    }
                    break;
                case "export-trip": if (Project != null) await ExportTrip(); break;
                case "dismiss": Notice = ""; break;
            }
        }
        catch (Exception e) { Notice = e.Message; dialogs.Error(e.Message); }
    }
}


