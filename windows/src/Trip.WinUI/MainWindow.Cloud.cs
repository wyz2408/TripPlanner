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
    static string CloudFolder => App.CheckOutput == null ? CloudData.Root : Path.Combine(App.CheckOutput, "test-cloud");
    static string IdentityFile => Path.Combine(CloudFolder, "session.bin");
    CloudApi? connection;
    CloudApi Api => connection ?? throw new InvalidOperationException("请先登录");
    CloudLibrary Library => ViewModel.Cloud ?? throw new InvalidOperationException("请先登录");
    JsonObject identity = new(), profile = new(), summary = new(), account = new();
    string UserFolder => Path.Combine(CloudFolder, Key(identity.S("userId")));
    string AccountName => profile.S("nickname") != "" ? profile.S("nickname") : identity.S("email");
    bool automatic => ViewModel.Cloud?.Index["automatic"]?.GetValue<bool>() ?? true;
    string cloudMessage = "";
    int generation;
    async Task Guard(Func<Task> action)
    {
        int current = generation;
        try { await action(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (current == generation) Report(ex is HttpRequestException or TaskCanceledException ? "连接失败，请检查网络后重试" : ex.Message);
        }
    }
    void StartCloud() => _ = Guard(async () =>
    {
        var saved = await Task.Run(() => Read(IdentityFile));
        if (saved.S("token") != "" && connection == null) await Connect(saved);
    });
    void StopCloud()
    {
        messageTools = null; searchHits.Clear(); SearchBox.ItemsSource = null; SearchBox.Text = "";
        generation++; connection?.Dispose(); connection = null;
        ViewModel.LeaveCloud(); ViewModel.Cloud = null; CloudLinks.Children.Clear(); ChatBadge.Visibility = Visibility.Collapsed;
        identity = new(); profile = new(); summary = new(); account = new(); cloudMessage = ""; ResetChat();
    }
    void LogoutLocal()
    {
        StopCloud(); File.Delete(IdentityFile); ShowSettings();
    }
    async Task Connect(JsonObject login, HttpMessageHandler? transport = null)
    {
        if (connection != null) return;
        var api = new CloudApi(login.S("token"), transport);
        identity = login;
        var lib = new CloudLibrary(api, UserFolder);
        await lib.Load();
        if (connection != null || identity != login) { api.Dispose(); return; }
        connection = api; ViewModel.Cloud = lib;
        var pulse = new SemaphoreSlim(0, 1);
        lib.Edited += () => { if (pulse.CurrentCount == 0) pulse.Release(); };
        _ = SyncLoop(api, lib, pulse);
        lib.Index["outbox"] ??= new JsonArray(); Outbox = lib.Index.A("outbox");
        api.Expired += () => DispatcherQueue.TryEnqueue(() => { if (connection == api) { LogoutLocal(); Report("登录已失效，请重新登录。未同步的行程仍保留在本机。"); } });
        lib.Changed += () => { if (connection == api) RenderCloudLinks(); };
        RenderCloudLinks();
        _ = BackgroundCloud(api, lib);
    }
    async Task BackgroundCloud(CloudApi api, CloudLibrary lib)
    {
        int delay = 1;
        while (!api.Lifetime.IsCancellationRequested)
        {
            try
            {
                await RefreshAccount();
                await lib.Shares();

                await PollChat(api);
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (connection != api) return;
                cloudMessage = ex is CloudError ? ex.Message : "云连接中断，正在重试";
                delay = Math.Max(delay, (ex as CloudError)?.Retry ?? 0);
                try { await Task.Delay(TimeSpan.FromSeconds(delay), api.Lifetime); } catch (OperationCanceledException) { return; }
                delay = Math.Min(30, delay * 2);
            }
        }
    }
    async Task SyncLoop(CloudApi api, CloudLibrary lib, SemaphoreSlim pulse)
    {
        while (connection == api)
        {
            if (automatic && !lib.Busy)
            {
                try { await SyncCloud(); }
                catch (Exception e) { cloudMessage = e is CloudError ? e.Message : "暂时无法同步"; }
            }
            try
            {
                if (await pulse.WaitAsync(TimeSpan.FromSeconds(60), api.Lifetime)) await Task.Delay(1000, api.Lifetime);
            }
            catch (OperationCanceledException) { return; }
        }
    }
    async Task RefreshAccount()
    {
        var api = Api;
        var a = await api.Call("account"); var p = await api.Call("chat/me"); var s = await api.Call("chat/summary");
        api.Lifetime.ThrowIfCancellationRequested();
        account = a; profile = p; summary = s; UpdateBadge();
    }
    async Task SyncCloud()
    {
        var lib = Library;
        await lib.Sync();
        if (lib == ViewModel.Cloud) cloudMessage = lib.Index["unsupported"] is JsonObject { Count: > 0 } ? "部分文件暂不兼容，原件已保留" : lib.Docs.Values.Any(d => d.Yes("conflict")) ? "存在同步冲突" : "已同步";
    }
    void RenderCloudLinks()
    {
        var lib = Library;
        var vm = ViewModel;
        if (vm.Book is { } book && !book.Active) vm.LeaveCloud();
        else if (vm.Book is { } current) UpdateOccupancy(current);
        if (vm.CloudPath is { } path)
        {
            if (lib.Shared(path) || lib.Docs[path].L("recycled") != 0) vm.LeaveCloud();
            else vm.OpenCloud(path, null, true);
        }
        CloudLinks.Children.Clear();
        void AddGroup(string name, IEnumerable<Button> rows)
        {
            var list = rows.ToList(); if (list.Count == 0) return;
            CloudLinks.Children.Add(Label(name, 12, false, .7, 12));
            foreach (var item in list) CloudLinks.Children.Add(item);
        }
        AddGroup("云端行程", lib.Docs.Values.Where(d => d.S("path").StartsWith("trip/") && d["value"] != null && d.L("recycled") == 0 && !lib.Shared(d.S("path"))).OrderByDescending(d => d.L("editedAt")).Select(d =>
        {
            var key = d.S("path");
            var button = Row("\uE753", d.O("value").S("name"), async () => { await vm.Flush(); if (vm.Cloud != lib) return; vm.OpenCloud(key, null); CloseUtility(); RenderCloudLinks(); }, d.Yes("conflict") ? "冲突" : d.S("operation") != "" ? "待同步" : "");
            if (vm.CloudPath == key) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            ToolTipService.SetToolTip(button, d.L("editedAt") > 0 ? "最近编辑  " + DateTimeOffset.FromUnixTimeSeconds(d.L("editedAt")).LocalDateTime : "编辑时间未知");
            button.ContextFlyout = PopupMenu(("移到云端回收站", async () =>
            {
                if (vm.Cloud == lib && await ConfirmCloud("移到云端回收站？", "保留 30 天。本地原文件不受影响。"))
                {
                    await lib.Edit(key, d.O("value"), Now); await SyncCloud();
                }
            }
            ));
            return button;
        }));
        AddGroup("共享行程", lib.Books.Values.Select(b =>
        {
            var own = b.Info.S("role") == "owner";
            var button = Row("\uE716", b.Project?.S("name") ?? ("与 " + b.Info.O(own ? "guest" : "owner").S("nickname") + " 共享"), async () =>
            {
                await vm.Flush();
                try { await b.Refresh(); }
                catch (HttpRequestException) when (b.Project != null && b.Active)
                {
                    vm.OpenCloud(null, b); vm.SharedStatus("离线 · 共享内容只读"); CloseUtility(); return;
                }
                if (vm.Cloud != lib || !b.Active) return;
                vm.OpenCloud(null, b); UpdateOccupancy(b); CloseUtility(); RenderCloudLinks();
                if (b.Pending) { await b.Recover(); vm.OpenCloud(null, b, true); }
                if (b.Draft is { } draft && draft.L("version") == 0) await vm.ResumeCreation(b, draft);
                else if (b.Draft != null) Report("有未提交的草稿，重新编辑相应内容可恢复");
            });
            if (vm.Book == b) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            button.ContextFlyout = PopupMenu((own ? "停止共享" : "退出共享", async () =>
            {
                if (!await ConfirmCloud(own ? "停止共享？" : "退出共享？", "双方将无法继续协作，原件由所有者保留。")) return;
                await Api.Call(b.Route + "/end", new { action = own ? "stop" : "leave" }); await SyncCloud();
            }
            ), ("核对未确认的提交", async () =>
            {
                if (!b.Pending) { Report("没有待确认的提交"); return; }
                try { await b.Recover(); } catch (InvalidOperationException e) { if (await ConfirmCloud("放弃待确认记录？", e.Message)) b.DiscardPending(); }
                if (vm.Book == b) vm.OpenCloud(null, b, true);
            }
            ));
            return button;
        }));
    }
    void UpdateOccupancy(SharedBook book)
    {
        if (ViewModel.Book != book) return;
        var names = book.Locks.Objects().Select(l => l.S("nickname")).Distinct().ToArray();
        ViewModel.SharedStatus(names.Length == 0 ? "双人共享" : "正在编辑 · " + string.Join("、", names));
    }
    void LocalMenu(FrameworkElement target, ProjectLink row)
    {

        var lib = ViewModel.Cloud;
        Task Act(string key) => ViewModel.Execute(key + "|" + row.Id);
        PopupMenu(("打开", () => Act("project")), ("添加到我的云端", async () =>
        {
            if (lib == null) { ShowAccount(); return; }
            if (!await ConfirmCloud("添加到我的云端？", "复制当前行程至账户。此后云端副本独立编辑，本地原件保持不变。")) return;
            await ViewModel.Flush(); await SyncCloud();
            Contract.Require(lib == ViewModel.Cloud);
            var p = ViewModel.LocalProject(row.Id);
            if (lib.Docs.ContainsKey("trip/" + Key(p.S("id"))))
            {
                if (!await ConfirmCloud("该项目已存在", "是否另存为独立的云端项目？")) return;
                p = Planner.Duplicate(p);
            }
            await lib.Edit("trip/" + Key(p.S("id")), p); await SyncCloud();
        }
        ), ("复制项目", () => Act("project-copy")), ("另存为", () => Act("project-save-as")), ("删除项目", () => Act("project-delete"))).ShowAt(target);
    }
    MenuFlyout PopupMenu(params (string name, Func<Task> run)[] actions)
    {
        var menu = new MenuFlyout();
        foreach (var (name, run) in actions) { var item = new MenuFlyoutItem { Text = name }; item.Click += async (_, _) => await Guard(run); menu.Items.Add(item); }
        return menu;
    }
    static TextBlock Label(string text, double size = 14, bool bold = false, double opacity = 1, double top = 0) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        Opacity = opacity,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, top, 0, 0)
    };
    static StackPanel Stack(params UIElement[] children)
    {
        var panel = new StackPanel { Spacing = 10 }; foreach (var child in children) panel.Children.Add(child); return panel;
    }
    static StackPanel Line(params UIElement[] children) { var panel = Stack(children); panel.Orientation = Orientation.Horizontal; return panel; }
    Button Cmd(string text, Func<Task> action, bool accent = false)
    {
        var b = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center };
        if (accent) b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        b.Click += async (_, _) => { b.IsEnabled = false; try { await Guard(action); } finally { b.IsEnabled = true; } };
        return b;
    }
    Button Row(string glyph, string name, Func<Task> action, string note = "")
    {
        var b = Cmd(name, action); b.Tag = name; b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var grid = new Grid { ColumnSpacing = 10 };
        foreach (var size in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) grid.ColumnDefinitions.Add(new() { Width = size });
        grid.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16 });
        var text = Label(name); text.TextWrapping = TextWrapping.NoWrap; text.TextTrimming = TextTrimming.CharacterEllipsis; Grid.SetColumn(text, 1); grid.Children.Add(text);
        var caption = Label(note, 12, false, .75); Grid.SetColumn(caption, 2); grid.Children.Add(caption);
        b.Content = grid; b.Padding = new Thickness(11, 10, 11, 10); return b;
    }
    static ScrollViewer Scroll(UIElement child) => new() { Content = child, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    void CloudPage(string title, FrameworkElement content, Action back)
    {
        var grid = new Grid { Padding = new Thickness(28, 20, 28, 20), RowSpacing = 20, CornerRadius = new CornerRadius(12) };
        void Surface() => grid.Background = Palette.Get("UtilitySurfaceBrush", grid);
        grid.Loaded += (_, _) => Surface(); grid.ActualThemeChanged += (_, _) => Surface();
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); grid.RowDefinitions.Add(new());
        grid.Children.Add(Line(Cmd("← 返回", () => { back(); return Task.CompletedTask; }), Label(title, 24, true)));
        Grid.SetRow(content, 1); grid.Children.Add(content); OpenUtility(grid);
    }
    async Task<bool> Ask(string title, object content, string primary = "确定")
    {
        var dlg = new PlannerDialog { Title = title, Content = content, PrimaryButtonText = primary, CloseButtonText = "取消", XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme };
        return await dlg.ShowAsync() == ContentDialogResult.Primary;
    }
    Task<bool> ConfirmCloud(string title, string text) => Ask(title, Label(text));
}
