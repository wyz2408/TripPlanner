using System.Diagnostics;
using System.Net.Http;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Trip.Core;
using Trip.Storage;

internal static class CloudChecks
{
    // Exercise the existing Cloud binary on loopback with a disposable database.
    sealed class Loopback(int port) : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            r.RequestUri = new Uri("http://127.0.0.1:" + port + r.RequestUri!.PathAndQuery);
            r.Headers.Add("X-Forwarded-Proto", "https");
            return base.SendAsync(r, ct);
        }
    }
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    public static async Task Run(string binary, JsonObject project)
    {
        var root = Directory.CreateTempSubdirectory("trip-win-test-").FullName;
        using var socket = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        socket.Start();
        var port = ((System.Net.IPEndPoint)socket.LocalEndpoint).Port; socket.Stop();
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(Path.GetFullPath(binary));
        start.Environment["Cloud__Directory"] = root;
        start.Environment["Cloud__StorageKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        start.Environment["Cloud__Port"] = port.ToString();
        using var server = Process.Start(start)!;
        try
        {
            using var guest = new CloudApi("", new Loopback(port));
            for (int i = 0; i < 80; i++)
            {
                try { await guest.Call("account"); }
                catch (CloudError e) when (e.Status == 401) { break; }
                catch (HttpRequestException) { await Task.Delay(150); }
            }
            async Task<CloudApi> Login(string name, bool register = true)
            {
                var session = await guest.Call(register ? "auth/register" : "auth/login", new { email = name + "@example.invalid", password = "window-test-123", deviceName = "Windows" });
                var api = new CloudApi(session.S("token"), new Loopback(port));
                if (register) await api.Call("chat/me", new { nickname = "测试", username = name }, "PUT");
                return api;
            }
            using var a = await Login("alice");
            using var a2 = await Login("alice", false);
            using var b = await Login("bravo");
            var first = new CloudLibrary(a, Path.Combine(root, "first"));
            var second = new CloudLibrary(a2, Path.Combine(root, "second"));
            await first.Load(); await second.Load();
            var path = "trip/" + CloudData.Key(project.S("id"));
            await first.Edit(path, project); await first.Sync(); await second.Sync();
            Check(JsonNode.DeepEquals(second.Docs[path]["value"], project), "round trip");
            var x = project.Copy(); var y = project.Copy(); x["name"] = "修改名称"; y["notes"] = "第二端";
            await first.Edit(path, x); await second.Edit(path, y);
            await first.Sync(); await second.Sync(); await first.Sync();
            var row = first.Docs[path];
            Check(row.O("value").S("notes") == "第二端" && row.O("value").S("name") == "修改名称", "merge");
            var people = (await a.Call("chat/search", new { type = "nickname", value = "测试" })).A("items");
            Check(people.Count == 2, "nickname");
            var person = await a.Call("chat/qr/resolve", await b.Call("chat/qr"));
            var request = await a.Call("chat/requests", new { userId = person.S("userId"), clientRequestId = J.Id() });
            await b.Call("chat/requests/" + request.S("requestId"), new { action = "accept" });
            await b.Call("chat/me", new { shareEmailWithFriends = true }, "PUT");
            var friend = (await a.Call("chat/friends")).A("items")[0]!;
            Check(friend.S("email") == "bravo@example.invalid", "email");
            string conversationId = friend.S("conversationId"), friendshipId = friend.S("friendshipId");
            var thread = "chat/conversations/" + conversationId;
            var text = new { friendshipId, clientMessageId = J.Id(), type = "text", text = "你好" };
            var msg = await a.Call(thread + "/messages", text);
            Check((await a.Call(thread + "/messages", text)).L("messageId") == msg.L("messageId"), "duplicate");
            await b.Call(thread + "/read", new { messageId = msg.L("messageId") });
            await b.Call(thread + "/mark-unread", new { unread = true });
            Check((await b.Call(thread)).L("unread") == 1, "unread");
            await b.Call(thread + "/clear", new { throughMessageId = msg.L("messageId") });
            Check(!(await b.Call(thread)).Yes("inRecents"), "clear");
            var bitmap = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgr24, null, new byte[64 * 64 * 3], 192);
            var encoder = new JpegBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var jpeg = new MemoryStream(); encoder.Save(jpeg);
            await a.Send($"sync/profile/avatar?baseRevision=0&operation={J.Id()}", "PUT", jpeg.ToArray(), "image/jpeg");
            var me = await a.Call("account");
            Check(me.Yes("hasAvatar") && (await b.Send("chat/people/" + me.S("id") + "/avatar")).Length > 0, "avatar");
            var attachment = JsonNode.Parse(await a.Send("chat/images", "POST", jpeg.ToArray(), "image/jpeg"))!;
            var imageId = attachment.S("imageId");
            var sent = await a.Call(thread + "/messages", new { friendshipId, type = "image", imageId, clientMessageId = J.Id() });
            Check((await b.Send($"chat/images/{imageId}?thumb=true")).Length > 0, "image");
            await a.Call(thread + "/messages/" + sent.L("messageId") + "/recall", new { });
            try { await b.Send("chat/images/" + imageId); throw new Exception("revoked image visible"); } catch (CloudError e) when (e.Status == 404) { }
            await b.Call("chat/me", new { shareEmailWithFriends = false }, "PUT");
            Check((await a.Call("chat/friends")).A("items")[0]!["email"] == null, "privacy");
            var invite = await a.Call("chat/shares/invites", new { key = path[5..], revision = row.L("revision"), conversationId, friendshipId, clientMessageId = J.Id() });
            await b.Call("chat/shares/invites/" + invite.S("inviteId"), new { action = "accept" });
            var other = new CloudLibrary(b, Path.Combine(root, "guest"));
            await other.Load(); await first.Shares(); await other.Shares();
            var owner = first.Books.Values.Single(); var shared = other.Books.Values.Single();
            await owner.Refresh(); await shared.Refresh();
            try { await first.Edit(path, project); throw new Exception("private overwrite"); } catch (InvalidDataException) { }
            var clone = new CloudLibrary(a, Path.Combine(root, "first")); await clone.Load(); await clone.Shares();
            Check(clone.Books.Values.Single().Project != null, "offline cache");
            var day = project.A("days")[0]!; var dayId = day.S("id");
            await using var lease = await shared.Acquire("day", dayId, false);
            try { await owner.Acquire("day", dayId, false); throw new Exception("lock bypass"); } catch (CloudError e) when (e.Status == 423) { }
            var change = lease.Data.O("value").Copy(); change["city"] = "杭州西湖";
            await lease.Save(change);
            await owner.Refresh(); Check(owner.Project!.A("days")[0]!.S("city") == "杭州西湖", "shared save");
            var note = Planner.Item("note", owner.Project!, dayId); note["name"] = "会合";
            var target = note.S("id");
            await using (var create = await owner.Acquire("item", target, true)) await create.Save(note, dayId);
            await shared.Refresh();
            Check(shared.Project!.Entries().Any(e => e.Item.S("id") == target), "create");
            var move = owner.Op("move", "item", target);
            move["fromDayId"] = dayId; move["dayId"] = dayId; move["beforeId"] = day.A("items")[0]!.S("id");
            await owner.Commit(move);
            Check(owner.Project!.A("days")[0]!["items"]![0]!.S("id") == target, "move");
            var undo = owner.Op("undo", "item", target); undo["undoOf"] = owner.Last!.S("operationId");
            await owner.Commit(undo);
            Check(owner.Project!.A("days")[0]!["items"]![0]!.S("id") != target, "undo");
            await using (var settings = await owner.Acquire("settings", project.S("id"), false))
            {
                var info = settings.Data.O("value").Copy(); info["name"] = "共享改名";
                await settings.Save(info);
            }
            await shared.Refresh(); Check(shared.Project!.S("name") == "共享改名", "settings");
            var train = owner.Project!.Entries().First(x => x.Item.S("type") == "transport");
            var ret = owner.Op("return", "item", J.Id()); ret["version"] = 0; ret["sourceId"] = train.Item.S("id");
            ret["sourceVersion"] = owner.Version("item", train.Item.S("id")); ret["fromDayId"] = dayId; ret["dayId"] = dayId;
            await owner.Commit(ret); await shared.Refresh();
            Check(shared.Project!.Entries().Last(x => x.Item.S("type") == "transport").Item.A("legs")[0]!.S("from") == "酒店", "return");
            var remove = owner.Op("delete", "item", ret.S("target")); remove["fromDayId"] = dayId;
            await owner.Commit(remove); await shared.Refresh();
            Check(shared.Project!.Entries().All(v => v.Item.S("id") != ret.S("target")), "delete");
            await a.Call(owner.Route + "/end", new { action = "stop" }); await first.Sync();
            Check(!owner.Active && row.O("value").A("days")[0]!.S("city") == "杭州西湖", "private recovery");
            await first.Edit(path, row.O("value"), CloudData.Now); await first.Sync(); await second.Sync();
            Check(second.Docs[path].Yes("bin"), "recycle");
            await first.Edit(path, row.O("value")); await first.Sync(); await second.Sync();
            Check(!second.Docs[path].Yes("bin"), "restore");
            var baseDoc = row.O("value");
            var left = baseDoc.Copy(); left["name"] = "第一端";
            var right = baseDoc.Copy(); right["name"] = "第二端";
            await first.Edit(path, left); await second.Edit(path, right); await first.Sync(); await second.Sync();
            Check(second.Docs[path].Yes("conflict") && second.Docs[path].O("value").S("name") == "第二端", "conflict");
            var reopened = new CloudLibrary(a2, Path.Combine(root, "second")); await reopened.Load();
            Check(reopened.Docs[path].Yes("conflict"), "conflict restart");
            await reopened.AcceptRemote(reopened.Docs[path]);
            await first.Edit(CloudLibrary.Platforms, J.Obj(new { format = "trip-planner.booking-platforms", version = 1, platforms = new[] { "铁路12306", "携程" } }));
            await first.Sync(); await reopened.Sync();
            Check(reopened.Docs[CloudLibrary.Platforms].O("value").A("platforms").Count == 2, "platforms");
            await a.Call("account/logout", new { });
        }
        finally
        {
            if (!server.HasExited) server.Kill();
            await server.WaitForExitAsync();
            for (int i = 0; ; i++)
            {
                try { Directory.Delete(root, true); break; } catch (IOException) when (i < 10) { await Task.Delay(150); }
            }
        }
    }
}
