using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace TripCloud;

internal sealed partial class Chat(Store db, Vault vault, TimeProvider clock, IConfiguration config)
{
    private SqliteConnection connection = null!;
    private SqliteTransaction tx = null!;
    private Device device = null!;
    private string Me => device.Owner;
    private long Now => clock.GetUtcNow().ToUnixTimeSeconds();
    private static string Id() => Guid.NewGuid().ToString("D");
    private static IResult Fail(string error, int status = 400) => Results.Json(new { error }, statusCode: status);
    private static IResult Missing() => Fail("not_found", 404);

    // Every interpolation is a bound value. All reads in one response share a SQLite snapshot.
    private SqliteCommand Command(FormattableString sql)
    {
        var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        var names = new object[sql.ArgumentCount];
        for (int i = 0; i < names.Length; i++)
        {
            var name = "$v" + i;
            names[i] = name;
            cmd.Parameters.AddWithValue(name, sql.GetArgument(i) ?? DBNull.Value);
        }
        cmd.CommandText = string.Format(CultureInfo.InvariantCulture, sql.Format, names);
        return cmd;
    }

    private List<T> Rows<T>(FormattableString sql, Func<SqliteDataReader, T> read)
    {
        using var cmd = Command(sql);
        using var reader = cmd.ExecuteReader();
        var list = new List<T>();
        while (reader.Read()) list.Add(read(reader));
        return list;
    }

    private int Exec(FormattableString sql)
    {
        using var cmd = Command(sql);
        return cmd.ExecuteNonQuery();
    }

    private object? Scalar(FormattableString sql)
    {
        using var cmd = Command(sql);
        return cmd.ExecuteScalar();
    }

    private long Number(FormattableString sql) => Scalar(sql) is long n ? n : 0;
    private static string? Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static long? Num(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);

    private IResult Run(bool write, Func<IResult> operation)
    {
        using var conn = new SqliteConnection(db.Database.GetConnectionString());
        conn.Open();
        connection = conn;
        using var transaction = conn.BeginTransaction(deferred: !write);
        tx = transaction;
        if (Number($"SELECT 1 FROM Devices d JOIN AspNetUsers u ON d.Owner=u.Id WHERE d.Id={device.Id} AND d.Owner={Me} AND d.Expires>{Now} AND NOT u.Disabled") == 0)
            return Results.Unauthorized();
        var result = operation();
        if (result is IStatusCodeHttpResult { StatusCode: >= 400 }) return result;
        tx.Commit();
        return result;
    }

    private void Event(string owner, string kind, string? peer = null, string? pair = null, long? message = null, long? point = null) =>
        Exec($"INSERT INTO ChatEvents(Owner,Kind,Peer,Pair,Message,Point,Stamp) VALUES({owner},{kind},{peer},{pair},{message},{point},{Now})");

    public static void Map(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        ChatSchema.Install(scope.ServiceProvider.GetRequiredService<Store>());
        ShareSchema.Install(scope.ServiceProvider.GetRequiredService<Store>());
        var limiter = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.GetSlidingWindowLimiter(key, s => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = s[0] switch { 'r' => 10, 's' => 30, 'i' => 12, _ => 120 },
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                QueueLimit = 0
            }));
        app.Lifetime.ApplicationStopped.Register(limiter.Dispose);
        var g = app.MapGroup("/v1/chat").AddEndpointFilter<RequireDevice>().AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            var chat = http.RequestServices.GetRequiredService<Chat>();
            chat.device = http.CurrentDevice();
            var path = http.Request.Path.Value!.TrimEnd('/').ToLowerInvariant();
            var bucket = path switch
            {
                "/v1/chat/search" or "/v1/chat/qr/resolve" => "s",
                "/v1/chat/requests" when http.Request.Method == "POST" => "r",
                "/v1/chat/images" => "i",
                _ when http.Request.Method != "GET" => "w",
                _ => null
            };
            if (bucket != null)
            {
                using var lease = limiter.AttemptAcquire(bucket + chat.Me);
                if (!lease.IsAcquired) return Fail("rate_limited", 429);
            }
            return await next(ctx);
        });
        MapShares(g.MapGroup("/shares"));
        g.MapGet("/me", (Chat c) => c.Run(false, c.MyProfile));
        g.MapPut("/me", (Chat c, EditProfile input) => c.Run(true, () => c.Update(input)));
        g.MapPost("/search", (Chat c, Lookup input) => c.Run(true, () => c.Search(input)));
        g.MapGet("/qr", (Chat c) => c.Run(true, () => c.Qr(false)));
        g.MapPost("/qr/reset", (Chat c) => c.Run(true, () => c.Qr(true)));
        g.MapPost("/qr/resolve", (Chat c, Scan input) => c.Run(true, () => c.Resolve(input)));
        g.MapGet("/people/{id}/avatar", (Chat c, string id) => c.Run(false, () => c.AvatarFor(id)));
        g.MapGet("/requests", (Chat c) => c.Run(false, c.Requests));
        g.MapPost("/requests", (Chat c, Invite input) => c.Run(true, () => c.SendRequest(input)));
        g.MapPost("/requests/{id}", (Chat c, string id, Decision input) => c.Run(true, () => c.Decide(id, input.Action)));
        g.MapGet("/friends", (Chat c) => c.Run(false, c.Friends));
        g.MapDelete("/friends/{friendshipId}", (Chat c, string friendshipId) => c.Run(true, () => c.Remove(friendshipId)));
        g.MapGet("/summary", (Chat c) => c.Run(false, c.Summary));
        g.MapGet("/events", (Chat c, long after, int? wait, HttpContext h) => c.Poll(after, wait ?? 0, h.RequestAborted))
            .RequireRateLimiting("poll");
        g.MapGet("/conversations", (Chat c, string? cursor) => c.Run(false, () => c.Conversations(cursor)));
        g.MapGet("/conversations/{id}", (Chat c, string id) => c.Run(false, () => c.Conversation(id)));
        var threads = g.MapGroup("/conversations/{id}");
        threads.MapPost("/clear", (Chat c, string id, ClearTo input) => c.Run(true, () => c.ClearThread(id, input.ThroughMessageId)));
        threads.MapPost("/mark-unread", (Chat c, string id, Mark input) => c.Run(true, () => c.MarkThread(id, input.Unread)));
        threads.MapGet("/messages", (Chat c, string id, long? before) => c.Run(false, () => c.History(id, before)));
        threads.MapPost("/messages", (Chat c, string id, Outgoing input) => c.Run(true, () => c.Send(id, input)));
        threads.MapGet("/messages/{mid:long}", (Chat c, string id, long mid) => c.Run(false, () => c.GetMessage(id, mid)));
        threads.MapDelete("/messages/{mid:long}", (Chat c, string id, long mid) => c.Run(true, () => c.RemoveMessage(id, mid, false)));
        threads.MapPost("/messages/{mid:long}/recall", (Chat c, string id, long mid) => c.Run(true, () => c.RemoveMessage(id, mid, true)));
        threads.MapPost("/read", (Chat c, string id, ReadTo input) => c.Run(true, () => c.MarkRead(id, input.MessageId)));
        g.MapPost("/images", (Chat c, HttpContext h) => c.Upload(h)).RequireRateLimiting("images");
        g.MapGet("/images/{id}", (Chat c, string id, bool? thumb) => c.Run(false, () => c.Image(id, thumb ?? false))).RequireRateLimiting("sync");
        g.MapDelete("/images/{id}", (Chat c, string id) => c.Run(true, () => c.Discard(id)));
    }
}
