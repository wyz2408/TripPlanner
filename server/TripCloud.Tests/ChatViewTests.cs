using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace TripCloud.Tests;

public sealed partial class ApiTests
{
    private async Task<HttpClient> OtherSession() =>
        As(await (await Post("auth/login", new { email = Email, password = Password })).Content.ReadFromJsonAsync<JsonElement>());

    private static async Task<long> SendText(HttpClient sender, string thread, string friendshipId) =>
        N(await Call(sender, thread + "/messages", new { friendshipId, type = "text", text = "周末出发", clientMessageId = Guid.NewGuid() }), "messageId");

    [Fact]
    public async Task FriendEmailIsOptInAndConfinedToFriendList()
    {
        var s = await BeginShare();
        var a = s.A; var b = s.B;
        async Task<JsonElement> Friend() => Assert.Single(Items(await Call(b, "friends")));
        Assert.False((await Call(a, "me")).GetProperty("shareEmailWithFriends").GetBoolean());
        Assert.Equal(JsonValueKind.Null, (await Friend()).GetProperty("email").ValueKind);
        await Call(a, "me", new { nickname = "山川", username = "river09", shareEmailWithFriends = true }, verb: "PUT");
        Assert.Equal(Email, S(await Friend(), "email"));
        Assert.Equal(JsonValueKind.Null, Assert.Single(Items(await Call(a, "friends"))).GetProperty("email").ValueKind);
        var listed = await Call(b, "search", new { type = "email", value = Email });
        Assert.False(listed.TryGetProperty("email", out _));
        await Call(a, "me", new { allowEmailSearch = false }, verb: "PUT");
        Assert.Equal(Email, S(await Friend(), "email"));
        await Call(b, "search", new { type = "email", value = Email }, 404);
        foreach (var result in new[]{
            await Call(b,"search",new {type="nickname",value="山川"}),
            await Call(b,"search",new {type="username",value="river09"}),
            await Call(b,"qr/resolve",await Call(a,"qr")),
            await Call(b,"conversations"),await Call(b,s.Invite),await Call(b,"shares")})
            Assert.DoesNotContain("\"email\"", result.ToString());
        var cursor = N(await Call(b, "summary"), "cursor");
        await Call(a, "me", new { shareEmailWithFriends = false }, verb: "PUT");
        Assert.Contains(Items(await Call(b, "events?after=" + cursor)), e => S(e, "type") == "profile");
        Assert.Equal(JsonValueKind.Null, (await Friend()).GetProperty("email").ValueKind);
        await Call(a, "me", new { shareEmailWithFriends = true }, verb: "PUT");
        await Call(a, "friends/" + s.Friendship, status: 204, verb: "DELETE");
        Assert.Empty(Items(await Call(b, "friends")));
        Assert.DoesNotContain(Email, (await Call(b, s.Root + "snapshot")).ToString());
    }

    [Fact]
    public async Task ClearNeverHidesConcurrentMessagesOrPeerHistory()
    {
        var s = await BeginShare();
        var a = s.A; var b = s.B;
        using var a2 = await OtherSession();
        using var c = As(await Register("other@example.invalid"));
        var thread = "conversations/" + s.Pair;
        var messages = thread + "/messages";
        var file = await Upload(b);
        var picture = new { type = "image", imageId = file, friendshipId = s.Friendship, clientMessageId = Guid.NewGuid() };
        var mid = N(await Call(b, messages, picture), "messageId");
        var until = new { throughMessageId = mid };
        await Call(c, thread + "/clear", until, 404);
        await Call(a, thread + "/clear", new { }, 400);
        await Call(a, thread + "/clear", new { throughMessageId = mid + 1 }, 400);
        var later = await SendText(b, thread, s.Friendship);
        var cursor = N(await Call(b, "summary"), "cursor");
        var clear = await Call(a, thread + "/clear", until);
        Assert.Equal(mid, N(clear, "clearedThrough"));
        Assert.Equal(later, N(clear.GetProperty("last"), "messageId"));
        Assert.Equal(1, N(await Call(a2, "summary"), "unread"));
        Assert.Equal(0, N(clear, "readThrough"));
        Assert.Single(Items(await Call(a2, messages)));
        Assert.Empty(Items(await Call(a, messages + "?before=" + later)));
        await Call(a2, messages + "/" + mid, status: 404);
        await Call(a2, thread + "/read", new { messageId = mid }, 400);
        await Call(b, messages + "/" + mid);
        Assert.Equal(3, Items(await Call(b, messages)).Length);
        foreach (var suffix in new[] { "", "?thumb=true" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync("chat/images/" + file + suffix)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("chat/images/" + file + suffix)).StatusCode);
        }
        var newer = await Call(a2, thread + "/clear", new { throughMessageId = later });
        Assert.False(newer.GetProperty("inRecents").GetBoolean());
        Assert.Empty(Items(await Call(a, "conversations")));
        Assert.Empty(Items(await Call(a, messages)));
        Assert.Single(Items(await Call(a, "friends")));
        Assert.Equal(0, N(await Call(a, "summary"), "unread"));
        Assert.Equal(later, N(await Call(a, thread + "/clear", until), "clearedThrough"));
        Assert.Empty(Items(await Call(b, "events?after=" + cursor)));
        await Call(a, s.Root + "snapshot");
        await Call(b, thread + "/clear", until);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync("chat/images/" + file)).StatusCode);
        await Call(b, messages, picture, 404);
        var again = await SendText(b, thread, s.Friendship);
        Assert.Equal(again, N(Assert.Single(Items(await Call(a, "conversations"))).GetProperty("last"), "messageId"));
        Assert.Single(Items(await Call(a2, messages)));
    }

    [Fact]
    public async Task MarkUnreadIsAccountLocalAndNeverDoubleCounts()
    {
        using var a = As(await Register());
        using var a2 = await OtherSession();
        using var b = As(await Register("b@example.invalid"));
        var (pair, friend) = await Friends(a, b);
        var t = "conversations/" + pair;
        await Call(a, t + "/clear", new { throughMessageId = 0 });
        Assert.Empty(Items(await Call(a2, "conversations")));
        Assert.Single(Items(await Call(b, "conversations")));
        await Call(a, t + "/mark-unread", new { unread = true }, 409);
        var first = await SendText(b, t, friend);
        await Call(a, t + "/read", new { messageId = first });
        var start = N(await Call(a, "summary"), "cursor");
        var theirs = N(await Call(b, "summary"), "cursor");
        await Call(a, t + "/mark-unread", new { }, 400);
        for (int i = 0; i < 2; i++) await Call(a, t + "/mark-unread", new { unread = true });
        var e = Assert.Single(Items(await Call(a2, "events?after=" + start)));
        Assert.Equal("conversationState", S(e, "type"));
        Assert.Empty(Items(await Call(a, "events?after=" + start)));
        Assert.Empty(Items(await Call(b, "events?after=" + theirs)));
        Assert.Equal(first, N(await Call(b, t), "peerReadThrough"));
        Assert.Equal(1, N(await Call(a2, "summary"), "unread"));
        Assert.True((await Call(a2, t)).GetProperty("markedUnread").GetBoolean());
        await SendText(b, t, friend);
        var last = await SendText(b, t, friend);
        Assert.Equal(2, N(await Call(a, t), "unread"));
        Assert.Equal(2, N(await Call(a2, "summary"), "unread"));
        Assert.Equal(2, N(await Call(a2, t + "/mark-unread", new { unread = false }), "unread"));
        await Call(a, t + "/mark-unread", new { unread = true });
        await Call(a, t + "/read", new { messageId = last });
        Assert.False((await Call(a2, t)).GetProperty("markedUnread").GetBoolean());
        Assert.Equal(0, N(await Call(a, "summary"), "unread"));
    }

    [Fact]
    public async Task ClearIsScopedToPairAndSafeDuringSend()
    {
        using var a = As(await Register());
        using var b = As(await Register("b@example.invalid"));
        using var c = As(await Register("third@example.invalid"));
        var (ab, friend) = await Friends(a, b);
        var (cb, other) = await Friends(c, b);
        var thread = "conversations/" + ab;
        var cutoff = await SendText(a, thread, friend);
        var foreign = await SendText(c, "conversations/" + cb, other);
        await Call(b, thread + "/clear", new { throughMessageId = foreign }, 400);
        await Call(c, thread + "/mark-unread", new { unread = true }, 404);
        var send = SendText(a, thread, friend);
        var clear = Call(b, thread + "/clear", new { throughMessageId = cutoff });
        await Task.WhenAll(send, clear);
        var last = await send;
        Assert.Equal(last, N(Assert.Single(Items(await Call(b, thread + "/messages"))), "messageId"));
        Assert.Equal(2, N(await Call(b, "summary"), "unread"));
        await Call(b, thread + "/mark-unread", new { unread = true });
        var before = N(await Call(b, "summary"), "cursor");
        var replay = await Call(b, thread + "/clear", new { throughMessageId = cutoff });
        Assert.True(replay.GetProperty("markedUnread").GetBoolean());
        Assert.Equal(before, N(await Call(b, "summary"), "cursor"));
        Assert.Equal(2, Items(await Call(b, "conversations")).Length);
    }
}
