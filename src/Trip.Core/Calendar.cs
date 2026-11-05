using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Trip.Core;

public sealed record CalendarOptions(bool DayOverview = true, int ReminderMinutes = 0, bool Costs = false);
public sealed record CalendarFile(string Text, int Events);

// iCalendar (RFC 5545) export. Every module becomes at least one event: timed modules and transport
// legs in UTC (so Outlook, Google and Apple Calendar place them without VTIMEZONE blocks), untimed
// ones as all-day events, and a hotel check-in as one stay running to its check-out, as TripIt does.
// UIDs come from stable .trip ids, so importing an updated export replaces earlier events.
public static class CalendarExport
{
    public const string UidDomain = "trip-planner.local";
    // A start without an end is shown with the usual one-hour default instead of a zero-length moment.
    public static readonly TimeSpan DefaultLength = TimeSpan.FromHours(1);

    public static CalendarFile Write(JsonObject p, CalendarOptions options, DateTime utcNow, Func<string, string>? bookingText = null)
    {
        var lines = new List<string> { "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//TripPlanner//旅行规划 1.0//ZH", "CALSCALE:GREGORIAN", "METHOD:PUBLISH", "X-WR-CALNAME:" + Escape(p.S("name")), "X-WR-TIMEZONE:" + p.Settings().S("timeZone") };
        string stamp = Utc(utcNow), zone = p.Settings().S("timeZone"); int events = 0;
        var days = p.A("days").Objects().ToList(); var dates = days.ToDictionary(d => d.S("id"), d => J.Date(d.S("date")));
        void Timed(string uid, string summary, DateTime start, DateTime? end, string location, string description, bool busy = true) =>
            Event(uid, summary, "DTSTART:" + Utc(start), "DTEND:" + Utc(end is { } e && e > start ? e : start + DefaultLength), location, description, busy, true);
        void AllDay(string uid, string summary, DateOnly first, DateOnly last, string location, string description) =>
            Event(uid, summary, "DTSTART;VALUE=DATE:" + first.ToString("yyyyMMdd"), "DTEND;VALUE=DATE:" + (last > first ? last : first.AddDays(1)).ToString("yyyyMMdd"), location, description, false, false);
        void Event(string uid, string summary, string start, string end, string location, string description, bool busy, bool alarm)
        {
            lines.Add("BEGIN:VEVENT"); lines.Add("UID:" + uid + "@" + UidDomain); lines.Add("DTSTAMP:" + stamp);
            lines.Add(start); lines.Add(end); lines.Add("SUMMARY:" + Escape(summary));
            if (location != "") lines.Add("LOCATION:" + Escape(location));
            if (description != "") lines.Add("DESCRIPTION:" + Escape(description));
            // All-day entries and multi-day stays must not mark the time as busy.
            lines.Add("TRANSP:" + (busy ? "OPAQUE" : "TRANSPARENT"));
            if (alarm && options.ReminderMinutes > 0) { lines.Add("BEGIN:VALARM"); lines.Add("ACTION:DISPLAY"); lines.Add("DESCRIPTION:" + Escape(summary)); lines.Add($"TRIGGER:-PT{options.ReminderMinutes}M"); lines.Add("END:VALARM"); }
            lines.Add("END:VEVENT"); events++;
        }
        string Join(params string[] parts) => string.Join("\n", parts.Where(x => !string.IsNullOrWhiteSpace(x)));
        var entries = p.Entries().ToList();
        foreach (var d in days)
        {
            var date = dates[d.S("id")];
            if (options.DayOverview)
            {
                var outline = d.A("items").Objects().Select(b => { var time = Planner.Schedule(b); return (time == "" ? "" : time + "  ") + Summary(b); }).ToList();
                if (d.S("notes") != "") outline.Add("备注：" + d.S("notes"));
                AllDay("day-" + d.S("id"), $"DAY {Planner.DayNumber(p, d)} · {d.S("city")}", date, date, d.S("city"), string.Join("\n", outline));
            }
            foreach (var b in d.A("items").Objects())
            {
                string extra = bookingText?.Invoke(b.S("id")) ?? "";
                if (b.S("type") == "transport")
                {
                    foreach (var (l, index) in b.A("legs").Objects().Select((l, i) => (l, i)))
                    {
                        var t = l.O("timing");
                        var info = new List<string> { $"第 {index + 1} 程  {l.S("from")} → {l.S("to")}" };
                        info.AddRange(new[] { l.S("mode"), l.S("service"), l.S("seat") }.Where(x => x != ""));
                        if (t.S("mode") == "duration") info.Add("时长：" + Planner.Duration(t.I("minutes")));
                        if (options.Costs && l["cost"] is JsonObject fare) info.Add("金额：" + Planner.CostText(fare));
                        string description = Join([.. info, b.S("reservation") == "" ? "" : "预约说明：" + b.S("reservation"), extra, b.S("notes") == "" ? "" : "备注：" + b.S("notes")]);
                        string summary = string.Join(" ", new[] { l.S("mode"), l.S("service") }.Where(x => x != "")) + " · " + l.S("from") + " → " + l.S("to");
                        string uid = b.S("id") + "-" + (index + 1);
                        var start = t.S("mode") == "time" && l.O("departure").S("time") != "" ? Point(p, l.O("departure")) : null;
                        if (start != null) { Timed(uid, summary, start.Value, l.O("arrival").S("time") == "" ? null : Point(p, l.O("arrival")), l.S("from"), description); continue; }
                        // Untimed legs sit on their departure day; a period or duration is kept in the title.
                        string when = t.S("mode") switch { "period" => t.S("label") + " · ", _ => "" };
                        string length = t.S("mode") == "duration" ? $"（{Planner.Duration(t.I("minutes"))}）" : "";
                        var depart = dates[l.O("departure").S("dayId")];
                        AllDay(uid, when + summary + length, depart, depart, l.S("from"), description);
                    }
                    continue;
                }
                var s = b.O("schedule"); string location = b.S("type") == "stay" ? b.S("place") : b.S("location");
                string details = Join(Planner.Details(p, b, options.Costs, true), Checks(b), extra);
                bool timed = s.S("mode") == "time" && (s.S("start") != "" || s.S("end") != "");
                DateTime? first = timed ? Local(date, s.S("start") != "" ? s.S("start") : s.S("end"), zone) : null;
                DateTime? last = timed && s.S("start") != "" && s.S("end") != "" ? Local(date.AddDays(s.I("endDayOffset")), s.S("end"), zone) : null;
                if (b.S("type") == "stay" && b.S("action") == "入住" && CheckOut(entries, b) is { } checkout)
                {
                    var (outDay, outItem) = checkout; var outDate = dates[outDay.S("id")]; var os = outItem.O("schedule");
                    int nights = Math.Max(0, outDate.DayNumber - date.DayNumber);
                    string summary = $"住宿 · {b.S("place")}" + (nights > 0 ? $"（{nights} 晚）" : "");
                    string outTime = os.S("mode") == "time" && os.S("start") != "" ? os.S("start") : "";
                    string stay = Join($"入住：{date:yyyy-MM-dd} {(first != null ? s.S("start") : "")}".TrimEnd(), $"退房：{outDate:yyyy-MM-dd} {outTime}".TrimEnd(), details);
                    if (first != null && outTime != "") Timed(b.S("id"), summary, first.Value, Local(outDate, outTime, zone), location, stay, busy: false);
                    else AllDay(b.S("id"), summary, date, outDate, location, stay);
                    continue;
                }
                if (first != null) Timed(b.S("id"), Summary(b), first.Value, last, location, details);
                else AllDay(b.S("id"), (s.S("mode") == "period" ? s.S("label") + " · " : "") + Summary(b), date, date, location, details);
            }
        }
        lines.Add("END:VCALENDAR");
        var text = new StringBuilder(); foreach (var line in lines) Fold(text, line);
        return new(text.ToString(), events);
    }

    // The next check-out at the same place after this check-in, unless another check-in there comes first.
    static (JsonObject Day, JsonObject Item)? CheckOut(List<(JsonObject Day, JsonObject Item)> entries, JsonObject checkIn)
    {
        int from = entries.FindIndex(e => ReferenceEquals(e.Item, checkIn));
        foreach (var e in entries.Skip(from + 1).Where(e => e.Item.S("type") == "stay" && e.Item.S("place") == checkIn.S("place")))
        {
            if (e.Item.S("action") == "入住") return null;
            if (e.Item.S("action") == "退房") return e;
        }
        return null;
    }
    static string Checks(JsonObject b) => b.S("type") != "checklist" ? "" : string.Join("\n", b.A("checks").Objects().Select(c => (c.B("done") ? "☑ " : "☐ ") + c.S("text")));

    static string Summary(JsonObject b)
    {
        string title = Planner.Title(b);
        if (b.S("type") == "stay") return b.S("action") + " · " + title;
        return string.IsNullOrWhiteSpace(title) ? Contract.Types[b.S("type")] : title;
    }

    static DateTime? Point(JsonObject p, JsonObject point)
    {
        // Validation already rejects nonexistent or ambiguous transport times; stay defensive for exports.
        try { return Contract.PointUtc(p, point)?.UtcDateTime; } catch (InvalidDataException) { return null; }
    }

    // Local wall-clock time in the project's zone to UTC. A time skipped by a daylight-saving jump
    // moves forward by the gap; a repeated time uses its first (daylight) occurrence, as calendars do.
    public static DateTime Local(DateOnly date, string time, string zoneId)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture)), DateTimeKind.Unspecified);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        if (zone.IsInvalidTime(local)) local = local.AddHours(1);
        if (zone.IsAmbiguousTime(local)) return DateTime.SpecifyKind(local - zone.GetAmbiguousTimeOffsets(local).Max(), DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    static string Utc(DateTime value) => value.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
    public static string Escape(string text) => text.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\\n");

    // Content lines are folded at 75 octets without splitting a UTF-8 sequence; continuation lines start with a space.
    public static void Fold(StringBuilder output, string line)
    {
        int budget = 75, used = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            int size = rune.Utf8SequenceLength;
            if (used + size > budget) { output.Append("\r\n "); used = 1; }
            output.Append(rune.ToString()); used += size;
        }
        output.Append("\r\n");
    }
}
