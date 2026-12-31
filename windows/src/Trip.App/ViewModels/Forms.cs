using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Trip.Core;
using Trip.Storage;

namespace Trip.App.ViewModels;

public record Choice(string Key, string Label, bool GroupStart = false);
public sealed class Field : ObservableObject
{
    string value = ""; bool flag; readonly Action<string>? write; readonly Action<bool>? toggle;
    public string Label { get; init; } = ""; public string Hint { get; init; } = ""; public string Kind { get; init; } = "Text";
    public IReadOnlyList<Choice> Choices { get; init; } = []; public bool ReadOnly { get; init; }
    public Func<bool>? CanChange { get; set; }
    public string RowGroup { get; set; } = "";
    public string GroupHeading { get; set; } = "";
    public int MaxLength { get; init; } = 20000;
    public string Error { get; private set; } = "";
    public string Value { get => value; set { if (value == null) return; if (this.value != value && CanChange?.Invoke() == false) { OnPropertyChanged(nameof(Value)); return; } if (SetProperty(ref this.value, value)) { try { write?.Invoke(value); Error = ""; } catch (Exception e) { Error = e.Message; } OnPropertyChanged(nameof(Error)); } } }
    public bool Flag { get => flag; set { if (flag != value && CanChange?.Invoke() == false) { OnPropertyChanged(nameof(Flag)); return; } if (SetProperty(ref flag, value)) toggle?.Invoke(value); } }
    public Field(string label, string initial, Action<string> write, string kind = "Text", IReadOnlyList<Choice>? choices = null, string hint = "", int maxLength = 20000) { Label = label; value = initial; this.write = write; Kind = kind; Choices = choices ?? []; Hint = hint; MaxLength = maxLength; }
    public Field(string label, bool initial, Action<bool> write) { Label = label; flag = initial; toggle = write; Kind = "Toggle"; }
}
public sealed class FormAction
{
    public string Label { get; }
    public ICommand Command { get; }
    public FormAction(string label, Action action) { Label = label; Command = new RelayCommand(action); }
    // Network or file-picker actions; the command stays disabled while one is running.
    public FormAction(string label, Func<Task> action) { Label = label; Command = new AsyncRelayCommand(action); }
}
public sealed class FormSection
{
    public string Title { get; init; } = "";
    public ObservableCollection<Field> Fields { get; } = [];
    public ObservableCollection<FormAction> Actions { get; } = [];
    public bool InlineActions { get; init; }
    public bool CompactRow { get; init; }
}
public sealed class FormViewModel : ObservableObject
{
    public string Title { get; }
    public string SubmitLabel { get; init; } = "保存";
    public ObservableCollection<FormSection> Sections { get; } = [];
    string error = ""; public string Error { get => error; set => SetProperty(ref error, value); }
    public ICommand SaveCommand { get; }
    public Action? Closed {get;set;}
    public event Action? Saved;
    public event Action<FormViewModel>? ChildRequested;
    public void OpenChild(FormViewModel child) => ChildRequested?.Invoke(child);
    public event Action? ScrollToTopRequested;
    public void RequestScrollToTop() => ScrollToTopRequested?.Invoke();
    public bool IsDirty { get; private set; }
    public FormViewModel(string title, Func<Task> save)
    {
        Title = title;
        Sections.CollectionChanged += (_, e) =>
        {
            if (e.NewItems == null) return;
            foreach (FormSection section in e.NewItems)
                section.Fields.CollectionChanged += (_, added) =>
                {
                    if (added.NewItems == null) return;
                    foreach (Field field in added.NewItems)
                    {
                        if (field.Kind is "Choice" or "Toggle" or "Check") field.CanChange = () =>
                        {
                            var invalid = Sections.SelectMany(s => s.Fields).FirstOrDefault(f => f != field && f.Error != "");
                            if (invalid == null) { Error = ""; return true; }
                            Error = invalid.Label + "：" + invalid.Error; return false;
                        };
                        field.PropertyChanged += (_, change) =>
                        {
                            if (change.PropertyName is nameof(Field.Value) or nameof(Field.Flag)) IsDirty = true;
                        };
                    }
                };
        };
        SaveCommand = new AsyncRelayCommand(async () => { try { EnsureFields(); await save(); Saved?.Invoke(); } catch (Exception e) { Error = e.Message; } });
    }
    public void EnsureFields() { var field = Sections.SelectMany(s => s.Fields).FirstOrDefault(f => f.Error != ""); if (field != null) throw new InvalidDataException(field.Label + "：" + field.Error); }
    public FormSection Section(string title) { var s = new FormSection { Title = title }; Sections.Add(s); return s; }
    public void Run(Action action) { try { EnsureFields(); action(); Error = ""; } catch (Exception e) { Error = e.Message; } }
}
public sealed class BookingDraft { public IReadOnlyList<string> Platforms { get; init; } = []; }
public sealed record RateUpdater(Func<IReadOnlyList<string>, Task<RateQuote>> Fetch, string Last);
public static class Forms
{
    static readonly Choice[] DefaultZones = [
        new("Asia/Shanghai", "Beijing / 北京"), new("Asia/Singapore", "Singapore / 新加坡"), new("Asia/Tokyo", "Tokyo / 东京"),
        new("Europe/London", "London / 伦敦", true), new("Europe/Paris", "Paris / 巴黎"),
        new("America/Los_Angeles", "Los Angeles / 洛杉矶", true), new("America/New_York", "New York / 纽约"),
        new("Pacific/Auckland", "Auckland / 奥克兰", true), new("UTC", "UTC / 协调世界时", true)
    ];
    static List<Choice> Choices(IEnumerable<string> values) => values.Select(v => new Choice(v, v)).ToList();
    static List<Choice> Choices(IEnumerable<KeyValuePair<string, string>> values) => values.Select(v => new Choice(v.Key, v.Value)).ToList();
    static void Text(FormSection s, JsonObject o, string key, string label, int length = 200, string kind = "Text", string hint = "") => s.Fields.Add(new Field(label, o.S(key), v => o[key] = v, kind, hint: hint, maxLength: length));
    static void Number(FormSection s, JsonObject o, string key, string label, bool nullable = false) => s.Fields.Add(new Field(label, o[key]?.ToString() ?? "", v => { if (nullable && string.IsNullOrWhiteSpace(v)) { o[key] = null; return; } if (!decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var n)) throw new InvalidDataException("请输入有效数字。"); o[key] = JsonValue.Create(n); }, "Number", hint: nullable ? "留空表示未设置" : ""));
    static void Select(FormSection s, JsonObject o, string key, string label, IReadOnlyList<Choice> choices, Action? changed = null) => s.Fields.Add(new Field(label, o.S(key), v => { o[key] = v; changed?.Invoke(); }, "Choice", choices));
    static void SelectNumber(FormSection s, JsonObject o, string key, string label, IReadOnlyList<Choice> choices) => s.Fields.Add(new Field(label, o[key]!.ToString(), v => o[key] = int.Parse(v), "Choice", choices));
    public static FormViewModel Project(JsonObject draft, Func<JsonObject, Task> save, bool create, RateUpdater? rates = null, bool budgetOnly = false)
    {
        FormViewModel form = null!; form = new(create ? "新建旅行项目" : budgetOnly ? "预算及汇率设置" : "项目设置", () =>
        {
            if (budgetOnly || draft.Features().B("multiPeople")) return save(draft);
            var snapshot = draft.Copy();
            var people = snapshot.Settings().A("participants");
            foreach (var unnamed in people.Objects().Where(person => string.IsNullOrWhiteSpace(person.S("name"))).ToList())
                people.Remove(unnamed);
            if (people.Count == 0) people.Add(J.Obj(new { id = J.Id(), name = "我" }));
            return save(snapshot);
        });
        void CurrencyEditor(bool remove)
        {
            var money = draft.Money();
            var custom = money.O("customCurrencies");
            var input = new JsonObject();
            var editor = new FormViewModel(remove ? "删除已添加的货币" : "添加货币", () =>
            {
                string code = input.S("code").Trim().ToUpperInvariant();
                if (remove)
                {
                    Contract.Require(custom.ContainsKey(code), "请选择要删除的货币。");
                    Contract.Require(code != money.S("currency") && !draft.Entries().Any(entry => Planner.Costs(entry.Item).Any(cost => cost.S("currency") == code)), "此货币仍是默认币种或已用于行程费用，请先修改相应设置。");
                    custom.Remove(code);
                    money.O("rates").Remove(code);
                }
                else
                {
                    string name = input.S("name").Trim();
                    Contract.Require(System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Z]{3,8}$") && !Contract.CurrencyMap(draft).ContainsKey(code), "请输入未使用的 3–8 位字母货币代码。");
                    Contract.Require(name.Length > 0 && custom.Count < 50, "请填写货币名称，最多可添加 50 种。");
                    decimal rate = input["rate"] == null ? 0 : input.N("rate");
                    Contract.Require(rate > 0 && rate <= 1000000000, "汇率必须大于 0 且不超过 1e9。");
                    custom[code] = name;
                    money.O("rates")[code] = rate;
                }
                Build();
                return Task.CompletedTask;
            });
            var fields = editor.Section("");
            if (remove)
            {
                Contract.Require(custom.Count > 0, "尚未添加自定义货币。");
                var choices = custom.Select(x => new Choice(x.Key, $"{x.Value} · {x.Key}")).ToList();
                input["code"] = choices[0].Key;
                Select(fields, input, "code", "货币", choices);
            }
            else
            {
                Text(fields, input, "name", "中文货币名称");
                Text(fields, input, "code", "货币代码", 8);
                Number(fields, input, "rate", "汇率（1 单位外币兑人民币）");
            }
            form.OpenChild(editor);
        }
        string rateStatus = rates == null || rates.Last == "" ? "尚未在线更新" : "上次更新：" + rates.Last;
        void Build()
        {
            form.Sections.Clear(); var s = draft.Settings(); var m = draft.Money();
            if (!budgetOnly)
            {
                var basic = form.Section("基本信息"); Text(basic, draft, "name", "项目名称"); Text(basic, draft, "description", "简介", 500); SelectNumber(basic, s, "dayStart", "行程日起始编号", [new("1", "Day 1"), new("0", "Day 0")]); Select(basic, s, "timeZone", "默认时区", DefaultZones); Text(basic, draft, "notes", "项目备注", 20000, "Multiline");
                var features = form.Section("规划选项"); foreach (var (key, label) in new[] { ("multiPeople", "多人同行"), ("budget", "启用预算"), ("multiCurrency", "多货币"), ("multiTimezone", "多时区") }) features.Fields.Add(new Field(label, s.O("features").B(key), v => { s.O("features")[key] = v; Build(); }));
                if (draft.Features().B("multiPeople"))
                {
                    var people = s.A("participants");
                    foreach (var person in people.Objects().ToList())
                    {
                        var part = new FormSection { Title = people.IndexOf(person) == 0 ? "同行人员" : "", InlineActions = true };
                        form.Sections.Add(part);
                        Text(part, person, "name", "姓名");
                        part.Actions.Add(new("移除同行人", () => form.Run(() =>
                        {
                            Contract.Require(people.Count > 1, "至少保留一位同行人员。");
                            people.Remove(person);
                            Build();
                        })));
                    }
                    form.Section("").Actions.Add(new("增加一人", () => form.Run(() =>
                    {
                        Contract.Require(people.Count < 100, "最多 100 人。");
                        people.Add(J.Obj(new { id = J.Id(), name = "" }));
                        Build();
                    })));
                }
            }
            // Rows: budget alone, default currency beside the online-rate status, then the rates two per row.
            var money = form.Section("预算及汇率"); if (s.O("features").B("budget")) { Number(money, m, "budget", "预算上限（人民币）", true); money.Fields[^1].RowGroup = "budget"; }
            Select(money, m, "currency", "默认币种", Choices(Contract.CurrencyMap(draft))); money.Fields[^1].RowGroup = "currency";
            if (!s.O("features").B("multiCurrency")) return;
            var shown = Contract.CurrencyMap(draft).Where(x => x.Key != "CNY").ToList();
            if (rates != null && shown.Count > 0)
            {
                var codes = shown.Select(x => x.Key).ToList();
                money.Fields.Add(new Field("在线汇率", rateStatus, _ => { }) { ReadOnly = true, RowGroup = "currency" });
                money.Actions.Add(new("在线更新汇率", async () =>
                {
                    try
                    {
                        form.EnsureFields(); var quote = await rates.Fetch(codes);
                        var currencies = Contract.CurrencyMap(draft);
                        foreach (var (code, rate) in quote.Rates)
                            if (currencies.ContainsKey(code)) m.O("rates")[code] = rate;
                        rateStatus = $"{quote.Date} · {quote.Source}" + (quote.Missing.Length > 0 ? "；未找到 " + string.Join("、", quote.Missing) + "，请手动填写" : "");
                        form.Error = ""; Build();
                    }
                    catch (Exception e) { form.Error = e.Message; }
                }));
            }
            foreach (var (code, name) in shown) { var rates = m.O("rates"); money.Fields.Add(new Field($"1 {name} {code} = 人民币", rates[code]?.ToString() ?? "", v => { if (string.IsNullOrWhiteSpace(v)) { rates.Remove(code); return; } if (!decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) || n <= 0 || n > 1000000000) throw new InvalidDataException("汇率必须大于 0 且不超过 1e9。"); rates[code] = n; }, hint: "未使用币种可以留空")); }
            var custom = form.Section("自定义货币");
            custom.Actions.Add(new("添加货币", () => form.Run(() => CurrencyEditor(false))));
            custom.Actions.Add(new("删除已添加的货币", () => form.Run(() => CurrencyEditor(true))));
        }
        Build(); return form;
    }
    public static FormViewModel Day(JsonObject draft, Func<JsonObject, Task> save, string title)
    {
        var f = new FormViewModel(title, () => save(draft)); var s = f.Section("行程日"); Text(s, draft, "date", "日期", 10, "Text", "YYYY-MM-DD，例如 2026-11-06"); Text(s, draft, "city", "当天城市"); Text(s, draft, "notes", "备注", 20000, "Multiline"); return f;
    }
    public static FormViewModel Item(JsonObject p, JsonObject b, string initialDay, Func<JsonObject, string, Task> save, BookingDraft? booking = null)
    {
        var scheduleDrafts = new Dictionary<JsonObject, Dictionary<string, JsonObject>>(ReferenceEqualityComparer.Instance);
        JsonObject SwitchTime(JsonObject owner, string key, string previous, string next)
        {
            if (!scheduleDrafts.TryGetValue(owner, out var modes)) scheduleDrafts[owner] = modes = [];
            var current = owner.O(key); current["mode"] = previous; modes[previous] = current;
            return modes.TryGetValue(next, out var draft) ? draft : next switch
            {
                "duration" => J.Obj(new { mode = next, minutes = 90 }),
                "period" => J.Obj(new { mode = next, label = "" }),
                "time" when key == "schedule" => J.Obj(new { mode = next, start = "", end = "", endDayOffset = 0 }),
                _ => J.Obj(new { mode = next })
            };
        }
        var initialLegs = b.S("type") == "transport" ? b.A("legs") : null;
        bool multipleLegs = b["multiLeg"]?.GetValue<bool>() == true || initialLegs?.Count > 1;
        bool overnight = b["overnight"]?.GetValue<bool>() == true || initialLegs?.Objects().Any(l => l.O("departure").S("dayId") != initialDay || l.O("arrival").S("dayId") != initialDay) == true;
        var costDrafts = new Dictionary<JsonObject, JsonObject>(ReferenceEqualityComparer.Instance);
        bool multiLegWholeFare = b["cost"] is JsonObject;
        bool UseWholeFare() => !multipleLegs || multiLegWholeFare;
        var hiddenFares = new Dictionary<JsonObject, JsonObject>(ReferenceEqualityComparer.Instance);
        void ToggleFare(JsonObject owner, bool show)
        {
            if (!show && owner["cost"] is JsonObject fare) { hiddenFares[owner] = fare; owner["cost"] = null; }
            if (show && hiddenFares.Remove(owner, out var savedFare)) owner["cost"] = savedFare;
        }
        void SyncTransportFares()
        {
            bool whole = UseWholeFare();
            ToggleFare(b, whole);
            foreach (var leg in initialLegs!.Objects()) ToggleFare(leg, !whole);
        }
        if (initialLegs != null)
        {
            // Older single-leg modules could store their only amount on the leg.
            if (!multipleLegs && b["cost"] == null && initialLegs[0]!["cost"] is JsonObject fare)
                b["cost"] = fare.DeepClone();
            SyncTransportFares();
        }
        string dayId = initialDay; FormViewModel f = null!; f = new("编辑" + Contract.Types[b.S("type")], () => { var snapshot = b.Copy(); return save(snapshot, Normalize(snapshot)); }); var days = p.A("days").Objects().Select(d => new Choice(d.S("id"), $"DAY {Planner.DayNumber(p, d)} · {d.S("date")} · {d.S("city")}")).ToList();
        bool multiPeople = p.Features().B("multiPeople");
        void AddCost(FormSection cost, JsonObject owner)
        {
            if (!costDrafts.TryGetValue(owner, out var c))
            {
                c = owner["cost"] as JsonObject ?? (multiPeople
                    ? J.Obj(new { amount = 0m, currency = p.Money().S("currency"), basis = "person", count = p.Settings().A("participants").Count })
                    : J.Obj(new { amount = 0m, currency = p.Money().S("currency"), basis = "total" }));
                costDrafts[owner] = c;
            }
            string displayAmount = owner["cost"] == null ? "" : multiPeople || c.S("basis") == "total"
                ? c["amount"]!.ToString()
                : Planner.CostTotal(c).ToString(CultureInfo.InvariantCulture);
            cost.Fields.Add(new Field(!p.Features().B("multiCurrency") && c.S("currency") != p.Money().S("currency") ? $"金额（{c.S("currency")}）" : "金额", displayAmount, value =>
            {
                if (string.IsNullOrWhiteSpace(value)) { owner["cost"] = null; return; }
                if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount < 0 || amount > 999999999) throw new InvalidDataException("金额须为 0–999999999 的数字。");
                if (!multiPeople)
                {
                    c["basis"] = "total";
                    c.Remove("count");
                }
                c["amount"] = amount; if (owner["cost"] == null) owner["cost"] = c;
            }, hint: "留空表示无金额"));
            if (p.Features().B("multiCurrency")) Select(cost, c, "currency", "币种", Choices(Contract.CurrencyMap(p)));
            if (!multiPeople) return;
            Select(cost, c, "basis", "计价方式", [new("person", "每人"), new("total", "合计")], () => { if (c.S("basis") == "total") c.Remove("count"); else c["count"] = p.Settings().A("participants").Count; Build(); });
            if (c.S("basis") == "person") SelectNumber(cost, c, "count", "计价人数", Enumerable.Range(1, p.Settings().A("participants").Count).Select(n => new Choice(n.ToString(), $"{n} 人")).ToList());
        }
        void ChangeScheduleDay(string next)
        {
            var schedule = b.O("schedule");
            if (schedule.S("mode") == "time" && schedule.I("endDayOffset") > 0)
            {
                int DateNumber(string id) => J.Date(p.A("days").Objects().First(d => d.S("id") == id).S("date")).DayNumber;
                schedule["endDayOffset"] = Math.Max(0, DateNumber(dayId) + schedule.I("endDayOffset") - DateNumber(next));
            }
            dayId = next;
        }
        string Normalize(JsonObject snapshot)
        {
            string savedDay = dayId;
            if (snapshot["stayPeriod"] is JsonObject period && snapshot.S("action") == "入住")
                savedDay = period.S("start");
            if (snapshot.S("type") == "transport")
            {
                snapshot["multiLeg"] = multipleLegs;
                snapshot["overnight"] = overnight;
                var legs = snapshot.A("legs");
                if (!multipleLegs)
                    while (legs.Count > 1) legs.RemoveAt(legs.Count - 1);
                if (overnight && legs[0]!.O("timing").S("mode") != "none")
                    savedDay = legs[0]!.O("departure").S("dayId");
                for (int index = 0; index < legs.Count; index++)
                {
                    var leg = legs[index]!.AsObject();
                    if (index > 0) leg["from"] = legs[index - 1]!.S("to");
                    string mode = leg.O("timing").S("mode");
                    if (leg.S("mode") is "步行" or "出租车" or "驾车") leg["service"] = "";
                    foreach (var key in new[] { "departure", "arrival" })
                    {
                        var point = leg.O(key);
                        if (!overnight || mode == "none") point["dayId"] = savedDay;
                        if (mode != "time") point["time"] = "";
                    }
                }
            }
            if (!Contract.HasBooking(snapshot))
            {
                snapshot.Remove("booking");
                snapshot.Remove("reservation");
                snapshot.Remove("bookingInfo");
            }
            if (!Contract.HasCost(snapshot)) snapshot.Remove("cost");
            return savedDay;
        }
        void Build()
        {
            f.Sections.Clear(); var type = b.S("type"); var s = f.Section(type == "transport" ? "交通设置" : Contract.Types[type]);
            if (type == "transport")
            {
                var legs = b.A("legs");
                s.Fields.Add(new Field("多程交通", multipleLegs, on =>
                {
                    multipleLegs = on;
                    SyncTransportFares();
                    Build();
                }) { Kind = "Check", RowGroup = "transportOptions" });
                s.Fields.Add(new Field("跨天交通", overnight, on => { overnight = on; Build(); }) { Kind = "Check", RowGroup = "transportOptions" });
                if (multipleLegs)
                    s.Fields.Add(new Field("交通费用", multiLegWholeFare ? "whole" : "legs", v =>
                    {
                        multiLegWholeFare = v == "whole";
                        SyncTransportFares();
                        Build();
                    }, "Choice", [new("legs", "按程填写"), new("whole", "全程总价")]) { RowGroup = "transportFare" });
                int visibleLegCount = multipleLegs ? legs.Count : 1;
                var linkedOrigins = new Field?[visibleLegCount];
                for (int i = 0; i < visibleLegCount; i++)
                {
                    int index = i;
                    var l = legs[index]!.AsObject();
                    var part = f.Section(multipleLegs ? $"第 {index + 1} 程" : "行程"); Select(part, l, "mode", "交通方式", Choices(Contract.Modes), () => { if (new[] { "步行", "出租车", "驾车" }.Contains(l.S("mode"))) l["service"] = ""; Build(); });
                    if (multipleLegs) part.Fields[0].GroupHeading = "行程";
                    part.Fields.Add(new Field(l.S("mode") switch { "飞机" => "航班号 / 机型", "铁路" or "轮船" => "班次", "公交" or "地铁" => "线路", _ => "线路 / 航班 / 车次" }, l.S("service"), v => l["service"] = v, maxLength: 300) { ReadOnly = new[] { "步行", "出租车", "驾车" }.Contains(l.S("mode")) });
                    if (index == 0)
                        Text(part, l, "from", "出发地点");
                    else
                    {
                        l["from"] = legs[index - 1]!.S("to");
                        var origin = new Field("出发地点", l.S("from"), value => l["from"] = value) { ReadOnly = true };
                        linkedOrigins[index] = origin;
                        part.Fields.Add(origin);
                    }
                    part.Fields.Add(new Field("到达地点", l.S("to"), value =>
                    {
                        l["to"] = value;
                        if (index + 1 < linkedOrigins.Length && linkedOrigins[index + 1] is { } next)
                            next.Value = value;
                    }, maxLength: 200));
                    Text(part, l, "seat", "舱位 / 车厢 / 座位", 300);
                    var t = l.O("timing"); string previousTiming = t.S("mode");
                    Select(part, t, "mode", "时间安排", [new("none", "未安排"), new("time", "具体时间"), new("duration", "时长"), new("period", "时间段")],
                        () => { l["timing"] = SwitchTime(l, "timing", previousTiming, t.S("mode")); Build(); });
                    part.Fields[^1].GroupHeading = "时间";
                    part.Fields[^1].RowGroup = "timingMode";
                    if (t.S("mode") == "duration")
                    {
                        int hours = t.I("minutes") / 60, minutes = t.I("minutes") % 60;
                        part.Fields.Add(new Field("小时", hours.ToString(), v => { if (!int.TryParse(v, out var n) || n < 0 || n > 168) throw new InvalidDataException("小时须为 0–168 的整数。"); hours = n; t["minutes"] = hours * 60 + minutes; }));
                        part.Fields.Add(new Field("分钟", minutes.ToString(), v => { if (!int.TryParse(v, out var n) || n < 0 || n > 59) throw new InvalidDataException("分钟须为 0–59 的整数。"); minutes = n; t["minutes"] = hours * 60 + minutes; }));
                    }
                    if (t.S("mode") == "period") { Text(part, t, "label", "时间段"); part.Fields[^1].RowGroup = "timingPeriod"; }
                    var points = new[] { (Key: "departure", Label: "出发"), (Key: "arrival", Label: "到达") };
                    bool specificTime = t.S("mode") == "time";
                    void AddPointTime(string key, string label, string rowGroup)
                    {
                        Text(part, l.O(key), "time", label + "时间", 5, "Text", "HH:mm，可留空");
                        part.Fields[^1].RowGroup = rowGroup;
                    }
                    void AddPointZone(string key, string label, string rowGroup)
                    {
                        var point = l.O(key);
                        if (!p.Features().B("multiTimezone") && point.S("zone") == p.Settings().S("timeZone")) return;
                        Select(part, point, "zone", label + "时区", Choices(Contract.Zones));
                        part.Fields[^1].RowGroup = rowGroup;
                    }
                    if (specificTime && !overnight)
                    {
                        foreach (var (key, label) in points) AddPointTime(key, label, "sameDayTimes");
                        foreach (var (key, label) in points) AddPointZone(key, label, "sameDayZones");
                    }
                    else if (overnight && t.S("mode") != "none")
                    {
                        foreach (var (key, label) in points)
                        {
                            string rowGroup = specificTime ? key : "travelDays";
                            Select(part, l.O(key), "dayId", label + "行程日", days);
                            part.Fields[^1].RowGroup = rowGroup;
                            if (!specificTime) continue;
                            AddPointTime(key, label, rowGroup);
                            AddPointZone(key, label, rowGroup);
                        }
                    }
                    if (!UseWholeFare())
                    {
                        int costIndex = part.Fields.Count;
                        AddCost(part, l);
                        part.Fields[costIndex].GroupHeading = "金额";
                    }
                    if (multipleLegs && legs.Count > 1) part.Actions.Add(new("删除此程", () => f.Run(() => { legs.Remove(l); costDrafts.Remove(l); Build(); f.RequestScrollToTop(); })));
                }
                if (multipleLegs) f.Section("").Actions.Add(new("添加下一程", () => f.Run(() => { Contract.Require(legs.Count < 30, "最多 30 程。"); legs.Add(Planner.Leg(p, dayId, legs.Last()!.AsObject())); Build(); })));
                if (UseWholeFare()) AddCost(f.Section("全程总价"), b);
            }
            else
            {
                if (type == "stay")
                {
                    Text(s, b, "place", "住宿地点"); var places = p.Entries().Where(x => x.Item.S("type") == "stay").Select(x => x.Item.S("id") == b.S("id") ? b.S("place") : x.Item.S("place")).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
                    if (places.Count > 0) s.Fields.Add(new Field("已用住宿地点", "", v => { b["place"] = v; Build(); }, "Choice", Choices(places)));
                    Select(s, b, "action", "行动", Choices(["入住", "退房", "回酒店"]), () => { if (Contract.HasBooking(b)) { b["booking"] ??= "unknown"; b["bookingInfo"] ??= BookingInfo.Empty(); if (!b.ContainsKey("cost")) b["cost"] = null; } else { b.Remove("booking"); b.Remove("reservation"); b.Remove("bookingInfo"); b.Remove("cost"); b.Remove("stayPeriod"); } Build(); });
                }
                else { Text(s, b, "name", type == "meal" ? "餐厅 / 用餐安排" : type == "activity" ? "景点 / 活动名称" : "名称"); Text(s, b, "location", type == "activity" ? "地址与地点" : "地点", 500); }
                if (type == "checklist") { var checks = b.A("checks"); f.Section("清单事项"); foreach (var check in checks.Objects().ToList()) { var row = new FormSection { InlineActions = true, CompactRow = true }; f.Sections.Add(row); row.Fields.Add(new Field("已完成", check.B("done"), v => check["done"] = v) { Kind = "Check", RowGroup = "check" }); Text(row, check, "text", "事项"); row.Fields.Last().RowGroup = "check"; row.Actions.Add(new("删除事项", () => f.Run(() => { checks.Remove(check); Build(); }))); } f.Section("").Actions.Add(new("添加事项", () => f.Run(() => { Contract.Require(checks.Count < 1000, "最多 1000 项。"); checks.Add(J.Obj(new { text = "", done = false })); Build(); }))); }
                var time = f.Section("时间");
                var schedule = b.O("schedule");
                time.Fields.Add(new Field("行程日", dayId, v =>
                {
                    ChangeScheduleDay(v);
                    if (b["stayPeriod"] is JsonObject stay) stay["start"] = v;
                    Build();
                }, "Choice", days));
                string previousSchedule = schedule.S("mode");
                Select(time, schedule, "mode", "时间安排", [new("none", "未安排"), new("period", "时间段"), new("time", "具体时间")], () =>
                {
                    b["schedule"] = SwitchTime(b, "schedule", previousSchedule, schedule.S("mode"));
                    Build();
                });
                if (schedule.S("mode") == "period") Text(time, schedule, "label", "时间段");
                if (schedule.S("mode") == "time")
                {
                    Text(time, schedule, "start", "开始", 5, "Text", "HH:mm，可留空");
                    Text(time, schedule, "end", "结束", 5, "Text", "HH:mm，可留空");
                    var start = J.Date(p.A("days").Objects().First(d => d.S("id") == dayId).S("date"));
                    var later = p.A("days").Objects().Select((d, i) => (Offset: J.Date(d.S("date")).DayNumber - start.DayNumber, days[i].Label))
                        .Where(d => d.Offset > 0).Select(d => new Choice(d.Offset.ToString(), d.Label)).ToList();
                    int offset = schedule.I("endDayOffset");
                    time.Fields.Add(new Field("跨天行程", offset > 0, on =>
                    {
                        schedule["endDayOffset"] = on ? int.Parse(later[0].Key) : 0;
                        Build();
                    }) { Kind = "Check", RowGroup = "overnight", ReadOnly = later.Count == 0 && offset == 0 });
                    if (offset > 0)
                    {
                        if (!later.Any(d => d.Key == offset.ToString()))
                            later.Add(new(offset.ToString(), start.AddDays(offset).ToString("yyyy-MM-dd") + "（原结束日期）"));
                        SelectNumber(time, schedule, "endDayOffset", "结束日期", later);
                        time.Fields[^1].RowGroup = "overnight";
                    }
                }
            }
            if (Contract.HasCost(b) && type != "transport")
            {
                var money = f.Section("金额"); AddCost(money, b);
                if (type == "stay")
                {
                    money.Fields.Add(new Field("住宿计价", b["stayPeriod"] == null ? "night" : "total", mode =>
                    {
                        if (mode == "night") b.Remove("stayPeriod");
                        else b["stayPeriod"] = J.Obj(new { start = dayId, end = days.SkipWhile(d => d.Key != dayId).Skip(1).FirstOrDefault()?.Key ?? "" });
                        Build();
                    }, "Choice", [new("night", "每晚"), new("total", "入住期间总价")]));
                    if (b["stayPeriod"] is JsonObject period)
                    {
                        Select(money, period, "start", "入住行程日", days, () =>
                        {
                            ChangeScheduleDay(period.S("start"));
                            Build();
                        });
                        money.Fields[^1].RowGroup = "stayDates";
                        Select(money, period, "end", "离店行程日", days);
                        money.Fields[^1].RowGroup = "stayDates";
                    }
                }
            }
            if (Contract.HasBooking(b))
            {
                var book = f.Section("预订与预约"); Select(book, b, "booking", "预订状态", Choices(Contract.Bookings), Build);
                if (b.S("booking") != "none")
                {
                var info = b["bookingInfo"] as JsonObject ?? (JsonObject)(b["bookingInfo"] = BookingInfo.Empty());
                book.Fields.Add(new Field("预订平台 / 商家", info.S("provider"), v => info["provider"] = v.Trim(), hint: "如 携程、酒店官网", maxLength: 200));
                if (booking != null)
                    book.Fields.Add(new Field("常用平台", "", v => { info["provider"] = v; Build(); }, "Choice", Choices(booking.Platforms)));
                book.Fields.Add(new Field("联系方式", info.S("contact"), v => info["contact"] = v.Trim(), hint: "电话或邮箱", maxLength: 200));
                book.Fields.Add(new Field("取消 / 付款截止", info.S("deadline"), v => info["deadline"] = v.Trim(), maxLength: 1000));
            }
            }
            Text(f.Section("备注"), b, "notes", "备注", 20000, "Multiline");
        }
        Build(); return f;
    }
    public static FormViewModel Calendar(Func<CalendarOptions, Task> export)
    {
        var options = new CalendarOptions(); var form = new FormViewModel("导出日历", () => export(options)) { SubmitLabel = "导出 .ics" };
        var s = form.Section("日历内容");
        s.Fields.Add(new Field("每日概览（全天事件）", options.DayOverview, v => options = options with { DayOverview = v }));
        s.Fields.Add(new Field("在描述中包含金额", options.Costs, v => options = options with { Costs = v }));
        s.Fields.Add(new Field("提前提醒", "0", v => options = options with { ReminderMinutes = int.Parse(v) }, "Choice", [new("0", "不提醒"), new("15", "15 分钟"), new("30", "30 分钟"), new("60", "1 小时"), new("120", "2 小时"), new("1440", "1 天")]));
        return form;
    }
    public static FormViewModel TextPrompt(string title, string label, string initial, Func<string, Task> save)
    {
        string value = initial; var form = new FormViewModel(title, () => save(value)); form.Section("").Fields.Add(new Field(label, value, v => value = v)); return form;
    }
    public static FormViewModel Choose(string title, string label, IReadOnlyList<Choice> options, string initial, Func<string, Task> save)
    {
        string value = initial; var form = new FormViewModel(title, () => save(value)); form.Section("").Fields.Add(new Field(label, value, v => value = v, "Choice", options)); return form;
    }
}

