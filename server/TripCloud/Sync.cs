using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace TripCloud;

public static class Sync
{
    private const int MaxTrip = 10 * 1024 * 1024;
    private const int MaxSettings = 256 * 1024;
    private const long Retention = 30 * 86400L;

    public static void MapSync(this WebApplication app)
    {
        var group = app.MapGroup("/v1/sync").RequireRateLimiting("sync").AddEndpointFilter<RequireDevice>();
        group.MapGet("/", List);
        group.MapGet("/{kind}/{key}", Download);
        group.MapPut("/{kind}/{key}", Upload);
        group.MapDelete("/{kind}/{key}", Remove);
    }

    private static async Task<IResult> List(long? after, HttpContext context, Store db)
    {
        var owner = context.CurrentDevice().Owner;
        var cursor = after ?? 0;
        if (cursor < 0) return Results.BadRequest();
        var changes = await db.Documents.AsNoTracking()
            .Where(d => d.Owner == owner && d.Revision > cursor)
            .OrderBy(d => d.Revision).Take(100)
            .Select(d => new { d.Kind, d.Key, d.Revision, d.Length, d.Expires, deleted = d.Length == 0, d.Operation, d.EditedAt })
            .ToListAsync();
        return Results.Ok(new { changes, next = changes.LastOrDefault()?.Revision ?? cursor });
    }

    private static async Task<IResult> Download(string kind, string key, HttpContext context, Store db, Vault vault, TimeProvider clock)
    {
        var owner = context.CurrentDevice().Owner;
        var doc = await db.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.Owner == owner && d.Kind == kind && d.Key == key);
        if (doc?.Payload == null || doc.Expires <= clock.GetUtcNow().ToUnixTimeSeconds()) return Results.NotFound();
        context.Response.Headers.ETag = $"\"{doc.Revision}\"";
        return Results.Bytes(vault.Open(doc), kind == "profile" ? "image/jpeg" : "application/json");
    }

    private static bool Valid(string kind, string key, ReadOnlyMemory<byte> body)
    {
        try
        {
            using var json = JsonDocument.Parse(body, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (kind == "settings") return key is "platforms" or "appearance";
            return kind == "trip" && root.GetProperty("format").GetString() == "trip-planner" &&
                root.GetProperty("version").GetDecimal() == 6.1m &&
                root.GetProperty("project").GetProperty("id").GetString() is { Length: > 0 } id &&
                Accounts.Digest(id) == key &&
                root.GetProperty("project").GetProperty("days").ValueKind == JsonValueKind.Array;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return false;
        }
    }

    private static async Task<IResult> Upload(string kind, string key, long baseRevision, Guid operation,
        long? recycledAt, long? editedAt, HttpContext context, Store db, Vault vault, TimeProvider clock)
    {
        var request = context.Request;
        var avatar = kind == "profile" && key == "avatar";
        var max = kind == "trip" ? MaxTrip : avatar ? Avatar.MaxBytes : MaxSettings;
        var limits = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limits is { IsReadOnly: false }) limits.MaxRequestBodySize = MaxTrip;
        if (avatar ? !string.Equals(request.ContentType, "image/jpeg", StringComparison.OrdinalIgnoreCase)
                   : !request.HasJsonContentType()) return Results.StatusCode(415);
        if (request.ContentLength is not long size) return Results.StatusCode(411);
        if (size < 2 || size > max) return Results.StatusCode(413);
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (recycledAt.HasValue && (kind != "trip" || recycledAt > now || recycledAt <= now - Retention))
            return Results.BadRequest(new { error = "invalid_recycle_date" });
        var body = new byte[(int)size];
        await request.Body.ReadExactlyAsync(body, context.RequestAborted);
        if (avatar)
        {
            var normalized = Avatar.Normalize(body);
            if (normalized == null) return Results.BadRequest(new { error = "invalid_avatar" });
            body = normalized;
        }
        else if (!Valid(kind, key, body)) return Results.BadRequest(new { error = "invalid_document" });
        return await Commit(kind, key, baseRevision, operation, recycledAt + Retention, body, context, db, vault,
            editedAt is > 0 && editedAt <= now ? editedAt : now);
    }

    private static Task<IResult> Remove(string kind, string key, long baseRevision, Guid operation,
        HttpContext context, Store db, Vault vault) =>
        Commit(kind, key, baseRevision, operation, null, null, context, db, vault);

    private static async Task<IResult> Commit(string kind, string key, long baseRevision, Guid operation, long? expires,
        byte[]? body, HttpContext context, Store db, Vault vault, long? editedAt = null)
    {
        if (operation == Guid.Empty || baseRevision < 0) return Results.BadRequest();
        var device = context.CurrentDevice();
        // Begin the SQLite write transaction before checking the revision or quota.
        await using var tx = await db.Database.BeginTransactionAsync();
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == device.Owner);
        if (user == null || user.Disabled || !await db.Devices.AnyAsync(d => d.Id == device.Id)) return Results.Unauthorized();
        var doc = await db.Documents.FindAsync(user.Id, kind, key);
        if (kind == "trip")
        {
            var active = await db.Database.SqlQuery<string>($"SELECT Id AS Value FROM Shares WHERE Owner={user.Id} AND Resource={key} AND Epoch IS NOT NULL").SingleOrDefaultAsync();
            if (active != null) return Results.Json(new {error="shared_active",sharedId=active, revision=doc?.Revision},statusCode:423);
        }
        if (doc?.Operation == operation) return Results.Ok(new { doc.Revision, user.Used });
        if ((doc?.Revision ?? 0) != baseRevision)
            return Results.Conflict(new { error = "revision_conflict", revision = doc?.Revision ?? 0 });
        if (body == null && (doc?.Payload == null || (kind == "trip" && doc.Expires == null)))
            return Results.BadRequest(new { error = "recycle_first" });

        var used = user.Used - (doc?.Length ?? 0) + (body?.Length ?? 0);
        if (used > user.Capacity && used > user.Used)
            return Results.Json(new { error = "quota_exceeded", user.Used, user.Capacity }, statusCode: 507);
        if (body != null && !vault.HasRoom(body.Length))
            return Results.Json(new { error = "storage_low" }, statusCode: 507);
        if (doc == null)
        {
            doc = new Document { Owner = user.Id, Kind = kind, Key = key };
            db.Documents.Add(doc);
        }
        if (kind == "trip" && body != null && expires == null && doc.Expires == null &&
            (doc.Payload == null || !TripTime.SameContent(vault.Open(doc), body)))
            doc.EditedAt = editedAt;
        user.Used = used;
        doc.Revision = ++user.Revision;
        doc.Operation = operation;
        doc.Expires = expires;
        doc.Length = body?.Length ?? 0;
        doc.Payload = body == null ? null : vault.Seal(doc, body);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Results.Ok(new { doc.Revision, user.Used });
    }
}

public sealed class ExpiryWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ExpiryWorker> log) : BackgroundService
{
    public async Task Purge(CancellationToken token)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Store>();
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (!scope.ServiceProvider.GetRequiredService<Vault>().HasRoom(0))
            log.LogWarning("Less than 1 GiB disk space available. New chat content and sync uploads are restricted.");
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM ChatFiles WHERE Expires<={now}", token);
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM ChatGrants WHERE Until<={now}", token);
        var expired = await db.Documents.AsNoTracking().Where(d => d.Expires <= now)
            .OrderBy(d => d.Expires).ThenBy(d => d.Owner).ThenBy(d => d.Revision)
            .Select(d => new { d.Owner, d.Kind, d.Key, d.Length }).Take(100).ToListAsync(token);
        foreach (var item in expired)
        {
            var user = (await db.Users.FindAsync([item.Owner], token))!;
            user.Used -= item.Length;
            var doc = new Document { Owner = item.Owner, Kind = item.Kind, Key = item.Key, Revision = ++user.Revision, Operation = Guid.NewGuid() };
            db.Documents.Update(doc);
        }
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10), clock);
        do
        {
            try { await Purge(stoppingToken); }
            catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
            {
                log.LogError("Recycle cleanup failed ({Kind})", e.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
