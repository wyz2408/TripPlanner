using Windows.Storage.Streams;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Trip.App.ViewModels;
using Trip.Core;
using Trip.Storage;
using Trip.WinUI.Views;
using static Trip.Storage.CloudData;

namespace Trip.WinUI;

public sealed partial class MainWindow
{
    readonly SortedDictionary<long, JsonObject> history = [];
    readonly Dictionary<long, (JsonObject Message, StackPanel Row, TextBlock Stamp)> bubbles = [];
    readonly SemaphoreSlim imageSlots = new(3);
    bool reading;
    async Task LoadThumbnail(Button bubble, CloudApi api, string imageId, long mid, int epoch)
    {
        await imageSlots.WaitAsync(api.Lifetime);
        try
        {
            if (epoch != roomEpoch || !history.ContainsKey(mid)) return;
            var source = await Bitmap(await api.Send("chat/images/" + imageId + "?thumb=true"));
            if (epoch == roomEpoch && history.TryGetValue(mid, out var msg) && msg.S("imageId") == imageId)
                bubble.Content = new Image { Source = source, MaxWidth = 190, MaxHeight = 160 };
        }
        finally { imageSlots.Release(); }
    }
    long earlier;
    int loadVersion;
    StackPanel? messageTools;
    readonly HashSet<string> sending = [];
    void AllowSend(bool enabled)
    {
        composer.IsEnabled = enabled;
        if (messageTools != null) foreach (var button in messageTools.Children.OfType<Button>()) button.IsEnabled = enabled;
        if (messageTools?.Parent is Grid grid) foreach (var button in grid.Children.OfType<Button>()) button.IsEnabled = enabled;
    }
    async Task OpenRoom(string id)
    {
        var origin = Api;
        JsonObject next;
        try { next = await origin.Call("chat/conversations/" + id); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && connection == origin && Recent[id] != null) { next = Recent.O(id).O("current"); }
        if (!InChat) return;
        if (RoomId != "") drafts[RoomId] = composer.Text;
        room = next; roomEpoch++; history.Clear(); bubbles.Clear(); earlier = 0;
        var epoch = roomEpoch;
        var right = new Grid { RowSpacing = 12 };
        foreach (var size in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) right.RowDefinitions.Add(new() { Height = size });
        var header = Row("\uE77B", next.O("person").S("nickname"), () => Person(next.O("person")), "资料  ›");
        var heading = new Grid { ColumnSpacing = 10 }; heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); heading.ColumnDefinitions.Add(new());
        var back = Cmd("←", () => { showList = true; SizeChat(); return Task.CompletedTask; });
        heading.Children.Add(back); Grid.SetColumn(header, 1); heading.Children.Add(header);
        heading.SizeChanged += (_, _) => back.Visibility = chatPage?.ActualWidth < 730 ? Visibility.Visible : Visibility.Collapsed;
        right.Children.Add(heading);
        messages = Stack(); conversation = Scroll(messages); Grid.SetRow(conversation, 1); right.Children.Add(conversation);
        conversation.ViewChanged += (_, e) => { if (!e.IsIntermediate && epoch == roomEpoch) _ = Guard(ReadVisible); };
        composer = new TextBox { PlaceholderText = "输入消息", Text = drafts.GetValueOrDefault(id, ""), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 68, MaxHeight = 130 };
        var bar = Line(Cmd("图片", () => SendPhoto()), Cmd("粘贴图片", PastePicture), Cmd("分享行程", Invite), Cmd("发送", SendText, true));
        composer.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter && !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
            {
                e.Handled = true; await Guard(SendText);
            }
        };
        var send = bar.Children.Last(); bar.Children.Remove(send);
        var tools = new Grid(); tools.Children.Add(bar); ((Button)send).HorizontalAlignment = HorizontalAlignment.Right; tools.Children.Add(send);
        var bottom = Stack(composer, tools); messageTools = bar; AllowSend(next.O("person").S("relationship") == "friends");
        Grid.SetRow(bottom, 2); right.Children.Add(bottom);
        Grid.SetColumn(right, 1); chatPage!.Children.RemoveAt(1); chatPage.Children.Add(right); showList = false; SizeChat(); Motion.Enter(right);
        await RefreshRoom(true);
    }
    async Task RefreshRoom(bool bottom = false, bool older = false)
    {
        if (RoomId == "" || !InChat) return;
        int epoch = roomEpoch, version = ++loadVersion;
        string path = ThreadPath;
        var api = Api;
        JsonObject current, page;
        var id = RoomId;
        bool offline = false;
        try
        {
            current = await api.Call(path);
            page = await api.Call(path + "/messages" + (older ? "?before=" + earlier : ""));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !older && connection == api && Recent[id] != null)
        {
            current = Recent.O(id).O("current").Copy(); page = Recent.O(id).O("page").Copy(); offline = true;
        }
        if (epoch != roomEpoch || version != loadVersion || !InChat) return;
        if (!offline && !older)
        {
            Recent.Remove(id);
            Recent[id] = J.Obj(new { current, page });
            while (Recent.Count > 10) Recent.Remove(Recent.First().Key);
            await Library.SaveIndex();
            if (epoch != roomEpoch || version != loadVersion || !InChat) return;
        }
        var offset = conversation.VerticalOffset; var height = conversation.ExtentHeight;
        bottom |= !older && conversation.ScrollableHeight - offset < 50;
        room = current;
        AllowSend(current.O("person").S("relationship") == "friends");
        var cutoff = Math.Max(current.L("clearedThrough"), page.L("clearedThrough"));
        if (!older && history.Count <= 50) history.Clear();
        if (current.O("person").S("relationship") == "closed") history.Clear();
        foreach (var mid in history.Keys.Where(x => x <= cutoff).ToList()) history.Remove(mid);
        if (older || history.Count == 0) earlier = page.L("next");
        foreach (var msg in page.A("items").Objects()) if (msg.L("messageId") > cutoff) history[msg.L("messageId")] = msg;
        var previousMax = bubbles.Count == 0 ? long.MaxValue : bubbles.Keys.Max();
        foreach (var stale in bubbles.Keys.Except(history.Keys).ToList()) bubbles.Remove(stale);
        var desired = new List<UIElement>();
        if (offline) desired.Add(Label("离线 · 显示上次查看的消息", 12, false, .75));
        if (!offline && earlier > cutoff) desired.Add(Cmd("加载更早消息", () => RefreshRoom(false, true)));
        foreach (var (mid, msg) in history)
        {
            if (msg.Yes("deleted")) continue;
            bool mine = msg.S("senderId") == identity.S("userId");
            var stamp = DateTimeOffset.FromUnixTimeSeconds(msg.L("sentAt")).LocalDateTime.ToString("MM-dd HH:mm") + (mine && mid <= current.L("peerReadThrough") ? "  已读" : "");
            if (bubbles.TryGetValue(mid, out var cached) && JsonNode.DeepEquals(msg, cached.Message))
            {
                cached.Stamp.Text = stamp; desired.Add(cached.Row); continue;
            }
            string type = msg["recalledAt"] != null ? "recall" : msg.S("type");
            var bubble = Cmd(type switch { "text" => msg.S("text"), "image" => "查看图片", "shareInvite" => "共享行程邀请  ›", "recall" => "消息已撤回", _ => "暂不支持该消息" }, async () =>
            {
                if (type == "shareInvite") await Invitation(msg.S("inviteId"));
                if (type == "image")
                {
                    var bitmap = await Bitmap(await api.Send("chat/images/" + msg.S("imageId")));
                    if (epoch != roomEpoch || !history.TryGetValue(mid, out var latest) || latest.S("imageId") != msg.S("imageId")) return;
                    await Ask("图片", new ScrollViewer { Content = new Image { Source = bitmap }, ZoomMode = ZoomMode.Enabled, MaxHeight = 480, HorizontalScrollMode = ScrollMode.Enabled }, "关闭");
                }
            }, mine && type == "text");
            bubble.CornerRadius = new CornerRadius(12); bubble.Padding = new Thickness(14, 9, 14, 9); bubble.MaxWidth = Math.Max(210, Root.ActualWidth * .38);
            if (type == "text")
            {
                bubble.Content = Label(msg.S("text"));
                bubble.IsTabStop = false;
            }
            if (!offline && type == "image") _ = Guard(() => LoadThumbnail(bubble, api, msg.S("imageId"), mid, epoch));
            async Task Remove(bool recall)
            {
                if (!await ConfirmCloud(recall ? "撤回消息？" : "删除消息？", recall ? "双方将看不到原消息。" : "仅从本人所有设备删除。")) return;
                await api.Call(path + "/messages/" + mid + (recall ? "/recall" : ""), recall ? new { } : null, recall ? "POST" : "DELETE");
                Recent.Remove(RoomId); await Library.SaveIndex(); history.Remove(mid); await RefreshRoom(); await AfterChat();
            }
            var menu = PopupMenu(("删除", () => Remove(false)));
            if (type == "text")
            {
                var copy = new MenuFlyoutItem { Text = "复制" };
                copy.Click += (_, _) =>
                {
                    var data = new Windows.ApplicationModel.DataTransfer.DataPackage(); data.SetText(msg.S("text"));
                    Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
                };
                menu.Items.Insert(0, copy);
            }
            if (mine && type != "recall" && Now - msg.L("sentAt") <= 120)
            {
                var recall = new MenuFlyoutItem { Text = "撤回" }; recall.Click += async (_, _) => await Guard(() => Remove(true)); menu.Items.Insert(0, recall);
            }
            bubble.ContextFlyout = menu;
            var timeLabel = Label(stamp, 11, false, .65);
            var row = Stack(bubble, timeLabel); row.Tag = mid; row.Spacing = 4; row.Margin = new Thickness(4, 3, 4, 3);
            row.HorizontalAlignment = bubble.HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            ((TextBlock)row.Children[1]).HorizontalAlignment = row.HorizontalAlignment;
            desired.Add(row); bubbles[mid] = (msg, row, timeLabel);
        }
        foreach (var entry in Outbox.Objects().Where(o => o.S("room") == RoomId).ToList())
        {
            var button = Cmd("未确认 · 点击重试   " + entry.O("body").S("text"), () => Deliver(entry));
            button.ContextFlyout = PopupMenu(("放弃发送", async () =>
            {
                Outbox.Remove(entry); await Library.SaveIndex();
                if (entry.O("body").S("type") == "image")
                {
                    try { await Api.Call("chat/images/" + entry.O("body").S("imageId"), null, "DELETE"); }
                    catch (CloudError e) when (e.Status is 404 or 409) { }
                }
                await RefreshRoom();
            }
            ));
            desired.Add(button);
        }
        var keep = desired.ToHashSet();
        for (int i = messages.Children.Count - 1; i >= 0; i--) if (!keep.Contains(messages.Children[i])) messages.Children.RemoveAt(i);
        for (int i = 0; i < desired.Count; i++)
        {
            var child = desired[i];
            if (i < messages.Children.Count && ReferenceEquals(messages.Children[i], child)) continue;
            messages.Children.Insert(i, child);
            if (child is StackPanel { Tag: long key } && key > previousMax) Motion.Enter(child);
        }
        messages.UpdateLayout();
        conversation.ChangeView(null, bottom ? conversation.ScrollableHeight : older ? offset + conversation.ExtentHeight - height : offset, null, true);
        if (offline) return;
        if (current.Yes("markedUnread") && history.Count == 0) { await api.Call(path + "/mark-unread", new { unread = false }); await AfterChat(); }
        await ReadVisible();
    }
    async Task ReadVisible()
    {
        if (reading || !InChat || chatPage!.Children[1].Visibility != Visibility.Visible || room == null || !windowActive || conversation.ActualHeight < 1) return;
        long max = 0;
        foreach (var row in messages.Children.OfType<StackPanel>())
        {
            double y = row.TransformToVisual(conversation).TransformPoint(default).Y;
            if (row.Tag is long id && y < conversation.ActualHeight && y + row.ActualHeight > 0) max = Math.Max(id, max);
        }
        var current = room;
        if (max == 0 || max <= current.L("readThrough") && !current.Yes("markedUnread")) return;
        reading = true;
        try
        {
            var result = await Api.Call(ThreadPath + "/read", new { messageId = max });
            current["readThrough"] = Math.Max(result.L("readThrough"), current.L("readThrough")); current["markedUnread"] = false;
            await AfterChat();
        }
        finally { reading = false; }
    }
    JsonArray Outbox = new();
    async Task SendText()
    {
        var text = composer.Text;
        Contract.Require(!string.IsNullOrWhiteSpace(text) && text.EnumerateRunes().Count() <= 512, "消息需为 1 至 512 个字符");
        var box = composer; box.Text = "";
        try { await QueueMessage(J.Obj(new { type = "text", text })); }
        catch { if (box.Text == "" && !Outbox.Objects().Any(o => o.O("body").S("text") == text)) box.Text = text; throw; }
    }
    async Task SendPhoto(IRandomAccessStream? stream = null)
    {
        int epoch = roomEpoch;
        var api = Api; var bytes = await ChooseImage(false, stream); if (bytes == null || epoch != roomEpoch) return;
        var image = JsonNode.Parse(await api.Send("chat/images", "POST", bytes, "image/jpeg"))!;
        if (epoch == roomEpoch) await QueueMessage(J.Obj(new { type = "image", imageId = image.S("imageId") }));
        else await api.Call("chat/images/" + image.S("imageId"), null, "DELETE");
    }
    async Task QueueMessage(JsonObject body, bool invitation = false)
    {
        var friendshipId = room!.O("person").S("friendshipId");
        Contract.Require(friendshipId != "", "请先添加对方为好友");
        body["clientMessageId"] = J.Id(); body["friendshipId"] = friendshipId;
        var entry = J.Obj(new { room = RoomId, body, invitation });
        Outbox.Add(entry); await Library.SaveIndex();
        await Deliver(entry);
    }
    async Task Deliver(JsonObject entry)
    {
        var key = entry.O("body").S("clientMessageId");
        if (!sending.Add(key)) return;
        try { await SendEntry(entry); } finally { sending.Remove(key); }
    }
    async Task SendEntry(JsonObject entry)
    {
        var lib = Library; var body = entry.O("body"); var id = entry.S("room");
        Contract.Require(id == RoomId && body.S("friendshipId") == room!.O("person").S("friendshipId"), "好友关系已变化，不能继续发送");
        try
        {
            await Api.Call(entry.Yes("invitation") ? "chat/shares/invites" : ThreadPath + "/messages", body);
            Outbox.Remove(entry); await lib.SaveIndex();
        }
        catch
        {
            if (id == RoomId && lib == ViewModel.Cloud)
            {
                var retry = Cmd("发送未确认 · 点击重试", () => Deliver(entry)); messages.Children.Add(retry);
                conversation.ChangeView(null, conversation.ScrollableHeight, null, true);
            }
            throw;
        }
        if (id == RoomId) await RefreshRoom(true);
        await AfterChat();
    }
    async Task Invite()
    {
        var id = RoomId; await SyncCloud();
        var available = Library.Docs.Values.Where(d => d.S("path").StartsWith("trip/") && !Library.Shared(d.S("path")) && d.S("operation") == "" && !d.Yes("conflict") && d["value"] != null && !d.Yes("bin")).ToList();
        Contract.Require(available.Count > 0, "请先右键本地行程并添加到云端");
        var choice = new ComboBox { ItemsSource = available.Select(d => d.O("value").S("name")).ToList(), SelectedIndex = 0 };
        if (!await Ask("邀请好友共同编辑", Stack(choice, Label("对方将看到全部行程、同行人员、预订联系方式、备注和费用。邀请有效期 7 天。")), "发送邀请") || id != RoomId) return;
        var row = available[choice.SelectedIndex];
        await QueueMessage(J.Obj(new { key = row.S("path")[5..], revision = row.L("revision"), conversationId = id }), true);
    }
    async Task Invitation(string id)
    {
        string path = "chat/shares/invites/" + id;
        var card = await Api.Call(path);
        var mine = card.S("recipientId") != identity.S("userId");
        if (card.S("state") != "pending")
        {
            Report(card.S("state") == "accepted" ? "已接受，请从侧栏打开共享行程" : "邀请已结束或失效"); return;
        }
        var choice = new ComboBox { ItemsSource = mine ? new[] { "取消邀请" } : new[] { "接受邀请", "拒绝邀请" }, SelectedIndex = 0 };
        if (!await Ask("共享行程", Stack(Label(card.S("name") + " · " + card.L("dayCount") + " 天", 18, true), choice))) return;
        await Api.Call(path, new { action = mine ? "cancel" : choice.SelectedIndex == 0 ? "accept" : "reject" });
        await Library.Shares(); await RefreshRoom(); await AfterChat();
    }
}
