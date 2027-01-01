using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace TripCloud.Tests;

public sealed partial class ApiTests
{
    [Fact]
    public async Task AdminChatUsageTracksSenderOnlyAndReleasesSpace()
    {
        var s = await BeginShare();
        using var admin = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{adminPort}/admin/api/") };
        await SignIn(admin, adminPassword);
        var path = $"conversations/{s.Pair}/messages";
        var text = await Call(s.A, path, new { friendshipId = s.Friendship, type = "text", text = "私密消息", clientMessageId = Guid.NewGuid() });
        var imageId = await Upload(s.A);

        async Task<JsonElement> Read()
        {
            var result = await admin.GetFromJsonAsync<JsonElement>("users");
            var summary = await Call(s.A, "summary");
            var users = result.GetProperty("users").EnumerateArray().ToArray();
            var a = users.Single(x => S(x, "email") == Email).GetProperty("chat");
            var b = users.Single(x => S(x, "email") != Email).GetProperty("chat");
            Assert.Equal(N(summary, "capacity"), N(result, "chatCapacity"));
            Assert.Equal(N(summary, "used"), N(a, "textBytes") + N(a, "imageBytes"));
            Assert.Equal(N(summary, "reserved"), N(a, "reserved"));
            Assert.Equal(0, N(b, "imageBytes") + N(b, "textBytes"));
            Assert.Equal(1, N(a, "friends"));
            Assert.Equal(1, N(a, "hosting"));
            Assert.Equal(1, N(b, "joined"));
            Assert.DoesNotContain(imageId, result.ToString());
            Assert.DoesNotContain("私密消息", result.ToString());
            return a;
        }

        var staged = await Read();
        Assert.Equal(1, N(staged, "pendingImages"));
        Assert.Equal(1, N(staged, "texts"));
        Assert.Equal(12, N(staged, "textBytes"));
        var sent = await Call(s.A, path, new { friendshipId = s.Friendship, type = "image", imageId, clientMessageId = Guid.NewGuid() });
        var billed = await Read();
        Assert.Equal(0, N(billed, "reserved"));
        Assert.Equal(1, N(billed, "images"));
        Assert.Equal(N(staged, "reserved"), N(billed, "imageBytes"));
        await Call(s.A, path + "/" + N(sent,"messageId") + "/recall", new { }, 204);
        var route = path + "/" + N(text,"messageId");
        await Call(s.A, route, null, 204, "DELETE");
        Assert.Equal(1, N(await Read(), "texts"));
        await Call(s.B, route, null, 204, "DELETE");
        await Upload(s.A);
        clock.Now = clock.Now.AddMinutes(61);
        await SignIn(admin, adminPassword);
        var cleared = await Read();
        Assert.Equal(0, N(cleared,"texts") + N(cleared,"images") + N(cleared,"pendingImages"));
    }
}
