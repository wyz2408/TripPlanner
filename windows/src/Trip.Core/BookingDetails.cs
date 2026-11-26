using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Trip.Core;

public static class BookingInfo
{
    public static readonly string[] Keys = ["provider", "contact", "deadline"];
    public static JsonObject Empty() => J.Obj(new { provider = "", contact = "", deadline = "" });

    public static bool IsDate(string value) => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    public static string CheckDate(string value)
    {
        value = value.Trim();
        Contract.Require(value == "" || IsDate(value), "日期格式应为 YYYY-MM-DD。");
        return value;
    }
    public static void Validate(JsonObject info)
    {
        Contract.Require(info.S("provider").Length <= 200 && info.S("contact").Length <= 200, "预订信息超出长度限制。");
        Contract.Require(info.S("deadline") == "" || IsDate(info.S("deadline")), "预订截止日期无效。");
    }

    // One entry per filled field, for module details, calendar descriptions and search.
    public static IEnumerable<(string Label, string Text)> Fields(JsonObject b)
    {
        if (b["bookingInfo"] is not JsonObject info) yield break;
        foreach (var (key, label) in new[] { ("provider", "预订平台"), ("contact", "联系方式"), ("deadline", "截止日期") })
            if (info.S(key) != "") yield return (label, info.S(key));
    }
    public static string Summary(JsonObject b, DateOnly today)
    {
        var parts = new List<string>();
        if (b["bookingInfo"] is JsonObject info)
        {
            if (info.S("provider") != "") parts.Add(info.S("provider"));
            if (info.S("deadline") != "") { var date = DateOnly.ParseExact(info.S("deadline"), "yyyy-MM-dd", CultureInfo.InvariantCulture); parts.Add($"截止 {date:MM-dd}" + (b.S("booking") == "pending" && date < today ? "（已过期）" : "")); }
        }
        return string.Join("  ·  ", parts);
    }
}
