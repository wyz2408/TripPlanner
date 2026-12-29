using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace TripCloud;

internal sealed partial class Chat
{
    internal record LeaseRequest(string Action, string Kind, string Target, Guid InstanceId, string? LockToken, bool Create = false);
    private record LeaseRow(string Kind, string Target, string Holder, string Device, string Instance, string Token, long Until, string Nick);
    private List<LeaseRow> CurrentLocks(Share s) => Rows($"""
        SELECT l.Kind,l.Target,l.Holder,l.Device,l.Instance,l.Token,l.Until,coalesce(p.Nick,'旅行者')
        FROM EditLocks l LEFT JOIN ChatProfiles p ON p.Owner=l.Holder JOIN Devices d ON d.Id=l.Device
        WHERE l.Share={s.Id} AND l.Epoch={s.Epoch} AND l.Until>{Now} AND d.Expires>{Now}
        """, r => new LeaseRow(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetInt64(6), r.GetString(7)));
    private static object PublicLock(LeaseRow row) => new { row.Kind, row.Target, row.Holder, nickname = row.Nick, expires = row.Until };
    private object[] Locks(Share s) => CurrentLocks(s).Select(PublicLock).ToArray();
    private static IResult Occupied(LeaseRow row) => Results.Json(new { error = "locked", holder = PublicLock(row) }, statusCode: 423);
    private bool Owns(LeaseRow? row, Guid instance, string? token) =>
        row != null && row.Holder == Me && string.Equals(row.Device, device.Id.ToString(), StringComparison.OrdinalIgnoreCase) &&
        row.Instance == instance.ToString("D") && row.Token == token && row.Until > Now;
    private void Unlock(Share s, string kind, string target) => Exec($"DELETE FROM EditLocks WHERE Share={s.Id} AND Kind={kind} AND Target={target}");

    private sealed record Part(JsonObject Value, JsonObject? Day);
    private static Part? Locate(JsonObject project, string kind, string target)
    {
        if (kind == "settings") return target == project.S("id") ? new(project, null) : null;
        foreach (var day in project.A("days").Objects())
        {
            if (kind == "day" && day.S("id") == target) return new(day, null);
            if (kind == "item")
                foreach (var item in day.A("items").Objects()) if (item.S("id") == target) return new(item, day);
        }
        return null;
    }
    private static JsonObject Fragment(Part part, string kind)
    {
        if (kind == "item") return part.Value;
        var data = new JsonObject();
        foreach (var k in kind == "day" ? new[] { "date", "city", "notes" } : new[] { "name", "description", "notes", "settings" })
            data[k] = part.Value[k]?.DeepClone();
        return data;
    }
    private long Version(Share s, string kind, string target) =>
        Scalar($"SELECT Revision FROM ShareObjects WHERE Share={s.Id} AND Kind={kind} AND Target={target}") is long n ? n : s.Baseline;
    private bool UsedId(Share s, string target) => Number($"SELECT 1 FROM ShareObjects WHERE Share={s.Id} AND Target={target} LIMIT 1") != 0;
    private static bool ValidTarget(string? kind, string? target) => kind is "settings" or "day" or "item" && !string.IsNullOrWhiteSpace(target) && target.Length <= 200;
    private IResult Lease(Share s, LeaseRequest body)
    {
        var (action, kind, target, instance, token, create) = body;
        if (!ValidTarget(kind, target) || instance == Guid.Empty) return Fail("invalid_target");
        var row = CurrentLocks(s).SingleOrDefault(x => x.Kind == kind && x.Target == target);
        if (action is "release" or "renew")
        {
            if (!Owns(row, instance, token)) return Fail("lock_expired", 409);
            if (action == "release") { Unlock(s, kind, target); return Results.NoContent(); }
            var until = Now + 60;
            Exec($"UPDATE EditLocks SET Until={until} WHERE Share={s.Id} AND Kind={kind} AND Target={target}");
            return Results.Ok(new { serverTime = Now, expires = until });
        }
        if (action != "acquire" || (kind == "settings" && create)) return Fail("invalid_lock");
        if (row != null && !Owns(row, instance, row.Token)) return Occupied(row);
        var file = JsonNode.Parse(vault.Open(Original(s)!))!.AsObject();
        var part = Locate(file.O("project"), kind, target);
        if (!create && part == null) return Fail("object_deleted", 404);
        if (create && (part != null || UsedId(s, target))) return Fail("id_conflict", 409);
        if (row == null)
        {
            Unlock(s, kind, target);
            row = new(kind, target, Me, device.Id.ToString("D"), instance.ToString("D"), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), Now + 60, "");
            Exec($"INSERT INTO EditLocks VALUES({s.Id},{s.Epoch},{kind},{target},{Me},{device.Id},{row.Instance},{row.Token},{row.Until})");
            Signal(s, "shareLocks");
        }
        return Results.Ok(new
        {
            kind,
            target,
            lockToken = row.Token,
            serverTime = Now,
            expires = row.Until,
            version = create ? 0 : Version(s, kind, target),
            dayId = part?.Day?.S("id"),
            value = part == null ? null : Fragment(part, kind)
        });
    }

    private IResult Snapshot(Share s, long? after)
    {
        var doc = Original(s)!;
        if (after != null && (after < s.Baseline || after > doc.Revision)) return Fail("snapshot_reset", 409);
        var file = after == doc.Revision ? null : JsonNode.Parse(vault.Open(doc))!.AsObject();
        var revisions = Rows($"""
            SELECT Kind,Target,Revision,Removed FROM ShareObjects WHERE Share={s.Id} AND Revision>{after ?? 0} ORDER BY Revision
            """, r => new { kind = r.GetString(0), target = r.GetString(1), version = r.GetInt64(2), deleted = r.GetBoolean(3) });
        // Index only changed fragments during the same pass that builds the canonical order.
        var wanted = revisions.Where(x => !x.deleted).Select(x => x.target).ToHashSet();
        var parts = new Dictionary<string, Part>();
        var order = new List<object>();
        if (after != null && file != null)
        {
            var project = file.O("project");
            parts[project.S("id")] = new(project, null);
            foreach (var day in project.A("days").Objects())
            {
                string dayId = day.S("id");
                parts[dayId] = new(day, null);
                var itemIds = new List<string>();
                foreach (var item in day.A("items").Objects())
                {
                    var id = item.S("id");
                    if (wanted.Contains(id)) parts[id] = new(item, day);
                    itemIds.Add(id);
                }
                order.Add(new { dayId, itemIds });
            }
        }
        var changes = revisions.Select(x =>
        {
            var part = x.deleted ? null : parts.GetValueOrDefault(x.target);
            return new { x.kind, x.target, x.version, x.deleted, dayId = part?.Day?.S("id"), value = part == null ? null : Fragment(part, x.kind) };
        }).ToArray();
        return Results.Ok(new { share = Describe(s), file = after == null ? file : null, changes, order = after == null || file == null ? null : order, locks = Locks(s), serverTime = Now });
    }
}
