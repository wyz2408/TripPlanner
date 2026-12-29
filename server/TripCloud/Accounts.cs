using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace TripCloud;

public record Credentials(string Email, string Password, string? DeviceName);
public record CloseAccount(string Password);
public record ChangePassword(string Password, string NewPassword);

public static class Accounts
{
    public const int MinimumPasswordLength = 6;

    public static void MapAccounts(this WebApplication app)
    {
        var auth = app.MapGroup("/v1/auth").RequireRateLimiting("auth");
        auth.MapPost("/register", Register);
        auth.MapPost("/login", Login);

        var account = app.MapGroup("/v1/account").AddEndpointFilter<RequireDevice>();
        account.MapPost("/password", Change).RequireRateLimiting("auth");
        account.MapPost("/close", Close).RequireRateLimiting("auth");
        account.MapGet("/", async (HttpContext context, Store db) =>
        {
            var user = context.UserAccount();
            var avatar = await db.Documents.AsNoTracking()
                .Where(d => d.Owner == user.Id && d.Kind == "profile" && d.Key == "avatar")
                .Select(d => new { d.Revision, d.Length }).SingleOrDefaultAsync();
            return new { user.Id, user.Email, user.Used, user.Capacity, user.Revision,
                avatarRevision = avatar?.Revision ?? 0, hasAvatar = avatar?.Length > 0 };
        });
        account.MapGet("/devices", async (HttpContext context, Store db, TimeProvider clock) =>
        {
            var current = context.CurrentDevice();
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            return await db.Devices.AsNoTracking().Where(x => x.Owner == current.Owner && x.Expires > now)
                .OrderByDescending(x => x.LastSeen)
                .Select(x => new { x.Id, x.Name, x.LastSeen, current = x.Id == current.Id }).ToListAsync();
        });
        account.MapDelete("/devices/{id:guid}", async (Guid id, HttpContext context, Store db) =>
        {
            var owner = context.CurrentDevice().Owner;
            await db.Devices.Where(d => d.Owner == owner && d.Id == id).ExecuteDeleteAsync();
            return Results.NoContent();
        });
        account.MapPost("/logout", async (HttpContext context, Store db) =>
        {
            var current = context.CurrentDevice();
            await db.Devices.Where(x => x.Id == current.Id).ExecuteDeleteAsync();
            return Results.NoContent();
        });
    }

    private static async Task<IResult> Close(CloseAccount input, HttpContext context,
        UserManager<Account> users, Store db, Chat chat)
    {
        var device = context.CurrentDevice();
        var user = await users.FindByIdAsync(device.Owner);
        if (user == null || user.Disabled || await users.IsLockedOutAsync(user)) return Denied();
        if (input.Password is not { Length: > 0 and <= 128 } || !await users.CheckPasswordAsync(user, input.Password))
        {
            await users.AccessFailedAsync(user);
            return Error("invalid_password");
        }
        await using var tx = await db.Database.BeginTransactionAsync();
        if (!await db.Devices.AnyAsync(x => x.Id == device.Id)) return Denied();
        chat.CloseShares(device);
        if (!(await users.DeleteAsync(user)).Succeeded) return Results.Conflict();
        await tx.CommitAsync();
        return Results.NoContent();
    }

    internal static bool ValidEmail(string? value) =>
        value is { Length: > 3 and <= 254 } && value.All(c => c > ' ' && c < 127) &&
        MailAddress.TryCreate(value, out var address) && address.Address == value &&
        address.Host.Contains('.') && !address.Host.EndsWith('.');

    private static bool ValidPassword(string? password) =>
        password is { Length: >= MinimumPasswordLength and <= 128 } && password.EnumerateRunes().Count() >= MinimumPasswordLength &&
        !string.IsNullOrWhiteSpace(password);

    private static IResult Error(string error) => Results.BadRequest(new { error });
    private static IResult Denied() => Results.Json(new { error = "login_failed" }, statusCode: 401);
    private static string Token() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    public static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static async Task<IResult> Register(Credentials input, Store db,
        UserManager<Account> users, TimeProvider clock)
    {
        if (!ValidEmail(input.Email)) return Error("invalid_email");
        if (!ValidPassword(input.Password)) return Error("password_policy");
        var user = new Account { Email = input.Email, UserName = input.Email, EmailConfirmed = false };
        await using var tx = await db.Database.BeginTransactionAsync();
        if (await db.Registration.AnyAsync(row => !row.Open))
            return Results.Json(new { error = "registration_closed" }, statusCode: 403);
        var result = await users.CreateAsync(user, input.Password);
        if (!result.Succeeded) return Error("registration_failed");
        var reply = await StartSession(user, input.DeviceName, db, clock);
        await tx.CommitAsync();
        return reply;
    }

    private static async Task<IResult> Login(Credentials input, Store db,
        UserManager<Account> users, TimeProvider clock, DummyPassword dummy)
    {
        if (!ValidEmail(input.Email) || input.Password is not { Length: > 0 and <= 128 }) return Denied();
        var user = await users.FindByEmailAsync(input.Email);
        if (user == null || user.Disabled || await users.IsLockedOutAsync(user))
        {
            dummy.Check(input.Password);
            return Denied();
        }
        if (!await users.CheckPasswordAsync(user, input.Password))
        {
            await users.AccessFailedAsync(user);
            return Denied();
        }

        await using var tx = await db.Database.BeginTransactionAsync();
        // A concurrent password change or suspension must win over a pending login.
        if (!await db.Users.AnyAsync(x => x.Id == user.Id && x.SecurityStamp == user.SecurityStamp && !x.Disabled))
            return Denied();
        if (!(await users.ResetAccessFailedCountAsync(user)).Succeeded) return Denied();
        var reply = await StartSession(user, input.DeviceName, db, clock);
        await tx.CommitAsync();
        return reply;
    }

    private static async Task<IResult> StartSession(Account user, string? name, Store db, TimeProvider clock)
    {
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var token = Token();
        var device = new Device
        {
            Owner = user.Id, Name = name is { Length: > 0 and <= 64 } && !name.Any(char.IsControl) ? name : "设备",
            TokenHash = Digest(token), Created = now, LastSeen = now,
            Expires = now + 30 * 86400
        };
        await db.Devices.Where(d => d.Expires <= now).ExecuteDeleteAsync();
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        return Results.Ok(new { userId = user.Id, deviceId = device.Id, token, device.Expires });
    }

    private static async Task<IResult> Change(ChangePassword input, HttpContext context, UserManager<Account> users, Store db)
    {
        var device = context.CurrentDevice();
        var user = await users.FindByIdAsync(device.Owner);
        if (user == null || user.Disabled || await users.IsLockedOutAsync(user)) return Denied();
        if (!ValidPassword(input.NewPassword)) return Error("password_policy");
        if (input.Password is not { Length: > 0 and <= 128 }) return Error("invalid_password");
        await using var tx = await db.Database.BeginTransactionAsync();
        if (!await db.Devices.AnyAsync(x => x.Id == device.Id)) return Denied();
        var changed = await users.ChangePasswordAsync(user, input.Password, input.NewPassword);
        if (!changed.Succeeded)
        {
            if (!changed.Errors.Any(e => e.Code == "PasswordMismatch")) return Error("password_policy");
            await users.AccessFailedAsync(user);
            await tx.CommitAsync();
            return Error("invalid_password");
        }
        await db.Devices.Where(x => x.Owner == user.Id).ExecuteDeleteAsync();
        await tx.CommitAsync();
        return Results.NoContent();
    }

    public static Device CurrentDevice(this HttpContext context) => (Device)context.Items[typeof(Device)]!;
    public static Account UserAccount(this HttpContext context) => (Account)context.Items[typeof(Account)]!;
}

public sealed class DummyPassword(IPasswordHasher<Account> hasher)
{
    private readonly Account account = new();
    private readonly string hash = hasher.HashPassword(new Account(), Guid.NewGuid().ToString());
    public void Check(string password) => hasher.VerifyHashedPassword(account, hash, password);
}

public sealed class RequireDevice(Store db, TimeProvider clock) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        var header = context.Request.Headers.Authorization.ToString();
        if (header.Length != 71 || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return Results.Unauthorized();
        var hash = Accounts.Digest(header[7..]);
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var session = await (from d in db.Devices.AsNoTracking()
                             join u in db.Users.AsNoTracking() on d.Owner equals u.Id
                             where d.TokenHash == hash && d.Expires > now && !u.Disabled
                             select new { Device = d, Account = u }).SingleOrDefaultAsync();
        if (session == null) return Results.Unauthorized();
        if (session.Device.LastSeen < now - 600)
            await db.Devices.Where(d => d.Id == session.Device.Id).ExecuteUpdateAsync(set => set.SetProperty(d => d.LastSeen, now));
        context.Items[typeof(Device)] = session.Device;
        context.Items[typeof(Account)] = session.Account;
        return await next(invocation);
    }
}
