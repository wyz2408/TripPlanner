using System.Text.Json;
using System.Text.Json.Nodes;

namespace Trip.Core;

// The exchange model is a discriminated JSON document. Exact shapes are enforced
// before it enters the editor; preserving the DOM avoids lossy DTO conversions.
public static class J
{
    public static string S(this JsonNode n, string key) => n[key]?.GetValue<string>() ?? "";
    public static int I(this JsonNode n, string key) => checked((int)decimal.Parse(n[key]!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture));
    public static decimal N(this JsonNode n, string key) => decimal.Parse(n[key]!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);
    public static bool B(this JsonNode n, string key) => n[key]!.GetValue<bool>();
    public static JsonObject O(this JsonNode n, string key) => n[key]!.AsObject();
    public static JsonArray A(this JsonNode n, string key) => n[key]!.AsArray();
    public static IEnumerable<JsonObject> Objects(this JsonArray a) => a.Select(n => n!.AsObject());
    public static JsonObject Copy(this JsonObject n) => (JsonObject)n.DeepClone();
    public static string Id() => Guid.NewGuid().ToString();
    public static JsonObject Obj(object value) => JsonSerializer.SerializeToNode(value)!.AsObject();
    public static JsonObject Settings(this JsonObject p) => p.O("settings");
    public static JsonObject Money(this JsonObject p) => p.Settings().O("money");
    public static JsonObject Features(this JsonObject p) => p.Settings().O("features");
    public static IEnumerable<(JsonObject Day, JsonObject Item)> Entries(this JsonObject p) => p.A("days").Objects().SelectMany(d => d.A("items").Objects().Select(i => (d, i)));
    public static DateOnly Date(string value) => DateOnly.ParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
