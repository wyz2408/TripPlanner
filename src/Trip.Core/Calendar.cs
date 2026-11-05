using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Trip.Core;

public sealed record CalendarOptions(bool DayOverview = true, int ReminderMinutes = 0, bool Costs = false);
public sealed record CalendarFile(string Text, int Events);

// iCalendar (RFC 5545) export. Timed modules and transport legs become events in UTC, so
// Outlook, Google and Apple Calendar place them correctly without VTIMEZONE blocks; each day
// can also appear as a free all-day overview. UIDs are derived from stable .trip ids, so
// importing an updated export replaces the earlier events instead of duplicating them.
public static class CalendarExport
{
    public const string UidDomain = "trip-planner.local";

    public static CalendarFile Write(JsonObject p, CalendarOptions options, DateTime utcNow, Func<string, string>? bookingText = null)
    {
        var lines = new List<string> { "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//TripPlanner//旅行规划 1.0//ZH", "CALSCALE:GREGORIAN", "METHOD:PUBLISH", "X-WR-CALNAME:" + Escape(p.S("name")), "X-WR-TIMEZONE:" + p.Settings().S("timeZone") };
        string stamp = Utc(utcNow); int events = 0; string zone = p.Settings().S("timeZone");
        string Booking(JsonObject b) => bookingText?.Invoke(b.S("id")) ?? "";
        void Event(string uid, string summary, string start, string? end, bool allDay, string location, string description, bool alarm)
        {
            lines.Add("BEGIN:VEVENT"); lines.Add("UID:" + uid + "@" + UidDomain); lines.Add("DTSTAMP:" + stamp);
            lines.Add(allDay ? "DTSTART;VALUE=DATE:" + start : "DTSTART:" + start);
            if (end != null) lines.Add(allDay ? "DTEND;VALUE=DATE:" + end : "DTEND:" + end);
            lines.Add("SUMMARY:" + Escape(summary));
            if (location != "") lines.Add("LOCATION:" + Escape(location));
            if (description != "") lines.Add("DESCRIPTION:" + Escape(description));
            // All-day overviews must not mark the whole day as busy.
            lines.Add("TRANSP:" + (allDay ? "TRANSPARENT" : "OPAQUE"));
            if (alarm && options.ReminderMinutes > 0) { lines.Add("BEGIN:VALARM"); lines.Add("ACTION:DISPLAY"); lines.Add("DESCRIPTION:" + Escape(summary)); lines.Add($"TRIGGER:-PT{options.ReminderMinutes}M"); lines.Add("END:VALARM"); }
            lines.Add("END:VEVENT"); events++;
        }
        foreach (var d in p.A("days").Objects())
        {
            var date = J.Date(d.S("date"));
            if (options.DayOverview)
            {
                var outline = d.A("items").Objects().Select(b => { var time = Planner.Schedule(b); return (time == "" ? "" : time + "  ") + Summary(b); }).ToList();
                if (d.S("notes") != "") outline.Add("备注：" + d.S("notes"));
                Event("day-" + d.S("id"), $"DAY {Planner.DayNumber(p, d)} · {d.S("city")}", date.ToString("yyyyMMdd"), date.AddDays(1).ToString("yyyyMMdd"), true, d.S("city"), string.Join("\n", outline), false);
            }
            foreach (var b in d.A("items").Objects())
            {
                string extra = Booking(b);
                if (b.S("type") == "transport")
                {
                    foreach (var (l, index) in b.A("legs").Objects().Select((l, i) => (l, i)))
                    {
                        if (l.O("timing").S("mode") != "time" || l.O("departure").S("time") == "") continue;
                        var start = Point(p, l.O("departure")); if (start == null) continue;
                        var end = l.O("arrival").S("time") == "" ? null : Point(p, l.O("arrival"));
                        var info = new List<string> { $"第 {index + 1} 程  {l.S("from")} → {l.S("to")}" };
                        info.AddRange(new[] { l.S("mode"), l.S("service"), l.S("seat") }.Where(x => x != ""));
                        if (options.Costs && l["cost"] is JsonObject fare) info.Add("金额：" + Planner.CostText(fare));
                        if (b.S("reservation") != "") info.Add("预约说明：" + b.S("reservation"));
                        if (extra != "") info.Add(extra);
                        if (b.S("notes") != "") info.Add("备注：" + b.S("notes"));
                        string summary = string.Join(" ", new[] { l.S("mode"), l.S("service") }.Where(x => x != "")) + " · " + l.S("from") + " → " + l.S("to");
                        Event(b.S("id") + "-" + (index + 1), summary, Utc(start.Value), end != null && end >= start ? Utc(end.Value) : null, false, l.S("from"), string.Join("\n", info), true);
                    }
                    continue;
                }
                var s = b.O("schedule"); if (s.S("mode") != "time" || s.S("start") == "" && s.S("end") == "") continue;
                // A module with only an end time is shown as a moment at that time.
                bool both = s.S("start") != "" && s.S("end") != "";
                var first = Local(date, s.S("start") != "" ? s.S("start") : s.S("end"), zone);
                var last = both ? Local(date.AddDays(s.I("endDayOffset")), s.S("end"), zone) : (DateTime?)null;
                string description = Planner.Details(p, b, options.Costs, true); if (extra != "") description += (description == "" ? "" : "\n") + extra;
                string location = b.S("type") == "stay" ? b.S("place") : b.S("location");
                Event(b.S("id"), Summary(b), Utc(first), last != null && last >= first ? Utc(last.Value) : null, false, location, description, true);
            }
        }
        lines.Add("END:VCALENDAR");
        var text = new StringBuilder(); foreach (var line in lines) Fold(text, line);
        return new(text.ToString(), events);
    }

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
        if (zone.IsAmbiguousTime(local)) return local - zone.GetAmbiguousTimeOffsets(local).Max();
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
