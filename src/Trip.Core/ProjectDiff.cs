using System.Text.Json.Nodes;

namespace Trip.Core;

public sealed record ProjectChanges(int AddedItems, int RemovedItems, int ChangedItems, int AddedDays, int RemovedDays, int ChangedDays, bool ProjectChanged, List<string> Lines)
{
    public bool None => AddedItems + RemovedItems + ChangedItems + AddedDays + RemovedDays + ChangedDays == 0 && !ProjectChanged;
    public string Summary => None ? "内容相同" : string.Join("，", new[]
    {
        AddedDays > 0 ? $"新增 {AddedDays} 天" : "", RemovedDays > 0 ? $"删除 {RemovedDays} 天" : "", ChangedDays > 0 ? $"修改 {ChangedDays} 天" : "",
        AddedItems > 0 ? $"新增 {AddedItems} 个模块" : "", RemovedItems > 0 ? $"删除 {RemovedItems} 个模块" : "", ChangedItems > 0 ? $"修改 {ChangedItems} 个模块" : "",
        ProjectChanged ? "项目设置有变化" : ""
    }.Where(x => x != ""));
}

// Compares two versions of one project by stable ids (as version-history views do), describing
// what restoring `version` would change in `current`: "added" items exist only in the version.
public static class ProjectDiff
{
    public static ProjectChanges Compare(JsonObject version, JsonObject current, int maxLines = 40)
    {
        var lines = new List<string>();
        var oldDays = version.A("days").Objects().ToDictionary(d => d.S("id")); var newDays = current.A("days").Objects().ToDictionary(d => d.S("id"));
        var oldItems = version.Entries().ToDictionary(e => e.Item.S("id")); var newItems = current.Entries().ToDictionary(e => e.Item.S("id"));
        static string Day(JsonObject d) => d.S("date") + " · " + d.S("city");
        static string Name(JsonObject b) { var t = Planner.Title(b); return (string.IsNullOrWhiteSpace(t) ? Contract.Types[b.S("type")] : t) + "（" + Contract.Types[b.S("type")] + "）"; }
        void Line(string text) { if (lines.Count < maxLines) lines.Add(text); }
        int addedDays = 0, removedDays = 0, changedDays = 0, added = 0, removed = 0, changed = 0;
        // Wording is from the current project's point of view: what this version has that the current one lacks.
        foreach (var (id, d) in oldDays) if (!newDays.ContainsKey(id)) { addedDays++; Line("＋ 行程日 " + Day(d)); }
        foreach (var (id, d) in newDays) if (!oldDays.ContainsKey(id)) { removedDays++; Line("－ 行程日 " + Day(d)); }
        foreach (var (id, d) in oldDays)
        {
            if (!newDays.TryGetValue(id, out var now)) continue;
            // Order is compared over modules present in both, so an insertion or deletion does not mark its neighbours.
            var common = d.A("items").Objects().Select(b => b.S("id")).Where(x => now.A("items").Objects().Any(n => n.S("id") == x)).ToList();
            var order = now.A("items").Objects().Select(b => b.S("id")).Where(common.Contains).ToList();
            if (d.S("date") != now.S("date") || d.S("city") != now.S("city") || d.S("notes") != now.S("notes")) { changedDays++; Line("～ 行程日 " + Day(d)); }
            else if (!common.SequenceEqual(order)) { changedDays++; Line("～ 模块顺序 · " + Day(d)); }
        }
        foreach (var (id, e) in oldItems) if (!newItems.ContainsKey(id)) { added++; Line("＋ " + Name(e.Item) + " · " + e.Day.S("date")); }
        foreach (var (id, e) in newItems) if (!oldItems.ContainsKey(id)) { removed++; Line("－ " + Name(e.Item) + " · " + e.Day.S("date")); }
        foreach (var (id, e) in oldItems)
            if (newItems.TryGetValue(id, out var now) && (!JsonNode.DeepEquals(e.Item, now.Item) || e.Day.S("id") != now.Day.S("id")))
            { changed++; Line("～ " + Name(e.Item) + " · " + e.Day.S("date")); }
        bool project = version.S("name") != current.S("name") || version.S("description") != current.S("description") || version.S("notes") != current.S("notes") || !JsonNode.DeepEquals(version["settings"], current["settings"]);
        if (project) Line("～ 项目名称、备注或设置");
        return new(added, removed, changed, addedDays, removedDays, changedDays, project, lines);
    }
}
