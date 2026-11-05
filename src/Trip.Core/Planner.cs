using System.Text.Json.Nodes;

namespace Trip.Core;

public record CostRow(string Date, string Category, string Name, string Currency, decimal Amount);
public record Totals(Dictionary<string, decimal> Currencies, string[] Missing, decimal? Total);
public static class Planner
{
    public static JsonObject Create(string name) => J.Obj(new { id = J.Id(), name, description = "", notes = "", settings = new { dayStart = 1, timeZone = "Asia/Shanghai", participants = new[] { new { id = J.Id(), name = "我" } }, stayPlaces = Array.Empty<string>(), features = new { multiCurrency = false, multiTimezone = false, multiPeople = false, budget = true }, money = new { currency = "CNY", customCurrencies = new { }, rates = new { }, budget = (decimal?)null } }, days = Array.Empty<object>() });
    public static JsonObject Day(string date, string city) => J.Obj(new { id = J.Id(), date, city, notes = "", items = Array.Empty<object>() });
    public static JsonObject Leg(JsonObject p, string dayId, JsonObject? previous = null) => J.Obj(new { mode = "铁路", service = "", from = previous?.S("to") ?? "", to = "", seat = "", timing = new { mode = "none" }, departure = new { dayId = previous?.O("arrival").S("dayId") ?? dayId, time = "", zone = previous?.O("arrival").S("zone") ?? p.Settings().S("timeZone") }, arrival = new { dayId = previous?.O("arrival").S("dayId") ?? dayId, time = "", zone = previous?.O("arrival").S("zone") ?? p.Settings().S("timeZone") } });
    public static JsonObject Item(string type, JsonObject p, string dayId)
    {
        var b = J.Obj(new { id = J.Id(), type, notes = "" }); if (type == "transport") b["legs"] = new JsonArray(Leg(p, dayId)); else { b["schedule"] = J.Obj(new { mode = "none" }); if (type == "stay") { b["place"] = ""; b["action"] = "入住"; } else { b["name"] = ""; b["location"] = ""; if (type == "checklist") b["checks"] = new JsonArray(); } }
        if (Contract.HasBooking(b)) { b["booking"] = "unknown"; b["reservation"] = ""; b["bookingInfo"] = BookingInfo.Empty(); }
        b["cost"] = null; return b;
    }
    public static string Title(JsonObject b) => b.S("type") == "stay" ? b.S("place") : b.S("type") == "transport" ? string.Join(" → ", b.A("legs").Objects().SelectMany(l => new[] { l.S("from"), l.S("to") }).Aggregate(new List<string>(), (a, s) => { if (a.LastOrDefault() != s) a.Add(s); return a; })) : b.S("name");
    public static int DayNumber(JsonObject p, JsonObject d) => p.Settings().I("dayStart") + J.Date(d.S("date")).DayNumber - J.Date(p.A("days")[0]!.S("date")).DayNumber;
    public static string Duration(int minutes) => minutes >= 60 ? $"{minutes / 60} 小时" + (minutes % 60 > 0 ? $" {minutes % 60} 分钟" : "") : $"{minutes} 分钟";
    public static decimal Round(decimal n) => decimal.Round(n, 2, MidpointRounding.AwayFromZero);
    public static decimal CostTotal(JsonObject cost) => Round(cost.N("amount") * (cost.S("basis") == "person" ? cost.I("count") : 1));
    public static IEnumerable<JsonObject> Costs(JsonObject item)
    {
        if (item["cost"] is JsonObject cost) yield return cost;
        if (item.S("type") == "transport")
            foreach (var leg in item.A("legs").Objects()) if (leg["cost"] is JsonObject fare) yield return fare;
    }
    public static decimal Planned(JsonObject item) => Costs(item).Sum(CostTotal);
    public static string CostText(JsonObject cost) => $"{cost.S("currency")} {cost.N("amount"):N2}" +
        (cost.S("basis") == "person" ? $" / 人 × {cost.I("count")}  ·  合计 {CostTotal(cost):N2}" : "  ·  合计");
    public static string AmountSummary(JsonObject item) => string.Join("；", Costs(item).GroupBy(c => c.S("currency")).Select(g => $"{g.Key} {g.Sum(CostTotal):N2}"));
    public static JsonObject? CombinedCost(JsonObject project, JsonObject item)
    {
        var groups = Costs(item).GroupBy(c => c.S("currency")).ToList();
        if (groups.Count == 0) return null;
        if (groups.Count == 1) return J.Obj(new { amount = groups[0].Sum(CostTotal), currency = groups[0].Key, basis = "total" });
        var total = Sum(project, Costs(item).Select(c => new CostRow("", "", "", c.S("currency"), CostTotal(c))));
        Contract.Require(total.Total.HasValue, "请先补全汇率，再将多币种交通转换为其他模块。");
        return J.Obj(new { amount = total.Total!.Value, currency = "CNY", basis = "total" });
    }
    public static List<CostRow> Rows(JsonObject project)
    {
        var rows = new List<CostRow>();
        var dates = project.A("days").Objects().ToDictionary(d => d.S("id"), d => d.S("date"));
        foreach (var (day, item) in project.Entries())
        {
            string category = Contract.Types[item.S("type")];
            if (item["cost"] is JsonObject cost) rows.Add(new(day.S("date"), category, Title(item), cost.S("currency"), CostTotal(cost)));
            if (item.S("type") != "transport") continue;
            foreach (var (leg, index) in item.A("legs").Objects().Select((leg, index) => (leg, index)))
                if (leg["cost"] is JsonObject fare)
                {
                    var departureDate = dates[leg.O("departure").S("dayId")];
                    rows.Add(new(departureDate, category, $"第 {index + 1} 程 · {leg.S("from")} → {leg.S("to")}", fare.S("currency"), CostTotal(fare)));
                }
        }
        return rows;
    }
    public static Totals Sum(JsonObject p, IEnumerable<CostRow>? rows = null)
    {
        var currencies = (rows ?? Rows(p)).GroupBy(r => r.Currency).ToDictionary(g => g.Key, g => Round(g.Sum(x => x.Amount))); var rates = p.Money().O("rates"); var missing = currencies.Where(c => c.Value > 0 && c.Key != "CNY" && !rates.ContainsKey(c.Key)).Select(c => c.Key).ToArray(); return new(currencies, missing, missing.Length > 0 ? null : Round(currencies.Sum(c => c.Value * (c.Key == "CNY" ? 1 : rates[c.Key]?.GetValue<decimal>() ?? 0))));
    }
    public static string Schedule(JsonObject b)
    {
        if (b.S("type") == "transport") { var l = b.A("legs")[0]!; return l.O("timing").S("mode") switch { "time" => l.O("departure").S("time"), "period" => l.O("timing").S("label"), _ => "" }; }
        var s = b.O("schedule"); return s.S("mode") switch { "period" => s.S("label"), "time" => string.Join(" — ", new[] { s.S("start"), s.S("end") }.Where(x => x != "")) + (s.I("endDayOffset") > 0 ? $" (+{s.I("endDayOffset")}天)" : ""), _ => "" };
    }
    public static string Details(JsonObject p, JsonObject b, bool costs = true, bool notes = true)
    {
        var lines = new List<string>(); if (b.S("type") == "transport") foreach (var (l, i) in b.A("legs").Objects().Select((l, i) => (l, i)))
            {
                var timing = l.O("timing"); string time = ""; if (timing.S("mode") == "duration") time = Duration(timing.I("minutes")); if (timing.S("mode") == "period") time = timing.S("label"); if (timing.S("mode") == "time") { string Point(JsonObject t) => p.A("days").Objects().First(d => d.S("id") == t.S("dayId")).S("date") + " " + t.S("time") + " " + t.S("zone"); time = Point(l.O("departure")) + " → " + Point(l.O("arrival")); var a = Contract.PointUtc(p, l.O("departure")); var z = Contract.PointUtc(p, l.O("arrival")); if (a != null && z != null) time += " · " + Duration((int)(z - a)!.Value.TotalMinutes); }
                if (costs && l["cost"] is JsonObject fare) time += (time == "" ? "" : "\n") + "金额：" + CostText(fare);
                lines.Add($"第{i + 1}程  {l.S("from")} → {l.S("to")}\n{string.Join(" · ", new[] { l.S("mode"), l.S("service"), l.S("seat"), time }.Where(x => x != ""))}");
            }
        else if (b.S("type") == "stay") lines.Add("行动：" + b.S("action")); else if (b.S("location") != "") lines.Add("地点：" + b.S("location"));
        if (b.S("reservation") != "") lines.Add("预约说明：" + b.S("reservation")); foreach (var (label, text) in BookingInfo.Fields(b)) lines.Add(label + "：" + text); if (costs && b["cost"] is JsonObject c) lines.Add($"金额：{c.S("currency")} {c.N("amount"):N2}" + (c.S("basis") == "person" ? $" / 人 × {c.I("count")}" : "")); if (notes && b.S("notes") != "") lines.Add("备注：" + b.S("notes")); return string.Join("\n", lines);
    }
    public static JsonObject Duplicate(JsonObject p)
    {
        var c = p.Copy(); c["id"] = J.Id(); c["name"] = p.S("name")[..Math.Min(196, p.S("name").Length)] + "（副本）"; foreach (var person in c.Settings().A("participants").Objects()) person["id"] = J.Id(); var map = c.A("days").Objects().ToDictionary(d => d.S("id"), _ => J.Id()); foreach (var d in c.A("days").Objects()) { d["id"] = map[d.S("id")]; foreach (var b in d.A("items").Objects()) { b["id"] = J.Id(); if (b.S("type") == "transport") foreach (var l in b.A("legs").Objects()) foreach (var key in new[] { "departure", "arrival" }) l.O(key)["dayId"] = map[l.O(key).S("dayId")]; } }
        Contract.Validate(c); return c;
    }
    public static void Reanchor(JsonObject p, JsonObject b, JsonObject source, JsonObject target)
    {
        if (b.S("type") != "transport" || source == target) return; var delta = J.Date(target.S("date")).DayNumber - J.Date(source.S("date")).DayNumber; foreach (var l in b.A("legs").Objects()) foreach (var key in new[] { "departure", "arrival" }) { var point = l.O(key); var old = p.A("days").Objects().First(d => d.S("id") == point.S("dayId")); var date = J.Date(old.S("date")).AddDays(delta).ToString("yyyy-MM-dd"); var next = p.A("days").Objects().FirstOrDefault(d => d.S("date") == date); Contract.Require(next != null, "目标行程日不足以容纳此交通安排，请先新增对应日期。"); point["dayId"] = next!.S("id"); }
    }
    public static void SortDays(JsonObject p) { var sorted = p.A("days").Objects().OrderBy(d => d.S("date")).ToList(); p.A("days").Clear(); foreach (var d in sorted) p.A("days").Add(d); }
}

public sealed class EditSession
{
    public JsonObject Project { get; private set; }
    readonly List<JsonObject> undo = [], redo = [];
    public bool CanUndo => undo.Count > 0; public bool CanRedo => redo.Count > 0;
    public EditSession(JsonObject project) { Contract.Validate(project); Project = project.Copy(); }
    public void Apply(Action<JsonObject> change) { var next = Project.Copy(); change(next); Planner.SortDays(next); Contract.Validate(next); if (next.ToJsonString() == Project.ToJsonString()) return; undo.Add(Project); if (undo.Count > 40) undo.RemoveAt(0); redo.Clear(); Project = next; }
    public void History(bool back) { var from = back ? undo : redo; var to = back ? redo : undo; if (from.Count == 0) return; to.Add(Project); Project = from[^1]; from.RemoveAt(from.Count - 1); }
}
