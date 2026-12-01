using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Trip.Core;

public static class Contract
{
    public const string OldVersion = "该文件版本过旧，当前版本不支持打开。";
    public const string NewerVersion = "该文件由更新版本的旅行规划创建，请升级软件后再打开。";
    public const int MaxBytes = 10 * 1024 * 1024;
    // v5 adds `bookingInfo` to bookable modules; v4 files are still read and upgraded on load.
    public const decimal Version = 6.1m;
    public static readonly Dictionary<string, string> Types = new() { ["activity"] = "景点与活动", ["transport"] = "交通", ["stay"] = "住宿", ["meal"] = "餐饮", ["note"] = "自由备注", ["checklist"] = "事项清单" };
    public static readonly Dictionary<string, string> Currencies = new() { ["CNY"] = "人民币", ["JPY"] = "日元", ["GBP"] = "英镑", ["USD"] = "美元", ["EUR"] = "欧元", ["HKD"] = "港币", ["NZD"] = "新西兰元" };
    public static readonly string[] Zones = ["Asia/Shanghai", "Asia/Tokyo", "Europe/London", "Europe/Paris", "Asia/Singapore", "America/New_York", "America/Los_Angeles", "Pacific/Auckland", "UTC"];
    public static readonly string[] Modes = ["飞机", "铁路", "地铁", "公交", "步行", "驾车", "出租车", "轮船", "其他"];
    public static readonly Dictionary<string, string> Bookings = new() { ["unknown"] = "未设置", ["none"] = "无需预订", ["pending"] = "待预订", ["booked"] = "已预订" };
    public static void Require(bool ok, string message = "项目数据格式无效。") { if (!ok) throw new InvalidDataException(message); }
    static void Keys(JsonNode? node, params string[] keys) { Require(node is JsonObject); var o = node!.AsObject(); Require(o.Count == keys.Length && keys.All(o.ContainsKey), "项目字段缺失或包含不支持的字段。"); }
    static void Text(JsonNode? n, int max = 20000, bool named = false) { Require(n is JsonValue v && v.TryGetValue<string>(out var s) && s.Length <= max && (!named || !string.IsNullOrWhiteSpace(s)), named ? "名称或地点为空或过长。" : "文字格式无效或超出长度限制。"); }
    static void Name(JsonNode? n) => Text(n, 200, true);
    static void Number(JsonNode? n, decimal min, decimal max, bool integer = false) { Require(n is JsonValue && n.GetValueKind() == JsonValueKind.Number && decimal.TryParse(n.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) && x >= min && x <= max && (!integer || decimal.Truncate(x) == x), "数值超出范围或格式不正确。"); }
    static void Bool(JsonNode? n) => Require(n is JsonValue v && v.TryGetValue<bool>(out _));
    static void List(JsonNode? n, int min, int max) => Require(n is JsonArray a && a.Count >= min && a.Count <= max, "列表数量超出范围。");
    static bool Clock(string x) => x == "" || Regex.IsMatch(x, @"^([01]\d|2[0-3]):[0-5]\d$");
    static void NoDuplicateProperties(JsonElement e) { if (e.ValueKind == JsonValueKind.Object) { var seen = new HashSet<string>(); foreach (var x in e.EnumerateObject()) { Require(seen.Add(x.Name), "文件包含重复字段。"); NoDuplicateProperties(x.Value); } } else if (e.ValueKind == JsonValueKind.Array) foreach (var x in e.EnumerateArray()) NoDuplicateProperties(x); }
    public static JsonObject Read(string raw)
    {
        Require(Encoding.UTF8.GetByteCount(raw) <= MaxBytes, "项目文件超过 10 MiB。");
        JsonObject envelope;
        try { raw = raw.TrimStart('\uFEFF'); using var doc = JsonDocument.Parse(raw); NoDuplicateProperties(doc.RootElement); Require(doc.RootElement.ValueKind == JsonValueKind.Object, "不支持此项目文件格式或版本。"); envelope = JsonObject.Create(doc.RootElement.Clone())!; }
        catch (JsonException) { throw new InvalidDataException("文件内容损坏，无法读取。"); }
        catch (InvalidOperationException) { throw new InvalidDataException("不支持此项目文件格式或版本。"); }
        if (envelope["format"] is JsonValue f && f.TryGetValue<string>(out var format) && format == "trip-planner")
        {
            if (!envelope.ContainsKey("version") || envelope["version"] is JsonValue v && v.TryGetValue<decimal>(out var version) && version < 4) throw new InvalidDataException(OldVersion);
            if (envelope["version"] is JsonValue newer && newer.TryGetValue<decimal>(out var newerVersion) && newerVersion > Version) throw new InvalidDataException(NewerVersion);
        }
        Require(envelope["format"]?.ToJsonString() == "\"trip-planner\"" && envelope["version"] is JsonValue versionValue && versionValue.TryGetValue<decimal>(out var numericVersion) && numericVersion is 4 or 5 or 6 or Version, "不支持此项目文件格式或版本。");
        Keys(envelope, "format", "version", "project"); Require(envelope["project"] is JsonObject); var p = envelope.O("project");
        envelope.Remove("project");
        if (envelope["version"]!.GetValue<decimal>() == 4) Upgrade(p);
        if (envelope["version"]!.GetValue<decimal>() < 6 && p["days"] is JsonArray days)
            foreach (var item in days.OfType<JsonObject>().SelectMany(d => d["items"] as JsonArray ?? []).OfType<JsonObject>())
            {
                item.Remove("reservation");
                if (item["bookingInfo"] is JsonObject info) { info.Remove("link"); info.Remove("confirmation"); }
            }
        Validate(p); return p;
    }
    // v4 → v5: every bookable module gains an empty `bookingInfo`. Malformed input is left for Validate to reject.
    public static void Upgrade(JsonObject p)
    {
        if (p["days"] is not JsonArray days) return;
        foreach (var b in days.OfType<JsonObject>().SelectMany(d => d["items"] as JsonArray ?? []).OfType<JsonObject>())
            if (b["type"] is JsonValue && b["booking"] != null && !b.ContainsKey("bookingInfo")) b["bookingInfo"] = BookingInfo.Empty();
    }
    static readonly JsonSerializerOptions FileOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Write(JsonObject p)
    {
        Validate(p);
        var raw = JsonSerializer.Serialize(new { format = "trip-planner", version = Version, project = p }, FileOptions);
        Require(Encoding.UTF8.GetByteCount(raw) <= MaxBytes, "项目文件超过 10 MiB。");
        return raw;
    }
    public static bool HasBooking(JsonObject b) => b.S("type") != "checklist" && (b.S("type") != "stay" || b.S("action") == "入住");
    public static bool HasCost(JsonObject b) => b.S("type") != "stay" || b.S("action") == "入住";
    public static Dictionary<string, string> CurrencyMap(JsonObject p) => Currencies.Concat(p.Money().O("customCurrencies").Select(x => new KeyValuePair<string, string>(x.Key, x.Value!.GetValue<string>()))).ToDictionary(x => x.Key, x => x.Value);
    public static void Validate(JsonObject p)
    {
        try { ValidateInternal(p); }
        catch (InvalidDataException) { throw; }
        catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException or OverflowException or NullReferenceException or KeyNotFoundException) { throw new InvalidDataException("项目数据格式无效。", e); }
    }
    static void ValidateInternal(JsonObject p)
    {
        Keys(p, "id", "name", "description", "notes", "settings", "days"); Name(p["name"]); Text(p["description"], 500); Text(p["notes"]);
        var ids = new HashSet<string>(); void Claim(JsonNode? n) { Name(n); Require(ids.Add(n!.GetValue<string>()), "标识重复。"); }
        Claim(p["id"]);
        var s = p.Settings(); Keys(s, "dayStart", "timeZone", "participants", "stayPlaces", "features", "money"); Number(s["dayStart"], 0, 1, true); Require(Zones.Contains(s.S("timeZone")), "时区不受支持。");
        Keys(s["features"], "multiCurrency", "multiTimezone", "multiPeople", "budget"); foreach (var f in s.O("features")) Bool(f.Value);
        List(s["participants"], 1, 100); foreach (var person in s.A("participants")) { Keys(person, "id", "name"); Claim(person!["id"]); Name(person["name"]); }
        List(s["stayPlaces"], 0, 500); var places = new HashSet<string>(); foreach (var place in s.A("stayPlaces")) { Name(place); Require(places.Add(place!.GetValue<string>())); }
        var m = p.Money(); Keys(m, "currency", "customCurrencies", "rates", "budget"); Require(m["customCurrencies"] is JsonObject custom && custom.Count <= 50);
        foreach (var c in m.O("customCurrencies")) { Require(Regex.IsMatch(c.Key, "^[A-Z]{3,8}$") && !Currencies.ContainsKey(c.Key)); Name(c.Value); }
        var cs = CurrencyMap(p); Require(cs.ContainsKey(m.S("currency"))); if (m["budget"] != null) Number(m["budget"], 0, 999999999);
        Require(m["rates"] is JsonObject); foreach (var rate in m.O("rates")) { Require(rate.Key != "CNY" && cs.ContainsKey(rate.Key)); Number(rate.Value, 0.0000000000000000000000000001m, 1000000000); }
        List(p["days"], 0, 500); var days = p.A("days").Objects().ToList(); var dates = new HashSet<string>(); string last = "";
        foreach (var d in days) { Keys(d, "id", "date", "city", "notes", "items"); Claim(d["id"]); var date = d.S("date"); Require(Regex.IsMatch(date, @"^\d{4}-\d{2}-\d{2}$") && DateOnly.TryParseExact(date, "yyyy-MM-dd", out _) && dates.Add(date) && string.CompareOrdinal(date, last) > 0, "行程日期无效、重复或未按日期排序。"); last = date; Name(d["city"]); Text(d["notes"]); List(d["items"], 0, 1000); }
        var byId = days.ToDictionary(d => d.S("id"));
        foreach (var d in days) foreach (var b in d.A("items").Objects())
            {
                var type = b.S("type"); Require(Types.ContainsKey(type)); var fields = new List<string> { "id", "type", "notes" };
                fields.AddRange(type == "transport" ? ["legs"] : type == "stay" ? ["place", "action", "schedule"] : type == "checklist" ? ["name", "location", "schedule", "checks"] : ["name", "location", "schedule"]);
                if (type == "transport")
                    foreach (var key in new[] { "multiLeg", "overnight" })
                        if (b.ContainsKey(key)) { Bool(b[key]); fields.Add(key); }
                if (type == "stay" && HasCost(b) && b.ContainsKey("stayPeriod"))
                {
                    fields.Add("stayPeriod");
                    var period = b.O("stayPeriod"); Keys(period, "start", "end");
                    int start = days.FindIndex(x => x.S("id") == period.S("start"));
                    int end = days.FindIndex(x => x.S("id") == period.S("end"));
                    Require(start >= 0 && end > start, "离店行程日必须晚于入住行程日。");
                    Require(DateOnly.ParseExact(days[end].S("date"), "yyyy-MM-dd").DayNumber -
                        DateOnly.ParseExact(days[start].S("date"), "yyyy-MM-dd").DayNumber == end - start,
                        "请先补齐住宿区间缺少的行程日。");
                }
                if (HasBooking(b)) fields.AddRange(["booking", "bookingInfo"]); if (HasCost(b)) fields.Add("cost"); Keys(b, fields.ToArray()); Claim(b["id"]); Text(b["notes"]);
                if (HasBooking(b)) { Require(Bookings.ContainsKey(b.S("booking"))); var info = b["bookingInfo"]; Keys(info, BookingInfo.Keys); foreach (var key in BookingInfo.Keys) Text(info![key], 1000); BookingInfo.Validate(info!.AsObject()); }
                if (HasCost(b) && b["cost"] is not null) ValidateCost(b.O("cost"), cs);
                if (type != "transport")
                {
                    var sc = b.O("schedule"); switch (sc.S("mode")) { case "none": Keys(sc, "mode"); break; case "period": Keys(sc, "mode", "label"); Name(sc["label"]); break; case "time": Keys(sc, "mode", "start", "end", "endDayOffset"); Require(Clock(sc.S("start")) && Clock(sc.S("end"))); Text(sc["start"], 5); Text(sc["end"], 5); Number(sc["endDayOffset"], 0, DateOnly.MaxValue.DayNumber - J.Date(d.S("date")).DayNumber, true); Require(sc.I("endDayOffset") != 0 || sc.S("start") == "" || sc.S("end") == "" || string.CompareOrdinal(sc.S("end"), sc.S("start")) >= 0, "结束时间早于开始时间。"); break; default: Require(false); break; }
                    if (type == "stay") { Name(b["place"]); Require(new[] { "入住", "退房", "回酒店" }.Contains(b.S("action"))); }
                    else { Name(b["name"]); Text(b["location"], 500); if (type == "checklist") { List(b["checks"], 0, 1000); foreach (var check in b.A("checks")) { Keys(check, "text", "done"); Name(check!["text"]); Bool(check["done"]); } } }
                    continue;
                }
                List(b["legs"], 1, 30); DateTimeOffset? previous = null; int index = 0;
                foreach (var l in b.A("legs").Objects())
                {
                    Keys(l, l.ContainsKey("cost") ? ["mode", "service", "from", "to", "seat", "timing", "departure", "arrival", "cost"] : ["mode", "service", "from", "to", "seat", "timing", "departure", "arrival"]);
                    if (l["cost"] is not null) { ValidateCost(l.O("cost"), cs); Require(b["cost"] == null, "交通整体金额与分程金额不能同时填写。"); } Require(Modes.Contains(l.S("mode"))); Name(l["from"]); Name(l["to"]); Text(l["service"], 300); Text(l["seat"], 300); if (new[] { "步行", "驾车", "出租车" }.Contains(l.S("mode"))) Require(l.S("service") == "", "当前交通方式无需填写线路、班次或航班信息。");
                    var t = l.O("timing"); switch (t.S("mode")) { case "none": case "time": Keys(t, "mode"); break; case "duration": Keys(t, "mode", "minutes"); Number(t["minutes"], 1, 10080, true); break; case "period": Keys(t, "mode", "label"); Name(t["label"]); break; default: Require(false); break; }
                    foreach (var point in new[] { l.O("departure"), l.O("arrival") }) { Keys(point, "dayId", "time", "zone"); Require(byId.ContainsKey(point.S("dayId")), "交通关联的行程日不存在，请先调整交通日期。"); Text(point["time"], 5); Require(Clock(point.S("time")) && Zones.Contains(point.S("zone"))); Require(t.S("mode") == "time" || point.S("time") == ""); }
                    var a = l.O("departure"); var z = l.O("arrival"); Require(index++ != 0 || a.S("dayId") == d.S("id"), "交通模块应归属于第一程的出发行程日。"); Require(string.CompareOrdinal(byId[z.S("dayId")].S("date"), byId[a.S("dayId")].S("date")) >= 0, "到达行程日早于出发。");
                    var start = PointUtc(p, a); var end = PointUtc(p, z); Require(start is null || end is null || end >= start, "到达早于出发，请检查日期与时区。"); Require(previous is null || start is null || start >= previous, "下一程出发早于上一程到达。"); previous = end;
                }
            }
    }
    static void ValidateCost(JsonObject cost, Dictionary<string, string> currencies)
    {
        Keys(cost, cost.S("basis") == "person" ? ["amount", "currency", "basis", "count"] : ["amount", "currency", "basis"]);
        Number(cost["amount"], 0, 999999999);
        Require(currencies.ContainsKey(cost.S("currency")) && cost.S("basis") is "person" or "total");
        if (cost.S("basis") == "person") Number(cost["count"], 1, 100, true);
    }
    public static DateTimeOffset? PointUtc(JsonObject p, JsonObject point)
    {
        if (point.S("time") == "") return null;
        var day = p.A("days").Objects().First(d => d.S("id") == point.S("dayId")); var local = DateTime.SpecifyKind(DateTime.ParseExact(day.S("date") + " " + point.S("time"), "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Unspecified); var zone = TimeZoneInfo.FindSystemTimeZoneById(point.S("zone"));
        Require(!zone.IsInvalidTime(local), "该时刻因夏令时切换不存在，请调整时间。");
        // The format cannot encode a fold/UTC offset. Reject ambiguity instead of silently
        // choosing an instant that another client may interpret differently.
        Require(!zone.IsAmbiguousTime(local), "该时刻处于夏令时重复时段，项目文件无法区分，请选择明确的时刻。");
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone));
    }
}
