using System.Text;
using System.Text.Json.Nodes;

namespace Trip.Core;

public enum SearchKind { Project, Day, Item }
public sealed record SearchHit(SearchKind Kind, string ProjectId, string DayId, string ItemId, string Title, string Context, string Snippet, int Score)
{
    public bool HasSnippet => Snippet != "";
}

// Searches every loaded project in memory. All query terms must occur somewhere in one
// project, day or module (AND semantics, like most desktop quick-search boxes); matches
// in a title rank above matches in details, and the current project ranks first on ties.
public static class ProjectSearch
{
    public delegate IEnumerable<(string Label, string Text)> ExtraFields(string projectId, string itemId);
    sealed record Candidate(SearchKind Kind, string ProjectId, string DayId, string ItemId, string Title, string Context, string Order, List<(string Label, string Text)> Fields);

    public static string Fold(string text) => text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
    public static string[] Terms(string query) => Fold(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct().Take(8).ToArray();

    public static List<SearchHit> Find(IEnumerable<JsonObject> projects, string query, string? currentProjectId = null, ExtraFields? extra = null, int limit = 40)
    {
        var terms = Terms(query); if (terms.Length == 0) return [];
        var hits = new List<(SearchHit Hit, string Order)>();
        foreach (var candidate in projects.SelectMany(p => Candidates(p, extra)))
        {
            var folded = candidate.Fields.Select(f => Fold(f.Text)).ToList();
            if (!terms.All(t => folded.Any(f => f.Contains(t, StringComparison.Ordinal)))) continue;
            string title = Fold(candidate.Title); string whole = string.Join(" ", terms);
            int score = title == whole ? 100 : title.StartsWith(terms[0], StringComparison.Ordinal) ? 70 : 0;
            score += terms.Count(t => title.Contains(t, StringComparison.Ordinal)) * 30;
            score += candidate.Kind switch { SearchKind.Item => 6, SearchKind.Day => 4, _ => 2 };
            if (candidate.ProjectId == currentProjectId) score += 5;
            hits.Add((new(candidate.Kind, candidate.ProjectId, candidate.DayId, candidate.ItemId, candidate.Title, candidate.Context, Snippet(candidate, folded, terms), score), candidate.Order));
        }
        return hits.OrderByDescending(h => h.Hit.Score).ThenBy(h => h.Hit.ProjectId == currentProjectId ? 0 : 1).ThenBy(h => h.Order, StringComparer.Ordinal).Take(limit).Select(h => h.Hit).ToList();
    }

    // Shows the first non-title field containing a term, cut around the match.
    static string Snippet(Candidate candidate, List<string> folded, string[] terms)
    {
        for (int i = 1; i < candidate.Fields.Count; i++)
        {
            var term = terms.FirstOrDefault(t => folded[i].Contains(t, StringComparison.Ordinal)); if (term == null) continue;
            var (label, text) = candidate.Fields[i]; text = text.Replace("\r", " ").Replace('\n', ' ');
            int at = folded[i].Length == text.Length ? Math.Max(0, folded[i].IndexOf(term, StringComparison.Ordinal)) : 0;
            int start = Math.Max(0, at - 16), length = Math.Min(text.Length - start, 56);
            return label + "：" + (start > 0 ? "…" : "") + text.Substring(start, length).Trim() + (start + length < text.Length ? "…" : "");
        }
        return "";
    }

    static IEnumerable<Candidate> Candidates(JsonObject p, ExtraFields? extra)
    {
        string pid = p.S("id"), name = p.S("name"); var days = p.A("days").Objects().ToList();
        yield return new(SearchKind.Project, pid, "", "", name, days.Count == 0 ? "项目" : $"项目 · {days.Count} 天 · {days[0].S("date")} 起", "0",
            [("项目名称", name), ("简介", p.S("description")), ("项目备注", p.S("notes"))]);
        foreach (var d in days)
        {
            string dayLabel = $"DAY {Planner.DayNumber(p, d)} · {d.S("date")}";
            yield return new(SearchKind.Day, pid, d.S("id"), "", d.S("city"), $"{name} · {dayLabel}", d.S("date"),
                [("城市", d.S("city")), ("日期", d.S("date")), ("当天备注", d.S("notes"))]);
            foreach (var (b, index) in d.A("items").Objects().Select((b, i) => (b, i)))
            {
                var fields = new List<(string, string)> { ("名称", Planner.Title(b)), ("类别", Contract.Types[b.S("type")]) };
                if (b.S("type") == "transport")
                    foreach (var l in b.A("legs").Objects()) fields.AddRange([("线路", l.S("service")), ("出发", l.S("from")), ("到达", l.S("to")), ("座位", l.S("seat"))]);
                else if (b.S("type") != "stay") fields.Add(("地点", b.S("location")));
                if (b.S("type") == "checklist") fields.AddRange(b.A("checks").Objects().Select(c => ("清单", c.S("text"))));
                fields.AddRange([("预约", b.S("reservation")), ("备注", b.S("notes"))]); fields.AddRange(BookingInfo.Fields(b));
                if (extra != null) fields.AddRange(extra(pid, b.S("id")));
                string title = Planner.Title(b); if (string.IsNullOrWhiteSpace(title)) title = Contract.Types[b.S("type")];
                yield return new(SearchKind.Item, pid, d.S("id"), b.S("id"), title, $"{name} · {dayLabel} · {d.S("city")} · {Contract.Types[b.S("type")]}", d.S("date") + "/" + index.ToString("D4"), fields);
            }
        }
    }
}
