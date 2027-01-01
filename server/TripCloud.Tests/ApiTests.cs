using SkiaSharp;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace TripCloud.Tests;

public sealed partial class ApiTests : IAsyncLifetime
{
    private const string Password = "local fixture only 77";
    private const string Email = "person@example.invalid";
    private readonly string folder = Path.Combine(Path.GetTempPath(), "TripCloudTests-" + Guid.NewGuid());
    private readonly TestClock clock = new();
    private readonly string adminPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private int adminPort;
    private WebApplication app = null!;
    private HttpClient client = null!;

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public async Task InitializeAsync()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        adminPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        Directory.CreateDirectory(folder);
        new AdminAccess(folder, clock).SetPassword(adminPassword);
        app = CloudHost.Create([], b =>
        {
            b.Configuration.AddInMemoryCollection(new Dictionary<string,string?>
            {
                ["Cloud:Directory"] = folder, ["Cloud:Port"] = "0",
                ["Cloud:AdminPort"] = adminPort.ToString(),
                ["Cloud:ChatBytes"] = "20000", ["Cloud:StorageKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            });
            b.Services.AddSingleton<TimeProvider>(clock);
        });
        await app.StartAsync();
        client = new HttpClient { BaseAddress = new Uri(app.Urls.Single(url => new Uri(url).Port != adminPort) + "/v1/") };
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(folder, true);
    }

    private async Task<HttpResponseMessage> Post(string route, object input, int expected = 200)
    {
        var result = await client.PostAsJsonAsync(route, input);
        Assert.Equal(expected, (int)result.StatusCode);
        return result;
    }

    [Fact]
    public async Task PasswordLengthAppliesToRegistrationAndChange()
    {
        await Post("auth/register", new { email = Email, password = "12345" }, 400);
        var session = await Post("auth/register", new { email = Email, password = "123456" });
        Authorize(await session.Content.ReadFromJsonAsync<JsonElement>());
        await Post("account/password", new { password = "123456", newPassword = "short" }, 400);
        await Post("account/password", new { password = "123456", newPassword = "abcdef" }, 204);
        await Post("auth/login", new { email = Email, password = "abcdef" });
    }

    [Fact]
    public async Task AvatarIsPrivateValidatedAndVersioned()
    {
        var session = await Register();
        const string path = "sync/profile/avatar";
        string Url(int version) => $"{path}?baseRevision={version}&operation={Guid.NewGuid()}";
        ByteArrayContent Jpeg(byte[] bytes) => new(bytes) { Headers = { ContentType = new("image/jpeg") } };
        byte[] Make(int width)
        {
            using var image = new SKBitmap(width, width);
            image.Erase(SKColors.SteelBlue);
            using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 91);
            return jpeg.ToArray();
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync(Url(0), Jpeg([1,2,3]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync(Url(0), Jpeg(Make(513)))).StatusCode);
        var image = Make(512);
        var op = Url(0);
        (await client.PutAsync(op, Jpeg(image))).EnsureSuccessStatusCode();
        (await client.PutAsync(op, Jpeg(image))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsync(Url(0), Jpeg(image))).StatusCode);
        var response = await client.GetAsync(path);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
        var account = await client.GetFromJsonAsync<JsonElement>("account");
        Assert.True(account.GetProperty("hasAvatar").GetBoolean());
        Assert.Equal(1, account.GetProperty("avatarRevision").GetInt64());
        Assert.Equal((await response.Content.ReadAsByteArrayAsync()).Length, account.GetProperty("used").GetInt64());
        await Register("other@example.invalid");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
        Authorize(session);
        (await client.DeleteAsync(Url(1))).EnsureSuccessStatusCode();
        account = await client.GetFromJsonAsync<JsonElement>("account");
        Assert.False(account.GetProperty("hasAvatar").GetBoolean());
        Assert.Equal(2, account.GetProperty("avatarRevision").GetInt64());
        Assert.Equal(0, account.GetProperty("used").GetInt64());
    }

    private async Task<JsonElement> Register(string email = Email)
    {
        var response = await Post("auth/register", new { email, password = Password, deviceName = "iPhone" });
        var session = await response.Content.ReadFromJsonAsync<JsonElement>();
        Authorize(session);
        return session;
    }

    private void Authorize(JsonElement session) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.GetProperty("token").GetString());

    [Fact]
    public async Task ClosingNeedsPasswordAndOnlyDeletesOwnData()
    {
        var first = await Register();
        var other = await Register("another@example.invalid");
        Authorize(first);
        var path = "sync/settings/platforms?baseRevision=0&operation=" + Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await Put(path, "{\"platforms\":[]}"u8.ToArray())).StatusCode);
        await Post("account/close", new { password = "wrong" }, 400);
        await Post("account/close", new { password = Password }, 204);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("account")).StatusCode);
        Authorize(other);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("account")).StatusCode);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Store>();
        Assert.Empty(await db.Documents.ToListAsync());
        Assert.Single(await db.Devices.ToListAsync());
    }

    private static async Task SignIn(HttpClient admin, string password)
    {
        using var login = await admin.PostAsJsonAsync("/admin/login", new { password });
        login.EnsureSuccessStatusCode();
        var body = await login.Content.ReadFromJsonAsync<JsonElement>();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("token").GetString());
    }

    [Fact]
    public async Task PasswordRotationPersistsAndRevokesAllAdminSessions()
    {
        using var admin = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{adminPort}/admin/api/") };
        using var second = new HttpClient { BaseAddress = admin.BaseAddress };
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/admin/login", new { password = adminPassword })).StatusCode);
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("users")).StatusCode);
        await SignIn(admin, adminPassword);
        await SignIn(second, adminPassword);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("password", new { current = "wrong", password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("password", new { current = adminPassword, password = "short" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("password", new { current = adminPassword, password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("users")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("users")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.PostAsJsonAsync("/admin/login", new { password = adminPassword })).StatusCode);
        Assert.DoesNotContain(Password, File.ReadAllText(Path.Combine(folder, "admin.password")));
        Assert.Equal(200, ((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)new AdminAccess(folder, clock)
            .Login(new AdminAccess.LoginRequest(Password))).StatusCode);
        await SignIn(admin, Password);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync("logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("users")).StatusCode);
        await SignIn(admin, Password);
        clock.Now = clock.Now.AddHours(1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("users")).StatusCode);
    }

    [Fact]
    public async Task DashboardShowsOnlyMetadataAndSeparatesRecycledTrips()
    {
        using var admin = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{adminPort}/admin/api/") };
        await SignIn(admin, adminPassword);
        var empty = await admin.GetFromJsonAsync<JsonElement>("users");
        Assert.Empty(empty.GetProperty("users").EnumerateArray());
        Assert.True(empty.GetProperty("diskSize").GetInt64() >= empty.GetProperty("free").GetInt64());
        await Register();
        var data = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "WindowsExchange.trip"));
        using var sample = JsonDocument.Parse(data);
        var id = sample.RootElement.GetProperty("project").GetProperty("id").GetString()!;
        var url = "sync/trip/" + Accounts.Digest(id);
        (await Put(url + "?baseRevision=0&operation=" + Guid.NewGuid(), data)).EnsureSuccessStatusCode();
        async Task Check(bool recycled)
        {
            var summary = await admin.GetFromJsonAsync<JsonElement>("users");
            var row = Assert.Single(summary.GetProperty("users").EnumerateArray());
            Assert.Equal(recycled ? 0 : 1, row.GetProperty("trips").GetInt32());
            Assert.Equal(recycled ? 1 : 0, row.GetProperty("recycled").GetInt32());
            Assert.Equal(recycled ? 0 : data.Length, row.GetProperty("tripBytes").GetInt64());
            Assert.Equal(recycled ? data.Length : 0, row.GetProperty("recycleBytes").GetInt64());
            Assert.Equal(data.Length, row.GetProperty("used").GetInt64());
            Assert.DoesNotContain(id, row.GetRawText());
            Assert.False(row.TryGetProperty("passwordHash", out _));
        }
        await Check(false);
        (await Put($"{url}?baseRevision=1&operation={Guid.NewGuid()}&recycledAt={clock.Now.ToUnixTimeSeconds()}", data)).EnsureSuccessStatusCode();
        await Check(true);
    }

    [Fact]
    public async Task AdminIsPrivateAndRevokesAccess()
    {
        using var plain = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.BadRequest, (await plain.GetAsync("/health")).StatusCode);
        var login = await Register();
        var id = login.GetProperty("userId").GetString();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/admin/api/users")).StatusCode);
        using var admin = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{adminPort}/admin/api/") };
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/v1/account")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("users")).StatusCode);
        await SignIn(admin, adminPassword);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("registration", new { open = false })).StatusCode);
        await Post("auth/register", new { email = "blocked@example.invalid", password = Password }, 403);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("registration", new { open = true })).StatusCode);
        Assert.Single((await admin.GetFromJsonAsync<JsonElement>("users")).GetProperty("users").EnumerateArray());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("users/" + id, new { action = "quota", bytes = 55_000_000 })).StatusCode);
        Assert.Equal(55_000_000, (await client.GetFromJsonAsync<JsonElement>("account")).GetProperty("capacity").GetInt64());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("users/" + id, new { action = "disable" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("account")).StatusCode);
        await Post("auth/login", new { email = Email, password = Password }, 401);
    }

    [Fact]
    public async Task RejectsMalformedAndOversizedUploads()
    {
        await Register();
        string Url() => "sync/trip/invalid?baseRevision=0&operation=" + Guid.NewGuid();
        foreach (var value in new[] { "[]", "{invalid", "{\"format\":null}", "{\"format\":1,\"format\":2}" })
            Assert.Equal(HttpStatusCode.BadRequest, (await Put(Url(), Encoding.UTF8.GetBytes(value))).StatusCode);
        var body = Encoding.UTF8.GetBytes("{\"blob\":\"" + new string('a', 300_000) + "\"}");
        Assert.Equal(413, (int)(await Put("sync/settings/appearance?baseRevision=0&operation=" + Guid.NewGuid(), body)).StatusCode);
        Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>("account")).GetProperty("used").GetInt64());
    }

    [Fact]
    public async Task RegisterLoginNewDeviceAndRevoke()
    {
        var first = await Register();
        await Post("auth/register", new { email = Email.ToUpperInvariant(), password = Password }, 400);
        await Post("auth/login", new { email = Email, password = "incorrect" }, 401);
        var response = await Post("auth/login", new { email = Email, password = Password, deviceName = "iPhone" });
        var other = await response.Content.ReadFromJsonAsync<JsonElement>();
        var devices = await client.GetFromJsonAsync<JsonElement>("account/devices");
        Assert.Equal(2, devices.GetArrayLength());
        Assert.DoesNotContain("token", devices.ToString().ToLowerInvariant());
        var secondId = other.GetProperty("deviceId").GetString();
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("account/devices/" + secondId)).StatusCode);
        Authorize(other);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("account")).StatusCode);
        Authorize(first);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("account")).StatusCode);
    }

    [Fact]
    public async Task PasswordChangeRequiresCurrentPasswordAndRevokesAllSessions()
    {
        await Register();
        var second = await Post("auth/login", new { email = Email, password = Password });
        const string replacement = "different password for test";
        await Post("account/password", new { password = "wrong", newPassword = replacement }, 400);
        await Post("account/password", new { password = Password, newPassword = replacement }, 204);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("account")).StatusCode);
        Authorize(await second.Content.ReadFromJsonAsync<JsonElement>());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("account")).StatusCode);
        await Post("auth/login", new { email = Email, password = Password }, 401);
        await Post("auth/login", new { email = Email, password = replacement });
    }

    [Fact]
    public async Task RejectsLegacyResetAndLocksAfterRepeatedFailures()
    {
        await Register();
        await Post("auth/reset", new { email = Email, password = Password }, 404);
        await Post("auth/code", new { email = Email }, 404);
        for (int i = 0; i < 6; i++)
            await Post("auth/login", new { email = Email, password = "invalid" }, 401);
        await Post("auth/login", new { email = Email, password = Password }, 401);
    }

    private Task<HttpResponseMessage> Put(string url, byte[] bytes) =>
        client.PutAsync(url, new ByteArrayContent(bytes) { Headers = { ContentType = new("application/json") } });

    [Fact]
    public async Task WindowsFixtureRoundTripsWithConflictProtectionAndAccountIsolation()
    {
        var first = await Register();
        var data = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory,"WindowsExchange.trip"));
        using var json = JsonDocument.Parse(data);
        var path = "sync/trip/" + Accounts.Digest(json.RootElement.GetProperty("project").GetProperty("id").GetString()!);
        var url = path + "?baseRevision=0&operation=" + Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await Put(url, data)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Put(url, data)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Put(path + "?baseRevision=0&operation=" + Guid.NewGuid(), data)).StatusCode);
        Assert.Equal(data, await client.GetByteArrayAsync(path));
        var account = await client.GetFromJsonAsync<JsonElement>("account");
        Assert.Equal(data.Length, account.GetProperty("used").GetInt64());
        Assert.Equal(1, account.GetProperty("revision").GetInt64());
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Store>();
        var row = await db.Documents.AsNoTracking().SingleAsync();
        Assert.NotEqual(data, row.Payload);
        row.Payload![15] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => scope.ServiceProvider.GetRequiredService<Vault>().Open(row));
        await Register("second@example.invalid");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>("sync")).GetProperty("changes").EnumerateArray());
        Authorize(first);
        var delete = path + "?baseRevision=1&operation=" + Guid.NewGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync(delete)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Put(delete + "&recycledAt=" + clock.Now.ToUnixTimeSeconds(), data)).StatusCode);
        clock.Now = clock.Now.AddDays(29);
        await app.Services.GetServices<IHostedService>().OfType<ExpiryWorker>().Single().Purge(default);
        Assert.Equal(data, await client.GetByteArrayAsync(path));
        clock.Now = clock.Now.AddDays(2);
        await app.Services.GetServices<IHostedService>().OfType<ExpiryWorker>().Single().Purge(default);
        var tombstone = await db.Documents.AsNoTracking().SingleAsync();
        Assert.Null(tombstone.Payload);
        Assert.Equal(3, tombstone.Revision);
        Assert.Equal(0, (await db.Users.SingleAsync(u => u.Email == Email)).Used);
    }

    [Fact]
    public async Task QuotaAndConcurrentWrites()
    {
        await Register();
        var payload = Encoding.UTF8.GetBytes("{\"platforms\":[\"测试平台\"]}");
        var path = "sync/settings/platforms";
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Store>();
        await db.Users.ExecuteUpdateAsync(s => s.SetProperty(u => u.Capacity, payload.Length - 1));
        Assert.Equal(507, (int)(await Put(path + "?baseRevision=0&operation=" + Guid.NewGuid(), payload)).StatusCode);
        await db.Users.ExecuteUpdateAsync(s => s.SetProperty(u => u.Capacity, payload.Length));
        var replies = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Put(path + "?baseRevision=0&operation=" + Guid.NewGuid(), payload)));
        Assert.Equal(new[] { 200, 409 }, replies.Select(r => (int)r.StatusCode).Order().ToArray());
        Assert.Equal(payload, await client.GetByteArrayAsync(path));
        await Post("account/logout", new {}, 204);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
    }
}
