using Trip.Storage;
using Trip.Core;
using System.Text.Json.Nodes;

namespace Trip.WinUI;

public sealed partial class MainWindow
{
    sealed class TestTransport(int port) : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            request.RequestUri = new Uri($"http://127.0.0.1:{port}" + request.RequestUri!.PathAndQuery);
            request.Headers.Add("X-Forwarded-Proto", "https");
            return base.SendAsync(request, ct);
        }
    }
    internal async Task VerifyCloudWindow(int port, Func<string, Task> capture)
    {
        Contract.Require(App.CheckOutput != null);
        var password = J.Id();
        using var client = new CloudApi("", new TestTransport(port));
        async Task<JsonObject> Create() => await client.Call("auth/register", new { email = J.Id() + "@example.invalid", password, deviceName = "WinUI" });
        var login = await Create();
        using var friend = new CloudApi((await Create()).S("token"), new TestTransport(port));
        await friend.Call("chat/me", new { nickname = "同行好友" }, "PUT");
        await Connect(login, new TestTransport(port));
        await RefreshAccount();
        ShowAccount(); await Task.Delay(500); await capture("account");
        var api = Api;
        var person = await api.Call("chat/qr/resolve", await friend.Call("chat/qr"));
        var request = await api.Call("chat/requests", new { clientRequestId = J.Id(), userId = person.S("userId") });
        await friend.Call("chat/requests/" + request.S("requestId"), new { action = "accept" });
        var peer = (await api.Call("chat/friends")).A("items")[0]!;
        var id = peer.S("conversationId");
        OnChat(this, new Microsoft.UI.Xaml.RoutedEventArgs());
        await Task.Delay(500);
        await OpenRoom(id);
        composer.Text = "周六上午出发，可以吗？"; await SendText();
        await friend.Call("chat/conversations/" + id + "/messages", new { friendshipId = peer.S("friendshipId"), type = "text", text = "可以，车站见。", clientMessageId = J.Id() });
        for (int i = 0; i < 40 && history.Count < 2; i++) await Task.Delay(150);
        Contract.Require(history.Count == 2, "消息未实时更新");
        await Task.Delay(500); await capture("chat");
        var p = Planner.Create("周末旅行");
        p.A("days").Add(Planner.Day("2027-02-10", "杭州"));
        var key = "trip/" + CloudData.Key(p.S("id"));
        await Library.Edit(key, p);
        for (int i = 0; i < 40 && Library.Docs[key].S("operation") != ""; i++) await Task.Delay(150);
        Contract.Require(Library.Docs[key].S("operation") == "", "自动同步失败");
        ViewModel.OpenCloud(key, null);
        Contract.Require(ViewModel.Title == "周末旅行");
        await QueueMessage(J.Obj(new { key = key[5..], revision = Library.Docs[key].L("revision"), conversationId = id }), true);
        var invite = (await friend.Call("chat/shares/invites")).A("items")[0]!;
        await friend.Call("chat/shares/invites/" + invite.S("inviteId"), new { action = "accept" });
        for (int i = 0; i < 50 && Library.Books.Count == 0; i++) await Task.Delay(150);
        Contract.Require(Library.Books.Count == 1, "共享清单未实时更新");
        var book = Library.Books.Values.Single();
        await book.Refresh();
        CloseUtility(); await Task.Delay(400);
        ViewModel.OpenCloud(null, book);
        await Task.Delay(300); await capture("shared");
        var member = (await friend.Call("chat/shares")).A("items")[0]!;
        var guest = new SharedBook(friend, member.AsObject(), Path.Combine(App.CheckOutput!, "guest-op"));
        await guest.Refresh();
        var day = p.A("days")[0]!.S("id");
        await using (var lease = await guest.Acquire("day", day, false))
        {
            var changed = lease.Data.O("value").Copy(); changed["city"] = "西湖";
            await lease.Save(changed);
        }
        for (int i = 0; i < 40 && ViewModel.DayTitle != "西湖"; i++) await Task.Delay(150);
        Contract.Require(ViewModel.DayTitle == "西湖", "共享编辑未更新至主窗口");
        await friend.Call(guest.Route + "/end", new { action = "leave" });
        for (int i = 0; i < 50 && ViewModel.Book != null; i++) await Task.Delay(150);
        Contract.Require(ViewModel.Book == null, "共享结束后权限仍存在");
        var cache = UserFolder;
        LogoutLocal();
        var keep = Path.Combine(cache, "keep.trip");
        File.WriteAllText(keep, "test");
        Contract.Require(Directory.EnumerateFiles(cache, "*.bin*").Any(), "未生成账户缓存");
        ClearCloudCopies(cache);
        Contract.Require(File.Exists(keep) && !Directory.EnumerateFiles(cache, "*.bin*").Any(), "账户缓存清理范围错误");
    }
}
