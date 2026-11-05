using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Trip.Core;

public sealed record Attachment(string Id, string Name, string File, long Size, DateTime Added)
{
    [JsonIgnore] public string SizeText => Size >= 1 << 20 ? $"{Size / 1048576d:0.0} MB" : $"{Math.Max(1, Size / 1024)} KB";
}

// Structured reservation fields of a bookable module (.trip v5 `bookingInfo`), as in TripIt or
// Tripsy: who it is booked with, the confirmation code, contact, link and the cancellation/payment
// deadline. Confirmation documents are files and travel only in the Windows package (.trippack).
public static class BookingInfo
{
    public const int MaxAttachments = 20;
    public const long MaxAttachmentBytes = 50L * 1024 * 1024;
    public static readonly string[] Keys = ["provider", "confirmation", "contact", "link", "deadline"];
    public static JsonObject Empty() => J.Obj(new { provider = "", confirmation = "", contact = "", link = "", deadline = "" });

    public static bool IsLink(string value) => value.Length <= 1000 && Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host != "";
    public static bool IsDate(string value) => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    public static string CheckLink(string value)
    {
        value = value.Trim(); if (value == "") return "";
        if (!value.Contains("://")) value = "https://" + value;
        Contract.Require(IsLink(value), "请输入有效的网址，例如 https://example.com。");
        return value;
    }
    public static string CheckDate(string value)
    {
        value = value.Trim();
        Contract.Require(value == "" || IsDate(value), "日期格式应为 YYYY-MM-DD。");
        return value;
    }
    public static void Validate(JsonObject info)
    {
        Contract.Require(info.S("provider").Length <= 200 && info.S("confirmation").Length <= 100 && info.S("contact").Length <= 200, "预订信息超出长度限制。");
        Contract.Require(info.S("link") == "" || IsLink(info.S("link")), "预订链接无效。");
        Contract.Require(info.S("deadline") == "" || IsDate(info.S("deadline")), "预订截止日期无效。");
    }

    // One entry per filled field, for module details, calendar descriptions and search.
    public static IEnumerable<(string Label, string Text)> Fields(JsonObject b)
    {
        if (b["bookingInfo"] is not JsonObject info) yield break;
        foreach (var (key, label) in new[] { ("provider", "预订平台"), ("confirmation", "确认号"), ("contact", "联系方式"), ("link", "预订链接"), ("deadline", "截止日期") })
            if (info.S(key) != "") yield return (label, info.S(key));
    }
    public static string Summary(JsonObject b, int attachments, DateOnly today)
    {
        var parts = new List<string>();
        if (b["bookingInfo"] is JsonObject info)
        {
            if (info.S("confirmation") != "") parts.Add("确认号 " + info.S("confirmation"));
            if (info.S("provider") != "") parts.Add(info.S("provider"));
            if (info.S("deadline") != "") { var date = DateOnly.ParseExact(info.S("deadline"), "yyyy-MM-dd", CultureInfo.InvariantCulture); parts.Add($"截止 {date:MM-dd}" + (b.S("booking") == "pending" && date < today ? "（已过期）" : "")); }
        }
        if (attachments > 0) parts.Add($"附件 {attachments}");
        return string.Join("  ·  ", parts);
    }
}
