using System.Text.Json;
using System.Text.Json.Nodes;

namespace TripCloud;

internal sealed partial class Chat
{
    internal record Edit(Guid OperationId, string Action, string Kind, string Target, long? Version,
        Guid InstanceId = default, string? LockToken = null, JsonObject? Value = null, string? FromDayId = null,
        string? DayId = null, string? BeforeId = null, string? SourceId = null, long? SourceVersion = null,
        Guid? UndoOf = null, int? Index = null, string? CheckText = null, bool? Done = null, Dictionary<string, long>? Children = null);
    private record Previous(JsonObject? Value, string? DayId, string? BeforeId, bool Relocate);
    private static readonly JsonSerializerOptions TripJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private IResult? Receipt(Share s, Guid op, string? hash)
    {
        var row = Rows($"SELECT Share,RequestHash,Revision,Kind,Target FROM ShareOps WHERE Actor={Me} AND Op={op}",
            r => new { share = r.GetString(0), hash = r.GetString(1), revision = r.GetInt64(2), kind = r.GetString(3), target = r.GetString(4) }).SingleOrDefault();
        if (row == null) return null;
        if (row.share != s.Id || (hash != null && row.hash != hash)) return hash == null ? Missing() : Fail("operation_conflict", 409);
        return Results.Ok(new { operationId = op, row.revision, row.kind, row.target, version = row.revision });
    }

    private static JsonNode? Ordered(JsonNode? n) => n switch
    {
        JsonObject o => new JsonObject(o.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => KeyValuePair.Create(k.Key, Ordered(k.Value)))),
        JsonArray a => new JsonArray(a.Select(Ordered).ToArray()),
        _ => n?.DeepClone()
    };
    private IResult CommitEdit(Share s, Edit e)
    {
        try
        {
            if (e.OperationId == Guid.Empty || !ValidTarget(e.Kind, e.Target) || e.Version is null or < 0) return Fail("invalid_edit");
            var hash = Accounts.Digest(s.Epoch + Ordered(JsonSerializer.SerializeToNode(e))!.ToJsonString());
            if (Receipt(s, e.OperationId, hash) is IResult replay) return replay;
            var doc = Original(s)!;
            var original = vault.Open(doc);
            var file = JsonNode.Parse(original)!.AsObject();
            var project = file.O("project");
            var part = Locate(project, e.Kind, e.Target);
            var locks = CurrentLocks(s);
            var held = locks.SingleOrDefault(x => x.Kind == e.Kind && x.Target == e.Target);
            bool form = e.Action is "save" or "create";
            if (held != null && (!form || !Owns(held, e.InstanceId, e.LockToken))) return Occupied(held);
            if (form && !Owns(held, e.InstanceId, e.LockToken)) return Fail("lock_expired", 409);

            Previous? restore = null;
            if (e.Action == "undo")
            {
                var last = Rows($"SELECT Op,Revision,Kind,Target,Undo FROM ShareOps WHERE Share={s.Id} AND Actor={Me} ORDER BY Revision DESC LIMIT 1",
                    r => new { op = r.GetGuid(0), revision = r.GetInt64(1), kind = r.GetString(2), target = r.GetString(3), body = (byte[])r[4] }).SingleOrDefault();
                if (last == null || last.op != e.UndoOf || last.kind != e.Kind || last.target != e.Target || last.revision != e.Version) return Fail("undo_unavailable", 409);
                restore = JsonSerializer.Deserialize<Previous>(vault.Open(Envelope(Me, "undo", s.Epoch + "/" + last.op, last.body)))!;
            }

            bool insert = e.Action is "create" or "copy" or "return";
            if (insert)
            {
                if (e.Kind == "settings" || e.Version != 0 || part != null || UsedId(s, e.Target)) return Fail("id_conflict", 409);
            }
            else
            {
                if (part == null && restore == null) return Fail("object_deleted", 404);
                var current = Version(s, e.Kind, e.Target);
                if (e.Version != current) return Results.Conflict(new { error = "version_conflict", currentVersion = current, revision = doc.Revision });
                if (e.Kind == "item" && restore == null && e.FromDayId != part!.Day!.S("id")) return Fail("source_changed", 409);
            }

            var previous = part == null ? new Previous(null, null, null, false) :
                new Previous(e.Kind == "day" ? part.Value.Copy() : Fragment(part, e.Kind).Copy(), part.Day?.S("id"), NextItem(part),
                    e.Action == "move" || (e.DayId != null && e.DayId != part.Day?.S("id")) || restore?.Relocate == true || e.Action == "delete");
            bool remove = e.Action == "delete" || (restore != null && restore.Value == null);
            if (e.Kind == "settings" && e.Action is not ("save" or "undo")) return Fail("invalid_edit");
            if (e.Kind == "day" && e.Action is not ("create" or "save" or "delete" or "undo")) return Fail("invalid_edit");

            var children = new List<string>();
            if (e.Kind == "day" && part != null)
            {
                var day = part.Value;
                var date = restore?.Value?["date"] ?? e.Value?["date"];
                if (remove || (date != null && date.GetValue<string>() != day.S("date")))
                {
                    if (DateConflict(project, day, locks, remove) is IResult conflict) return conflict;
                    if (remove)
                    {
                        children = day.A("items").Objects().Select(x => x.S("id")).ToList();
                        if ((e.Children?.Count ?? 0) != children.Count || children.Any(id => e.Children?.GetValueOrDefault(id) != Version(s, "item", id)))
                            return Results.Conflict(new { error = "children_changed", affectedIds = children });
                    }
                }
                // Day undo must never include a list of somebody else's items.
                if (!remove) previous.Value!.Remove("items");
            }
            if (remove)
            {
                if (part == null) return Fail("object_deleted", 404);
                part.Value.Parent!.AsArray().Remove(part.Value);
            }
            else if (e.Kind == "item")
            {
                if (ApplyItem(s, project, part, e, restore, locks) is IResult failure) return failure;
            }
            else
            {
                var patch = restore?.Value ?? e.Value;
                if (e.Kind == "day" && restore != null && part == null && patch?["items"] is JsonArray restored)
                {
                    children = restored.Objects().Select(x => x.S("id")).ToList();
                    if (children.Any(id => Version(s, "item", id) != e.Version)) return Fail("children_changed", 409);
                }
                // An undo image was sealed by the server and may include IDs and extension fields.
                // Only accept writable fields from the caller.
                if (patch == null || patch.Count == 0 || restore == null && patch.Any(x => !(e.Kind == "day" ? x.Key is "city" or "date" or "notes" :
                    x.Key is "name" or "description" or "notes" or "settings"))) return Fail("invalid_patch");
                var dest = part?.Value ?? new JsonObject { ["id"] = e.Target, ["items"] = new JsonArray() };
                if (part == null) project.A("days").Add(dest);
                if (patch["settings"] is JsonObject settings && settings.Any(k => k.Key is not ("dayStart" or "timeZone" or "participants" or "features" or "money" or "stayPlaces") && !dest.O("settings").ContainsKey(k.Key))) return Fail("invalid_patch");
                Merge(dest, patch);
                if (e.Kind == "day")
                {
                    if (project.A("days").Objects().Any(x => x != dest && x.S("date") == dest.S("date"))) return Fail("duplicate_date", 409);
                    TripRules.SortDays(project);
                }
            }

            if (TripRules.Check(project) is IResult invalid) return invalid;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(file, TripJson);
            if (bytes.Length > 10 * 1024 * 1024) return Fail("trip_too_large", 413);
            if (bytes.Length > doc.Length && Number($"SELECT 1 FROM AspNetUsers WHERE Id={s.Owner} AND Used+{bytes.Length - doc.Length}>Capacity") == 1)
                return Fail("quota_exceeded", 507);
            if (!vault.HasRoom(bytes.Length)) return Fail("storage_low", 507);
            if (form && held!.Until <= Now) return Fail("lock_expired", 409);
            var revision = Publish(doc, bytes, TripTime.SameContent(original, bytes) ? null : Now);
            Exec($"INSERT OR REPLACE INTO ShareObjects VALUES({s.Id},{e.Kind},{e.Target},{revision},{remove})");
            foreach (var child in children)
                Exec($"INSERT OR REPLACE INTO ShareObjects VALUES({s.Id},'item',{child},{revision},{remove})");
            var undo = vault.Seal(Envelope(Me, "undo", s.Epoch + "/" + e.OperationId), JsonSerializer.SerializeToUtf8Bytes(previous, TripJson));
            Exec($"UPDATE ShareOps SET Undo=NULL WHERE Share={s.Id} AND Actor={Me} AND Undo IS NOT NULL");
            Exec($"INSERT INTO ShareOps VALUES({s.Id},{Me},{e.OperationId},{hash},{revision},{e.Kind},{e.Target},{undo})");
            if (form) Unlock(s, e.Kind, e.Target);
            Signal(s, "shareChanged", revision);
            return Receipt(s, e.OperationId, null)!;
        }
        catch (InvalidDataException) { return Fail("dependency_conflict", 409); }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or FormatException or KeyNotFoundException or ArgumentException or NullReferenceException or OverflowException)
        {
            return Fail("invalid_patch", 422);
        }
    }

    private static string? NextItem(Part part)
    {
        if (part.Day == null) return null;
        var items = part.Day.A("items");
        int next = items.IndexOf(part.Value) + 1;
        return next < items.Count ? items[next]!.S("id") : null;
    }

    private static void Merge(JsonObject dest, JsonObject patch)
    {
        foreach (var (k, v) in patch)
        {
            if (v is JsonObject child && dest[k] is JsonObject old && k is not ("cost" or "schedule" or "rates" or "customCurrencies" or "stayPeriod")) Merge(old, child);
            else dest[k] = v?.DeepClone();
        }
    }

    private static IResult? DateConflict(JsonObject project, JsonObject day, List<LeaseRow> locks, bool remove)
    {
        var id = day.S("id");
        var date = J.Date(day.S("date"));
        var affected = new List<string>();
        foreach (var d in project.A("days").Objects())
            foreach (var item in d.A("items").Objects())
            {
                var stay = item["stayPeriod"] as JsonObject;
                var points = item["legs"] as JsonArray;
                int offset = item["schedule"] is JsonObject sc && sc.S("mode") == "time" ? sc.I("endDayOffset") : 0;
                bool endpoint = points != null && points.Objects().Any(l => l.O("departure").S("dayId") == id || l.O("arrival").S("dayId") == id);
                bool lodging = stay != null && (stay.S("start") == id || stay.S("end") == id);
                bool cross = offset > 0 && (d == day || J.Date(d.S("date")).DayNumber + offset == date.DayNumber);
                if (d != day && !endpoint && !lodging && !cross) continue;
                if (locks.FirstOrDefault(x => x.Kind == "item" && x.Target == item.S("id")) is LeaseRow locked) return Occupied(locked);
                if ((remove && d != day) || (!remove && cross)) affected.Add(item.S("id"));
            }
        return affected.Count == 0 ? null : Results.Conflict(new { error = "dependency_conflict", affectedIds = affected });
    }

    private IResult? ApplyItem(Share s, JsonObject project, Part? part, Edit e, Previous? restore, List<LeaseRow> locks)
    {
        var source = part?.Day;
        var destination = restore?.DayId ?? e.DayId ?? source?.S("id");
        if (destination == null || Locate(project, "day", destination) is not Part target) return Fail("target_day_missing", 409);
        var day = target.Value;
        var anchor = restore != null ? restore.BeforeId : e.BeforeId;
        var obj = part?.Value ?? new JsonObject { ["id"] = e.Target };
        bool relocate = source != day || e.Action == "move" || restore?.Relocate == true;
        if (restore != null)
        {
            obj = restore.Value!;
        }
        else if (e.Action is "copy" or "return")
        {
            if (e.SourceId == null || Locate(project, "item", e.SourceId) is not Part original) return Fail("object_deleted", 404);
            if (e.SourceVersion != Version(s, "item", e.SourceId) || original.Day!.S("id") != e.FromDayId) return Fail("source_changed", 409);
            if (locks.FirstOrDefault(x => x.Kind == "item" && x.Target == e.SourceId) is LeaseRow locked) return Occupied(locked);
            if (e.Action == "return" && original.Value.S("type") != "transport") return Fail("invalid_edit");
            obj = e.Action == "return" ? TripRules.ReturnTransport(original.Value, destination) : original.Value.Copy();
            if (e.Action == "copy") TripRules.ShiftDay(project, obj, original.Day!, day);
            obj["id"] = e.Target;
        }
        else if (e.Action == "check")
        {
            if (obj.S("type") != "checklist" || e.Index is not int index || index < 0 || index >= obj.A("checks").Count || e.Done == null || source != day) return Fail("invalid_check");
            var check = obj.A("checks")[index]!;
            if (check.S("text") != e.CheckText) return Fail("check_changed", 409);
            check["done"] = e.Done.Value;
        }
        else if (e.Action == "move")
        {
            TripRules.ShiftDay(project, obj, source!, day);
        }
        else if (e.Action is "save" or "create")
        {
            if (e.Value == null || e.Value.Count == 0 || e.Value.Any(k => !TripRules.ItemFields.Contains(k.Key)))
                return Fail("invalid_patch");
            if (e.Value.ContainsKey("type") && obj.S("type") != "" && obj.S("type") != e.Value.S("type"))
                foreach (var key in new[] { "name", "location", "place", "action", "schedule", "stayPeriod", "legs", "checks", "multiLeg", "overnight", "booking", "bookingInfo", "cost" }) obj.Remove(key);
            if (source != null && source != day)
            {
                if (obj.S("type") == "transport" && !e.Value.ContainsKey("legs") || obj.ContainsKey("stayPeriod") && !e.Value.ContainsKey("stayPeriod"))
                    TripRules.ShiftDay(project, obj, source, day);
            }
            Merge(obj, e.Value);
            if (obj["stayPeriod"] == null) obj.Remove("stayPeriod");
            if (obj.S("type") == "stay" && obj.S("action") != "入住")
                foreach (var field in new[] { "cost", "booking", "bookingInfo", "stayPeriod" }) obj.Remove(field);
        }
        else return Fail("invalid_edit");

        var items = day.A("items");
        if (!relocate)
        {
            if (restore != null) items[items.IndexOf(part!.Value)] = obj;
            return null;
        }
        if (part != null) source!.A("items").Remove(part.Value);
        int position = anchor == null ? items.Count : items.Objects().ToList().FindIndex(x => x.S("id") == anchor);
        if (position < 0) return Fail("anchor_changed", 409);
        items.Insert(position, obj);
        return null;
    }
}
