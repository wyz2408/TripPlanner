using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SkiaSharp;
using Xunit;

namespace TripCloud.Tests;

public sealed partial class ApiTests
{
    private HttpClient As(JsonElement session)
    {
        var c = new HttpClient { BaseAddress = client.BaseAddress };
        c.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", S(session, "token"));
        return c;
    }
    private static string S(JsonElement obj, string key) => obj.GetProperty(key).GetString()!;
    private static long N(JsonElement obj, string key) => obj.GetProperty(key).GetInt64();
    private static JsonElement[] Items(JsonElement obj) => obj.GetProperty("items").EnumerateArray().ToArray();
    private static async Task<JsonElement> Call(HttpClient c, string route, object? body = null, int status = 200, string? verb = null)
    {
        using var req = new HttpRequestMessage(new HttpMethod(verb ?? (body == null ? "GET" : "POST")), "chat/" + route);
        if (body != null) req.Content = JsonContent.Create(body);
        using var res = await c.SendAsync(req);
        Assert.Equal(status, (int)res.StatusCode);
        if (status == 204 || status == 401 || status == 429) return default;
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static byte[] Photo(int width = 128)
    {
        using var img = new SKBitmap(width, 128);
        img.Erase(SKColors.Coral);
        using var jpg = img.Encode(SKEncodedImageFormat.Jpeg, 90);
        return jpg.ToArray();
    }
    private static ByteArrayContent Jpeg(byte[] data) => new(data) { Headers = { ContentType = new("image/jpeg") } };
    private static async Task<string> Upload(HttpClient c)
    {
        using var result = await c.PostAsync("chat/images", Jpeg(Photo(400)));
        result.EnsureSuccessStatusCode();
        return S(await result.Content.ReadFromJsonAsync<JsonElement>(), "imageId");
    }
    private static async Task<(string Pair, string Friendship)> Friends(HttpClient a, HttpClient b)
    {
        var peer = await Call(a, "search", new { type = "email", value = "b@example.invalid" });
        var invite = new { userId = S(peer, "userId"), clientRequestId = Guid.NewGuid() };
        var first = await Call(a, "requests", invite);
        var id = S(first, "requestId");
        Assert.Equal(id, S(await Call(a, "requests", invite), "requestId"));
        var mine = await Call(a, "me");
        await Call(b, "requests", new { userId = S(mine, "userId"), clientRequestId = Guid.NewGuid() }, 409);
        Assert.Single(Items(await Call(b, "requests")));
        await Call(a, "requests/" + id, new { action = "accept" }, 404);
        var response = await Call(b, "requests/" + id, new { action = "accept" });
        await Call(b, "requests/" + id, new { action = "accept" });
        var person = response.GetProperty("person");
        Assert.Single(Items(await Call(a, "friends")));
        return (S(person, "conversationId"), S(person, "friendshipId"));
    }

    [Fact]
    public async Task DiscoveryPrivacyRenameRaceAndQrReset()
    {
        using var a = As(await Register());
        using var b = As(await Register("b@example.invalid"));
        using var c = As(await Register("c@example.invalid"));
        var email = new { type = "email", value = "B@example.invalid" };
        var peer = await Call(a, "search", email);
        Assert.False(peer.TryGetProperty("email", out _));
        Assert.Equal("none", S(peer, "relationship"));
        Assert.Equal(JsonValueKind.Null, peer.GetProperty("username").ValueKind);
        await Call(b, "me", new { allowEmailSearch = false, nickname = "山川" }, verb: "PUT");
        Assert.Equal((await Call(a, "search", email, 404)).ToString(), (await Call(a, "search", new { type = "email", value = "absent@example.invalid" }, 404)).ToString());
        var qr = await Call(b, "qr");
        Assert.Equal("山川", S(await Call(a, "qr/resolve", qr), "nickname"));
        await Call(b, "qr/reset", new { });
        await Call(a, "qr/resolve", qr, 404);
        (await b.PutAsync($"sync/profile/avatar?baseRevision=0&operation={Guid.NewGuid()}", Jpeg(Photo()))).EnsureSuccessStatusCode();
        var path = "chat/people/" + S(peer, "userId") + "/avatar";
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(path)).StatusCode);
        var contenders = await Task.WhenAll(a.PutAsJsonAsync("chat/me", new { username = " @River " }), b.PutAsJsonAsync("chat/me", new { username = "river" }));
        Assert.Equal(new[] { 200, 409 }, contenders.Select(x => (int)x.StatusCode).Order());
        var winner = contenders[0].IsSuccessStatusCode ? a : b;
        Assert.Equal("river", S(await Call(c, "search", new { type = "username", value = "@RIVER" }), "username"));
        clock.Now = clock.Now.AddDays(29);
        Assert.Equal("username_cooldown", S(await Call(winner, "me", new { username = "road" }, 409, "PUT"), "error"));
        clock.Now = clock.Now.AddDays(1);
        var fresh = await Post("auth/login", new { email = winner == a ? Email : "b@example.invalid", password = Password });
        using var again = As(await fresh.Content.ReadFromJsonAsync<JsonElement>());
        Assert.Equal("road", S(await Call(again, "me", new { username = "road" }, verb: "PUT"), "username"));
        Assert.Equal(HttpStatusCode.OK, (await again.GetAsync("account")).StatusCode);
    }

    [Fact]
    public async Task StableHistoryAndReadWatermarksAcrossDevices()
    {
        using var a = As(await Register());
        using var b = As(await Register("b@example.invalid"));
        using var c = As(await Register("c@example.invalid"));
        var second = await Post("auth/login", new { email = Email, password = Password });
        using var a2 = As(await second.Content.ReadFromJsonAsync<JsonElement>());
        var (pair, friendshipId) = await Friends(a, b);
        var path = "conversations/" + pair;
        var messages = path + "/messages";
        var start = N(await Call(a, "summary"), "cursor");
        var poll = Call(a2, "events?wait=4&after=" + start);
        var input = new { friendshipId, type = "text", text = "早上见", clientMessageId = Guid.NewGuid() };
        var sent = await Task.WhenAll(Call(b, messages, input), Call(b, messages, input));
        var first = N(sent[0], "messageId");
        Assert.Equal(first, N(sent[1], "messageId"));
        Assert.Equal(first, N(Items(await poll).First(), "messageId"));
        Assert.Equal(9, N(await Call(b, "summary"), "used"));
        for (int i = 0; i < 51; i++) await Call(b, messages, input with { clientMessageId = Guid.NewGuid() });
        var latest = await Call(a, messages);
        Assert.Equal(50, Items(latest).Length);
        var older = Items(await Call(a, messages + "?before=" + N(latest, "next")));
        Assert.Equal(2, older.Length);
        Assert.Equal(first, N(older.Last(), "messageId"));
        Assert.Equal(52, N(await Call(a, "summary"), "unread"));
        var top = N(Items(latest)[0], "messageId");
        await Call(a2, path + "/read", new { messageId = top });
        Assert.Equal(top, N(await Call(a, path + "/read", new { messageId = first }), "readThrough"));
        Assert.Equal(0, N(await Call(a, "summary"), "unread"));
        Assert.Equal(top, N(await Call(b, path), "peerReadThrough"));
        await Call(c, messages, null, 404);
        await Call(c, messages, input, 404);
        Assert.Empty(Items(await Call(c, "events?after=0")));
        await Call(a, messages + "/" + top, null, 204, "DELETE");
        Assert.True((await Call(a2, messages + "/" + top)).GetProperty("deleted").GetBoolean());
        Assert.Equal(51, N((await Call(a, path)).GetProperty("last"), "messageId") - first + 1);
        Assert.Equal(top, N((await Call(b, path)).GetProperty("last"), "messageId"));
        Assert.Contains(Items(await Call(a2, "events?after=" + start)), e => S(e, "type") == "deleted");
        await Call(b, "friends/" + friendshipId, null, 204, "DELETE");
        await Call(a, messages, input, 403);
        await Call(b, messages, input with { clientMessageId = Guid.NewGuid() }, 403);
        var restored = await Friends(a, b);
        Assert.Equal(pair, restored.Pair);
        await Call(a, messages, input, 403);
        await Call(a, messages, input with { friendshipId = restored.Friendship });
        await Call(a, "me", new { username = "travel" }, verb: "PUT");
        Assert.Equal("travel", S((await Call(b, path)).GetProperty("person"), "username"));
        Assert.Equal(0, N(await a.GetFromJsonAsync<JsonElement>("account"), "revision"));
    }

    [Fact]
    public async Task ImagesRecallQuotaExpiryAndClosure()
    {
        using var a = As(await Register());
        using var b = As(await Register("b@example.invalid"));
        using var c = As(await Register("c@example.invalid"));
        var (pair, friendshipId) = await Friends(a, b);
        var path = "conversations/" + pair + "/messages";
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsync("chat/images", Jpeg([1, 2, 3, 4]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsync("chat/images", Jpeg(Photo(4097)))).StatusCode);
        var imageId = await Upload(a);
        var url = "chat/images/" + imageId;
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync(url)).StatusCode);
        var input = new { friendshipId, type = "image", imageId, clientMessageId = Guid.NewGuid() };
        await Call(b, path, input, 409);
        var m = N(await Call(a, path, input), "messageId");
        Assert.Equal(m, N(await Call(a, path, input), "messageId"));
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync(url + "?thumb=true")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(url)).StatusCode);
        Assert.Equal(0, N(await Call(b, "summary"), "used"));
        Assert.Equal(0, N(await a.GetFromJsonAsync<JsonElement>("account"), "used"));
        await Call(b, path + "/" + m + "/recall", new { }, 403);
        clock.Now = clock.Now.AddSeconds(120);
        await Call(a, path + "/" + m + "/recall", new { }, 204);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync(url)).StatusCode);
        Assert.Equal(0, N(await Call(a, "summary"), "used"));
        var pending = await Upload(a);
        clock.Now = clock.Now.AddSeconds(3601);
        await app.Services.GetServices<IHostedService>().OfType<ExpiryWorker>().Single().Purge(default);
        Assert.Equal(0, N(await Call(a, "summary"), "reserved"));
        await Call(a, path, input with { imageId = pending, clientMessageId = Guid.NewGuid() }, 409);
        await Call(a, path + "/" + m + "/recall", new { }, 204);
        var text = new { friendshipId, type = "text", text = new string('旅', 500), clientMessageId = Guid.NewGuid() };
        for (int i = 0; i < 13; i++) await Call(a, path, text with { clientMessageId = Guid.NewGuid() });
        await Call(a, path, text, 507);
        var mid = N(Items(await Call(b, path))[0], "messageId");
        clock.Now = clock.Now.AddSeconds(121);
        await Call(a, path + "/" + mid + "/recall", new { }, 409);
        await Call(a, path + "/" + mid, null, 204, "DELETE");
        await Call(b, path + "/" + mid, null, 204, "DELETE");
        await Call(a, path, text);
        var after = N(await Call(a, "summary"), "cursor");
        var poll = Call(a, "events?wait=5&after=" + after, null, 401);
        (await a.PostAsJsonAsync("account/close", new { password = Password })).EnsureSuccessStatusCode();
        await poll;
        Assert.Equal("closed", S((await Call(b, "conversations/" + pair)).GetProperty("person"), "relationship"));
        Assert.Equal(0, N(await Call(b, "summary"), "unread"));
    }

    [Fact]
    public async Task PrivateRequestsRejectionLimitsAndRemoteLogout()
    {
        var first = await Register();
        using var a = As(first);
        using var b = As(await Register("b@example.invalid"));
        using var other = As(await (await Post("auth/login", new { email = Email, password = Password })).Content.ReadFromJsonAsync<JsonElement>());
        var person = await Call(a, "search", new { type = "email", value = "b@example.invalid" });
        var invite = new { userId = S(person, "userId"), clientRequestId = Guid.NewGuid() };
        var id = S(await Call(a, "requests", invite), "requestId");
        await Call(b, "requests/" + id, new { action = "reject" });
        await Call(b, "requests/" + id, new { action = "accept" }, 409);
        Assert.Equal("rejected", S(await Call(a, "requests", invite), "state"));
        Assert.Empty(Items(await Call(a, "friends")));
        Assert.Empty(Items(await Call(b, "requests")));
        var pos = N(await Call(a, "summary"), "cursor");
        var waiting = Call(a, "events?after=" + pos + "&wait=5", null, 401);
        await Task.Delay(120);
        (await other.DeleteAsync("account/devices/" + S(first, "deviceId"))).EnsureSuccessStatusCode();
        await waiting;
        await Call(a, "me", null, 401);
        for (int i = 0; i < 29; i++) await Call(other, "qr/resolve", new { content = "bad" }, 404);
        await Call(other, "search", new { type = "email", value = Email }, 429);
    }
}
