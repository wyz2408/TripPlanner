using System.Text.Json.Nodes;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using Trip.Core;

namespace Trip.Pdf;
public sealed record ExportOptions(string Mode = "itinerary", bool Costs = true, bool Notes = true, bool EachDay = false);
public sealed record PrintRun(string Text, double X, double Y, double Size, bool Bold, string Color);
public sealed record PrintBox(double X, double Y, double Width, double Height, string Fill, string Stroke, double Radius = 6);
public sealed class PrintPage { public List<PrintRun> Runs { get; } = []; public List<PrintBox> Boxes { get; } = []; }
public sealed record PrintLayout(double Width, double Height, List<PrintPage> Pages);
public static class ExportService
{
    const string HeadingInk = "#20344A", BodyInk = "#364C61";
    const double TableLeading = 16, ModuleTitleSize = 10.5, ModuleTitleLeading = 16;
    const double SideMargin = 36; // Half an inch in PDF points.
    const double DetailSize = 9, DetailLineHeight = 15;
    sealed record CardLine(string Text, string Label = "", double Indent = 40, bool Bold = false, string Color = HeadingInk, double Before = 0, int Leg = 0);
    static ExportService() { PdfSharp.Fonts.GlobalFontSettings.FontResolver = new WindowsFontResolver(); }
    public static string FontFamily => WindowsFontResolver.DisplayFamily;
    public static readonly Dictionary<string, string> Modes = new() { ["itinerary"] = "详细行程", ["overview"] = "行程总览", ["budget"] = "预算摘要" };
    public static PrintLayout Layout(JsonObject p, ExportOptions options, string currentDay)
    {
        Contract.Validate(p); bool landscape = options.Mode != "itinerary"; double width = landscape ? 841.89 : 595.28, height = landscape ? 595.28 : 841.89; var pages = new List<PrintPage>(); PrintPage page = null!; double y = 0;
        using var measureDoc = new PdfDocument(); using var gfx = XGraphics.FromPdfPage(measureDoc.AddPage()); var fonts = new Dictionary<(double, bool), XFont>(); XFont Font(double size, bool bold) { if (!fonts.TryGetValue((size, bold), out var f)) fonts[(size, bold)] = f = new XFont("Microsoft YaHei", size, bold ? XFontStyleEx.Bold : XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode)); return f; }
        double contentTop = 0;
        JsonObject? activeDay = null;
        void NewPage()
        {
            page = new(); pages.Add(page); y = 30;
            bool first = pages.Count == 1;
            page.Runs.Add(new(Modes[options.Mode], first ? SideMargin : width - 2 * SideMargin, y, 8, true, "#326DAC")); if (first) y += 18;
            double titleSize = first ? 21 : 12;
            foreach (var line in HeadingLines(p.S("name"), titleSize, width - (first ? 2 * SideMargin : 2 * SideMargin + 60)))
            { page.Runs.Add(new(line, SideMargin, y, titleSize, true, HeadingInk)); y += titleSize + 7; }
            if (first && p.S("description") != "")
                foreach (var line in Wrap(p.S("description"), 9, false, width - 2 * SideMargin))
                { page.Runs.Add(new(line, SideMargin, y, 9, false, BodyInk)); y += 14; }
            if (pages.Count == 1 && p.A("days").Count > 0)
            {
                var allDays = p.A("days").Objects().ToList();
                string summary = $"{allDays[0].S("date")} — {allDays[^1].S("date")}  ·  {allDays.Count} 个行程日  ·  出行人数：{p.Settings().A("participants").Count} 人";
                foreach (var line in Wrap(summary, 9, false, width - 2 * SideMargin))
                { page.Runs.Add(new(line, SideMargin, y, 9, false, BodyInk)); y += 14; }
            }
            page.Boxes.Add(new(SideMargin, y + 5, width - 2 * SideMargin, .5, "#A9BCCF", "#A9BCCF", 0));
            y += 18; contentTop = y;
            if (!first && activeDay != null)
            {
                foreach (var line in Wrap($"DAY {Planner.DayNumber(p, activeDay)}  ·  {activeDay.S("date")}  ·  {activeDay.S("city")}（续）", 9, true, width - 2 * SideMargin))
                { page.Runs.Add(new(line, SideMargin, y, 9, true, BodyInk)); y += 14; }
                y += 8;
            }
        }
        void Ensure(double needed) { if (y + needed > height - 45) NewPage(); }
        List<string> Wrap(string text, double size, bool bold, double maxWidth)
        {
            var result = new List<string>(); foreach (var paragraph in text.Replace("\r", "").Split('\n')) { if (paragraph.Length == 0) { result.Add(""); continue; } var line = ""; foreach (var rune in paragraph.EnumerateRunes()) { var next = line + rune; if (gfx.MeasureString(next, Font(size, bold)).Width > maxWidth && line.Length > 0) { result.Add(line); line = rune.ToString(); } else line = next; } result.Add(line); }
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
            void Header() { Ensure(56); page.Boxes.Add(new(SideMargin, y - 5, totalWidth, 27, "#EAF0F7", "#EAF0F7", 4)); double x = SideMargin; for (int i = 0; i < headings.Length; i++) { double tx = rightAligned.Contains(i) ? x + widths[i] - 8 - gfx.MeasureString(headings[i], Font(9, true)).Width : x + 8; page.Runs.Add(new(headings[i], tx, y + 1, 9, true, BodyInk)); x += widths[i]; } y += 28; }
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
                    page.Boxes.Add(new(SideMargin, y - 2 + segmentHeight, totalWidth, .35, "#C0CDDA", "#C0CDDA", 0));
                    y += 4;
                    for (int n = 0; n < take; n++, line++)
                    {
                        double x = SideMargin;
                        for (int col = 0; col < wrapped.Length; col++)
                        {
                            if (line < wrapped[col].Count)
                            {
                                string value = wrapped[col][line];
                                double tx = rightAligned.Contains(col) ? x + widths[col] - 8 - gfx.MeasureString(value, Font(9, false)).Width : x + 8;
                                page.Runs.Add(new(value, tx, y, 9, false, HeadingInk));
                            }
                            x += widths[col];
                        }
                        y += TableLeading;
                    }
                    y += 6;
                }
                rowNumber++;
            }
            y += 10;
        }
        void Section(string title) => pendingSection = title;
        List<CardLine> CardContent(JsonObject item, double cardWidth)
        {
            var lines = new List<CardLine>();
            int legNumber = 0;
            void Field(string label, string value, bool bold = false, double before = 3, string color = HeadingInk)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                var wrapped = Wrap(value, DetailSize, bold, cardWidth - 64);
                for (int i = 0; i < wrapped.Count; i++) lines.Add(new(wrapped[i], i == 0 ? label : "", 40, bold, color, i == 0 ? before : 0, legNumber));
            }
            if (Wrap(Planner.Schedule(item), 8.5, false, 42).Count > 3) Field("安排", Planner.Schedule(item));
            if (item.S("type") == "transport")
            {
                foreach (var (leg, index) in item.A("legs").Objects().Select((l, i) => (l, i)))
                {
                    legNumber = index + 1;
                    Field($"第{index + 1}程", leg.S("from") + " → " + leg.S("to"), before: index == 0 ? 0 : 9, color: HeadingInk);
                    Field("", string.Join(" · ", new[] { leg.S("mode"), leg.S("service"), leg.S("seat") }.Where(s => s != "")), before: 1, color: BodyInk);
                    var timing = leg.O("timing"); var depart = leg.O("departure"); var arrive = leg.O("arrival");
                    if (timing.S("mode") == "time")
                    {
                        bool zones = p.Features().B("multiTimezone") || depart.S("zone") != arrive.S("zone");
                        string Point(JsonObject point) => p.A("days").Objects().First(d => d.S("id") == point.S("dayId")).S("date")[5..] + "  " + (point.S("time") == "" ? "时刻未定" : point.S("time")) + (zones ? "  " + point.S("zone") : "");
                        var a = Contract.PointUtc(p, depart); var z = Contract.PointUtc(p, arrive);
                        string duration = a != null && z != null ? Duration((int)(z.Value - a.Value).TotalMinutes) : "";
                        if (!zones && depart.S("dayId") == arrive.S("dayId"))
                            Field("时间", Point(depart) + " → " + (arrive.S("time") == "" ? "时刻未定" : arrive.S("time")) + (duration == "" ? "" : " · " + duration), color: "#2E5476");
                        else
                        {
                            Field("出发", Point(depart), color: "#2E5476"); Field("到达", Point(arrive), before: 1, color: "#2E5476");
                            if (duration != "") Field("时长", duration, before: 1);
                        }
                    }
                    else if (timing.S("mode") == "duration") Field("时长", Duration(timing.I("minutes")));
                    else if (timing.S("mode") == "period") Field("时段", timing.S("label"));
                    if (timing.S("mode") != "time" && depart.S("dayId") != arrive.S("dayId"))
                        Field("日期", p.A("days").Objects().First(d => d.S("id") == depart.S("dayId")).S("date") + " → " + p.A("days").Objects().First(d => d.S("id") == arrive.S("dayId")).S("date"));
                    if (options.Costs && leg["cost"] is JsonObject fare) Field("金额", Planner.CostText(fare), color: "#2E5476");
                }
            }
            else if (item.S("type") == "stay") Field("行动", item.S("action"), before: 0);
            else Field("地点", item.S("location"), before: 0);
            legNumber = 0;
            if (options.Costs && item["cost"] is JsonObject cost) Field("金额", Planner.CostText(cost), color: "#2E5476");
            if (options.Notes) Field("备注", item.S("notes"));
            if (item.S("type") == "checklist")
                foreach (var check in item.A("checks").Objects()) Field(check.B("done") ? "已完成" : "待办", check.S("text"));
            return lines;
        }
        void Card(JsonObject item)
        {
            var (tint, accent) = Palette(item.S("type"));
            double cardX = SideMargin + 56, cardWidth = (width - 2 * SideMargin - 56) * (item.S("type") == "transport" ? .94 : 1);
            string type = Contract.Types[item.S("type")];
            double typeWidth = gfx.MeasureString(type, Font(8, true)).Width;
            double titleIndent = typeWidth + 12;
            bool booked = item.S("booking") is "pending" or "booked";
            var titles = Wrap(Planner.Title(item), ModuleTitleSize, false, cardWidth - 26 - titleIndent - (booked ? 47 : 0));
            var content = CardContent(item, cardWidth);
            double headerHeight = 13 + titles.Count * ModuleTitleLeading;
            double fullHeight = headerHeight + (content.Count > 0 ? content.Sum(r => DetailLineHeight + r.Before) + 14 : 4);
            // Move complete modules as a unit only when they can fit on a fresh sheet.
            if (fullHeight < height - 160 && y + fullHeight > height - 49) NewPage();
            bool first = true; int offset = 0;
            do
            {
                double header = first ? headerHeight : 30;
                Ensure(header + 40);
                double top = y, used = header + (content.Count > offset ? 14 : 4);
                int take = 0;
                while (offset + take < content.Count && top + used + DetailLineHeight + content[offset + take].Before <= height - 49)
                {
                    var line = content[offset + take];
                    if (take > 0 && line.Leg > 0 && line.Leg != content[offset + take - 1].Leg)
                    {
                        double legHeight = content.Skip(offset + take).TakeWhile(r => r.Leg == line.Leg).Sum(r => DetailLineHeight + r.Before);
                        if (top + used + legHeight > height - 49) break;
                    }
                    used += DetailLineHeight + line.Before;
                    take++;
                }
                page.Boxes.Add(new(cardX, top, cardWidth, used, "#FFFFFF", "#C3CED9", 10));
                page.Boxes.Add(new(cardX + .6, top + .6, cardWidth - 1.2, header, tint, tint, 9));
                page.Boxes.Add(new(cardX + .6, top + header - 5, cardWidth - 1.2, 5, tint, tint, 0));
                page.Boxes.Add(new(SideMargin + 48, top, .4, used + 9, "#B7C6D5", "#B7C6D5", 0));
                if (first)
                {
                    double ty = top + 10;
                    var timeline = Wrap(Planner.Schedule(item).Replace(" — ", "\n"), 8.5, false, 42);
                    if (timeline.Count > 3) timeline = ["见安排"];
                    foreach (var time in timeline)
                    { page.Runs.Add(new(time, SideMargin + 41 - gfx.MeasureString(time, Font(8.5, false)).Width, ty, 8.5, false, BodyInk)); ty += 12; }
                    page.Runs.Add(new(type, cardX + 13, top + 10, 8, true, accent));
                    page.Boxes.Add(new(cardX + 18 + typeWidth, top + 9, .4, 10, "#A5B6C6", "#A5B6C6", 0));
                    if (booked)
                    {
                        string label = Contract.Bookings[item.S("booking")];
                        double badgeWidth = gfx.MeasureString(label, Font(8, false)).Width + 12;
                        double badgeX = cardX + cardWidth - badgeWidth - 10;
                        page.Boxes.Add(new(badgeX, top + 6, badgeWidth, 15, item.S("booking") == "booked" ? "#E4F1E9" : "#FFF0D9", tint, 4));
                        page.Runs.Add(new(label, badgeX + 6, top + 9, 8, false, item.S("booking") == "booked" ? "#37715A" : "#78511C"));
                    }
                    for (int i = 0; i < titles.Count; i++) page.Runs.Add(new(titles[i], cardX + 13 + titleIndent, top + 8 + i * ModuleTitleLeading, ModuleTitleSize, false, HeadingInk));
                }
                else
                {
                    string title = Contract.Types[item.S("type")] + " · " + Planner.Title(item);
                    page.Runs.Add(new(Wrap(title, 9, true, cardWidth - 52)[0], cardX + 13, top + 10, 9, true, BodyInk));
                    page.Runs.Add(new("续", cardX + cardWidth - 22, top + 10, 8, false, accent));
                }
                y = top + header + 6;
                for (int i = 0; i < take; i++)
                {
                    var row = content[offset + i]; y += row.Before;
                    if (i > 0 && row.Leg > 1 && content[offset + i - 1].Leg < row.Leg)
                        page.Boxes.Add(new(cardX + 15, y - 5, cardWidth - 30, .5, "#AFBFD0", "#AFBFD0", 0));
                    bool amount = row.Label == "金额";
                    string text = amount ? "金额：" + row.Text : row.Text;
                    if (!amount && row.Label != "") page.Runs.Add(new(row.Label, cardX + 13, y, 8, false, BodyInk));
                    double textX = amount ? cardX + cardWidth - 13 - gfx.MeasureString(text, Font(DetailSize, row.Bold)).Width : cardX + 13 + row.Indent;
                    page.Runs.Add(new(text, textX, y, DetailSize, row.Bold, row.Color)); y += DetailLineHeight;
                }
                offset += take; y = top + used + 8; first = false;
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
                    string.Join("\n", CardContent(item, (width - 2 * SideMargin) * .59 + 22).Select(r => (r.Label == "" ? "" : r.Label + "：") + r.Text))
                        + (item.S("booking") is "pending" or "booked" ? "\n预订：" + Contract.Bookings[item.S("booking")] : "")
                ];
                var overviewRows = options.Mode == "overview" ? d.A("items").Objects().Select(OverviewRow).ToList() : [];
                double required = 110;
                if (options.Mode == "itinerary" && d.A("items").Objects().FirstOrDefault() is { } firstItem)
                {
                    double cw = (width - 2 * SideMargin - 56) * (firstItem.S("type") == "transport" ? .94 : 1);
                    double titleSpace = cw - 38 - gfx.MeasureString(Contract.Types[firstItem.S("type")], Font(8, true)).Width - (firstItem.S("booking") is "pending" or "booked" ? 47 : 0);
                    double firstCardHeight = 35 + Wrap(Planner.Title(firstItem), ModuleTitleSize, false, titleSpace).Count * ModuleTitleLeading + CardContent(firstItem, cw).Sum(r => DetailLineHeight + r.Before);
                    double headingHeight = 42 + Wrap(d.S("city"), 15, true, width - 2 * SideMargin).Count * 22.5
                        + (options.Notes && d.S("notes") != "" ? Wrap(d.S("notes"), 9, false, width - 2 * SideMargin).Count * 13.5 + 5 : 0);
                    required = Math.Min(height - 190, headingHeight + Math.Min(firstCardHeight, height - 250));
                }
                if (overviewRows.Count > 0)
                {
                    double[] columns = [.14, .27, .59];
                    double firstRowHeight = overviewRows[0].Select((text, col) => Wrap(text, 9, false, columns[col] * (width - 2 * SideMargin) - 14).Count).Max() * TableLeading + 10;
                    double headingHeight = 19 + (d.S("city") == "" ? 0 : Wrap(d.S("city"), 15, true, width - 2 * SideMargin).Count * 22.5 + 6)
                        + (options.Notes && d.S("notes") != "" ? Wrap(d.S("notes"), 9, false, width - 2 * SideMargin).Count * 13.5 + 6 : 0);
                    required = Math.Min(height - contentTop - 50, headingHeight + 28 + firstRowHeight);
                }
                if (y > contentTop + 1) { y += 12; Ensure(required); }
                var dayLabel = $"DAY {Planner.DayNumber(p, d)}";
                var dayWidth = gfx.MeasureString(dayLabel, Font(9, true)).Width + 16;
                page.Boxes.Add(new(SideMargin, y, dayWidth, 19, "#254B76", "#254B76", 4));
                page.Runs.Add(new(dayLabel, SideMargin + 8, y + 3, 9, true, "#FFFFFF"));
                page.Runs.Add(new(d.S("date"), SideMargin + dayWidth + 11, y + 4, 9, false, BodyInk));
                y += 25;
                activeDay = d;
                if (d.S("city") != "") Text(d.S("city"), 15, true, HeadingInk, gap: 5);
                if (options.Notes && d.S("notes") != "") Text(d.S("notes"), 9, false, BodyInk, gap: 5);
                page.Boxes.Add(new(SideMargin, y, width - 2 * SideMargin, .5, "#B7C6D5", "#B7C6D5", 0)); y += 12;
                if (options.Mode == "overview") Table(["时间", "类别 / 事项", "安排详情"], overviewRows, [.14, .27, .59]);
                else if (d.A("items").Count == 0) Text("当天暂无安排", 9, false, BodyInk, 56, 12);
                else foreach (var b in d.A("items").Objects()) Card(b);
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
                    page.Boxes.Add(new(x, y, metricWidth, 62, i == 1 ? "#EEF4FD" : "#F5F8FC", "#D5E1EF", 6));
                    page.Runs.Add(new(metrics[i].Item1, x + 12, y + 11, 9, false, BodyInk));
                    double numberSize = 13;
                    while (numberSize > 8 && gfx.MeasureString(metrics[i].Item2, Font(numberSize, true)).Width > metricWidth - 24) numberSize -= .5;
                    page.Runs.Add(new(metrics[i].Item2, x + 12, y + 31, numberSize, true, HeadingInk));
                }
                y += 76;
                Text("原币合计   " + (totals.Currencies.Count == 0 ? "暂无费用" : string.Join("    /    ", totals.Currencies.Select(c => $"{c.Key} {c.Value:N2}"))), 9, false, BodyInk, gap: 12);
            }
            else Text("金额已隐藏", 11);
            Ensure(230);
            double panelWidth = (width - 2 * SideMargin - 16) / 2, panelTop = y;
            var categories = Contract.Types.Select(c => (Label: c.Value, Total: Planner.Sum(p, rows.Where(r => r.Category == c.Value)).Total, Accent: Palette(c.Key).Accent)).ToList();
            var daily = days.Select(d => (Label: d.S("date")[5..] + " · " + d.S("city"), Total: Planner.Sum(p, rows.Where(r => r.Date == d.S("date"))).Total, Accent: "#345F91")).ToList();
            int capacity = Math.Max(6, (int)((height - 58 - panelTop - 52) / 28));
            int shownDays = Math.Min(daily.Count, capacity);
            double panelHeight = 50 + Math.Max(6, shownDays) * 28;
            void Panel(string title, double x, IEnumerable<(string Label, decimal? Total, string Accent)> entries)
            {
                page.Boxes.Add(new(x, panelTop, panelWidth, panelHeight, "#FFFFFF", "#B8C6D6", 7));
                page.Runs.Add(new(title, x + 14, panelTop + 13, 12, true, HeadingInk));
                page.Runs.Add(new("合计（人民币）", x + panelWidth - 80, panelTop + 15, 8, false, BodyInk));
                page.Boxes.Add(new(x + 14, panelTop + 37, panelWidth - 28, .4, "#C0CDDA", "#C0CDDA", 0));
                int i = 0;
                foreach (var entry in entries)
                {
                    double rowY = panelTop + 48 + i++ * 28;
                    string label = Wrap(entry.Label, 9, false, panelWidth - 146)[0];
                    // Long city lists continue in the full daily table below.
                    if (label != entry.Label) label = Wrap(entry.Label, 9, false, panelWidth - 156)[0] + "…";
                    page.Runs.Add(new(label, x + 14, rowY, 9, false, HeadingInk));
                    string amount = options.Costs ? Money(entry.Total) : "已隐藏";
                    page.Runs.Add(new(amount, x + panelWidth - 14 - gfx.MeasureString(amount, Font(9, false)).Width, rowY, 9, false, HeadingInk));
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
        foreach (var (pg, i) in pages.Select((pg, i) => (pg, i))) { pg.Boxes.Add(new(SideMargin,height-37,width - 2 * SideMargin,.5,"#A9BCCF","#A9BCCF",0)); pg.Runs.Add(new("旅行规划 · " + Modes[options.Mode], SideMargin, height - 24, 8, false, BodyInk)); pg.Runs.Add(new($"{i + 1} / {pages.Count}", width - SideMargin - 42, height - 24, 8, false, BodyInk)); }
        return new(width, height, pages);
    }
    static string Duration(int minutes) => Planner.Duration(minutes);
    static (string Tint, string Accent) Palette(string type) => type switch
    {
        "activity" => ("#F0F6F1", "#346448"), "transport" => ("#F0F4FA", "#345F91"),
        "stay" => ("#F4F1F8", "#695183"), "meal" => ("#FAF5EB", "#765820"),
        "checklist" => ("#EFF6F5", "#356B68"), _ => ("#F2F5F8", "#45617C")
    };
    public static void Save(PrintLayout layout, string path)
    {
        var fonts = new Dictionary<(double, bool), XFont>();
        XFont Font(PrintRun run)
        {
            var key = (run.Size, run.Bold);
            if (!fonts.TryGetValue(key, out var font)) fonts[key] = font = new XFont("Microsoft YaHei", run.Size, run.Bold ? XFontStyleEx.Bold : XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
            return font;
        }
        using var pdf = new PdfDocument(); pdf.Info.Title = "旅行规划"; pdf.Info.Creator = "TripPlanner Native"; foreach (var pg in layout.Pages) { var page = pdf.AddPage(); page.Width = XUnit.FromPoint(layout.Width); page.Height = XUnit.FromPoint(layout.Height); using var gfx = XGraphics.FromPdfPage(page);
            XColor Color(string hex) => XColor.FromArgb(Convert.ToInt32(hex[1..], 16) | unchecked((int)0xFF000000));
            foreach (var box in pg.Boxes) gfx.DrawRoundedRectangle(new XPen(Color(box.Stroke), .6), new XSolidBrush(Color(box.Fill)), box.X, box.Y, box.Width, box.Height, box.Radius, box.Radius);
            foreach (var run in pg.Runs) { var color = XColor.FromArgb(Convert.ToInt32(run.Color[1..], 16) | unchecked((int)0xFF000000)); gfx.DrawString(run.Text, Font(run), new XSolidBrush(color), new XPoint(run.X, run.Y + run.Size)); } }
        var target = Path.GetFullPath(path); Directory.CreateDirectory(Path.GetDirectoryName(target)!); var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp"; try { pdf.Save(temp); SafeFile.Commit(temp, target); } finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
