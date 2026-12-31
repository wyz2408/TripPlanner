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
    Border AccountPanel(StackPanel body)
    {
        var panel = SettingsPage.Panel(body);
        panel.MaxWidth = connection == null ? 468 : 840;
        panel.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Margin = new Thickness(0, 20, 0, 20);
        panel.Loaded += (_, _) =>
        {
            if (panel.Parent is FrameworkElement host)
            {
                void Resize() => panel.Width = Math.Min(panel.MaxWidth, Math.Max(280, host.ActualWidth - 20));
                Resize(); host.SizeChanged += (_, _) => Resize();
            }
        };
        return panel;
    }
    Button AccountButton() => Row("\uE77B", connection == null ? "账户与云服务" : AccountName, () => { ShowAccount(); return Task.CompletedTask; }, connection == null ? "登录或注册  ›" : "账户与云服务  ›");
    static TextBox Field(string title, string value = "") => new() { Header = title, Text = value, MinWidth = 200 };
    static CheckBox Option(string title, bool value) => new() { Content = title, IsChecked = value };
    void ShowAccount()
    {
        var body = Stack(); body.Spacing = 15;
        CloudPage("账户与云服务", Scroll(AccountPanel(body)), ShowSettings);
        void Add(params UIElement[] rows) { foreach (var row in rows) body.Children.Add(row); }
        if (connection == null)
        {
            body.MaxWidth = 420;
            var email = Field("邮箱"); var password = new PasswordBox { Header = "密码" };
            var nickname = Field("昵称"); var trip = Field("TripID（可修改）", "trip_" + Guid.NewGuid().ToString("N")[..10]);
            var extra = Stack(nickname, trip); extra.Visibility = Visibility.Collapsed;
            var error = Label(""); bool register = false;
            var submit = Cmd("登录", async () =>
            {
                try
                {
                    using var guest = new CloudApi();
                    bool create = register;
                    var mail = email.Text.Trim();
                    if (create) Contract.Require(nickname.Text.Trim() != "" && trip.Text.Trim() != "", "请填写昵称与 TripID");
                    var login = await guest.Call(create ? "auth/register" : "auth/login", new { email = mail, password = password.Password, deviceName = "Windows" });
                    login["email"] = mail;
                    if (create) login["pending"] = J.Obj(new { nickname = nickname.Text.Trim(), username = trip.Text.Trim() });
                    if (!create)
                    {
                        var previous = Read(IdentityFile);
                        if (previous.S("userId") == login.S("userId") && previous["pending"] != null) login["pending"] = previous["pending"]!.DeepClone();
                    }
                    await Write(IdentityFile, login);
                    await Connect(login);
                    ShowAccount(); await RefreshAccount();
                    if (create || identity["pending"] != null) await FinishProfile();
                    ShowAccount();
                }
                catch (Exception e) { if (connection != null) { ShowAccount(); Report(e.Message); return; } error.Text = e is CloudError ? e.Message : "登录失败，请检查网络"; }
            }, true);
            Button? change = null;
            change = Cmd("注册账户", () =>
            {
                register = !register; extra.Visibility = register ? Visibility.Visible : Visibility.Collapsed;
                submit.Content = register ? "创建账户" : "登录"; change!.Content = register ? "已有账户，去登录" : "注册账户"; return Task.CompletedTask;
            });
            Add(Label("登录旅行规划", 24, true, 1, 8), Label("在 Windows 与 iPhone 之间同步行程，与好友共同规划。", 14, false, .75), email, password, extra, Line(submit, change), error);
            return;
        }
        var api = Api; var lib = Library;
        var portrait = new PersonPicture { DisplayName = AccountName, Width = 62, Height = 62 };
        if (account.Yes("hasAvatar")) _ = Guard(async () => portrait.ProfilePicture = await Bitmap(await api.Send("sync/profile/avatar")));
        Add(Line(portrait, Stack(Label(AccountName, 21, true), Label(identity.S("email") + "    " + profile.S("username"), 13, false, .75)),
            Cmd("更换头像", async () =>
            {
                var image = await ChooseImage(true); if (image == null) return;
                await api.Send($"sync/profile/avatar?baseRevision={account.L("avatarRevision")}&operation={J.Id()}", "PUT", image, "image/jpeg");
                await RefreshAccount(); ShowAccount();
            })));
        if (account.Yes("hasAvatar")) Add(Cmd("移除头像", async () =>
        {
            if (await ConfirmCloud("移除头像？", "此更改会同步至其他设备。"))
            {
                await api.Call($"sync/profile/avatar?baseRevision={account.L("avatarRevision")}&operation={J.Id()}", null, "DELETE"); await RefreshAccount(); ShowAccount();
            }
        }));
        Add(Row("\uE77B", identity["pending"] != null ? "完成个人资料" : "个人资料与隐私", FinishProfile, "›"),
            Row("\uED14", "我的二维码", MyCode, "›"), Label("云服务", 19, true, 1, 10));
        void Meter(string name, JsonObject state)
        {
            long used = state.L("used") + state.L("reserved"), max = state.L("capacity");
            double percent = max > 0 ? Math.Clamp(used * 100d / max, 0, 100) : 0;
            Add(Label(max == 0 ? name + " · 暂未获取" : $"{name}     {used / 1048576d:N1} / {max / 1048576d:N1} MB     {percent:F0}%"),
                new ProgressBar { Value = percent });
        }
        Meter("云空间", account); Meter("聊天空间", summary);
        var auto = new ToggleSwitch { Header = "自动同步", IsOn = automatic, OnContent = "开启", OffContent = "关闭" };
        auto.Toggled += async (_, _) => await Guard(async () => { lib.Index["automatic"] = auto.IsOn; await lib.SaveIndex(); });
        if (lib.Index.L("last") > 0) Add(Label("上次同步    " + DateTimeOffset.FromUnixTimeSeconds(lib.Index.L("last")).LocalDateTime, 13, false, .75));
        Add(Line(auto, Cmd("立即同步", async () => { await SyncCloud(); await RefreshAccount(); ShowAccount(); }, true), Label(cloudMessage)),
            Row("\uE898", "添加本地行程到云端", SelectLocalProjects, "选择行程  ›"),
            Row("\uE74D", "云端回收站与同步冲突", () => { ShowBin(); return Task.CompletedTask; }, "›"),
            Row("\uE8B7", "合并本机常用预约平台", async () =>
            {
                if (!await ConfirmCloud("合并常用平台？", "将本机列表追加到云端并去重。")) return;
                await SyncCloud();
                await ViewModel.SaveBookingPlatforms(string.Join("\n", ViewModel.BookingPlatforms.Concat(ViewModel.LocalPlatforms).Distinct()));
                await SyncCloud(); ShowAccount();
            }), Label("账户安全", 19, true, 1, 10),
            Line(Cmd("修改密码", () => Security(false)), Cmd("注销账户", () => Security(true))),
            Row("\uE772", "登录设备", async () =>
            {
                var list = Stack();
                foreach (var device in (await api.Call("account/devices")).A("items").Objects())
                {
                    var current = device.Yes("current");
                    list.Children.Add(Row("\uE770", device.S("name"), async () =>
                    {
                        if (!await ConfirmCloud("撤销此设备？", "该设备需重新登录。")) return;
                        await api.Call("account/devices/" + device.S("id"), null, "DELETE");
                        if (current) LogoutLocal(); else ShowAccount();
                    }, (current ? "本机 · " : "") + DateTimeOffset.FromUnixTimeSeconds(device.L("lastSeen")).LocalDateTime + "  ·  撤销"));
                }
                CloudPage("登录设备", Scroll(list), ShowAccount);
            }, "›"),
            Cmd("退出登录", async () =>
            {
                var remove = Option("移除此账户在本机的缓存及未同步副本", false);
                if (!await Ask("退出登录？", Stack(Label("默认保留加密副本，重新登录后可继续同步。外部文件不受影响。"), remove), "退出登录")) return;
                var folder = UserFolder;
                if (remove.IsChecked == true && !await ConfirmCloud("移除本机副本？", "未同步的修改和消息草稿将无法恢复。")) return;
                await ViewModel.Flush();
                try { await api.Call("account/logout", new { }); }
                catch (Exception) { if (!await ConfirmCloud("未能撤销云端会话", "是否仅退出本机登录？")) return; }
                LogoutLocal();
                if (remove.IsChecked == true) ClearCloudCopies(folder);
            }));
    }
    async Task FinishProfile()
    {
        var api = Api;
        var p = await api.Call("chat/me"); var seed = identity["pending"] ?? p;
        var nick = Field("昵称", seed.S("nickname")); var username = Field("TripID", p.S("username") != "" ? p.S("username") : seed.S("username"));
        username.IsEnabled = p.L("usernameChangeAt") <= Now;
        var find = Option("允许通过邮箱查找我", p.Yes("allowEmailSearch"));
        var display = Option("向好友展示我的邮箱", p.Yes("shareEmailWithFriends"));
        if (!await Ask("个人资料与隐私", Stack(nick, username, Label(username.IsEnabled ? "TripID 设置后每 30 天可修改一次" : "下次可修改时间 " + DateTimeOffset.FromUnixTimeSeconds(p.L("usernameChangeAt")).LocalDateTime, 12, false, .7), find, display), "保存")) return;
        var fields = J.Obj(new { nickname = nick.Text.Trim(), username = username.Text.Trim(), allowEmailSearch = find.IsChecked, shareEmailWithFriends = display.IsChecked });
        if (fields.S("username") == "") fields.Remove("username");
        foreach (var key in fields.Select(x => x.Key).ToArray()) if (JsonNode.DeepEquals(fields[key], p[key])) fields.Remove(key);
        if (fields.ContainsKey("username") && !await ConfirmCloud("确认 TripID？", fields.S("username") + " 设置后 30 天内不可更改。")) return;
        profile = fields.Count == 0 ? p : await api.Call("chat/me", fields, "PUT");
        identity.Remove("pending"); await Write(IdentityFile, identity); ShowAccount();
    }
    static void ClearCloudCopies(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var path in Directory.EnumerateFiles(folder))
            if (System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path), @"^[0-9a-fA-F]{64}\.bin(?:\.(?:resource|draft|snapshot))?$")) File.Delete(path);
    }
    async Task Security(bool close)
    {
        var current = new PasswordBox { Header = "当前密码" }; var next = new PasswordBox { Header = "新密码" };
        if (!await Ask(close ? "注销账户" : "修改密码", Stack(current, close ? Label("云端行程、回收站及发起的共享将永久删除。请先导出需要保留的行程。") : next), close ? "继续" : "保存")) return;
        if (close && !await ConfirmCloud("永久注销账户？", "此操作无法撤销。")) return;
        var folder = UserFolder;
        await Api.Call(close ? "account/close" : "account/password", close ? new { password = current.Password } : (object)new { password = current.Password, newPassword = next.Password });
        LogoutLocal();
        if (close) ClearCloudCopies(folder);
    }
    async Task SelectLocalProjects()
    {
        var lib = Library;
        var options = ViewModel.Projects.Where(p => !p.Missing)
            .Select(p => (p.Id, box: Option(p.Name, false))).ToList();
        if (options.Count == 0) { Report("暂无可添加的本地行程"); return; }
        var list = Scroll(Stack(options.Select(o => o.box).ToArray())); list.MaxHeight = 320;
        if (!await Ask("添加到我的云端", Stack(Label("只复制选中的行程。云端副本独立编辑，本地原件保持不变。"), list), "添加")) return;
        var selected = options.Where(o => o.box.IsChecked == true).ToList();
        if (selected.Count == 0) return;
        await ViewModel.Flush(); await SyncCloud();
        foreach (var option in selected)
        {
            Contract.Require(lib == ViewModel.Cloud);
            var project = ViewModel.LocalProject(option.Id);
            if (lib.Docs.ContainsKey("trip/" + Key(option.Id)))
            {
                if (!await ConfirmCloud("已存在同一行程", project.S("name") + " 是否另存为独立项目？")) continue;
                project = Planner.Duplicate(project);
            }
            await lib.Edit("trip/" + Key(project.S("id")), project);
        }
        await SyncCloud(); ShowAccount();
    }
    void ShowBin()
    {
        var lib = Library; var panel = Stack(Label("回收站中的行程保留 30 天。", 14, false, .75));
        foreach (var row in lib.Docs.Values.Where(r => r.Yes("conflict") || r.L("recycled") > 0 && r["value"] != null))
        {
            var key = row.S("path"); bool conflict = row.Yes("conflict");
            var actions = Stack(Label(key == CloudLibrary.Platforms ? "常用预约平台" : row.O("value").S("name"), 16, true, 1, 12));
            panel.Children.Add(actions);
            if (conflict)
            {
                actions.Children.Add(Label("两端修改冲突 · 保留云端版本并将本机内容另存"));
                if (key.StartsWith("trip/") && row["base"] is JsonObject remote && row["value"] is JsonObject local)
                {
                    var diff = ProjectDiff.Compare(remote, local, 8);
                    actions.Children.Add(Label(diff.Summary + "\n" + string.Join("\n", diff.Lines), 13, false, .8));
                }
                actions.Children.Add(Cmd("保留两份", async () =>
                {
                    if (key == CloudLibrary.Platforms)
                    {
                        var path = await new Trip.App.Services.Dialogs().SaveFile("常用预约平台", "json"); if (path == null) return;
                        await WorkspaceStore.AtomicWrite(path, row.O("value").ToJsonString());
                    }
                    else
                    {
                        var p = Planner.Duplicate(row.O("value")); await lib.Edit("trip/" + Key(p.S("id")), p);
                    }
                    await lib.AcceptRemote(row); ShowBin();
                }));
            }
            else actions.Children.Add(Line(Cmd("还原", async () => { await lib.Edit(key, row.O("value")); await SyncCloud(); ShowBin(); }),
                Cmd("永久删除", async () =>
                {
                    if (await ConfirmCloud("永久删除？", "无法恢复该云端行程。"))
                    {
                        await SyncCloud(); Contract.Require(row.Yes("bin") && !row.Yes("conflict"), "请刷新回收站");
                        await lib.Edit(key, null, delete: true); await SyncCloud(); ShowBin();
                    }
                })));
        }
        CloudPage("云端回收站与同步冲突", Scroll(panel), ShowAccount);
    }
}
