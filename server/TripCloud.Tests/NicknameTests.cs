using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace TripCloud.Tests;

public sealed partial class ApiTests
{
    private static async Task<JsonElement[]> ByNickname(HttpClient viewer, string value)
    {
        var response = await Call(viewer, "search", new { type = "nickname", value });
        Assert.Single(response.EnumerateObject());
        var people = Items(response);
        foreach (var person in people)
            Assert.Equal(new[] { "avatarRevision", "conversationId", "friendshipId", "nickname",
                "relationship", "requestId", "userId", "username" },
                person.EnumerateObject().Select(k => k.Name).Order(StringComparer.Ordinal));
        return people;
    }

    [Fact]
    public async Task NicknameSearchUsesPublicProfilesAndNormalDiscoveryGrants()
    {
        using var a = As(await Register());
        using var b = As(await Register("b@example.invalid"));
        using var c = As(await Register("c@example.invalid"));
        Assert.Equal(3, (await ByNickname(a, "旅行者")).Length);
        await Call(a, "me", new { nickname = "山川" }, verb: "PUT");
        await Call(b, "me", new { nickname = " 山川 ", username = "river_31", allowEmailSearch = false }, verb: "PUT");
        await Call(c, "me", new { nickname = "山川远" }, verb: "PUT");
        (await b.PutAsync($"sync/profile/avatar?baseRevision=0&operation={Guid.NewGuid()}", Jpeg(Photo()))).EnsureSuccessStatusCode();
        var found = await ByNickname(a, "  山川　");
        Assert.Equal(2, found.Length);
        var me = found.Single(x => S(x, "relationship") == "self");
        var peer = found.Single(x => S(x, "relationship") == "none");
        var id = S(peer, "userId");
        Assert.Equal("river_31", S(peer, "username"));
        Assert.Equal(1, N(peer, "avatarRevision"));
        Assert.Equal("山川", S(peer, "nickname"));
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync($"chat/people/{id}/avatar")).StatusCode);
        var sent = await Call(a, "requests", new { userId = id, clientRequestId = Guid.NewGuid() });
        var request = S(sent, "requestId");
        var outgoing = (await ByNickname(a, "山川")).Single(p => S(p, "userId") == id);
        Assert.Equal("outgoing", S(outgoing, "relationship"));
        Assert.Equal(request, S(outgoing, "requestId"));
        var incoming = (await ByNickname(b, "山川")).Single(p => S(p, "userId") == S(me, "userId"));
        Assert.Equal("incoming", S(incoming, "relationship"));
        Assert.Equal(request, S(incoming, "requestId"));
        var accepted = (await Call(b, "requests/" + request, new { action = "accept" })).GetProperty("person");
        var friend = (await ByNickname(a, "山川")).Single(p => S(p, "userId") == id);
        Assert.Equal("friends", S(friend, "relationship"));
        Assert.Equal(S(accepted, "conversationId"), S(friend, "conversationId"));
        Assert.Equal(S(accepted, "friendshipId"), S(friend, "friendshipId"));
        await Call(a, "search", new { type = "email", value = "b@example.invalid" }, 404);
        Assert.Equal(friend.ToString(), (await Call(a, "search", new { type = "username", value = "@RIVER_31" })).ToString());
        Assert.Equal(friend.ToString(), (await Call(a, "qr/resolve", await Call(b, "qr"))).ToString());
        Assert.Equal(S(me, "userId"), S(await Call(b, "search", new { type = "email", value = Email }), "userId"));
    }

    [Fact]
    public async Task NicknameSearchLimitsAndOrdersOnlyEligibleAccounts()
    {
        using var a = As(await Register());
        var ids = new List<string>();
        for (int i = 0; i < 13; i++)
        {
            using var peer = As(await Register($"peer{i}@example.invalid"));
            var named = await Call(peer, "me", new { nickname = i % 2 == 0 ? "River" : "rIVER" }, verb: "PUT");
            if (i == 0)
                (await peer.PostAsJsonAsync("account/close", new { password = Password })).EnsureSuccessStatusCode();
            else ids.Add(S(named, "userId"));
        }
        ids.Sort(StringComparer.Ordinal);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Store>();
        var disabled = ids[0];
        await db.Users.Where(x => x.Id == disabled).ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, true));
        var results = await ByNickname(a, "river");
        Assert.Equal(ids.Skip(1).Take(10), results.Select(p => S(p, "userId")));
        Assert.Equal(results.Select(p => p.ToString()), (await ByNickname(a, "RIVER")).Select(p => p.ToString()));
        var grants = await db.Database.SqlQueryRaw<string>("SELECT Peer AS Value FROM ChatGrants ORDER BY Peer").ToListAsync();
        Assert.Equal(ids.Skip(1).Take(10), grants);
        await Call(a, "requests", new { userId = ids[^1], clientRequestId = Guid.NewGuid() }, 403);
        clock.Now = clock.Now.AddSeconds(900);
        await Call(a, "requests", new { userId = ids[1], clientRequestId = Guid.NewGuid() }, 403);
    }

    [Fact]
    public async Task NicknameSearchIsExactNormalizedAndRateLimited()
    {
        using var a = As(await Register());
        using var b = As(await Register("b@example.invalid"));
        await Call(b, "me", new { nickname = " Cafe\u0301 旅人 " }, verb: "PUT");
        Assert.Equal("Café 旅人", S(Assert.Single(await ByNickname(a, "CAFé 旅人")), "nickname"));
        Assert.Single(await ByNickname(a, "Cafe\u0301 旅人"));
        Assert.Empty(await ByNickname(a, "Café"));
        Assert.Empty(await ByNickname(a, "不存在"));
        foreach (var input in new string?[] { null, "", "   ", "山*", "%川", "?", "_", "[山]", "山\n川", new string('a', 33) })
            Assert.Equal("invalid_nickname", S(await Call(a, "search", new { type = "nickname", value = input }, 400), "error"));
        using var batch = await a.PostAsJsonAsync("chat/search", new { type = "nickname", value = new[] { "a", "b" } });
        Assert.Equal(HttpStatusCode.BadRequest, batch.StatusCode);
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        anonymous.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        await Call(anonymous, "search", new { type = "nickname", value = "昵称" }, 401);
        for (int n = 0; n < 29; n++) await ByNickname(b, "none");
        await Call(b, "search", new { type = "email", value = Email });
        await Call(b, "search", new { type = "nickname", value = "昵称" }, 429);
        await Call(b, "qr/resolve", new { content = "unused" }, 429);
    }
}
