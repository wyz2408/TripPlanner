using System.Globalization;
using System.Text.Json.Serialization;

namespace Trip.Core;

public sealed record Attachment(string Id, string Name, string File, long Size, DateTime Added)
{
    [JsonIgnore] public string SizeText => Size >= 1 << 20 ? $"{Size / 1048576d:0.0} MB" : $"{Math.Max(1, Size / 1024)} KB";
}

// Reservation fields kept beside the .trip file (the shared v4 format has only free-text
// `reservation`): who it is booked with, the confirmation code, contact, link, the
// cancellation/payment deadline and the confirmation documents, as in TripIt or Tripsy.
public sealed class BookingDetails
{
    public const int MaxAttachments = 20;
    public const long MaxAttachmentBytes = 50L * 1024 * 1024;
    public string Provider { get; set; } = "";
    public string Confirmation { get; set; } = "";
    public string Contact { get; set; } = "";
    public string Link { get; set; } = "";
    public string Deadline { get; set; } = "";
    public List<Attachment> Attachments { get; set; } = [];

    [JsonIgnore] public bool IsEmpty => Provider == "" && Confirmation == "" && Contact == "" && Link == "" && Deadline == "" && Attachments.Count == 0;
    public BookingDetails Copy() => new() { Provider = Provider, Confirmation = Confirmation, Contact = Contact, Link = Link, Deadline = Deadline, Attachments = [.. Attachments] };

    public static string CheckLink(string value)
    {
        value = value.Trim(); if (value == "") return "";
        if (!value.Contains("://")) value = "https://" + value;
        Contract.Require(value.Length <= 1000 && Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host != "", "请输入有效的网址，例如 https://example.com。");
        return value;
    }
    public static string CheckDate(string value)
    {
        value = value.Trim();
        Contract.Require(value == "" || DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _), "日期格式应为 YYYY-MM-DD。");
        return value;
    }
    public void Validate()
    {
        Contract.Require(Provider.Length <= 200 && Confirmation.Length <= 100 && Contact.Length <= 200, "预订信息超出长度限制。");
        Contract.Require(CheckLink(Link) == Link.Trim() || Link == "", "请输入有效的网址。"); CheckDate(Deadline);
        Contract.Require(Attachments.Count <= MaxAttachments, $"每个模块最多 {MaxAttachments} 个附件。");
        Contract.Require(Attachments.Select(a => a.Id).Distinct().Count() == Attachments.Count && Attachments.All(a => a.Name.Length is > 0 and <= 260 && System.IO.Path.GetFileName(a.File) == a.File && a.File != ""), "附件记录无效。");
    }

    // One line per filled field, used for calendar descriptions and search.
    public IEnumerable<(string Label, string Text)> Fields()
    {
        if (Provider != "") yield return ("预订平台", Provider);
        if (Confirmation != "") yield return ("确认号", Confirmation);
        if (Contact != "") yield return ("联系方式", Contact);
        if (Link != "") yield return ("链接", Link);
        if (Deadline != "") yield return ("截止日期", Deadline);
        foreach (var a in Attachments) yield return ("附件", a.Name);
    }
    [JsonIgnore] public string Text => string.Join("\n", Fields().Where(f => f.Label != "附件").Select(f => f.Label + "：" + f.Text));
    public string Summary(DateOnly today, bool pending)
    {
        var parts = new List<string>();
        if (Confirmation != "") parts.Add("确认号 " + Confirmation);
        if (Provider != "") parts.Add(Provider);
        if (Deadline != "") { var date = DateOnly.ParseExact(Deadline, "yyyy-MM-dd", CultureInfo.InvariantCulture); parts.Add($"截止 {date:MM-dd}" + (pending && date < today ? "（已过期）" : "")); }
        if (Attachments.Count > 0) parts.Add($"附件 {Attachments.Count}");
        return string.Join("  ·  ", parts);
    }
}
