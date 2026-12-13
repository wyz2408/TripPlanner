using System.Text.Json.Nodes;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using Trip.Core;

namespace Trip.Pdf;
public sealed record ExportOptions(string Mode = "itinerary", bool Costs = true, bool Notes = true, bool EachDay = false);
public sealed record PrintRun(string Text, double X, double Y, double Size, bool Bold, string Color);
public sealed record PrintBox(double X, double Y, double Width, double Height, string? Fill, string Stroke, double Radius = 6, double StrokeWidth = .75, bool TopCornersOnly = false);
public sealed class PrintPage { public List<PrintRun> Runs { get; } = []; public List<PrintBox> Boxes { get; } = []; }
public sealed record PrintLayout(double Width, double Height, List<PrintPage> Pages, string Title = "旅行规划");
public static class ExportService
{
    const string HeadingInk = "#1F3A5F", BodyInk = "#2B3A4A", MutedInk = "#5F6E7E";
    const string RuleInk = "#C9D4DE", CardStroke = "#D5DEE6", TableTint = "#E8F1FA";
    const string OutdoorRule = "#5F7893";
    const double OutdoorRuleWidth = 1;
    const double ModuleCorner = 12, BadgeCorner = 10, CategoryOffset = 2;
    const double CardRadius = 6, TimelineWidth = 52, TimelineRule = 56, CardOffset = 64;
    const double BottomReserve = 49;
    const double TableLeading = 16, ModuleTitleSize = 10, ModuleTypeSize = 9, ModuleTitleLeading = 16;
    const double SideMargin = 34;
    const double CardInset = 17, BodyTop = 6, BodyBottom = 7, HeaderPadding = 12, FieldIndent = 33;
    const double DetailSize = 9.5, LabelSize = 9, DetailLineHeight = 14.5, AmountRuleGap = 7.5, AmountRowHeight = 17.33, ModuleGap = 8.5;
    // Runs are drawn at Y + Size. Chinese glyphs in the embedded fonts have
    // their optical center about one third of an em above the baseline.
    static double CenterText(double centerY, double size) => centerY - size * .65;
    sealed record CardLine(string Text, string Label = "", double Indent = 40, bool Bold = false, string Color = HeadingInk, double Before = 0, int Leg = 0)
    {
        public double Height => Label == "金额" ? AmountRowHeight : DetailLineHeight;
        public double Space => Height + Before;
    }
    static ExportService() { PdfSharp.Fonts.GlobalFontSettings.FontResolver = new WindowsFontResolver(); }
    public static string FontFamily => WindowsFontResolver.DisplayFamily;
    public static readonly Dictionary<string, string> Modes = new() { ["itinerary"] = "详细行程", ["overview"] = "行程总览", ["budget"] = "预算摘要" };
    public static PrintLayout Layout(JsonObject p, ExportOptions options, string currentDay)
    {
        Contract.Validate(p); bool landscape = options.Mode != "itinerary"; double width = landscape ? 841.89 : 595.28, height = landscape ? 595.28 : 841.89; var pages = new List<PrintPage>(); PrintPage page = null!; double y = 0;
        using var measureDoc = new PdfDocument(); using var gfx = XGraphics.FromPdfPage(measureDoc.AddPage()); var fonts = new Dictionary<(double, bool), XFont>(); XFont Font(double size, bool bold) { if (!fonts.TryGetValue((size, bold), out var f)) fonts[(size, bold)] = f = new XFont(FontFamily, size, bold ? XFontStyleEx.Bold : XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode)); return f; }
        bool detailed = options.Mode == "itinerary";
        string pageRule = detailed ? OutdoorRule : RuleInk;
        double headerRuleWidth = detailed ? OutdoorRuleWidth : .75;
        double footerRuleWidth = detailed ? OutdoorRuleWidth : .5;
        double contentTop = 0;
        JsonObject? activeDay = null;
        void NewPage()
        {
            page = new(); pages.Add(page); y = 40;
            bool first = pages.Count == 1;
            if (first || !detailed)
            {
                string headerLabel = !first && activeDay != null ? $"DAY {Planner.DayNumber(p, activeDay)}" : Modes[options.Mode];
                double labelX = first ? SideMargin : width - SideMargin - gfx.MeasureString(headerLabel, Font(9, true)).Width;
                page.Runs.Add(new(headerLabel, labelX, y, 9, true, HeadingInk));
            }
            if (first) y += 18;
            double titleSize = first ? 22 : 12;
            foreach (var line in HeadingLines(p.S("name"), titleSize, width - (first ? 2 * SideMargin : 2 * SideMargin + 60)))
            { page.Runs.Add(new(line, SideMargin, y, titleSize, true, HeadingInk)); y += titleSize + 7; }
            if (first && p.S("description") != "")
                foreach (var line in Wrap(p.S("description"), 9, false, width - 2 * SideMargin))
                { page.Runs.Add(new(line, SideMargin, y, 9, false, BodyInk)); y += 14; }
            if (pages.Count == 1 && p.A("days").Count > 0)
            {
                var allDays = p.A("days").Objects().ToList();
                string summary = $"{allDays[0].S("date")} — {allDays[^1].S("date")}  ·  {allDays.Count} 个行程日";
                if (p.Features().B("multiPeople")) summary += $"  ·  出行人数：{p.Settings().A("participants").Count} 人";
                foreach (var line in Wrap(summary, 9, false, width - 2 * SideMargin))
                { page.Runs.Add(new(line, SideMargin, y, 9, false, BodyInk)); y += 14; }
            }
            page.Boxes.Add(new(SideMargin, y + 5, width - 2 * SideMargin, headerRuleWidth, pageRule, pageRule, 0));
            y += 18; contentTop = y;
            if (!first && activeDay != null)
            {
                foreach (var line in Wrap(DayContinuation(activeDay), 9, true, width - 2 * SideMargin))
                { page.Runs.Add(new(line, SideMargin, y, 9, true, BodyInk)); y += 14; }
                y += 8;
            }
        }
        void Ensure(double needed) { if (y + needed > height - 45) NewPage(); }
        var advances = new Dictionary<(System.Text.Rune Rune, double Size, bool Bold), double>();
        List<string> Wrap(string text, double size, bool bold, double maxWidth)
        {
            var result = new List<string>();
            var font = Font(size, bold);
            foreach (var paragraph in text.Replace("\r", "").Split('\n'))
            {
                if (paragraph.Length == 0 || (paragraph.Length <= 80 && gfx.MeasureString(paragraph, font).Width <= maxWidth))
                {
                    result.Add(paragraph);
                    continue;
                }
                int start = 0, end = 0;
                double widthUsed = 0;
                foreach (var rune in paragraph.EnumerateRunes())
                {
                    var key = (rune, size, bold);
                    if (!advances.TryGetValue(key, out double advance))
                        advances[key] = advance = gfx.MeasureString(rune.ToString(), font).Width;
                    if (end > start && widthUsed + advance > maxWidth)
                    {
                        result.Add(paragraph[start..end]);
                        start = end;
                        widthUsed = 0;
                    }
                    end += rune.Utf16SequenceLength;
                    widthUsed += advance;
                }
                result.Add(paragraph[start..]);
            }
            return result;
        }
        List<string> HeadingLines(string text, double size, double maxWidth)
        {
            var lines = Wrap(text, size, true, maxWidth);
            // Balance a short trailing line instead of stranding one or two
            // Chinese characters under a full-width document heading.
            if (lines.Count > 1 && gfx.MeasureString(lines[^1], Font(size, true)).Width < maxWidth * .3)
            {
                var previous = lines[^2].EnumerateRunes().ToList();
                string tail = lines[^1];
                while (previous.Count > 1)
                {
                    string before = string.Concat(previous.Select(r => r.ToString()));
                    string nextTail = previous[^1] + tail;
                    if (gfx.MeasureString(before, Font(size, true)).Width <= gfx.MeasureString(nextTail, Font(size, true)).Width) break;
                    previous.RemoveAt(previous.Count - 1); tail = nextTail;
                }
                lines[^2] = string.Concat(previous.Select(r => r.ToString())); lines[^1] = tail;
            }
            return lines;
        }
        string DayContinuation(JsonObject day) =>
            $"DAY {Planner.DayNumber(p, day)}  ·  {day.S("date")}  ·  {day.S("city")}（续）";

        double ContinuationRoom(JsonObject? day)
        {
            double header = 40 + HeadingLines(p.S("name"), 12, width - 2 * SideMargin - 60).Count * 19 + 18;
            double context = day == null ? 0 : Wrap(DayContinuation(day), 9, true, width - 2 * SideMargin).Count * 14 + 8;
            return height - BottomReserve - header - context;
        }
        void Text(string text, double size = 10, bool bold = false, string color = HeadingInk, double indent = 0, double gap = 5)
        {
            var lines = Wrap(text, size, bold, width - 2 * SideMargin - indent); foreach (var line in lines) { Ensure(size * 1.5); page.Runs.Add(new(line, SideMargin + indent, y, size, bold, color)); y += size * 1.5; }
            y += gap;
        }
        string? pendingSection = null;
        void Table(string[] headings, IEnumerable<string[]> data, double[] proportions, params int[] rightAligned)
        {
            double totalWidth = width - 2 * SideMargin; var widths = proportions.Select(v => v * totalWidth).ToArray();
            var dataRows = data.ToList();
            double firstHeight = dataRows.Count == 0 ? 25 : dataRows[0].Select((v, i) => Wrap(v, 9, false, widths[i] - 16).Count).Max() * TableLeading + 10;
            Ensure(32 + (pendingSection == null ? 0 : 38) + (firstHeight < height - 180 ? firstHeight : 56));
            if (pendingSection != null) { y += 6; Text(pendingSection, 13, true, HeadingInk, gap: 12); pendingSection = null; }
            void Header() { Ensure(56); page.Boxes.Add(new(SideMargin, y - 5, totalWidth, 27, TableTint, TableTint, CardRadius)); double x = SideMargin; for (int i = 0; i < headings.Length; i++) { double tx = rightAligned.Contains(i) ? x + widths[i] - 8 - gfx.MeasureString(headings[i], Font(9, true)).Width : x + 8; page.Runs.Add(new(headings[i], tx, CenterText(y + 8.5, 9), 9, true, BodyInk)); x += widths[i]; } y += 28; }
            Header(); int rowNumber = 0;
            foreach (var row in dataRows)
            {
                var wrapped = row.Select((v, i) => Wrap(v, 9, false, widths[i] - 16)).ToArray();
                int lines = wrapped.Max(x => x.Count), line = 0;
                double rowHeight = lines * TableLeading + 10;
                if (rowHeight < height - contentTop - 72 && y + rowHeight > height - 45) { NewPage(); Header(); }
                while (line < lines)
                {
                    if (y + 25 > height - 45) { NewPage(); Header(); }
                    int take = Math.Min(lines - line, Math.Max(1, (int)((height - 45 - y - 10) / TableLeading)));
                    double segmentHeight = take * TableLeading + 10;
                    string background = rowNumber % 2 == 0 ? "#FFFFFF" : "#F7F9FC";
                    page.Boxes.Add(new(SideMargin, y - 2, totalWidth, segmentHeight, background, background, 0));
                    page.Boxes.Add(new(SideMargin, y - 2 + segmentHeight, totalWidth, .75, RuleInk, RuleInk, 0));
                    double x = SideMargin;
                    for (int col = 0; col < wrapped.Length; col++)
                    {
                        int visibleLines = Math.Clamp(wrapped[col].Count - line, 0, take);
                        double center = y - 2 + segmentHeight / 2;
                        for (int n = 0; n < visibleLines; n++)
                        {
                            string value = wrapped[col][line + n];
                            double textX = rightAligned.Contains(col)
                                ? x + widths[col] - 8 - gfx.MeasureString(value, Font(9, false)).Width
                                : x + 8;
                            double lineCenter = center + (n - (visibleLines - 1) / 2d) * TableLeading;
                            page.Runs.Add(new(value, textX, CenterText(lineCenter, 9), 9, false, HeadingInk));
                        }
                        x += widths[col];
                    }
                    line += take;
                    y += segmentHeight;
                }
                rowNumber++;
            }
            y += 10;
        }
        void Section(string title) => pendingSection = title;
        double ModuleWidth(JsonObject item) => (width - 2 * SideMargin - CardOffset) * (item.S("type") == "transport" ? .86 : 1);

        List<CardLine> CardContent(JsonObject item, double cardWidth, bool wrapFields = true)
        {
            var lines = new List<CardLine>();
            int legNumber = 0;
            void Field(string label, string value, bool bold = false, double before = 3, string color = HeadingInk)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                var wrapped = wrapFields ? Wrap(value, DetailSize, bold, cardWidth - 2 * CardInset - FieldIndent) : [value];
                for (int i = 0; i < wrapped.Count; i++) lines.Add(new(wrapped[i], i == 0 ? label : "", FieldIndent, bold, color, i == 0 ? before : 0, legNumber));
            }
            if (Wrap(Planner.Schedule(item), 9, false, TimelineWidth).Count > 3) Field("安排", Planner.Schedule(item));
            if (item.S("type") == "transport")
            {
                foreach (var (leg, index) in item.A("legs").Objects().Select((l, i) => (l, i)))
                {
                    legNumber = index + 1;
                    Field((item["multiLeg"]?.GetValue<bool>() == true || item.A("legs").Count > 1) ? $"第{index + 1}程" : "行程", leg.S("from") + " → " + leg.S("to"), before: index == 0 ? 0 : 9, color: HeadingInk);
                    Field("", string.Join(" · ", new[] { leg.S("mode"), leg.S("service"), leg.S("seat") }.Where(s => s != "")), before: 1, color: BodyInk);
                    var timing = leg.O("timing"); var depart = leg.O("departure"); var arrive = leg.O("arrival");
                    if (timing.S("mode") == "time")
                    {
                        bool zones = p.Features().B("multiTimezone") || depart.S("zone") != arrive.S("zone");
                        string Point(JsonObject point) => p.A("days").Objects().First(d => d.S("id") == point.S("dayId")).S("date")[5..] + "  " + (point.S("time") == "" ? "时刻未定" : point.S("time")) + (zones ? "  " + point.S("zone") : "");
                        var a = Contract.PointUtc(p, depart); var z = Contract.PointUtc(p, arrive);
                        string duration = a != null && z != null ? Duration((int)(z.Value - a.Value).TotalMinutes) : "";
                        if (!zones && depart.S("dayId") == arrive.S("dayId"))
                            Field("时间", Point(depart) + " → " + (arrive.S("time") == "" ? "时刻未定" : arrive.S("time")) + (duration == "" ? "" : " · " + duration), color: HeadingInk);
                        else
                        {
                            Field("出发", Point(depart), color: HeadingInk); Field("到达", Point(arrive), before: 1, color: HeadingInk);
                            if (duration != "") Field("时长", duration, before: 1);
                        }
                    }
                    else if (timing.S("mode") == "duration") Field("时长", Duration(timing.I("minutes")));
                    else if (timing.S("mode") == "period") Field("时段", timing.S("label"));
                    if (timing.S("mode") != "time" && depart.S("dayId") != arrive.S("dayId"))
                        Field("日期", p.A("days").Objects().First(d => d.S("id") == depart.S("dayId")).S("date") + " → " + p.A("days").Objects().First(d => d.S("id") == arrive.S("dayId")).S("date"));
                    if (options.Costs && leg["cost"] is JsonObject fare) lines.Add(new(Planner.CostText(fare, p.Features().B("multiPeople")), "金额", Color: HeadingInk, Before: AmountRuleGap, Leg: legNumber));
                }
            }
            else if (item.S("type") == "stay") Field("行动", item.S("action"), before: 0);
            else Field("地点", item.S("location"), before: 0);
            legNumber = 0;
            if (options.Notes) Field("备注", item.S("notes"));
            if (item.S("type") == "checklist")
                foreach (var check in item.A("checks").Objects()) Field(check.B("done") ? "已完成" : "待办", check.S("text"));
            if (options.Costs && item["cost"] is JsonObject cost)
                lines.Add(new(Planner.CostText(cost, p.Features().B("multiPeople")), "金额", Color: HeadingInk, Before: AmountRuleGap));
            return lines;
        }
        void Card(JsonObject item, bool firstOfDay)
        {
            string kind = item.S("type");
            var (previousTint, previousAccent) = Palette(kind);
            var (outdoorTint, outdoorAccent, outdoorOutline) = OutdoorPalette(kind);
            string tint = MixColor(previousTint, outdoorTint, .20);
            string accent = MixColor(previousAccent, outdoorAccent, .20);
            string outline = MixColor(CardStroke, outdoorOutline, .20);
            string divider = MixColor(tint, "#FFFFFF", .40);
            double cardX = SideMargin + CardOffset, cardWidth = ModuleWidth(item);
            string type = Contract.Types[item.S("type")];
            double typeWidth = gfx.MeasureString(type, Font(ModuleTypeSize, true)).Width;
            double titleIndent = typeWidth + 12;
            bool booked = item.S("booking") is "pending" or "booked";
            var titles = Wrap(Planner.Title(item), ModuleTitleSize, true, cardWidth - 2 * CardInset - titleIndent - (booked ? 47 : 0));
            var content = CardContent(item, cardWidth);
            double headerHeight = HeaderPadding + titles.Count * ModuleTitleLeading;
            double fullHeight = headerHeight + (content.Count > 0 ? content.Sum(r => r.Space) + BodyTop + BodyBottom : 0);
            // Move complete modules as a unit only when they can fit on a fresh sheet.
            double availableOnContinuation = ContinuationRoom(activeDay);
            if (!firstOfDay && fullHeight <= availableOnContinuation && y + fullHeight > height - BottomReserve) NewPage();
            bool first = true; int offset = 0;
            do
            {
                double header = first ? headerHeight : 30;
                double minimum = header + (offset < content.Count ? BodyTop + BodyBottom + content[offset].Space : 0);
                if (y + minimum > height - BottomReserve) NewPage();
                double top = y, used = header + (content.Count > offset ? BodyTop + BodyBottom : 0);
                int take = 0;
                while (offset + take < content.Count && top + used + content[offset + take].Space <= height - BottomReserve)
                {
                    var line = content[offset + take];
                    if (take > 0 && line.Label != "金额" && line.Leg > 0 && line.Leg != content[offset + take - 1].Leg)
                    {
                        double legHeight = content.Skip(offset + take).TakeWhile(r => r.Leg == line.Leg).Sum(r => r.Space);
                        if (top + used + legHeight > height - BottomReserve) break;
                    }
                    used += line.Space;
                    take++;
                }
                if (content.Count == 0)
                    page.Boxes.Add(new(cardX, top, cardWidth, header, tint, tint, ModuleCorner));
                else
                {
                    page.Boxes.Add(new(cardX, top, cardWidth, used, "#FFFFFF", "#FFFFFF", ModuleCorner));
                    page.Boxes.Add(new(cardX, top, cardWidth, header, tint, tint, ModuleCorner, TopCornersOnly: true));
                }
                page.Boxes.Add(new(cardX, top, cardWidth, used, null, outline, ModuleCorner, 1));
                page.Boxes.Add(new(SideMargin + TimelineRule, top, OutdoorRuleWidth, used + ModuleGap, OutdoorRule, OutdoorRule, 0));
                if (first)
                {
                    double firstLineCenter = top + header / 2 - (titles.Count - 1) * ModuleTitleLeading / 2;
                    string schedule = Planner.Schedule(item);
                    bool clock = !string.IsNullOrEmpty(schedule) && char.IsAsciiDigit(schedule[0]) && schedule.Contains(':');
                    string[] times = clock ? schedule.Split(" — ") : [schedule];
                    double timeSize = clock && times.Length == 1 ? 10 : 9;
                    if (!clock && gfx.MeasureString(schedule, Font(9, false)).Width > TimelineWidth
                        && gfx.MeasureString(schedule, Font(8.5, false)).Width <= TimelineWidth)
                        timeSize = 8.5;
                    var timeline = times.SelectMany(time => Wrap(time, timeSize, clock, TimelineWidth)).ToList();
                    if (timeline.Count > 3) timeline = ["见安排"];
                    for (int i = 0; i < timeline.Count; i++)
                    {
                        string time = timeline[i];
                        double timeX = SideMargin + TimelineWidth - gfx.MeasureString(time, Font(timeSize, clock)).Width;
                        page.Runs.Add(new(time, timeX, CenterText(firstLineCenter + (i - (timeline.Count - 1) / 2d) * 11, timeSize), timeSize, clock, clock ? BodyInk : MutedInk));
                    }
                    page.Runs.Add(new(type, cardX + CardInset - CategoryOffset, CenterText(firstLineCenter, ModuleTypeSize), ModuleTypeSize, true, accent));
                    page.Boxes.Add(new(cardX + CardInset + 6 + typeWidth - CategoryOffset / 2, firstLineCenter - 5.5, 2, 11, divider, divider, 0));
                    if (booked)
                    {
                        string label = Contract.Bookings[item.S("booking")];
                        double badgeWidth = gfx.MeasureString(label, Font(8, false)).Width + 12;
                        double badgeX = cardX + cardWidth - badgeWidth - CardInset;
                        bool confirmed = item.S("booking") == "booked";
                        double badgeY = firstLineCenter - 7.5;
                        if (confirmed)
                        {
                            page.Boxes.Add(new(badgeX, badgeY, badgeWidth, 15, "#CDE8D8", "#CDE8D8", BadgeCorner));
                            page.Boxes.Add(new(badgeX, badgeY, badgeWidth, 15, null, "#2F6B4F", BadgeCorner, 1));
                        }
                        else
                            page.Boxes.Add(new(badgeX, badgeY, badgeWidth, 15, "#FFFFFF", "#78511C", BadgeCorner));
                        page.Runs.Add(new(label, badgeX + 6, CenterText(firstLineCenter, 8), 8, false, confirmed ? "#1E5E3A" : "#78511C"));
                    }
                    for (int i = 0; i < titles.Count; i++) page.Runs.Add(new(titles[i], cardX + CardInset + titleIndent, CenterText(firstLineCenter + i * ModuleTitleLeading, ModuleTitleSize), ModuleTitleSize, true, HeadingInk));
                }
                else
                {
                    string title = Contract.Types[item.S("type")] + " · " + Planner.Title(item);
                    page.Runs.Add(new(Wrap(title, 9, true, cardWidth - 52)[0], cardX + CardInset, CenterText(top + header / 2, 9), 9, true, BodyInk));
                    page.Runs.Add(new("（续）", cardX + cardWidth - 36, CenterText(top + header / 2, 8), 8, false, accent));
                }
                y = top + header + BodyTop;
                for (int i = 0; i < take; i++)
                {
                    var row = content[offset + i]; y += row.Before;
                    if (row.Label != "金额" && i > 0 && row.Leg > 1 && content[offset + i - 1].Leg < row.Leg)
                        page.Boxes.Add(new(cardX + CardInset, y - row.Before / 2, cardWidth - 2 * CardInset, OutdoorRuleWidth, divider, divider, 0));
                    bool amount = row.Label == "金额";
                    double rowCenter = y + row.Height / 2;
                    if (amount)
                    {
                        double ruleY = y - row.Before / 2;
                        if (i > 0)
                            page.Boxes.Add(new(cardX + CardInset, ruleY, cardWidth - 2 * CardInset, OutdoorRuleWidth, divider, divider, 0));

                        double lowerEdge = top + used - 1;
                        if (i + 1 < take)
                            lowerEdge = y + row.Height + content[offset + i + 1].Before / 2;
                        double upperEdge = i > 0 ? ruleY + OutdoorRuleWidth : top + header;
                        rowCenter = (upperEdge + lowerEdge) / 2;

                        if (row.Leg > 0 && i == 0)
                            page.Runs.Add(new($"第{row.Leg}程", cardX + CardInset, CenterText(rowCenter, 8.5), 8.5, false, BodyInk));
                    }
                    string text = amount ? "金额：" + row.Text : row.Text;
                    if (!amount && row.Label != "")
                        page.Runs.Add(new(row.Label, cardX + CardInset, CenterText(rowCenter, LabelSize), LabelSize, false, MutedInk));
                    double textX = amount ? cardX + cardWidth - CardInset - gfx.MeasureString(text, Font(DetailSize, row.Bold)).Width : cardX + CardInset + row.Indent;
                    page.Runs.Add(new(text, textX, CenterText(rowCenter, DetailSize), DetailSize, row.Bold, row.Color));
                    y += row.Height;
                }
                offset += take; y = top + used + ModuleGap; first = false;
                if (offset < content.Count) NewPage();
            } while (offset < content.Count);
        }
        NewPage(); var days = p.A("days").Objects().ToList();
        if (options.Mode is "itinerary" or "overview")
        {
            foreach (var (d, index) in days.Select((d, i) => (d, i)))
            {
                activeDay = null;
                if (index > 0 && options.EachDay && options.Mode == "itinerary") NewPage();
                string[] OverviewRow(JsonObject item) =>
                [
                    Planner.Schedule(item),
                    Contract.Types[item.S("type")] + "\n" + Planner.Title(item),
                    (string.Join("\n", CardContent(item, 0, wrapFields: false).Select(r => (r.Label == "" ? "" : (r.Label == "金额" && r.Leg > 0 ? $"第{r.Leg}程金额" : r.Label) + "：") + r.Text))
                        + (item.S("booking") is "pending" or "booked" ? "\n预订：" + Contract.Bookings[item.S("booking")] : "")).TrimStart('\n')
                ];
                var overviewRows = options.Mode == "overview" ? d.A("items").Objects().Select(OverviewRow).ToList() : [];
                double required = 110;
                if (options.Mode == "itinerary" && d.A("items").Objects().FirstOrDefault() is { } firstItem)
                {
                    double cw = ModuleWidth(firstItem);
                    double titleSpace = cw - 2 * CardInset - 12 - gfx.MeasureString(Contract.Types[firstItem.S("type")], Font(ModuleTypeSize, true)).Width - (firstItem.S("booking") is "pending" or "booked" ? 47 : 0);
                    var firstContent = CardContent(firstItem, cw);
                    double firstHeader = HeaderPadding + Wrap(Planner.Title(firstItem), ModuleTitleSize, true, titleSpace).Count * ModuleTitleLeading;
                    double firstRow = firstContent.Count == 0 ? 0 : BodyTop + BodyBottom + firstContent[0].Space;
                    double firstCardHeight = firstHeader + (firstContent.Count == 0 ? 0 : BodyTop + BodyBottom + firstContent.Sum(r => r.Space));
                    double headingHeight = 37 + (d.S("city") == "" ? 0 : 5 + Wrap(d.S("city"), 16, true, width - 2 * SideMargin).Count * 24)
                        + (options.Notes && d.S("notes") != "" ? Wrap(d.S("notes"), 9, false, width - 2 * SideMargin).Count * 13.5 + 5 : 0);
                    double room = ContinuationRoom(null);
                    bool needsWholeCard = firstCardHeight <= ContinuationRoom(d);
                    required = headingHeight + (needsWholeCard && headingHeight + firstCardHeight <= room ? firstCardHeight : firstHeader + firstRow);
                }
                if (overviewRows.Count > 0)
                {
                    double[] columns = [.14, .27, .59];
                    double firstRowHeight = overviewRows[0].Select((text, col) => Wrap(text, 9, false, columns[col] * (width - 2 * SideMargin) - 14).Count).Max() * TableLeading + 10;
                    double headingHeight = 19 + (d.S("city") == "" ? 0 : Wrap(d.S("city"), 16, true, width - 2 * SideMargin).Count * 24 + 6)
                        + (options.Notes && d.S("notes") != "" ? Wrap(d.S("notes"), 9, false, width - 2 * SideMargin).Count * 13.5 + 6 : 0);
                    required = Math.Min(height - contentTop - 50, headingHeight + 28 + firstRowHeight);
                }
                if (y > contentTop + 1) y += 18;
                if (options.Mode == "itinerary" && y + required > height - BottomReserve && y > 60) NewPage();
                else if (options.Mode == "overview" && y > contentTop + 1) Ensure(required);
                var dayLabel = $"DAY {Planner.DayNumber(p, d)}";
                var dayWidth = gfx.MeasureString(dayLabel, Font(9, true)).Width + 16;
                page.Boxes.Add(new(SideMargin, y, dayWidth, 19, HeadingInk, HeadingInk, 4));
                page.Runs.Add(new(dayLabel, SideMargin + 8, CenterText(y + 9.5, 9), 9, true, "#FFFFFF"));
                page.Runs.Add(new(d.S("date"), SideMargin + dayWidth + 11, CenterText(y + 9.5, 9), 9, false, BodyInk));
                y += 25;
                activeDay = d;
                if (d.S("city") != "") Text(d.S("city"), 16, true, HeadingInk, gap: 5);
                if (options.Notes && d.S("notes") != "") Text(d.S("notes"), 9, false, BodyInk, gap: 5);
                page.Boxes.Add(new(SideMargin, y, width - 2 * SideMargin, headerRuleWidth, pageRule, pageRule, 0)); y += 12;
                if (options.Mode == "overview") Table(["时间", "类别 / 事项", "安排详情"], overviewRows, [.14, .27, .59]);
                else if (d.A("items").Count == 0) Text("当天暂无安排", 9, false, BodyInk, 56, 12);
                else foreach (var (item, itemIndex) in d.A("items").Objects().Select((item, itemIndex) => (item, itemIndex))) Card(item, itemIndex == 0);
            }
            activeDay = null;
            if (options.Notes && p.S("notes") != "") { Ensure(40); Text("项目备注", 12, true); Text(p.S("notes"), 10, false, BodyInk); }
        }
        else if (options.Mode == "budget")
        {
            var dateSet = days.Select(d => d.S("date")).ToHashSet(); var rows = Planner.Rows(p).Where(r => dateSet.Contains(r.Date)).ToList(); var totals = Planner.Sum(p, rows); string Money(decimal? n) => n == null ? "汇率待填写" : $"CNY {n:N2}";
            if (options.Costs)
            {
                Ensure(84);
                var metrics = new[] {
                    ("预算上限 · 人民币", p.Money()["budget"] == null ? "未设置" : Money(p.Money().N("budget"))),
                    ("计划费用 · 人民币", Money(totals.Total)),
                    ("剩余预算 · 人民币", p.Money()["budget"] == null || totals.Total == null ? "—" : Money(p.Money().N("budget") - totals.Total))
                };
                double metricWidth = (width - 2 * SideMargin - 20) / 3;
                for (int i = 0; i < metrics.Length; i++)
                {
                    double x = SideMargin + i * (metricWidth + 10);
                    page.Boxes.Add(new(x, y, metricWidth, 62, i == 1 ? TableTint : "#F5F8FC", CardStroke, CardRadius));
                    page.Runs.Add(new(metrics[i].Item1, x + 12, CenterText(y + 20, 9), 9, false, BodyInk));
                    double numberSize = 13;
                    while (numberSize > 8 && gfx.MeasureString(metrics[i].Item2, Font(numberSize, true)).Width > metricWidth - 24) numberSize -= .5;
                    page.Runs.Add(new(metrics[i].Item2, x + 12, CenterText(y + 42, numberSize), numberSize, true, HeadingInk));
                }
                y += 76;
                Text("原币合计   " + (totals.Currencies.Count == 0 ? "暂无费用" : string.Join("    /    ", totals.Currencies.Select(c => $"{c.Key} {c.Value:N2}"))), 9, false, BodyInk, gap: 12);
            }
            else Text("金额已隐藏", 11);
            Ensure(230);
            double panelWidth = (width - 2 * SideMargin - 16) / 2, panelTop = y;
            var categories = Contract.Types.Select(c => (Label: c.Value, Total: Planner.Sum(p, rows.Where(r => r.Category == c.Value)).Total, Accent: Palette(c.Key).Accent)).ToList();
            var daily = days.Select(d => (Label: d.S("date")[5..] + " · " + d.S("city"), Total: Planner.Sum(p, rows.Where(r => r.Date == d.S("date"))).Total, Accent: HeadingInk)).ToList();
            int capacity = Math.Max(6, (int)((height - 58 - panelTop - 52) / 28));
            int shownDays = Math.Min(daily.Count, capacity);
            double panelHeight = 50 + Math.Max(6, shownDays) * 28;
            void Panel(string title, double x, IEnumerable<(string Label, decimal? Total, string Accent)> entries)
            {
                page.Boxes.Add(new(x, panelTop, panelWidth, panelHeight, "#FFFFFF", "#B8C6D6", 7));
                page.Runs.Add(new(title, x + 14, CenterText(panelTop + 18, 12), 12, true, HeadingInk));
                page.Runs.Add(new("合计（人民币）", x + panelWidth - 80, CenterText(panelTop + 18, 8), 8, false, BodyInk));
                page.Boxes.Add(new(x + 14, panelTop + 37, panelWidth - 28, .4, RuleInk, RuleInk, 0));
                int i = 0;
                foreach (var entry in entries)
                {
                    double rowY = panelTop + 48 + i++ * 28;
                    string label = Wrap(entry.Label, 9, false, panelWidth - 146)[0];
                    // Long city lists continue in the full daily table below.
                    if (label != entry.Label) label = Wrap(entry.Label, 9, false, panelWidth - 156)[0] + "…";
                    page.Runs.Add(new(label, x + 14, CenterText(rowY + 5, 9), 9, false, HeadingInk));
                    string amount = options.Costs ? Money(entry.Total) : "已隐藏";
                    page.Runs.Add(new(amount, x + panelWidth - 14 - gfx.MeasureString(amount, Font(9, false)).Width, CenterText(rowY + 5, 9), 9, false, HeadingInk));
                    if (options.Costs && entry.Total > 0 && totals.Total > 0)
                    {
                        double barWidth = (double)(entry.Total.Value / totals.Total.Value) * (panelWidth - 28);
                        page.Boxes.Add(new(x + 14, rowY + 16, Math.Max(1, barWidth), 2, entry.Accent, entry.Accent, 1));
                    }
                }
            }
            Panel("费用分类", SideMargin, categories);
            Panel("每日费用", SideMargin + 16 + panelWidth, daily.Take(shownDays));
            y = panelTop + panelHeight + 16;
            if (shownDays < days.Count || daily.Any(d => Wrap(d.Label, 9, false, panelWidth - 146).Count > 1))
            {
                Section("每日费用明细");
                Table(["日期 / 城市", "合计（人民币）"], days.Select(d => new[] { d.S("date") + " · " + d.S("city"), options.Costs ? Money(Planner.Sum(p, rows.Where(r => r.Date == d.S("date"))).Total) : "已隐藏" }), [.7, .3], 1);
            }
            Section("费用明细");
            Table(["日期", "类别", "事项", "原币金额", "合计（人民币）"], rows.Select(r => new[] { r.Date, r.Category, r.Name, options.Costs ? $"{r.Currency} {r.Amount:N2}" : "已隐藏", options.Costs ? Money(Planner.Sum(p, [r]).Total) : "已隐藏" }), [.13, .13, .38, .18, .18], 3, 4);
        }
        foreach (var (pg, i) in pages.Select((pg, i) => (pg, i))) { pg.Boxes.Add(new(SideMargin,height-37,width - 2 * SideMargin,footerRuleWidth,pageRule,pageRule,0)); pg.Runs.Add(new("旅行规划 · " + Modes[options.Mode], SideMargin, height - 24, 8, false, MutedInk)); pg.Runs.Add(new($"{i + 1} / {pages.Count}", width - SideMargin - 42, height - 24, 8, false, BodyInk)); }
        if (detailed)
        {
            var inkColors = new Dictionary<string, string>();
            foreach (var sheet in pages)
                for (int i = 0; i < sheet.Runs.Count; i++)
                {
                    var run = sheet.Runs[i];
                    if (run.Color == "#FFFFFF") continue;
                    if (!inkColors.TryGetValue(run.Color, out var darker))
                        inkColors[run.Color] = darker = MixColor(run.Color, "#000000", 1 - .93 * .90);
                    sheet.Runs[i] = run with { Color = darker };
                }
        }
        var decorationColors = new Dictionary<(string Color, double Lighten), string>();
        string Lighten(string color, double amount)
        {
            if (color == "#FFFFFF") return color;
            if (!decorationColors.TryGetValue((color, amount), out var lighter))
                decorationColors[(color, amount)] = lighter = MixColor(color, "#FFFFFF", amount);
            return lighter;
        }
        foreach (var sheet in pages)
            for (int i = 0; i < sheet.Boxes.Count; i++)
            {
                var box = sheet.Boxes[i];
                bool rule = box.Radius == 0 && box.Fill == box.Stroke && (box.Width <= 2 || box.Height <= 1);
                double amount = rule ? .10 : .15;
                sheet.Boxes[i] = box with { Fill = box.Fill == null ? null : Lighten(box.Fill, amount), Stroke = Lighten(box.Stroke, amount) };
            }
        string title = p.S("name");
        if (days.Count > 0) title += $" {days[0].S("date")} – {days[^1].S("date")}";
        return new(width, height, pages, title);
    }
    static string Duration(int minutes) => Planner.Duration(minutes);
    static (string Tint, string Accent) Palette(string type) => type switch
    {
        "activity" => ("#EAF3EA", "#2F6B4F"), "transport" => (TableTint, "#2E5E8C"),
        "stay" => ("#F3EEF8", "#6B4E8C"), "meal" => ("#FBF3E4", "#765820"),
        "checklist" => ("#EFF6F5", "#356B68"), _ => ("#F1F3F5", "#5A6B7A")
    };
    static (string Band, string Title, string Outline) OutdoorPalette(string type) => type switch
    {
        "transport" => ("#B9D2EE", "#1F4E79", "#4A7DBA"),
        "activity" => ("#B9DFC4", "#1E5B3C", "#4C9268"),
        "meal" => ("#F3D9A6", "#7A4E0A", "#B8862E"),
        "stay" => ("#D2C2EA", "#5A3A80", "#8463B5"),
        "checklist" => ("#B7DEDC", "#215B58", "#427F7D"),
        _ => ("#C2CFDC", "#3E5266", "#71869B")
    };
    static string MixColor(string start, string end, double amount)
    {
        int from = Convert.ToInt32(start[1..], 16);
        int to = Convert.ToInt32(end[1..], 16);
        int Channel(int shift) => (int)Math.Round(
            ((from >> shift) & 255) * (1 - amount) + ((to >> shift) & 255) * amount);
        return $"#{Channel(16):X2}{Channel(8):X2}{Channel(0):X2}";
    }

    public static void Save(PrintLayout layout, string path)
    {
        var fonts = new Dictionary<(double, bool), XFont>();
        XFont Font(PrintRun run)
        {
            var key = (run.Size, run.Bold);
            if (!fonts.TryGetValue(key, out var font)) fonts[key] = font = new XFont(FontFamily, run.Size, run.Bold ? XFontStyleEx.Bold : XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
            return font;
        }
        using var pdf = new PdfDocument(); pdf.Info.Title = layout.Title; pdf.Info.Creator = "TripPlanner Native"; foreach (var pg in layout.Pages) { var page = pdf.AddPage(); page.Width = XUnit.FromPoint(layout.Width); page.Height = XUnit.FromPoint(layout.Height); using var gfx = XGraphics.FromPdfPage(page);
            XColor Color(string hex) => XColor.FromArgb(Convert.ToInt32(hex[1..], 16) | unchecked((int)0xFF000000));
            foreach (var box in pg.Boxes)
            {
                if (box.Fill == null)
                {
                    double inset = box.StrokeWidth / 2;
                    double innerRadius = Math.Max(0, box.Radius - box.StrokeWidth);
                    gfx.DrawRoundedRectangle(new XPen(Color(box.Stroke), box.StrokeWidth),
                        box.X + inset, box.Y + inset, box.Width - 2 * inset, box.Height - 2 * inset, innerRadius, innerRadius);
                    continue;
                }
                var fill = new XSolidBrush(Color(box.Fill));
                if (box.TopCornersOnly)
                {
                    double right = box.X + box.Width, bottom = box.Y + box.Height;
                    double diameter = box.Radius, half = diameter / 2;
                    var band = new XGraphicsPath();
                    band.AddArc(box.X, box.Y, diameter, diameter, 180, 90);
                    band.AddLine(box.X + half, box.Y, right - half, box.Y);
                    band.AddArc(right - diameter, box.Y, diameter, diameter, 270, 90);
                    band.AddLine(right, box.Y + half, right, bottom);
                    band.AddLine(right, bottom, box.X, bottom);
                    band.CloseFigure();
                    gfx.DrawPath(fill, band);
                }
                else if (box.Fill == box.Stroke && box.Radius == 0)
                    gfx.DrawRectangle(fill, box.X, box.Y, box.Width, box.Height);
                else
                    gfx.DrawRoundedRectangle(new XPen(Color(box.Stroke), box.StrokeWidth), fill, box.X, box.Y, box.Width, box.Height, box.Radius, box.Radius);
            }
            foreach (var run in pg.Runs) { var color = XColor.FromArgb(Convert.ToInt32(run.Color[1..], 16) | unchecked((int)0xFF000000)); gfx.DrawString(run.Text, Font(run), new XSolidBrush(color), new XPoint(run.X, run.Y + run.Size)); } }
        var target = Path.GetFullPath(path); Directory.CreateDirectory(Path.GetDirectoryName(target)!); var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp"; try { pdf.Save(temp); SafeFile.Commit(temp, target); } finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
