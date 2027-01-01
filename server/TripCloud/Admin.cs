using System.Net;
using Microsoft.EntityFrameworkCore;

namespace TripCloud;

// Only the HTTPS gateway may route /admin to this independent loopback socket.
public sealed class Admin
{
    public int Port { get; }
    public bool Enabled { get; }
    private readonly string folder;
    private AdminAccess access = null!;

    public Admin(IConfiguration config, string folder)
    {
        this.folder = folder;
        Enabled = File.Exists(Path.Combine(folder, "admin.password"));
        Port = config.GetValue("Cloud:AdminPort", 5139);
        if (Enabled && (Port is < 1 or > 65535 || Port == config.GetValue("Cloud:Port", 5138)))
            throw new InvalidOperationException("Invalid management port.");
    }

    public async Task Route(HttpContext context, RequestDelegate next)
    {
        var dashboard = Enabled && context.Connection.LocalPort == Port;
        if (dashboard != context.Request.Path.StartsWithSegments("/admin"))
        {
            context.Response.StatusCode = 404;
            return;
        }
        context.Response.Headers.CacheControl = "no-store";
        if (dashboard)
        {
            if (!IPAddress.IsLoopback(context.Connection.RemoteIpAddress!) ||
                context.Request.Host.Host is not ("127.0.0.1" or "localhost") ||
                context.Request.Headers.ContainsKey("X-Forwarded-For") ||
                context.Request.Headers.ContainsKey("X-Forwarded-Proto"))
            {
                context.Response.StatusCode = 403;
                return;
            }
            context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; form-action 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'";
            if (context.Request.Path.StartsWithSegments("/admin/api"))
            {
                if (!access.Authorized(context.Request))
                {
                    context.Response.StatusCode = 401;
                    return;
                }
            }
        }
        await next(context);
    }

    public void Map(WebApplication app)
    {
        access = new AdminAccess(folder, app.Services.GetRequiredService<TimeProvider>());
        if (!access.Enabled) throw new InvalidOperationException("Empty administrator password hash.");
        void Asset(string route, string name, string mime)
        {
            using var stream = typeof(Admin).Assembly.GetManifestResourceStream("TripCloud.Console." + name)!;
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            app.MapGet(route, () => Results.Text(text, mime + "; charset=utf-8"));
        }
        Asset("/admin", "index.html", "text/html");
        Asset("/admin/site.js", "site.js", "text/javascript");
        Asset("/admin/site.css", "site.css", "text/css");
        app.MapPost("/admin/login", access.Login).RequireRateLimiting("auth");
        app.MapPost("/admin/api/password", access.ChangePassword).RequireRateLimiting("auth");
        app.MapPost("/admin/api/logout", access.Logout);
        app.MapGet("/admin/api/users", async (Store db, TimeProvider clock, Chat chat, CancellationToken token) =>
        {
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            var accounts = await db.Users.AsNoTracking().OrderBy(u => u.Email).Select(u => new
            {
                u.Id, u.Email, u.Disabled, u.Capacity, u.Used,
                devices = db.Devices.Count(d => d.Owner == u.Id && d.Expires > now),
                lastSeen = db.Devices.Where(d => d.Owner == u.Id && d.Expires > now).Max(d => (long?)d.LastSeen),
                trips = db.Documents.Count(d => d.Owner == u.Id && d.Kind == "trip" && d.Length > 0 && d.Expires == null),
                recycled = db.Documents.Count(d => d.Owner == u.Id && d.Kind == "trip" && d.Length > 0 && d.Expires > now),
                tripBytes = db.Documents.Where(d => d.Owner == u.Id && d.Kind == "trip" && d.Expires == null).Sum(d => d.Length),
                recycleBytes = db.Documents.Where(d => d.Owner == u.Id && d.Kind == "trip" && d.Expires != null).Sum(d => d.Length)
            }).ToListAsync(token);
            var stats = await ChatUsage.Read(db, now, token);
            var users = accounts.Select(u => new
            {
                u.Id, u.Email, u.Disabled, u.Capacity, u.Used, u.devices, u.lastSeen,
                u.trips, u.recycled, u.tripBytes, u.recycleBytes,
                chat = stats.GetValueOrDefault(u.Id) ?? new ChatUsage()
            });
            var disk = new DriveInfo(Path.GetPathRoot(db.Database.GetDbConnection().DataSource)!);
            var registration = !await db.Registration.AnyAsync(row => !row.Open);
            return Results.Ok(new { users, chatCapacity = chat.Capacity, registration, diskSize = disk.TotalSize, free = disk.AvailableFreeSpace, memory = Environment.WorkingSet });
        });
        app.MapPost("/admin/api/registration", async (RegistrationPolicy input, Store db) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var current = await db.Registration.FindAsync(1);
            if (current == null) db.Registration.Add(new RegistrationPolicy { Open = input.Open });
            else current.Open = input.Open;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.NoContent();
        });
        app.MapPost("/admin/api/users/{id}", async (string id, Change update, Store db) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var user = await db.Users.FindAsync(id);
            if (user == null) return Results.NotFound();
            switch (update.Action)
            {
                case "quota" when update.Bytes is >= 0 and <= 1_000_000_000_000:
                    user.Capacity = update.Bytes.Value;
                    break;
                case "enable": user.Disabled = false; break;
                case "disable":
                case "revoke":
                    if (update.Action == "disable") user.Disabled = true;
                    user.SecurityStamp = Guid.NewGuid().ToString();
                    await db.Devices.Where(d => d.Owner == id).ExecuteDeleteAsync();
                    break;
                default: return Results.BadRequest();
            }
            user.ConcurrencyStamp = Guid.NewGuid().ToString();
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.NoContent();
        });
    }

    public record Change(string Action, long? Bytes);
}
