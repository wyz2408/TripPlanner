using System.Text.Json.Nodes;

namespace Trip.Core;

public record CostRow(string Date, string Category, string Name, string Currency, decimal Amount, int? People = null);
public record Totals(Dictionary<string, decimal> Currencies, string[] Missing, decimal? Total);
public static class Planner
{
    public static JsonObject Create(string name) => J.Obj(new { id = J.Id(), name, description = "", notes = "", settings = new { dayStart = 1, timeZone = "Asia/Shanghai", participants = new[] { new { id = J.Id(), name = "我" } }, stayPlaces = Array.Empty<string>(), features = new { multiCurrency = false, multiTimezone = false, multiPeople = false, budget = true }, money = new { currency = "CNY", customCurrencies = new { }, rates = new { }, budget = (decimal?)null } }, days = Array.Empty<object>() });
    public static JsonObject Day(string date, string city) => J.Obj(new { id = J.Id(), date, city, notes = "", items = Array.Empty<object>() });
    public static JsonObject Leg(JsonObject p, string dayId, JsonObject? previous = null) => J.Obj(new { mode = "铁路", service = "", from = previous?.S("to") ?? "", to = "", seat = "", timing = new { mode = "none" }, departure = new { dayId = previous?.O("arrival").S("dayId") ?? dayId, time = "", zone = previous?.O("arrival").S("zone") ?? p.Settings().S("timeZone") }, arrival = new { dayId = previous?.O("arrival").S("dayId") ?? dayId, time = "", zone = previous?.O("arrival").S("zone") ?? p.Settings().S("timeZone") } });
    public static JsonObject Item(string type, JsonObject p, string dayId)
    {
        var b = J.Obj(new { id = J.Id(), type, notes = "" }); if (type == "transport") b["legs"] = new JsonArray(Leg(p, dayId)); else { b["schedule"] = J.Obj(new { mode = "none" }); if (type == "stay") { b["place"] = ""; b["action"] = "入住"; } else { b["name"] = ""; b["location"] = ""; if (type == "checklist") b["checks"] = new JsonArray(); } }
        if (Contract.HasBooking(b)) { b["booking"] = "unknown"; b["bookingInfo"] = BookingInfo.Empty(); }
        b["cost"] = null; return b;
    }
    public static JsonObject ReturnTransport(JsonObject outbound, string dayId)
    {
        if (outbound.S("type") != "transport") throw new ArgumentException("请选择交通模块。", nameof(outbound));
        var result = outbound.Copy();
        result["id"] = J.Id();
        result["booking"] = "unknown";
        result["bookingInfo"] = BookingInfo.Empty();
        result["overnight"] = false;
        var legs = result.A("legs");
        var reversed = new JsonArray();
        while (legs.Count > 0)
        {
            var index = legs.Count - 1;
            var back = legs[index]!.AsObject();
            legs.RemoveAt(index);
            var from = back.S("from");
            back["from"] = back.S("to");
            back["to"] = from;
            var departureZone = back.O("departure").S("zone");
            back["departure"] = J.Obj(new { dayId, time = "", zone = back.O("arrival").S("zone") });
            back["arrival"] = J.Obj(new { dayId, time = "", zone = departureZone });
            if (back.O("timing").S("mode") != "duration") back["timing"] = J.Obj(new { mode = "none" });
            reversed.Add(back);
        }
        result["legs"] = reversed;
        return result;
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
    public static string CostText(JsonObject cost, bool multiPeople = true) => !multiPeople
        ? $"{cost.S("currency")} {CostTotal(cost):N2}"
        : $"{cost.S("currency")} {cost.N("amount"):N2}" +
        (cost.S("basis") == "person" ? $" / 人 × {cost.I("count")}  ·  合计 {CostTotal(cost):N2}" : "  ·  合计");
    public static string AmountSummary(JsonObject item) => string.Join("；", Costs(item).GroupBy(c => c.S("currency")).Select(g => $"{g.Key} {g.Sum(CostTotal):N2}"));
    public static List<CostRow> Rows(JsonObject project)
    {
        bool multiPeople = project.Features().B("multiPeople");
        int? People(JsonObject cost) => multiPeople && cost.S("basis") == "person" ? cost.I("count") : null;
        var rows = new List<CostRow>();
        var dates = project.A("days").Objects().ToDictionary(d => d.S("id"), d => d.S("date"));
        foreach (var (day, item) in project.Entries())
        {
            string category = Contract.Types[item.S("type")];
            var legs = item.S("type") == "transport" ? item.A("legs").Objects().ToList() : null;
            string name = legs == null ? Title(item) : $"{legs[0].S("from")} → {legs[^1].S("to")}";
            if (item["cost"] is JsonObject cost)
            {
                var total = CostTotal(cost);
                if (item["stayPeriod"] is JsonObject period)
                {
                    var nights = project.A("days").Objects().SkipWhile(d => d.S("id") != period.S("start"))
                        .TakeWhile(d => d.S("id") != period.S("end")).ToList();
                    decimal allocated = 0;
                    for (int i = 0; i < nights.Count; i++)
                    {
                        decimal cumulative = Round(total * (i + 1) / nights.Count);
                        rows.Add(new(nights[i].S("date"), category, name, cost.S("currency"), cumulative - allocated, People(cost)));
                        allocated = cumulative;
                    }
                }
                else rows.Add(new(day.S("date"), category, name, cost.S("currency"), total, People(cost)));
            }
            if (legs == null) continue;
            foreach (var leg in legs)
                if (leg["cost"] is JsonObject fare)
                {
                    var departureDate = dates[leg.O("departure").S("dayId")];
                    rows.Add(new(departureDate, category, name, fare.S("currency"), CostTotal(fare), People(fare)));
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
                if (costs && l["cost"] is JsonObject fare) time += (time == "" ? "" : "\n") + "金额：" + CostText(fare, p.Features().B("multiPeople"));
                lines.Add($"第{i + 1}程  {l.S("from")} → {l.S("to")}\n{string.Join(" · ", new[] { l.S("mode"), l.S("service"), l.S("seat"), time }.Where(x => x != ""))}");
            }
        else if (b.S("type") == "stay") lines.Add("行动：" + b.S("action")); else if (b.S("location") != "") lines.Add("地点：" + b.S("location"));
        foreach (var (label, text) in BookingInfo.Fields(b)) lines.Add(label + "：" + text); if (costs && b["cost"] is JsonObject c) lines.Add("金额：" + CostText(c, p.Features().B("multiPeople"))); if (notes && b.S("notes") != "") lines.Add("备注：" + b.S("notes")); return string.Join("\n", lines);
    }
    public static JsonObject Duplicate(JsonObject p)
    {
        var c = p.Copy(); c["id"] = J.Id(); c["name"] = p.S("name")[..Math.Min(196, p.S("name").Length)] + "（副本）"; foreach (var person in c.Settings().A("participants").Objects()) person["id"] = J.Id(); var map = c.A("days").Objects().ToDictionary(d => d.S("id"), _ => J.Id()); foreach (var d in c.A("days").Objects()) { d["id"] = map[d.S("id")]; foreach (var b in d.A("items").Objects()) { b["id"] = J.Id(); if (b["stayPeriod"] is JsonObject period) foreach (var key in new[] { "start", "end" }) period[key] = map[period.S(key)]; if (b.S("type") == "transport") foreach (var l in b.A("legs").Objects()) foreach (var key in new[] { "departure", "arrival" }) l.O(key)["dayId"] = map[l.O(key).S("dayId")]; } }
        Contract.Validate(c); return c;
    }
    public static void Reanchor(JsonObject p, JsonObject b, JsonObject source, JsonObject target)
    {
        if (source == target) return;
        var days = p.A("days").Objects().ToList();
        int delta = J.Date(target.S("date")).DayNumber - J.Date(source.S("date")).DayNumber;
        string Shift(string id, string message)
        {
            var old = days.First(d => d.S("id") == id);
            int shifted = J.Date(old.S("date")).DayNumber + delta;
            return days.FirstOrDefault(d => J.Date(d.S("date")).DayNumber == shifted)?.S("id")
                ?? throw new InvalidDataException(message);
        }
        if (b["stayPeriod"] is JsonObject period)
        {
            const string message = "目标行程日不足以容纳此住宿区间，请先新增对应日期。";
            var start = Shift(period.S("start"), message);
            var end = Shift(period.S("end"), message);
            period["start"] = start; period["end"] = end;
        }
        if (b.S("type") != "transport") return;
        foreach (var leg in b.A("legs").Objects())
            foreach (var key in new[] { "departure", "arrival" })
            {
                var point = leg.O(key);
                point["dayId"] = Shift(point.S("dayId"), "目标行程日不足以容纳此交通安排，请先新增对应日期。");
            }
    }
    public static void SortDays(JsonObject p) { var sorted = p.A("days").Objects().OrderBy(d => d.S("date")).ToList(); p.A("days").Clear(); foreach (var d in sorted) p.A("days").Add(d); }
}

public sealed class EditSession
{
    JsonObject? current;
    byte[]? suspended;
    public string Name { get; private set; }
    public JsonObject Project => current ?? Unpack(suspended!);
    readonly List<byte[]> undo = [], redo = [];
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public EditSession(JsonObject project)
    {
        Contract.Validate(project);
        current = project.Copy();
        Name = project.S("name");
    }
    static byte[] Pack(JsonObject value)
    {
        using var buffer = new MemoryStream();
        using (var compressed = new System.IO.Compression.BrotliStream(buffer, System.IO.Compression.CompressionLevel.Fastest, true))
            System.Text.Json.JsonSerializer.Serialize(compressed, value);
        return buffer.ToArray();
    }
    static JsonObject Unpack(byte[] data)
    {
        using var buffer = new MemoryStream(data);
        using var stream = new System.IO.Compression.BrotliStream(buffer, System.IO.Compression.CompressionMode.Decompress);
        return JsonNode.Parse(stream)!.AsObject();
    }
    public void Suspend()
    {
        if (current == null) return;
        suspended = Pack(current);
        current = null;
    }
    public void Activate()
    {
        current ??= Unpack(suspended!);
        suspended = null;
    }
    public bool Apply(Action<JsonObject> change)
    {
        Activate();
        var next = Project.Copy();
        change(next); Planner.SortDays(next); Contract.Validate(next);
        if (JsonNode.DeepEquals(next, Project)) return false;
        undo.Add(Pack(Project));
        if (undo.Count > 40) undo.RemoveAt(0);
        redo.Clear(); current = next; Name = next.S("name");
        return true;
    }
    public void History(bool back)
    {
        var from = back ? undo : redo;
        var to = back ? redo : undo;
        if (from.Count == 0) return;
        var restored = Unpack(from[^1]);
        to.Add(suspended ?? Pack(Project));
        current = restored; suspended = null; Name = restored.S("name");
        from.RemoveAt(from.Count - 1);
    }
}
