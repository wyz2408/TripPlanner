using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace TripCloud;

internal static class TripTime
{
    public static bool SameContent(byte[] oldBytes, byte[] newBytes)
    {
        if (oldBytes.AsSpan().SequenceEqual(newBytes)) return true;
        using var left = JsonDocument.Parse(oldBytes);
        using var right = JsonDocument.Parse(newBytes);
        return JsonElement.DeepEquals(left.RootElement, right.RootElement);
    }

    public static void Install(Store db, Vault vault, TimeProvider clock)
    {
        using var tx = db.Database.BeginTransaction();
        if (db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('Documents')").Contains("EditedAt"))
            return;
        db.Database.ExecuteSqlRaw("ALTER TABLE Documents ADD COLUMN EditedAt INTEGER NULL");
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var styles = db.Documents.AsNoTracking()
            .Where(d => d.Kind == "settings" && d.Key == "appearance" && d.Length > 0).ToList();
        foreach (var style in styles)
        {
            using var json = JsonDocument.Parse(vault.Open(style));
            foreach (var tile in json.RootElement.EnumerateObject())
            {
                var value = tile.Value;
                if (value.ValueKind != JsonValueKind.Object ||
                    !value.TryGetProperty("tripRevision", out var rev) || rev.ValueKind != JsonValueKind.Number ||
                    !rev.TryGetInt64(out var revision) || revision <= 0 ||
                    !value.TryGetProperty("editedAtMs", out var ms) || ms.ValueKind != JsonValueKind.Number ||
                    !ms.TryGetInt64(out var millis) || millis < 1000 || millis / 1000 > now) continue;
                var key = Accounts.Digest(tile.Name);
                db.Database.ExecuteSqlInterpolated($"""
                    UPDATE Documents SET EditedAt={millis / 1000}
                    WHERE Owner={style.Owner} AND Kind='trip' AND [Key]={key}
                    AND Revision={revision} AND Length>0 AND EditedAt IS NULL
                    """);
            }
        }
        tx.Commit();
    }
}
