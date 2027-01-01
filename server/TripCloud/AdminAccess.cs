using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;

namespace TripCloud;

// One administrator independent of the accounts stored in the sync database.
internal sealed class AdminAccess
{
    private static readonly PasswordHasher<string> Hasher =
        new(Options.Create(new PasswordHasherOptions { IterationCount = 220_000 }));
    private readonly Dictionary<string, DateTimeOffset> sessions = new();
    private readonly Lock gate = new();
    private readonly string path;
    private readonly TimeProvider clock;
    private string? hash;

    public AdminAccess(string folder, TimeProvider clock)
    {
        this.clock = clock;
        path = Path.Combine(folder, "admin.password");
        if (File.Exists(path)) hash = File.ReadAllText(path).Trim();
    }

    public bool Enabled => !string.IsNullOrEmpty(hash);
    public static bool Valid(string? password) => password is { Length: >= 12 and <= 128 }
        && !string.IsNullOrWhiteSpace(password);

    public void SetPassword(string password)
    {
        if (!Valid(password)) throw new ArgumentException("Use 12–128 characters.");
        var next = Hasher.HashPassword("admin", password);
        var tmp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var writer = new StreamWriter(new FileStream(tmp, options))) writer.Write(next);
            File.Move(tmp, path, true);
            hash = next;
            sessions.Clear();
        }
        finally { File.Delete(tmp); }
    }

    private bool Matches(string? password) => Valid(password) &&
        Hasher.VerifyHashedPassword("admin", hash!, password!) != PasswordVerificationResult.Failed;

    public IResult Login(LoginRequest request)
    {
        lock (gate)
        {
            if (!Matches(request.Password)) return Results.Unauthorized();
            var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            if (sessions.Count >= 8) sessions.Remove(sessions.MinBy(pair => pair.Value).Key);
            sessions.Add(Accounts.Digest(token), clock.GetUtcNow().AddHours(1));
            return Results.Ok(new { token });
        }
    }

    private static string? Session(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        return header.Length == 71 && header.StartsWith("Bearer ", StringComparison.Ordinal)
            ? Accounts.Digest(header[7..]) : null;
    }

    public bool Authorized(HttpRequest request)
    {
        lock (gate) return Session(request) is { } id && sessions.TryGetValue(id, out var until) && until > clock.GetUtcNow();
    }

    public IResult Logout(HttpRequest request)
    {
        lock (gate) if (Session(request) is { } id) sessions.Remove(id);
        return Results.NoContent();
    }

    public IResult ChangePassword(HttpRequest request, PasswordChange change)
    {
        lock (gate)
        {
            if (!Authorized(request)) return Results.Unauthorized();
            if (!Matches(change.Current)) return Results.BadRequest(new { error = "当前密码不正确" });
            if (!Valid(change.Password)) return Results.BadRequest(new { error = "新密码需要 12 至 128 个字符" });
            if (change.Current == change.Password) return Results.BadRequest(new { error = "新密码不能与当前密码相同" });
            SetPassword(change.Password!);
            return Results.NoContent();
        }
    }

    public record LoginRequest(string? Password);
    public record PasswordChange(string? Current, string? Password);
}
