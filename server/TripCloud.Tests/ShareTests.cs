using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace TripCloud.Tests;

public sealed partial class ApiTests
{
    private record TestShare(HttpClient A, HttpClient B, string Root, string Key, long V, string Pair, string Friendship, string Invite, JsonObject File)
    {
        public JsonObject Day(int d) => File["project"]!["days"]![d]!.AsObject();
        public string D(int d) => Day(d)["id"]!.GetValue<string>();
        public string Item(int d, int i) => Day(d)["items"]![i]!["id"]!.GetValue<string>();
    }
    private async Task<JsonElement> PutTrip(HttpClient c, string key, JsonObject file, long rev, int code = 200, bool trash = false)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(file);
        var path = $"sync/trip/{key}?baseRevision={rev}&operation={Guid.NewGuid()}" + (trash ? "&recycledAt=" + clock.Now.ToUnixTimeSeconds() : "");
        var res = await c.PutAsync(path, new ByteArrayContent(bytes) { Headers = { ContentType = new("application/json") } });
        Assert.Equal(code, (int)res.StatusCode);
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static async Task<JsonElement> Invite(HttpClient a, string key, long revision, string pair, string friendship, int code = 200) =>
        await Call(a, "shares/invites", new { key, revision, conversationId = pair, friendshipId = friendship, clientMessageId = Guid.NewGuid() }, code);
    private async Task<TestShare> BeginShare()
    {
        var a = As(await Register());
        var b = As(await Register("b@example.invalid"));
        var (pair, friendship) = await Friends(a, b);
        var file = JsonNode.Parse(await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "WindowsExchange.trip")))!.AsObject();
        var key = Accounts.Digest(file["project"]!["id"]!.GetValue<string>());
        file["project"]!["days"]![0]!["items"]![0]!["extra"] = "keep";
        await PutTrip(a, key, file, 0);
        await PutTrip(b, key, file, 0);
        var invite = await Invite(a, key, 1, pair, friendship);
        Assert.DoesNotContain("notes", invite.ToString());
        Assert.True(invite.GetProperty("share").ValueKind == JsonValueKind.Null);
        var route = "shares/invites/" + S(invite, "inviteId");
        var replies = await Task.WhenAll(Call(b, route, new { action = "accept" }), Call(b, route, new { action = "accept" }));
        var s = replies[0].GetProperty("share");
        Assert.Equal(s.ToString(), replies[1].GetProperty("share").ToString());
        Assert.Single(Items(await Call(a, "shares")));
        Assert.Single(Items(await Call(b, "shares")));
        return new(a, b, "shares/" + S(s, "sharedId") + "/members/" + S(s, "membershipId") + "/", key, N(s, "baseline"), pair, friendship, route, file);
    }
    private static object Lock(string target, Guid instance, string kind = "item", string action = "acquire", string? lockToken = null, bool create = false) =>
        new { action, kind, target, instanceId = instance, lockToken, create };
    private static async Task<JsonElement> Save(TestShare s, HttpClient c, string target, string? day, object value, string kind = "item", long? version = null)
    {
        var instanceId = Guid.NewGuid();
        var lease = await Call(c, s.Root + "locks", Lock(target, instanceId, kind));
        return await Call(c, s.Root + "ops", new
        {
            operationId = Guid.NewGuid(),
            kind,
            target,
            action = "save",
            fromDayId = day,
            version = version ?? s.V,
            instanceId,
            lockToken = S(lease, "lockToken"),
            value
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShareConcurrentSavesAndIndependentOriginal(bool first)
    {
        var s = await BeginShare();
        var a = s.A; var b = s.B;
        using var c = As(await Register("c@example.invalid"));
        await Call(c, s.Root + "snapshot", status: 403);
        await Call(c, s.Invite, status: 404);
        await Call(b, s.Root + "end", new { action = "stop" }, 403);
        var path = s.Root + "locks";
        var hotel = s.Item(0, 1); var flight = s.Item(0, 0);
        var instA = Guid.NewGuid(); var instB = Guid.NewGuid();
        var h = await Call(a, path, Lock(hotel, instA));
        var f = await Call(b, path, Lock(flight, instB));
        var conflict = await Call(b, path, Lock(hotel, Guid.NewGuid()), 423);
        Assert.DoesNotContain("lockToken", conflict.ToString());
        Assert.Equal(S(h, "lockToken"), S(await Call(a, path, Lock(hotel, instA)), "lockToken"));
        var editA = new { operationId = Guid.NewGuid(), action = "save", kind = "item", target = hotel, fromDayId = s.D(0), version = s.V, instanceId = instA, lockToken = S(h, "lockToken"), value = new { notes = "hotel" } };
        var editB = editA with { operationId = Guid.NewGuid(), target = flight, instanceId = instB, lockToken = S(f, "lockToken"), value = new { notes = "flight" } };
        var ops = s.Root + "ops";
        await Call(first ? a : b, ops, first ? editA : editB);
        await Call(first ? b : a, ops, first ? editB : editA);
        var receipt = await Call(b, ops, editB);
        Assert.Equal(receipt.ToString(), (await Call(b, ops + "/" + editB.operationId)).ToString());
        await Call(b, ops, editB with { value = new { notes = "other" } }, 409);
        await Save(s, a, s.D(0), null, new { city = "修改" }, "day");
        await Save(s, b, s.File["project"]!["id"]!.GetValue<string>(), null, new { notes = "updated" }, "settings");
        var changes = await Call(b, s.Root + "snapshot?after=" + s.V);
        Assert.Equal(4, changes.GetProperty("changes").GetArrayLength());
        var snap = await Call(b, s.Root + "snapshot");
        var trip = snap.GetProperty("file").GetProperty("project");
        var items = trip.GetProperty("days")[0].GetProperty("items");
        Assert.Equal("flight", S(items[0], "notes"));
        Assert.Equal("keep", S(items[0], "extra"));
        Assert.Equal("hotel", S(items[1], "notes"));
        Assert.Equal("updated", S(trip, "notes"));
        await PutTrip(a, s.Key, s.File, s.V + 4, 423, true);
        await PutTrip(a, s.Key, s.File, 1, 423);
        Assert.Equal(423, (int)(await a.DeleteAsync($"sync/trip/{s.Key}?baseRevision={s.V + 4}&operation={Guid.NewGuid()}")).StatusCode);
        var card = await Call(a, s.Invite);
        await Call(b, "conversations/" + s.Pair + "/messages/" + N(card, "messageId"), status: 204, verb: "DELETE");
        await Call(b, "friends/" + s.Friendship, status: 204, verb: "DELETE");
        await Call(b, s.Root + "snapshot");
        var end = await Call(a, s.Root + "end", new { action = "stop" });
        await Call(b, s.Root + "snapshot", status: 403);
        await Call(b, ops, editB, 403);
        Assert.Equal(s.V + 5, N(end, "revision"));
        await PutTrip(a, s.Key, s.File, s.V + 4, 409);
        var own = await a.GetFromJsonAsync<JsonElement>("sync/trip/" + s.Key);
        Assert.Equal("updated", S(own.GetProperty("project"), "notes"));
        Assert.True(JsonNode.DeepEquals(s.File, await b.GetFromJsonAsync<JsonNode>("sync/trip/" + s.Key)));
    }

    [Fact]
    public async Task ShareLockRaceExpiryAndMembershipRotation()
    {
        var s = await BeginShare();
        var a = s.A; var b = s.B;
        using var a2 = As(await (await Post("auth/login", new { email = Email, password = Password })).Content.ReadFromJsonAsync<JsonElement>());
        var id = s.Item(2, 0); var path = s.Root + "locks"; var instance = Guid.NewGuid();
        var attempts = await Task.WhenAll(new[] { a, b }.Select(x => x.PostAsJsonAsync("chat/" + path, Lock(id, instance))));
        Assert.Equal(new[] { 200, 423 }, attempts.Select(x => (int)x.StatusCode).Order());
        var winner = attempts[0].IsSuccessStatusCode ? a : b;
        var token = S(await attempts.Single(x => x.IsSuccessStatusCode).Content.ReadFromJsonAsync<JsonElement>(), "lockToken");
        await Call(a2, path, Lock(id, instance), 423);
        await Call(a2, path, Lock(id, instance, action: "release", lockToken: token), 409);
        await Call(winner, path, Lock(id, instance, action: "renew", lockToken: token));
        foreach (var action in new[] { "check", "delete", "move" })
            await Call(a2, s.Root + "ops", new { action, kind = "item", target = id, version = s.V, operationId = Guid.NewGuid(), fromDayId = s.D(2) }, 423);
        clock.Now = clock.Now.AddSeconds(61);
        var current = await Call(a2, path, Lock(id, instance));
        await Call(winner, path, Lock(id, instance, action: "release", lockToken: token), 409);
        await Call(a2, path, Lock(id, instance, action: "release", lockToken: S(current, "lockToken")), 204);
        await Call(b, path, Lock(id, Guid.NewGuid()));
        var stop = await Call(b, s.Root + "end", new { action = "leave" });
        var invitation = await Invite(a, s.Key, N(stop, "revision"), s.Pair, s.Friendship);
        var now = (await Call(b, "shares/invites/" + S(invitation, "inviteId"), new { action = "accept" })).GetProperty("share");
        Assert.DoesNotContain(S(now, "membershipId"), s.Root);
        await Call(b, path, status: 403);
        Assert.Empty(Items(await Call(a, "shares/" + S(now, "sharedId") + "/members/" + S(now, "membershipId") + "/locks")));
        (await b.PostAsJsonAsync("account/close", new { password = Password })).EnsureSuccessStatusCode();
        Assert.Empty(Items(await Call(a, "shares")));
        Assert.Equal(N(now, "baseline") + 1, N(await a.GetFromJsonAsync<JsonElement>("account"), "revision"));
    }
    [Fact]
    public async Task ShareInvitationLifecycleAndOwnerClosure()
    {
        var s = await BeginShare();
        var a = s.A; var b = s.B;
        var end = await Call(a, s.Root + "end", new { action = "stop" });
        var rev = N(end, "revision");
        async Task<string> Create() => "shares/invites/" + S(await Invite(a, s.Key, rev, s.Pair, s.Friendship), "inviteId");
        var cancel = await Create();
        await Call(a, cancel, new { action = "cancel" });
        await Call(b, cancel, new { action = "accept" }, 409);
        var expired = await Create();
        clock.Now = clock.Now.AddDays(7);
        await Call(b, expired, new { action = "accept" }, 410);
        var rejected = await Create();
        await Call(b, rejected, new { action = "reject" });
        await Call(b, rejected, new { action = "accept" }, 409);
        var prior = await Create();
        await Call(a, "friends/" + s.Friendship, status: 204, verb: "DELETE");
        await Call(b, prior, new { action = "accept" }, 409);
        var (pair, friendship) = await Friends(a, b);
        await Invite(a, s.Key, rev - 1, pair, friendship, 409);
        var race = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => a.PostAsJsonAsync("chat/shares/invites", new { key = s.Key, revision = rev, conversationId = pair, friendshipId = friendship, clientMessageId = Guid.NewGuid() })));
        Assert.Equal(new[] { 200, 409 }, race.Select(x => (int)x.StatusCode).Order());
        var pending = Assert.Single(Items(await Call(b, "shares/invites")));
        s.File["project"]!["name"] = "new name";
        await PutTrip(a, s.Key, s.File, rev);
        var joined = (await Call(b, "shares/invites/" + S(pending, "inviteId"), new { action = "accept" })).GetProperty("share");
        var path = "shares/" + S(joined, "sharedId") + "/members/" + S(joined, "membershipId") + "/snapshot";
        Assert.Equal("new name", S((await Call(b, path)).GetProperty("file").GetProperty("project"), "name"));
        (await a.PostAsJsonAsync("account/close", new { password = Password })).EnsureSuccessStatusCode();
        await Call(b, path, status: 403);
        Assert.Empty(Items(await Call(b, "shares")));
        Assert.Contains(Items(await Call(b, "events?after=0")), x => S(x, "type") == "shareEnded");
    }

    [Fact]
    public async Task ShareMoveCopyCheckUndoAndQuota()
    {
        var s = await BeginShare(); var a = s.A; var b = s.B;
        var ops = s.Root + "ops";
        var flight = s.Item(0, 0);
        var move = new { action = "move", kind = "item", operationId = Guid.NewGuid(), target = flight, version = s.V, fromDayId = s.D(0), dayId = s.D(1), beforeId = s.Item(1, 0) };
        var changed = await Call(b, ops, move);
        async Task<JsonElement> Days() => (await Call(a, s.Root + "snapshot")).GetProperty("file").GetProperty("project").GetProperty("days");
        var moved = (await Days())[1].GetProperty("items")[0];
        Assert.Equal(flight, S(moved, "id"));
        Assert.Equal(s.D(1), S(moved.GetProperty("legs")[0].GetProperty("departure"), "dayId"));
        var undo = new { operationId = Guid.NewGuid(), action = "undo", kind = "item", target = flight, version = N(changed, "revision"), undoOf = move.operationId };
        await Call(b, ops, undo);
        Assert.Equal(flight, S((await Days())[0].GetProperty("items")[0], "id"));
        var redo = undo with { operationId = Guid.NewGuid(), version = s.V + 2, undoOf = undo.operationId };
        await Call(b, ops, redo);
        var copy = new { action = "return", kind = "item", target = Guid.NewGuid().ToString(), version = 0, operationId = Guid.NewGuid(), dayId = s.D(2), fromDayId = s.D(1), sourceId = flight, sourceVersion = s.V + 3 };
        await Call(a, ops, copy);
        await Call(a, ops, copy);
        var returned = (await Days())[2].GetProperty("items").EnumerateArray().Last();
        Assert.Equal(S(moved.GetProperty("legs")[1], "to"), S(returned.GetProperty("legs")[0], "from"));
        var check = s.Item(2, 0);
        var tick = new { action = "check", kind = "item", target = check, operationId = Guid.NewGuid(), version = s.V, fromDayId = s.D(2), index = 0, checkText = "wrong", done = true };
        await Call(b, ops, tick, 409);
        var actual = tick with { checkText = s.Day(2)["items"]![0]!["checks"]![0]!["text"]!.GetValue<string>() };
        await Call(b, ops, actual);
        await Call(a, ops, actual with { operationId = Guid.NewGuid() }, 409);
        var newer = await Save(s, a, check, s.D(2), new { notes = "later" }, version: s.V + 5);
        await Call(b, ops, new { action = "undo", kind = "item", target = check, operationId = Guid.NewGuid(), version = s.V + 5, undoOf = actual.operationId }, 409);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Store>();
        await db.Users.Where(x => x.Email == Email).ExecuteUpdateAsync(u => u.SetProperty(x => x.Capacity, 0));
        var instanceId = Guid.NewGuid();
        var h = await Call(b, s.Root + "locks", Lock(check, instanceId));
        var over = new { action = "save", operationId = Guid.NewGuid(), version = N(newer, "revision"), kind = "item", target = check, fromDayId = s.D(2), instanceId, lockToken = S(h, "lockToken"), value = new { notes = new string('a', 2000) } };
        await Call(b, ops, over, 507);
        Assert.Equal("later", S((await Days())[2].GetProperty("items")[0], "notes"));
        Assert.Single(Items(await Call(a, s.Root + "locks")));
        Assert.Equal(s.V + 6, N(await a.GetFromJsonAsync<JsonElement>("account"), "revision"));
    }

    [Fact]
    public async Task ShareDatesNewItemsAndDependencyValidation()
    {
        var s = await BeginShare(); var a = s.A; var b = s.B; var path = s.Root + "locks"; var ops = s.Root + "ops";
        var dateId = s.D(1);
        var stay = s.Item(0, 1);
        await Save(s, a, stay, s.D(0), new { action = "入住", booking = "none", bookingInfo = new { provider = "", contact = "", deadline = "" }, cost = new { basis = "total", currency = "CNY", amount = 2 }, stayPeriod = new { start = s.D(0), end = dateId } });
        await Call(b, ops, new { action = "delete", operationId = Guid.NewGuid(), kind = "day", target = dateId, version = s.V }, 409);
        var instance = Guid.NewGuid();
        var h = await Call(a, path, Lock(dateId, instance, "day"));
        var update = new { action = "save", operationId = Guid.NewGuid(), kind = "day", target = dateId, version = s.V, instanceId = instance, lockToken = S(h, "lockToken"), value = new { date = s.Day(0)["date"]!.GetValue<string>() } };
        await Call(a, ops, update, 409);
        await Call(a, ops, update with { value = new { date = "2026-11-12" } }, 422);
        await Call(a, path, Lock(dateId, instance, "day", "release", S(h, "lockToken")), 204);
        var same = Guid.NewGuid().ToString();
        async Task<string> Add(HttpClient c)
        {
            var target = Guid.NewGuid().ToString();
            var i = Guid.NewGuid();
            var l = await Call(c, path, Lock(target, i, create: true));
            var notes = s.Day(0)["items"]![2]!.DeepClone().AsObject();
            notes.Remove("id"); notes["name"] = same;
            await Call(c, ops, new { action = "create", target, kind = "item", operationId = Guid.NewGuid(), version = 0, instanceId = i, lockToken = S(l, "lockToken"), dayId = dateId, value = notes });
            return target;
        }
        var ids = await Task.WhenAll(Add(a), Add(b));
        var snapshot = await Call(a, s.Root + "snapshot");
        var items = snapshot.GetProperty("file").GetProperty("project").GetProperty("days")[1].GetProperty("items");
        Assert.Equal(2, items.EnumerateArray().Count(x => ids.Contains(S(x, "id"))));
        var version = N(snapshot.GetProperty("share"), "revision");
        await Call(b, s.Root + "snapshot?after=" + (version + 100), status: 409);
        var id = s.D(2);
        var del = new { action = "delete", target = id, kind = "day", operationId = Guid.NewGuid(), version = s.V };
        await Call(a, ops, del, 409);
        var result = await Call(a, ops, new { del.action, del.operationId, del.target, del.kind, del.version, children = s.Day(2)["items"]!.AsArray().ToDictionary(x => x!["id"]!.GetValue<string>(), _ => s.V) });
        await Call(a, ops, new { action = "undo", target = id, kind = "day", operationId = Guid.NewGuid(), version = N(result, "revision"), undoOf = del.operationId });
        var current = (await Call(a, s.Root + "snapshot")).GetProperty("file").GetProperty("project").GetProperty("days");
        Assert.Equal(3, current.GetArrayLength());
        Assert.Equal(3, current[2].GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task ShareReconnectCopyAndCrossDayConflict()
    {
        var s = await BeginShare();
        var a = s.A; var b = s.B;
        var ops = s.Root + "ops";
        var locks = s.Root + "locks";
        var flight = s.Item(0, 0);
        var instance = Guid.NewGuid();
        var lease = await Call(a, locks, Lock(flight, instance));
        var legs = s.Day(0)["items"]![0]!["legs"]!.DeepClone();
        legs[1]!["arrival"]!["dayId"] = s.D(1);
        var edit = new
        {
            action = "save",
            kind = "item",
            target = flight,
            fromDayId = s.D(0),
            version = s.V,
            operationId = Guid.NewGuid(),
            instanceId = instance,
            lockToken = S(lease, "lockToken"),
            value = new { legs, overnight = true }
        };
        clock.Now = clock.Now.AddSeconds(61);
        await Call(a, ops, edit, 409);
        var fresh = Guid.NewGuid();
        var held = await Call(b, locks, Lock(flight, fresh));
        await Call(a, ops, edit, 423);
        var success = edit with { instanceId = fresh, operationId = Guid.NewGuid(), lockToken = S(held, "lockToken") };
        await Call(b, ops, success);
        await Call(b, ops, success);
        var copy = new
        {
            action = "copy",
            kind = "item",
            target = Guid.NewGuid().ToString(),
            version = 0,
            sourceId = flight,
            sourceVersion = s.V + 1,
            fromDayId = s.D(0),
            dayId = s.D(2),
            operationId = Guid.NewGuid()
        };
        await Call(a, ops, copy, 409);
        await Call(a, ops + "/" + copy.operationId, status: 404);
        var valid = copy with { dayId = s.D(1) };
        await Call(a, ops, valid);
        var diff = await Call(b, s.Root + "snapshot?after=" + s.V);
        Assert.Equal(2, diff.GetProperty("changes").GetArrayLength());
        Assert.Equal(s.D(2), S(diff.GetProperty("changes")[1].GetProperty("value").GetProperty("legs")[1].GetProperty("arrival"), "dayId"));
        var del = new { action = "delete", kind = "day", target = s.D(2), version = s.V, operationId = Guid.NewGuid() };
        var blocked = await Call(a, ops, del, 409);
        Assert.Equal("dependency_conflict", S(blocked, "error"));
        var replay = await Call(b, s.Root + "snapshot?after=" + s.V);
        Assert.Equal(diff.GetProperty("changes").ToString(), replay.GetProperty("changes").ToString());
        var empty = await Call(b, s.Root + "snapshot?after=" + (s.V + 2));
        Assert.Equal(0, empty.GetProperty("changes").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("order").ValueKind);
        var events = await Call(b, "events?after=0");
        Assert.Equal(2, Items(events).Count(x => S(x, "type") == "shareChanged"));
        Assert.DoesNotContain("lockToken", events.ToString());
        await Call(b, "events?after=" + (N(events, "next") + 1), status: 409);
    }
}
