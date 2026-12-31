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
    Grid? chatPage;
    StackPanel contacts = Stack(), messages = Stack();
    ScrollViewer conversation = Scroll(new Grid());
    TextBox composer = new();
    JsonObject? room;
    string RoomId => room?.S("conversationId") ?? "";
    string ThreadPath => "chat/conversations/" + RoomId;
    bool InChat => chatPage != null && ReferenceEquals(UtilityHost.Content, chatPage);
    bool showFriends, windowActive = true;
    int roomEpoch, listEpoch;
    readonly Dictionary<string, string> drafts = [];
    readonly Dictionary<string, Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage>> portraits = [];
    JsonObject Recent
    {
        get
        {
            Library.Index["recent"] ??= new JsonObject();
            return Library.Index.O("recent");
        }
    }
    void ResetChat()
    {
        showList = true; bubbles.Clear(); history.Clear(); Outbox = new(); friendTab = null; room = null; chatPage = null; roomEpoch++; listEpoch++; drafts.Clear(); portraits.Clear();
        composer = new(); contacts = Stack(); messages = Stack(); conversation = Scroll(messages);
    }
    void UpdateBadge()
    {
        ChatBadge.Value = (int)Math.Min(99, summary.L("unread"));
        ChatBadge.Visibility = summary.L("unread") + summary.L("pending") > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (friendTab != null) friendTab.Content = summary.L("pending") > 0 ? $"联系人 · {summary.L("pending")}" : "联系人";
    }
    async Task PollChat(CloudApi api)
    {
        var lib = Library;
        var index = lib.Index;
        long cursor = index["events"] == null ? summary.L("cursor") : index.L("events");
        bool more = false;
        int delay = 1;
        while (!api.Lifetime.IsCancellationRequested)
        {
            try
            {
                var page = await api.Call($"chat/events?after={cursor}&wait={(more ? 0 : 20)}");
                api.Lifetime.ThrowIfCancellationRequested();
                var events = page.A("items").Objects().ToList();
                if (events.Count != 0)
                {
                    foreach (var ev in events)
                    {
                        if (ev.S("type") is "closed" or "removed") Recent.Clear();
                        if (ev.S("type") is "conversationState" or "deleted" or "recalled")
                        {
                            Recent.Remove(ev.S("conversationId"));
                            if (!InChat && ev.S("conversationId") == RoomId)
                            {
                                history.Clear(); bubbles.Clear(); messages.Children.Clear();
                            }
                        }
                    }
                    if (events.Any(e => e.S("type") is "shareStarted" or "shareEnded"))
                    {
                        await lib.Shares();
                        if (automatic) await Guard(SyncCloud);
                    }
                    if (ViewModel.Book is { } open && events.Any(e => e.S("membershipId") == open.Info.S("membershipId") && e.S("type") == "shareLocks"))
                    {
                        await open.UpdateLocks(); UpdateOccupancy(open);
                    }
                    if (ViewModel.Book is { } b && events.Any(e => e.S("membershipId") == b.Info.S("membershipId") && e.S("type") == "shareChanged"))
                    {
                        await b.Refresh(); if (ViewModel.Book == b) ViewModel.OpenCloud(null, b, true);
                    }
                    if (events.Any(e => e.S("type") is "profile" or "removed" or "closed"))
                    {
                        portraits.Clear(); if (openEmail != null) openEmail.Text = "邮箱    未公开";
                        profile = await api.Call("chat/me");
                    }
                    if (events.Any(e => e.S("type") == "closed"))
                    {
                        history.Clear(); bubbles.Clear(); messages.Children.Clear();
                    }
                    if (InChat)
                    {
                        foreach (var ev in events.Where(e => e.S("conversationId") == RoomId && e.S("type") is "deleted" or "recalled"))
                        {
                            var mid = ev.L("messageId");
                            if (history.Remove(mid) && ev.S("type") == "recalled")
                            {
                                var epoch = roomEpoch;
                                try
                                {
                                    var recalled = await api.Call(ThreadPath + "/messages/" + mid);
                                    if (epoch == roomEpoch) history[mid] = recalled;
                                }
                                catch (CloudError e) when (e.Status == 404) { }
                            }
                        }
                        await LoadContacts();
                        if (RoomId != "" && events.Any(e => e.S("conversationId") == RoomId || e.S("type") is "removed" or "closed" or "profile")) await RefreshRoom();
                    }
                    summary = await api.Call("chat/summary"); UpdateBadge();
                }
                more = page.Yes("hasMore");
                if (page.L("next") != cursor) { index["events"] = page.L("next"); await lib.SaveIndex(); cursor = page.L("next"); }
                delay = 1;
            }
            catch (CloudError e) when (e.Code == "cursor_reset")
            {
                Recent.Clear(); summary = await api.Call("chat/summary"); cursor = summary.L("cursor");
                await lib.Shares(); if (InChat) { await LoadContacts(); await RefreshRoom(); }
                index["events"] = cursor; await lib.SaveIndex();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (connection != api) return;
                await Task.Delay(TimeSpan.FromMilliseconds(1000 * Math.Max(delay, (ex as CloudError)?.Retry ?? 0) + Random.Shared.Next(300)), api.Lifetime);
                delay = Math.Min(30, delay * 2);
            }
        }
    }
    bool showList = true;
    void SizeChat()
    {
        if (chatPage == null || chatPage.Children.Count < 2) return;
        bool narrow = chatPage.ActualWidth < 730;
        chatPage.ColumnDefinitions[0].Width = narrow ? new GridLength(showList ? 1 : 0, GridUnitType.Star) : new GridLength(260);
        chatPage.ColumnDefinitions[1].Width = new GridLength(narrow && showList ? 0 : 1, GridUnitType.Star);
        chatPage.Children[0].Visibility = narrow && !showList ? Visibility.Collapsed : Visibility.Visible;
        chatPage.Children[1].Visibility = narrow && showList ? Visibility.Collapsed : Visibility.Visible;
        chatPage.ColumnSpacing = narrow ? 0 : 20;
    }
    TextBlock? openEmail;
    Button? friendTab;
    void OnChat(object sender, RoutedEventArgs args) => _ = Guard(async () =>
    {
        if (connection == null) { ShowAccount(); return; }
        if (InChat) { showList = true; SizeChat(); await LoadContacts(); return; }
        await ViewModel.Flush();
        if (chatPage == null)
        {
            contacts = Stack(); contacts.Spacing = 5;
            friendTab = Cmd("联系人", async () => { showFriends = true; await LoadContacts(); });
            var back = Cmd("←", () => { CloseUtility(); return Task.CompletedTask; });
            ToolTipService.SetToolTip(back, "返回行程");
            var tools = Line(back, Cmd("消息", async () => { showFriends = false; await LoadContacts(); }), friendTab, Cmd("＋", FindFriend));
            tools.Spacing = 5;
            foreach (var control in tools.Children.OfType<Button>()) control.Padding = new Thickness(7, 6, 7, 6);
            ToolTipService.SetToolTip(tools.Children[3], "添加好友");
            var left = new Grid { RowSpacing = 14, Padding = new Thickness(0, 0, 15, 0), BorderThickness = new Thickness(0, 0, 1, 0) };
            var search = new TextBox { PlaceholderText = "搜索聊天或联系人" };
            search.TextChanged += (_, _) =>
            {
                foreach (var el in contacts.Children.OfType<Button>())
                    el.Visibility = el.Tag is string name && !name.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase) ? Visibility.Collapsed : Visibility.Visible;
            };
            var top = Stack(tools, search); left.RowDefinitions.Add(new() { Height = GridLength.Auto }); left.RowDefinitions.Add(new());
            left.Children.Add(top); var scroller = Scroll(contacts); Grid.SetRow(scroller, 1); left.Children.Add(scroller);
            chatPage = new Grid { ColumnSpacing = 22 }; chatPage.ColumnDefinitions.Add(new() { Width = new(245) }); chatPage.ColumnDefinitions.Add(new());
            chatPage.Children.Add(left);
            void Surface()
            {
                left.BorderBrush = Palette.Get("HairlineBrush", left);
                if (left.Parent is Grid g) g.Background = Palette.Get("UtilitySurfaceBrush", g);
            }
            left.Loaded += (_, _) => Surface(); left.ActualThemeChanged += (_, _) => Surface();
            chatPage.CornerRadius = new CornerRadius(12);
            chatPage.SizeChanged += (sender, _) => { if (ReferenceEquals(sender, chatPage)) SizeChat(); };
            var placeholder = Label("选择会话，或通过 ＋ 添加好友", 16, false, .65); placeholder.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(placeholder, 1); chatPage.Children.Add(placeholder);
        }
        UpdateBadge(); OpenUtility(chatPage);
        chatPage.Padding = new Thickness(20, 16, 20, 16);
        try { await LoadContacts(); await RefreshRoom(); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && connection != null)
        {
            contacts.Children.Clear(); contacts.Children.Add(Label("离线 · 最近查看的会话", 13, true));
            foreach (var pair in Recent.Reverse())
            {
                var cached = pair.Value!.O("current");
                contacts.Children.Add(Row("\uE8BD", cached.O("person").S("nickname"), () => OpenRoom(pair.Key)));
            }
            contacts.Children.Add(Cmd("重新连接", async () => { await LoadContacts(); await RefreshRoom(); }));
        }
    });
    async Task LoadContacts()
    {
        int epoch = ++listEpoch;
        var api = Api;
        var rows = new List<UIElement>();
        if (!showFriends)
        {
            var invitations = await api.Call("chat/shares/invites");
            foreach (var card in invitations.A("items").Objects())
                rows.Add(Row("\uE716", card.S("name"), () => Invitation(card.S("inviteId")), card.S("recipientId") == identity.S("userId") ? "待处理" : "已邀请"));
        }
        if (showFriends)
        {
            var requests = await api.Call("chat/requests");
            foreach (var req in requests.A("items").Objects())
            {
                var incoming = req.S("direction") == "incoming";
                rows.Add(Row("\uE8FA", req.O("person").S("nickname"), async () =>
                {
                    if (!incoming) return;
                    var action = new ComboBox { ItemsSource = new[] { "接受", "拒绝" }, SelectedIndex = 0 };
                    if (await Ask("好友申请", Stack(Label(req.O("person").S("nickname")), action)))
                    {
                        await api.Call("chat/requests/" + req.S("requestId"), new { action = action.SelectedIndex == 0 ? "accept" : "reject" });
                        await LoadContacts();
                    }
                }, incoming ? "查看申请" : "已申请"));
            }
            rows.Add(Label("我的好友", 13, true, .8, 8));
            foreach (var p in (await api.Call("chat/friends")).A("items").Objects()) rows.Add(Row("\uE77B", p.S("nickname"), () => Person(p), "›"));
        }
        else
        {
            string next = ""; var seen = new HashSet<string>();
            do
            {
                var page = await api.Call("chat/conversations" + (next == "" ? "" : "?cursor=" + Uri.EscapeDataString(next)));
                foreach (var r in page.A("items").Objects())
                {
                    var id = r.S("conversationId"); if (!seen.Add(id)) continue;
                    var last = r["last"]; string preview = last == null ? "开始聊天" : last["recalledAt"] != null ? "消息已撤回" : last.S("type") switch { "text" => last.S("text"), "image" => "[图片]", "shareInvite" => "[共享邀请]", _ => "[消息]" };
                    var b = Row("\uE8BD", r.O("person").S("nickname"), () => OpenRoom(id), r.L("unread") > 0 ? r.L("unread").ToString() : "");
                    var snippet = Label(preview.ReplaceLineEndings(" "), 12, false, .7); snippet.TextWrapping = TextWrapping.NoWrap; snippet.TextTrimming = TextTrimming.CharacterEllipsis;
                    b.Tag = r.O("person").S("nickname") + " " + preview;
                    if (id == RoomId) b.BorderThickness = new Thickness(3, 1, 1, 1);
                    var head = (Grid)b.Content; b.Content = null; b.Content = Stack(head, snippet);
                    b.ContextFlyout = PopupMenu((r.Yes("markedUnread") ? "取消标记" : "标为未读", async () =>
                    {
                        await api.Call($"chat/conversations/{id}/mark-unread", new { unread = !r.Yes("markedUnread") }); await AfterChat();
                    }
                    ), ("清空会话", async () =>
                    {
                        var cutoff = last?.L("messageId") ?? 0;
                        if (!await ConfirmCloud("清空会话？", "仅清空本人所有设备上截至此时的消息，不影响对方及共享行程。")) return;
                        await api.Call($"chat/conversations/{id}/clear", new { throughMessageId = cutoff });
                        Recent.Remove(id); await Library.SaveIndex(); if (RoomId == id) { messages.Children.Clear(); await RefreshRoom(); }
                        await AfterChat();
                    }
                    ));
                    rows.Add(b);
                }
                next = page.S("next");
            } while (next != "" && epoch == listEpoch);
        }
        if (epoch != listEpoch) return;
        contacts.Children.Clear();
        if (rows.Count == 0) rows.Add(Label("暂无会话", 14, false, .7, 10));
        var query = chatPage == null ? "" : Descendant<TextBox>(chatPage.Children[0])?.Text.Trim() ?? "";
        foreach (var row in rows)
        {
            if (row is Button button && button.Tag is string name && !name.Contains(query, StringComparison.OrdinalIgnoreCase)) row.Visibility = Visibility.Collapsed;
            contacts.Children.Add(row);
        }
    }
    async Task AfterChat()
    {
        summary = await Api.Call("chat/summary"); UpdateBadge();
        if (InChat) await LoadContacts();
    }
    async Task FindFriend()
    {
        var kind = new ComboBox { ItemsSource = new[] { "TripID", "昵称", "邮箱" }, SelectedIndex = 0 };
        var term = Field("查找内容");
        var source = new ComboBox { ItemsSource = new[] { "输入查找", "识别二维码图片", "查看我的二维码" }, SelectedIndex = 0 };
        var fields = Stack(kind, term);
        source.SelectionChanged += (_, _) => fields.Visibility = source.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!await Ask("添加好友", Stack(source, fields), "继续")) return;
        if (source.SelectedIndex == 1) { await ScanCode(); return; }
        if (source.SelectedIndex == 2) { await MyCode(); return; }
        var result = await Api.Call("chat/search", new { type = new[] { "username", "nickname", "email" }[kind.SelectedIndex], value = term.Text.Trim() });
        if (kind.SelectedIndex != 1) { await Person(result); return; }
        var people = result.A("items").Objects().ToArray();
        Contract.Require(people.Length > 0, "没有找到匹配的用户");
        var choice = new ComboBox { ItemsSource = people.Select(p => p.S("nickname") + " · " + p.S("username")).ToArray(), SelectedIndex = 0 };
        if (await Ask("选择用户", choice, "查看资料")) await Person(people[choice.SelectedIndex]);
    }
    async Task Person(JsonObject person)
    {
        var api = Api; var id = person.S("userId"); var relation = person.S("relationship");
        var friend = relation == "friends";
        if (friend) person = (await api.Call("chat/friends")).A("items").Objects().First(p => p.S("userId") == id);
        var avatar = new PersonPicture { DisplayName = person.S("nickname"), Width = 66, Height = 66 };
        if (person.L("avatarRevision") > 0)
        {
            var key = id + "/" + person.L("avatarRevision");
            if (!portraits.TryGetValue(key, out var task)) portraits[key] = task = LoadAvatar();
            async Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage> LoadAvatar() => await Bitmap(await api.Send("chat/people/" + id + "/avatar"));
            try { avatar.ProfilePicture = await task; } catch (Exception) { portraits.Remove(key); }
        }
        var panel = Stack(avatar, Label(person.S("nickname"), 20, true), Label("TripID    " + person.S("username")));
        var action = new ComboBox { ItemsSource = new[] { "发送消息", "删除好友" }, SelectedIndex = 0 };
        if (friend) { panel.Children.Add(openEmail = Label("邮箱    " + (person.S("email") == "" ? "未公开" : person.S("email")))); panel.Children.Add(action); }
        bool ok;
        try { ok = await Ask("个人资料", panel, friend ? "继续" : relation == "none" ? "申请添加好友" : relation == "incoming" ? "查看申请" : relation == "outgoing" ? "已发送申请" : "确定"); }
        finally { openEmail = null; }
        if (!ok || api != connection) return;
        if (friend)
        {
            if (action.SelectedIndex == 0) { await OpenRoom(person.S("conversationId")); return; }
            await Library.Shares();
            var shared = Library.Books.Values.Where(b => b.Info.O("guest").S("userId") == id || b.Info.O("owner").S("userId") == id).ToList();
            foreach (var b in shared) if (b.Project == null) await b.Refresh();
            if (await ConfirmCloud("删除好友？", "聊天记录保留。已生效的共享不受影响，可在侧栏右键结束共享。\n" + string.Join("、", shared.Select(b => b.Project!.S("name")))))
                await api.Call("chat/friends/" + person.S("friendshipId"), null, "DELETE");
        }
        else if (relation == "none") await api.Call("chat/requests", new { userId = id, clientRequestId = J.Id() });
        showFriends = true; await AfterChat();
    }
}
