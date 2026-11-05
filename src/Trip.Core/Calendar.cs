using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Trip.Core;

public sealed record CalendarOptions(bool DayOverview = true, int ReminderMinutes = 0, bool Costs = false);
public sealed record CalendarFile(string Text, int Events);

// iCalendar (RFC 5545) export. Every module becomes an event at its own time — each hotel action
// (check-in, back to hotel, check-out) included — in UTC, so Outlook, Google and Apple Calendar place
// them without VTIMEZONE blocks. Exporting requires every module to have a time (see Untimed).
// UIDs come from stable .trip ids, so importing an updated export replaces earlier events.
public static class CalendarExport
{
    public const string UidDomain = "trip-planner.local";
    // A start without an end is shown with the usual one-hour default instead of a zero-length moment.
    public static readonly TimeSpan DefaultLength = TimeSpan.FromHours(1);

    // A module is timed when it has a start (or end) time; transport needs a departure time on every leg.
    public static bool IsTimed(JsonObject b) => b.S("type") == "transport"
        ? b.A("legs").Objects().All(l => l.O("timing").S("mode") == "time" && l.O("departure").S("time") != "")
        : b.O("schedule").S("mode") == "time" && (b.O("schedule").S("start") != "" || b.O("schedule").S("end") != "");
    public static List<(JsonObject Day, JsonObject Item)> Untimed(JsonObject p) => p.Entries().Where(e => !IsTimed(e.Item)).ToList();

    public static CalendarFile Write(JsonObject p, CalendarOptions options, DateTime utcNow)
    {
        var lines = new List<string> { "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//TripPlanner//旅行规划 1.0//ZH", "CALSCALE:GREGORIAN", "METHOD:PUBLISH", "X-WR-CALNAME:" + Escape(p.S("name")), "X-WR-TIMEZONE:" + p.Settings().S("timeZone") };
        string stamp = Utc(utcNow), zone = p.Settings().S("timeZone"); int events = 0;
        void Event(string uid, string summary, string start, string end, string location, string description, bool busy, bool alarm)
        {
            lines.Add("BEGIN:VEVENT"); lines.Add("UID:" + uid + "@" + UidDomain); lines.Add("DTSTAMP:" + stamp);
            lines.Add(start); lines.Add(end); lines.Add("SUMMARY:" + Escape(summary));
            if (location != "") lines.Add("LOCATION:" + Escape(location));
            if (description != "") lines.Add("DESCRIPTION:" + Escape(description));
            // All-day overviews must not mark the day as busy.
            lines.Add("TRANSP:" + (busy ? "OPAQUE" : "TRANSPARENT"));
            if (alarm && options.ReminderMinutes > 0) { lines.Add("BEGIN:VALARM"); lines.Add("ACTION:DISPLAY"); lines.Add("DESCRIPTION:" + Escape(summary)); lines.Add($"TRIGGER:-PT{options.ReminderMinutes}M"); lines.Add("END:VALARM"); }
            lines.Add("END:VEVENT"); events++;
        }
        void Timed(string uid, string summary, DateTime start, DateTime? end, string location, string description) =>
            Event(uid, summary, "DTSTART:" + Utc(start), "DTEND:" + Utc(end is { } e && e > start ? e : start + DefaultLength), location, description, true, true);
        string Join(params string[] parts) => string.Join("\n", parts.Where(x => !string.IsNullOrWhiteSpace(x)));
        foreach (var d in p.A("days").Objects())
        {
            var date = J.Date(d.S("date"));
            if (options.DayOverview)
            {
                var outline = d.A("items").Objects().Select(b => { var time = Planner.Schedule(b); return (time == "" ? "" : time + "  ") + Summary(b); }).ToList();
                if (d.S("notes") != "") outline.Add("备注：" + d.S("notes"));
                Event("day-" + d.S("id"), $"DAY {Planner.DayNumber(p, d)} · {d.S("city")}", "DTSTART;VALUE=DATE:" + date.ToString("yyyyMMdd"), "DTEND;VALUE=DATE:" + date.AddDays(1).ToString("yyyyMMdd"), d.S("city"), string.Join("\n", outline), false, false);
            }
            foreach (var b in d.A("items").Objects().Where(IsTimed))
            {
                if (b.S("type") == "transport")
                {
                    foreach (var (l, index) in b.A("legs").Objects().Select((l, i) => (l, i)))
                    {
                        var start = Point(p, l.O("departure")); if (start == null) continue;
                        var info = new List<string> { $"第 {index + 1} 程  {l.S("from")} → {l.S("to")}" };
                        info.AddRange(new[] { l.S("mode"), l.S("service"), l.S("seat") }.Where(x => x != ""));
                        if (options.Costs && l["cost"] is JsonObject fare) info.Add("金额：" + Planner.CostText(fare));
                        info.AddRange(BookingInfo.Fields(b).Select(f => f.Label + "：" + f.Text));
                        string description = Join([.. info, b.S("reservation") == "" ? "" : "预约说明：" + b.S("reservation"), b.S("notes") == "" ? "" : "备注：" + b.S("notes")]);
                        string summary = string.Join(" ", new[] { l.S("mode"), l.S("service") }.Where(x => x != "")) + " · " + l.S("from") + " → " + l.S("to");
                        Timed(b.S("id") + "-" + (index + 1), summary, start.Value, l.O("arrival").S("time") == "" ? null : Point(p, l.O("arrival")), l.S("from"), description);
                    }
                    continue;
                }
                var s = b.O("schedule");
                var first = Local(date, s.S("start") != "" ? s.S("start") : s.S("end"), zone);
                DateTime? last = s.S("start") != "" && s.S("end") != "" ? Local(date.AddDays(s.I("endDayOffset")), s.S("end"), zone) : null;
                Timed(b.S("id"), Summary(b), first, last, b.S("type") == "stay" ? b.S("place") : b.S("location"), Join(Planner.Details(p, b, options.Costs, true), Checks(b)));
            }
        }
        lines.Add("END:VCALENDAR");
        var text = new StringBuilder(); foreach (var line in lines) Fold(text, line);
        return new(text.ToString(), events);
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
