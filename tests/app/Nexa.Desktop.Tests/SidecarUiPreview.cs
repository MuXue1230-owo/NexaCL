using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Nexa.Sidecar.Protocol;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Renderer.Backend.Avalonia;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private static readonly int[] SidecarPreviewWidths = [1040, 800];
    private static readonly string[] ClonePreviewOptions = ["Mods", "Config", "Resources", "Shaders", "Worlds"];
    private static async Task SidecarUiPreview(string source, string output, bool roomsOnly = false, bool accountsOnly = false, bool storeOnly = false, bool chatOnly = false, bool setupOnly = false, bool assistantOnly = false)
    {
        var (declarations, states) = ReadSidecarFixture(source);
        Directory.CreateDirectory(output);
        await using var startup = await AvaloniaUiStartupSession.StartWithAppearanceAsync([], true,
            new AvaloniaUiStartupAppearance(XsrUiThemeMode.Light, ReducedMotion: true));
        await startup.InvokeAsync(async () =>
        {
            using var fixture = new LaunchPageFixture(new ImmediateInstanceSource([]));
            await using var previewTheme = await DefaultPreviewTheme.LoadAsync(fixture);
            var shell = fixture.Shell;
            shell.Renderer.ReducedMotion = true;
            using var preferences = assistantOnly ? new Nexa.Desktop.Ui.SettingsPageController(shell, fixture.Intents,
                fixture.Foundation.Queries, fixture.Foundation.Commands, fixture.Store, fixture.Feedback) : null;
            if (preferences != null) fixture.Controller.SettingsPage = preferences.Page;
            if (setupOnly || assistantOnly) fixture.Store.Publish(fixture.Store.Resolve(Nexa.Desktop.Ui.FirstRunState.NavigationVisible), false);
            var adapter = new DesktopSidecarNxml(fixture.Store);
            List<string> warnings = []; string? copied = null; Uri? opened = null;
            using var edge = adapter.Attach(shell, fixture.Intents, fixture.Store, warnings.Add, shell.Stage.Navigation.Current,
                openLink: uri => opened = uri, copyText: text => { copied = text; return Task.CompletedTask; });
            var (session, peer) = await ActivateCaptionPatch(new(), "", declarations: declarations,
                features: SidecarFeatures.All, initialState: states, nxml: adapter,
                packageName: assistantOnly ? "Nexa.Mcp.Sidecar" : "Nexa.Cloud.Market.Sidecar");
            using (session) using (peer)
            {
                var window = new Window
                {
                    Width = 1040,
                    Height = 760,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Position = new PixelPoint(-10000, -10000)
                };
                window.Show();
                try
                {
                    if (assistantOnly)
                    {
                        if (warnings.Count != 0) throw new InvalidOperationException(string.Join(Environment.NewLine, warnings));
                        await Capture("assistant");
                        Set("mcp.enabled", "true"); Set("mcp.next", "下一步");
                        await Capture("assistant-enabled");
                        Activate("ui.sidecar.onboarding.continue");
                        fixture.Store.Publish(fixture.Store.Resolve(Nexa.Desktop.Ui.FirstRunState.NavigationVisible), true);
                        Emit(fixture.Intents, "ui.navigation.settings");
                        shell.Render(new(1040, 700));
                        await Capture("assistant-entry");
                        Activate("ui.sidecar.page.open", "#NexaMcpSettings");
                        shell.Render(new(1040, 700));
                        AssertEqual("NexaMcpSettings", shell.Tree.Name(shell.Stage.Navigation.Current));
                        Set("mcp.pending", "true");
                        Set("mcp.prompt.note", "已复制提示词。请交给本机助手，连接后在此确认配对。");
                        await Capture("assistant-copied");
                        using (var confirmation = new DesktopSidecarConfirmation())
                        using (var binding = confirmation.Attach(fixture.Feedback))
                        {
                            var decision = confirmation.AskAsync(new(session.PluginName, session.SessionId),
                                "允许「codex-mcp-client」管理启动器？",
                                "这是本机助手自报的名称。仅在你刚配置了这个助手时允许。配对后它可读取和更改账号、版本、模组、存档与设置，启动或关闭游戏，并能删除文件。可在「设置 → 助手」撤销。",
                                CancellationToken.None);
                            await Capture("assistant-pairing");
                            AssertTrue(fixture.Feedback.ResolveDialog(fixture.Feedback.Snapshot().Dialog!.Id, true));
                            AssertTrue(await decision);
                            shell.Render(new(1040, 700));
                        }
                        Set("mcp.pending", "false");
                        Set("mcp.prompt.note", "把提示词发给本机助手，交给它添加并检查连接。");
                        Set("mcp.clients", "codex-mcp-client"); Set("mcp.has.clients", "true");
                        await Capture("assistant-settings");
                        Set("mcp.pending", "true");
                        Set("mcp.manual.note", "把程序路径和参数填入本机 MCP 客户端。");
                        Set("mcp.manual.visible", "true"); Set("mcp.manual.label", "收起配置");
                        Set("mcp.command", @"C:\Program Files\NexaCL\Nexa.Mcp.Sidecar.nsc");
                        Set("mcp.arguments", "--stdio --channel 0123456789abcdef0123456789abcdef --profile " + new string('a', 64));
                        await Capture("assistant-manual");
                        Emit(fixture.Intents, "ui.page.back");
                        shell.Render(new(1040, 700));
                        AssertEqual("SettingsPage", shell.Tree.Name(shell.Stage.Navigation.Current));
                        if (warnings.Count != 0) throw new InvalidOperationException(string.Join(Environment.NewLine, warnings));
                        Console.WriteLine("PASS: Native assistant setup, settings entry and return at both widths and themes.");
                        return;
                    }
                    if (storeOnly)
                    {
                        await PreviewStoreWithoutPlugin(shell, adapter, Set, Activate, Capture, TapStoreTitle);
                        if (warnings.Count > 0) throw new InvalidOperationException(string.Join("\n", warnings));
                        Console.WriteLine("PASS: Store follows sign-in, offline plugin controls remain available, touch, deep links, back and sign-out retire product pages at both widths and themes.");
                        return;
                    }
                    await Capture("onboarding");
                    Set("nsc.device.code", "ABCD-EFGH"); Set("nsc.device.waiting", "true"); Set("nsc.device.idle", "false");
                    if (setupOnly) Set("nsc.device.status", "等待浏览器授权…");
                    await Capture("onboarding-device-code");
                    Set("nsc.device.code", ""); Set("nsc.device.waiting", "false"); Set("nsc.device.idle", "true");
                    if (setupOnly)
                    {
                        Set("nsc.account.signed_in", "true");
                        Set("nsc.account.name", "云杉");
                        Set("nsc.sync.prompt", "true");
                        Set("nsc.sync.favorites", "true"); Set("nsc.sync.profiles", "true");
                        Set("nsc.sync.status", "选择要在设备之间同步的内容。");
                        await Capture("onboarding-sync");
                        Set("nsc.sync.prompt", "false");
                        Set("nsc.auth.continue.label", "下一步");
                        await Capture("onboarding-ready");
                        Activate("ui.sidecar.onboarding.continue");
                        if (warnings.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, warnings));
                        Console.WriteLine("PASS: Host setup, device login and explicit sync choice at both widths and themes.");
                        return;
                    }
                    await Task.Delay(350);
                    Activate("ui.sidecar.onboarding.continue");
                    if (accountsOnly)
                    {
                        Activate("ui.sidecar.page.open", "#NexaMcAccountPage");
                        await CaptureAccountViews(Set, Capture);
                        await CaptureSignOut();
                        if (warnings.Count > 0) throw new InvalidOperationException(string.Join("\n", warnings));
                        Console.WriteLine("PASS: account pages, cloud settings, sync in progress and account handoff at both widths and themes.");
                        return;
                    }
                    Activate("ui.sidecar.page.open", "#NexaMcOnlinePage");
                    await Capture("online-guest");
                    Set("nsc.online.idle", "false"); Set("nsc.online.room.visible", "true");
                    Set("nsc.online.room.title", "陶瓦联机房间"); Set("nsc.online.room.members", "你是房主。请在游戏中选择“对局域网开放”。");
                    Set("nsc.online.room.invite", "U/TU0H-QLKA-KKCY-G3BT"); Set("nsc.online.room.invite.visible", "true");
                    Set("nsc.online.room.connection", "房间已开放。复制陶瓦邀请码发给朋友即可加入。");
                    await Capture("online-host");
                    Set("nsc.online.room.members", "来自其他启动器的陶瓦联机房间");
                    Set("nsc.online.room.connection", "已通过陶瓦联机连接。");
                    Set("nsc.online.room.address.visible", "true"); Set("nsc.online.room.address", "在多人游戏中添加服务器：127.0.0.1:25565");
                    await Capture("online-joined");
                    Set("nsc.online.idle", "true"); Set("nsc.online.room.visible", "false");
                    Activate("ui.sidecar.page.open", "#NexaMcAccountPage");
                    await Capture("account-signed-out");
                    Set("nsc.device.code", "ABCD-EFGH"); Set("nsc.device.waiting", "true"); Set("nsc.device.idle", "false");
                    Set("nsc.auth.message", ""); Set("nsc.auth.message.visible", "false");
                    await Capture("account-device-code");
                    Set("nsc.account.signed_in", "true"); Set("nsc.account.name", "Nexa 玩家"); Set("nsc.account.email", "player@example.test");
                    Set("nsc.account.section.ready", "true");
                    Set("nsc.account.level.title", "Lv3 · 账户 Lv3"); Set("nsc.account.level.experience", "6200 Exp");
                    Set("nsc.account.level.next", "距离 Lv4 还需 3800 Exp · 累计目标 10000 Exp");
                    Set("nsc.account.level.activity", "今日经验 42 Exp · 连续启动 7 天 · 最长 12 天\nMinecraft 36.5 小时 · 启动器 48.0 小时");
                    for (int i = 0; i < 7; i++)
                    { Set($"nsc.account.level.badge.{i}.visible", "true"); Set($"nsc.account.level.badge.{i}.text", $"社区铭牌 {i + 1} · 未获得\n参与社区活动以解锁"); }
                    await Capture("account-overview");
                    Set("nsc.account.view.overview", "false"); Set("nsc.account.view.profile", "true");
                    Set("nsc.account.section.title", "个人资料"); Set("nsc.account.handle", "nexa_player"); Set("nsc.account.id", "123456");
                    await Capture("account-profile");
                    Set("nsc.account.view.profile", "false"); Set("nsc.account.view.local", "true");
                    Set("nsc.account.section.title", "此启动器"); Set("nsc.account.storage", "登录信息仅保存在此设备上。");
                    await Capture("account-local");
                    await CaptureSignOut();
                    Set("nsc.account.view.local", "false");
                    Set("nsc.account.view.overview", "true"); Set("nsc.account.section.title", "账户概览");
                    Activate("ui.sidecar.page.open", "#NexaMcOnlinePage");
                    Set("nsc.online.available", "true"); Set("nsc.online.status.visible", "false");
                    await Capture("online-signed-in");
                    bool hasTimeline = session.Mirror!.Store.TryResolve(XsrSemanticId.Parse("nsc.online.chat.tail"), out _);
                    if (session.Mirror!.Store.TryResolve(XsrSemanticId.Parse("nsc.online.chat.scope"), out _))
                    {
                        Set("nsc.online.chat.scope", Guid.NewGuid().ToString("N"));
                        Set("nsc.online.temporary.scope", Guid.NewGuid().ToString("N"));
                    }
                    bool hasGroups = session.Mirror!.Store.TryResolve(XsrSemanticId.Parse("nsc.online.group.active"), out _);
                    bool hasVoice = session.Mirror!.Store.TryResolve(XsrSemanticId.Parse("nsc.online.voice.available"), out _);
                    if (hasGroups)
                    {
                        Set("nsc.online.mode.fast", "true"); Set("nsc.online.mode.compatible", "false");
                        await Capture("online-fast");
                        if (hasVoice)
                        {
                            Set("nsc.online.idle", "false"); Set("nsc.online.room.visible", "true"); Set("nsc.online.enabled", "true");
                            Set("nsc.online.room.invite.visible", "false"); Set("nsc.online.room.address.visible", "false");
                            Set("nsc.online.room.title", "星野的房间"); Set("nsc.online.room.code", "B3D7AU");
                            Set("nsc.online.room.members", "成员：星野、Nexa 玩家");
                            Set("nsc.online.room.connection", "填写本机游戏端口。「对局域网开放」也可能允许局域网玩家进入。");
                            Set("nsc.online.host.port.visible", "true");
                            await Capture("online-fast-port");
                            Set("nsc.online.host.port.visible", "false");
                            Set("nsc.online.idle", "true"); Set("nsc.online.room.visible", "false");
                        }
                        Set("nsc.online.mode.fast", "false"); Set("nsc.online.mode.compatible", "true");
                    }
                    if (roomsOnly)
                    {
                        AssertTrue(hasGroups && hasVoice);
                        await CaptureRooms(true,
                        [
                            ("星野", "19:42", "我已开好房间，还是上次的存档。"),
                            ("星尘", "19:43", "在多人游戏列表找到了，马上来！"),
                            ("星野", "19:44", "好，我在车站等你。")
                        ]);
                        if (warnings.Count > 0) throw new InvalidOperationException(string.Join("\n", warnings));
                        Console.WriteLine("PASS: fast room port and voice controls at both widths and themes.");
                        return;
                    }
                    Set("nsc.online.play.selected", "false"); Set("nsc.online.friends.selected", "true");
                    bool hasFriendPages = session.Mirror!.Store.TryResolve(XsrSemanticId.Parse("nsc.online.friends.list"), out _);
                    bool hasHostPages = session.Mirror!.Store.TryResolve(XsrSemanticId.Parse("nsc.online.add.permission.status.allow"), out _);
                    string draft = hasHostPages ? "nsc.online.add.permission." : "nsc.online.permission.";
                    void Friend(string key, string value = "true") => Set("nsc.online." + key, value);
                    if (hasFriendPages)
                    {
                        Friend("friends.empty");
                        await Capture("online-friends-empty");
                        Friend("friends.title", "好友列表 · 4");
                        Friend("requests.label", "好友申请 · 2");
                        Friend("friends.handle.visible"); Friend("friends.handle", "nexa_player");
                        var sampleFriends = new[] { ("Nexa 玩家", "游戏中 · 生存"), ("星野", "在线"), ("Akira", "游戏中 · Better MC 26.1.2"), ("南风", "离线") };
                        for (int i = 0; i < sampleFriends.Length; i++)
                        {
                            var (name, status) = sampleFriends[i];
                            Friend($"friend.{i}.visible"); Friend($"friend.{i}.name", name + "（@player_" + i + "）");
                            Friend($"friend.{i}.status", status); Friend($"chat.friend.{i}.initial", name[..1]);
                            Friend($"choice.{i}.clone.visible", i % 2 == 0 ? "true" : "false");
                        }
                    }
                    Set("nsc.online.friends.empty", "false"); Set("nsc.online.friend.0.visible", "true");
                    if (!hasFriendPages)
                    {
                        Set("nsc.online.friend.0.name", "Nexa 玩家"); Set("nsc.online.friend.0.status", "游戏中 · 生存");
                    }
                    if (hasGroups) Friend("choice.0.clone.visible");
                    await Capture("online-friends");
                    if (hasFriendPages)
                    {
                        Friend("clone.ticket", "preview-ticket"); Friend("clone.ready"); Friend("clone.target", "Nexa 玩家 · 生存");
                        Friend("clone.hint", "提交后对方将打包所选内容，接收完成后自动安装。请仅克隆信任的版本包。");
                        Friend("clone.worlds.enabled"); Friend("clone.worlds.hint", "勾选后将向对方申请世界存档");
                        shell.Render(new(1040, 700));
                        var read = adapter.ReadDialogsAsync(session, 0, default).AsTask();
                        await Present(read);
                        var dialog = (await read).Dialogs.Single(d => d.Target == "#NscCloneInstance");
                        async Task CloneDialog(bool open)
                        {
                            var change = adapter.ChangeDialogAsync(session, 0, dialog.Document, open, default).AsTask();
                            await Present(change);
                        }
                        await CloneDialog(true);
                        await Capture("online-clone");
                        Friend("clone.worlds"); Friend("clone.config", "false"); Friend("clone.resources", "false"); Friend("clone.shaders", "false");
                        Friend("clone.action", "发送申请"); Friend("clone.hint", "选中的内容会合并为一次申请。对方同意后才会打包并传输。");
                        await Capture("online-clone-ask");
                        Friend("clone.action", "开始克隆"); Friend("clone.hint", "提交后对方将打包所选内容，接收完成后自动安装。请仅克隆信任的版本包。");
                        Friend("clone.worlds", "false"); Friend("clone.worlds.enabled", "false"); Friend("clone.worlds.hint", "对方未开放世界存档");
                        Friend("clone.config"); Friend("clone.resources"); Friend("clone.shaders");
                        await Capture("online-clone-restricted");
                        await CloneDialog(false);
                        if ((await read).Dialogs.SingleOrDefault(d => d.Target == "#NscShareInstance") is { } share)
                        {
                            Friend("share.recipient", "分享给 星野");
                            Friend("share.ticket", "share-dialog");
                            Friend("share.confirmation", "row-1");
                            Friend("share.ready");
                            Friend("share.searchable");
                            Friend("share.pager");
                            Friend("share.next");
                            Friend("share.position", "1 / 3");
                            string[] samples = ["星野的生存服", "山谷铁路", "Better MC 26.1.2 · NeoForge", "红石实验室", "光影测试"];
                            for (int i = 0; i < samples.Length; i++)
                            {
                                Friend($"share.{i}.visible");
                                Friend($"share.{i}.title", samples[i]);
                                Friend($"share.{i}.detail", i == 0 ? "1.20.1 · 当前版本" : i == 2 ? "26.1.2" : "1.21.1");
                                Friend($"share.{i}.key", "row-" + i);
                            }
                            Friend("share.1.selected");
                            await Present(adapter.ChangeDialogAsync(session, 0, share.Document, true, default).AsTask());
                            await Capture("online-share");
                            await Present(adapter.ChangeDialogAsync(session, 0, share.Document, false, default).AsTask());
                        }
                        if (hasHostPages) Activate("ui.sidecar.page.open", "#NscFriendsAddPage");
                        Friend("friends.list", "false"); Friend("friends.add"); Friend("permission.visible");
                        Friend("permission.hint", "对方接受申请后生效。选择“需要申请”时，每次克隆只询问一次。");
                        await Capture("online-add");
                    }
                    if (hasGroups)
                    {
                        Set(draft + "clone.allow", "false"); Set(draft + "clone.ask", "true");
                        Set(draft + "world.deny", "false"); Set(draft + "world.ask", "true");
                        await Capture("online-ask");
                        Set(draft + "clone.ask", "false"); Set(draft + "clone.deny", "true");
                        Set(draft + "world.visible", "false");
                        await Capture("online-no-clone");
                        Set(draft + "status.allow", "false"); Set(draft + "status.deny", "true");
                        Set(draft + "clone.visible", "false");
                        await Capture("online-private");
                        if (hasFriendPages)
                        {
                            if (hasHostPages)
                            {
                                Activate("ui.sidecar.page.open", "#NscFriendsRequestsPage");
                                AssertEqual(3, shell.Stage.Navigation.Depth);
                            }
                            Friend("friends.add", "false"); Friend("requests.selected"); Friend("permission.visible", "false");
                            Friend("permission.status.allow"); Friend("permission.status.deny", "false"); Friend("permission.clone.visible");
                            Friend("permission.clone.deny", "false"); Friend("permission.clone.allow"); Friend("permission.world.visible");
                            Friend("permission.world.ask", "false"); Friend("permission.world.deny");
                            Friend("requests.visible", "false");
                            await Capture("online-requests-empty");
                            Friend("requests.incoming.label", "收到的 · 2"); Friend("requests.outgoing.label", "已发出 · 1");
                            Friend("request.0.visible"); Friend("request.0.name", "萤火虫（@firefly）");
                            Friend("request.1.visible"); Friend("request.1.name", "很长很长的玩家名字也需要保留右侧按钮（@player_12）");
                            Friend("requests.visible"); Friend("permission.visible");
                            Friend("permission.hint", "接受申请时使用以下权限。接受后仍可在好友列表中修改。");
                            await Capture("online-requests");
                            Friend("request.1.visible", "false"); Friend("request.0.name", "明月（@moon）");
                            Friend("requests.incoming", "false"); Friend("requests.outgoing"); Friend("permission.visible", "false");
                            await Capture("online-sent");
                            if (hasHostPages)
                            {
                                Activate("ui.page.back");
                                AssertEqual("NscFriendsAddPage", shell.Tree.Name(shell.Stage.Navigation.Current));
                                Activate("ui.page.back");
                                AssertEqual("NexaMcOnlinePage", shell.Tree.Name(shell.Stage.Navigation.Current));
                                var pages = adapter.ReadPagesAsync(session, 0, default).AsTask();
                                await Present(pages);
                                var editor = (await pages).Pages.Single(p => p.Target == "#NscFriendsPermissionPage");
                                var open = adapter.ChangePageAsync(session, 0, editor.Document, true, default).AsTask();
                                await Present(open);
                            }
                            Friend("requests.selected", "false"); Friend("permission.visible"); Friend("permission.editing");
                            if (hasTimeline) Friend("friend.remark.value", "小星");
                            Friend("permission.title", "好友权限 · 星野");
                            Friend("permission.hint", "修改立即生效。拒绝上一级后，下级权限也会关闭。");
                            await Capture("online-permissions");
                            if (hasHostPages) Activate("ui.page.back");
                            Friend("permission.visible", "false"); Friend("permission.editing", "false");
                            Friend("friends.list"); Friend("friends.title", "选择群成员");
                        }
                        Set("nsc.online.group.selecting", "true"); Set("nsc.online.choice.0.selected", "true");
                        Set("nsc.online.group.selection", "已选 1 位好友");
                        await Capture("online-create-group");
                        Set("nsc.online.group.selecting", "false");
                    }
                    Set("nsc.online.friends.selected", "false"); Set("nsc.online.chat.selected", "true");
                    var contacts = new[] { ("Nexa 玩家", "游戏中 · 生存"), ("星野", "在线"), ("Akira", "离开"), ("南风", "离线") };
                    for (int i = 0; i < contacts.Length; i++)
                    {
                        Set($"nsc.online.friend.{i}.visible", "true"); Set($"nsc.online.friend.{i}.name", contacts[i].Item1);
                        Set($"nsc.online.friend.{i}.status", contacts[i].Item2);
                        Set($"nsc.online.chat.friend.{i}.name", contacts[i].Item1);
                        Set($"nsc.online.chat.friend.{i}.initial", contacts[i].Item1[..1]);
                    }
                    if (hasTimeline)
                    {
                        Set("nsc.online.chat.unread", "3");
                        Set("nsc.online.chat.unread.visible", "true");
                        Set("nsc.online.chat.friend.1.unread", "3");
                        Set("nsc.online.chat.friend.1.unread.visible", "true");
                    }
                    await Capture("online-chat-empty");
                    Set("nsc.online.chat.ready", "true"); Set("nsc.online.chat.peer", "Nexa 玩家");
                    Set("nsc.online.chat.friend.0.selected", "true"); Set("nsc.online.chat.status", "游戏中 · 生存");
                    Set("nsc.online.chat.log", "Nexa 玩家：你好\n我：一起玩吗？");
                    var messages = new[]
                    {
                        ("Nexa 玩家", "19:42", "今晚要一起建车站吗？"),
                        ("", "", "我把红石和铁轨放在出生点的箱子里了。"),
                        ("星尘", "19:43", "好呀，还是上次那个生存存档吗？"),
                        ("Nexa 玩家", "19:44", "对，我已经开好房间了。"),
                        ("星尘", "19:45", "来了！我带上地图。")
                    };
                    for (int i = 0; i < messages.Length; i++)
                    {
                        var (author, time, body) = messages[i];
                        string prefix = $"nsc.online.chat.message.{i}.";
                        Set(prefix + "visible", "true"); Set(prefix + "header", author.Length > 0 ? "true" : "false");
                        Set(prefix + "initial", author.Length > 0 ? author[..1] : "");
                        Set(prefix + "self", author == "星尘" ? "true" : "false");
                        Set(prefix + "author", author); Set(prefix + "time", time.Length == 0 ? "" : "12-19 " + time);
                        Set(prefix + "body", body);
                        if (hasTimeline) Set(prefix + "key", "message-" + i);
                    }
                    if (hasGroups)
                    {
                        Set("nsc.online.chat.private", "true"); Set("nsc.online.chat.clone.visible", "true");

                    }
                    await Capture("online-chat");
                    if (hasTimeline)
                    {
                        Set("nsc.online.chat.message.1.shot.visible", "true");
                        Set("nsc.online.chat.message.1.body", "游戏截图");
                        Set("nsc.online.chat.message.2.failed", "true");
                        Set("nsc.online.chat.message.4.pending", "true");
                        await Capture("online-chat-delivery");
                        Set("nsc.online.chat.message.1.shot.visible", "false");
                        Set("nsc.online.chat.message.2.failed", "false");
                        Set("nsc.online.chat.message.4.pending", "false");
                    }
                    Set("nsc.online.chat.peer", "山谷铁路施工队 · 计划与调度");
                    Set("nsc.online.chat.friend.0.name", "山谷铁路施工队 · 计划与调度");
                    Set("nsc.online.chat.message.0.author", "山谷铁路施工队 · 计划与调度");
                    Set("nsc.online.chat.message.1.body", "沿着河向南走，经过两座桥，到村庄的图书馆前右转。带上深色橡木、石砖和灯笼。\n第二条线从山脚一直通到港口。");
                    if (hasTimeline)
                    {
                        SetChatHistory(Set, true);
                        Set("nsc.online.chat.tail", "1");
                    }
                    await Capture("online-chat-long");
                    if (hasTimeline)
                    {
                        Set("nsc.online.chat.unseen", "3 条新消息");
                        Set("nsc.online.chat.unseen.visible", "true");
                        await Capture("online-chat-unseen");
                        Set("nsc.online.chat.unseen.visible", "false");
                        SetChatHistory(Set, false);
                        Set("nsc.online.chat.tail", "2");
                    }
                    if (hasGroups)
                    {
                        void Online(string key, string value = "true") => Set("nsc.online." + key, value);
                        Online("chat.private", "false"); Online("groups.empty", "false"); Online("group.active");
                        Online("chat.friend.0.selected", "false"); Online("group.0.visible"); Online("group.0.selected");
                        Online("group.0.title", "山谷铁路施工队"); Online("group.0.summary", "4 人 · 联机中");
                        Online("chat.peer", "山谷铁路施工队"); Online("chat.status", "4 位成员");
                        Online("group.can.join"); Online("group.invitation"); Online("group.invitation.text", "星野 发起了联机");
                        Online("group.member.title", "群成员"); Online("chat.message.0.author", "星野");
                        Online("chat.friend.0.name", "Nexa 玩家"); Online("chat.older", "false"); Online("chat.newer", "false");
                        if (hasTimeline)
                        {
                            Online("group.muted"); Online("group.0.muted");
                        }
                        await Capture("online-group");
                        if (hasTimeline)
                        {
                            Online("group.muted", "false"); Online("group.0.muted", "false");
                        }
                        Online("group.members.visible"); Online("group.member.title", "返回聊天"); Online("group.can.leave");
                        for (int i = 0; i < contacts.Length - 1; i++)
                        {
                            string prefix = $"member.{i}.";
                            Online(prefix + "visible"); Online(prefix + "name", contacts[i].Item1);
                            Online(prefix + "status", contacts[i].Item2);
                        }

                        Online("member.0.clone.visible");
                        await Capture("online-members");
                        Online("group.members.visible", "false");
                        Online("transfer.visible"); Online("transfer.approve.visible"); Online("transfer.cancel.visible");
                        Online("transfer.text", "星野 申请克隆「生存」（模组、世界存档）");
                        await Capture("online-approval");
                        await CaptureRooms(hasVoice, messages);
                    }
                    Activate("ui.sidecar.page.open", "#NexaMcMarketPage");
                    bool storePages = session.Mirror!.Store.TryResolve(XsrSemanticId.Parse("nsc.market.detail.ready"), out _);
                    void Market(string key, string value = "true") => Set("nsc.market." + key, value);
                    Market("ready"); Market("home"); Set("nsc.auth.can.submit", "true");
                    if (storePages)
                    {
                        Market("overview.error", "false"); Market("plugin.count", "浏览插件 · 暂无上架"); Market("theme.count", "浏览主题 · 1 款");
                        Market("feature.2.visible"); Market("feature.2.name", "琉璃极光"); Market("feature.2.summary", "柔和的色彩，轻盈的玻璃质感。");
                        Market("feature.2.meta", "主题 · Nexa · 免费 · 暂无评分"); Market("feature.2.target", "#NscMarketDetailPage?argument=theme-1");
                    }
                    await Capture("market-home");
                    if (storePages)
                    {
                        await TapStoreTitle("主题", "#NscMarketCatalogPage?argument=theme");
                        AssertEqual("NscMarketCatalogPage", shell.Tree.Name(shell.Stage.Navigation.Current));
                        Market("ready", "false"); Market("busy");
                        await Capture("market-loading");
                        Market("busy", "false"); Market("ready"); Market("empty"); Market("page.label", "已加载 0 / 0");
                        await Capture("market-empty");
                        Market("empty", "false");
                    }
                    Market("home", "false"); Market("list"); Market("title", "主题"); Market("page.label", "已加载 10 / 10");
                    Market("home.selected", "false"); Market("theme.selected");
                    for (int i = 0; i < 10; i++)
                    {
                        Market($"item.{i}.visible"); Market($"item.{i}.name", $"社区主题 {i + 1}");
                        Market($"item.{i}.summary", "简洁的配色与舒适的阅读层级，让启动器更像你。");
                        Market($"item.{i}.meta", "社区创作者 · 免费 · 暂无评分");
                        if (storePages) Market($"item.{i}.target", $"#NscMarketDetailPage?argument=theme-{i + 1}");
                    }
                    await Capture("market-list");
                    if (storePages)
                    {
                        await TapStoreTitle("社区主题 1", "#NscMarketDetailPage?argument=theme-1");
                        AssertEqual("NscMarketDetailPage", shell.Tree.Name(shell.Stage.Navigation.Current));
                        Market("url", "https://pcln.top/store/themes/theme-1");
                        Market("detail.busy", "false"); Market("detail.ready"); Market("detail.theme"); Market("install.allowed"); Market("install.label", "获取并下载");
                        Market("install.hint", "下载并校验主题包后，可以在这里应用主题。");
                        Market("meta", "社区创作者 · 1.1.0\n12 人拥有 · 0 人评分 · 暂无评分");
                        Market("delivery.info", "主题包"); Market("reviews", "暂无评价。");
                        Market("security", "SHA-256  " + new string('b', 64));
                    }
                    else Market("list", "false");
                    Market("detail.visible"); Market("title", "社区主题 1"); Market("subtitle", "柔和的色彩，轻盈的玻璃质感。");
                    Market("description", "主题会调整启动器的背景、卡片与按钮配色，支持浅色和深色模式。");
                    await Capture("market-detail");
                    if (storePages)
                    {
                        Activate("ui.page.back");
                        AssertEqual("NscMarketCatalogPage", shell.Tree.Name(shell.Stage.Navigation.Current));
                        AssertTrue(shell.Render(new(800, 700)).Nodes.Any(n => n.Text == "社区主题 1"));
                        Activate("ui.page.back");
                        AssertEqual("NexaMcMarketPage", shell.Tree.Name(shell.Stage.Navigation.Current));
                        Activate("ui.sidecar.page.open", "#NscMarketDetailPage?argument=theme-1");
                        Market("url", "https://pcln.top/store/plugins/theme-1");
                        Market("detail.theme", "false"); Market("title", "示例插件"); Market("subtitle", "本地测试，展示插件安装流程。");
                        Market("description", "安装前请仔细检查插件请求的权限。"); Market("delivery.info", "插件 · example.desktop · 1.0.0");
                        Market("install.label", "获取并安装"); Market("install.hint", "安装前会校验插件签名，并请你确认所需权限。");
                        Market("reviews.failed"); Market("reviews", "暂时无法加载评价。");
                        await Capture("market-plugin");
                        Market("install.allowed", "false"); Market("install.pending"); Market("install.cancel");
                        Market("notice.visible"); Market("notice", "正在下载插件… 60%");
                        await Capture("market-transfer");
                        Activate("ui.page.back");
                        AssertEqual("NexaMcMarketPage", shell.Tree.Name(shell.Stage.Navigation.Current));
                    }
                    if (warnings.Count > 0) throw new InvalidOperationException(string.Join("\n", warnings));
                    Console.WriteLine("PASS: offscreen Sidecar UI; raw touch opens store tiles, copies device codes, explicitly opens the unfilled device page and drags lists at both widths and themes.");
                }
                finally { window.Close(); }
                void Set(string name, string value)
                { var store = session.Mirror!.Store; store.Publish(store.Resolve(XsrSemanticId.Parse(name)), value); }
                void Activate(string command, string? argument = null)
                {
                    var scene = shell.Render(new(1040, 760));
                    var node = scene.Nodes.First(n => shell.Tree.GetComponent<XsrUiCommandBinding>(n.Entity)?.Command.Value == command
                        && (argument is null || shell.Renderer.ReadIntentArgument(n.Entity) == argument));
                    AssertTrue(shell.Renderer.Activate(node.Entity));
                }
                async Task TapStoreTitle(string title, string argument)
                {
                    // Hit the text inside the tile, away from the chevron. A list drag must still scroll.
                    using var surface = previewTheme.CreateSurface(800, 700);
                    window.Content = surface;
                    surface.Measure(new Size(800, 700)); surface.Arrange(new Rect(0, 0, 800, 700));
                    // A filtered preview can skip the previous capture while the new page is still projecting.
                    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    bool IsTarget(XsrUiSceneNode n) => n.IsClickable && n.IsEnabled
                        && shell.Tree.GetComponent<XsrUiCommandBinding>(n.Entity)?.Command.Value == "ui.sidecar.page.open"
                        && shell.Renderer.ReadIntentArgument(n.Entity) == argument;
                    do
                    {
                        surface.CommitScene(); window.UpdateLayout(); surface.UpdateLayout();
                        // Allow the compositor to attach the current hit-test tree before the single raw tap.
                        await Task.Delay(100, stop.Token);
                    } while (!surface.Scene!.Nodes.Any(IsTarget));
                    var scene = surface.Scene!;
                    var tile = scene.Nodes.Single(IsTarget);
                    var caption = scene.Nodes.Single(n => n.Text == title && tile.Rect.Contains(new(n.Rect.X + 8, n.Rect.Y + 8)));
                    using var touch = new SidecarPreviewTouch(window, surface);
                    touch.Tap(new(caption.Rect.X + 8, caption.Rect.Y + caption.Rect.Height / 2));
                    window.Content = null;
                }
                async Task CaptureRooms(bool hasVoice, (string, string, string)[] messages)
                {
                    void Online(string key, string value = "true") => Set("nsc.online." + key, value);
                    Online("transfer.visible", "false"); Online("temporary.active"); Online("temporary.visible");
                    Online("temporary.code", "U/TU0H-QLKA-KKCY-G3BT"); Online("temporary.extra"); Online("temporary.extra.code", "B3D7AU");
                    Online("temporary.route", "多启动器兼容 · 陶瓦联机"); Online("temporary.sendable");
                    Online("temporary.can.create"); Online("temporary.can.bind"); Online("temporary.empty", "false");
                    Online("temporary.hint", "已通过陶瓦隧道连接，消息与房间成员互通。");
                    if (hasVoice) { Online("voice.available"); Online("voice.status", "加入后仅收听 · WSS 加密中继"); }
                    for (int i = 0; i < messages.Length; i++)
                    {
                        var (person, time, body) = messages[i];
                        string prefix = $"temporary.message.{i}.";
                        Online(prefix + "visible"); Online(prefix + "header", person.Length > 0 ? "true" : "false");
                        Online(prefix + "initial", person.Length > 0 ? person[..1] : "");
                        Online(prefix + "self", person == "星尘" ? "true" : "false");
                        Online(prefix + "author", person); Online(prefix + "time", time); Online(prefix + "body", body);
                    }
                    await Capture("online-temporary");
                    Online("temporary.binding"); await Capture("online-bind");
                    Online("temporary.binding", "false"); Online("temporary.extra", "false"); Online("temporary.code", "B3D7AU");
                    Online("temporary.route", "快速代理 · TLS · IPv6 直连"); Online("temporary.hint", "消息仅在本次房间内显示。");
                    if (hasVoice)
                    {
                        Online("voice.status", "加入后仅收听");
                        Online("room.address", "已加入所选实例的多人游戏列表 · NexaCL 临时联机 · 127.0.0.1:51482");
                        Online("room.address.visible");
                    }
                    await Capture("online-direct");
                    if (hasVoice)
                    {
                        Online("voice.listening"); Online("voice.status", "仅收听 · 麦克风已关闭");
                        await Capture("online-voice-listen");
                        Online("voice.talking"); Online("voice.status", "麦克风已打开 · 房间成员可听见");
                        await Capture("online-voice-speaking");
                        Online("temporary.visible", "false"); Online("voice.compact");
                        Online("play.selected"); Online("chat.selected", "false"); Online("friends.selected", "false");
                        Online("idle", "false"); Online("room.visible"); Online("room.connection", "已连接 · TLS · IPv6 直连");
                        await Capture("online-voice-compact");
                        Online("voice.compact", "false"); Online("voice.talking", "false"); Online("voice.listening", "false");
                    }
                    Online("temporary.visible", "false"); Online("temporary.active", "false");
                }
                async Task CaptureSignOut()
                {
                    if (roomsOnly) return;
                    using var confirmation = new DesktopSidecarConfirmation();
                    using var binding = confirmation.Attach(fixture.Feedback);
                    var pending = confirmation.AskAsync(new(session.PluginName, session.SessionId),
                        SignOutTitle, SignOutDetails, CancellationToken.None);
                    await Capture("account-signout");
                    var dialog = fixture.Feedback.Snapshot().Dialog!;
                    AssertTrue(fixture.Feedback.ResolveDialog(dialog.Id, false));
                    AssertFalse(await pending);
                    shell.Render(new(1040, 700));
                }
                async Task Present(Task control)
                {
                    // Control work may be admitted on the next UI pulse after a fragment reload.
                    while (!control.IsCompleted)
                    {
                        shell.Render(new(1040, 700));
                        if (warnings.Count > 0) throw new InvalidOperationException(string.Join("\n", warnings));
                        if (!control.IsCompleted) await Task.Delay(12);
                    }
                    await control;
                    shell.Render(new(1040, 700));
                }
                async Task Capture(string name)
                {
                    // Keep the same navigation and state transitions, but don't
                    // allocate bitmaps or synthesize touches for unrelated pages.
                    if (chatOnly && !name.StartsWith("online-chat", StringComparison.Ordinal) &&
                        name is not ("online-group" or "online-permissions" or "online-clone-ask" or "online-share" or "online-temporary") ||
                        accountsOnly && !name.StartsWith("account-", StringComparison.Ordinal) ||
                        roomsOnly && name is not ("online-guest" or "online-fast" or "online-fast-port" or
                        "online-temporary" or "online-direct" or "online-voice-listen" or "online-voice-speaking" or "online-voice-compact"))
                    {
                        shell.Render(new(1040, 700));
                        return;
                    }
                    string? expected = name switch { "account-device-code" or "onboarding-device-code" => "ABCD-EFGH", "account-overview" => "6200 Exp", "market-list" => "社区主题 1", "market-detail" => "柔和的色彩，轻盈的玻璃质感。", "market-plugin" => "获取并安装", "market-transfer" => "正在下载插件… 60%", _ => null };
                    if (accountsOnly) expected = AccountPreviewMarker(name);
                    if (storeOnly) expected = StorePreviewMarker(name);
                    long until = Environment.TickCount64 + 10000;
                    while (expected is not null && !shell.Render(new(1040, 700)).Nodes.Any(n => n.Text == expected))
                    {
                        if (Environment.TickCount64 >= until) throw new InvalidOperationException("Preview state was not presented: " + name);
                        await Task.Delay(25);
                    }
                    await Task.Delay(250);
                    foreach (int width in SidecarPreviewWidths)
                        foreach (bool dark in WardrobePreviewThemes)
                        {
                            await previewTheme.SetDarkAsync(dark);
                            using var surface = previewTheme.CreateSurface(width, 700);
                            window.Content = surface;
                            surface.Measure(new Size(width, 700)); surface.Arrange(new Rect(0, 0, width, 700));
                            for (int frame = 0; frame < 4; frame++) surface.CommitScene();
                            window.UpdateLayout(); surface.UpdateLayout();
                            await Task.Delay(100); // Allow the native compositor hit-test tree to observe the attached surface.
                            if (name is "online-chat-long" or "online-chat-unseen" &&
                                session.Mirror!.Store.TryResolve(XsrSemanticId.Parse("nsc.online.chat.tail"), out _))
                            {
                                var viewport = surface.Scene!.Nodes.Single(n => shell.Tree.Name(n.Entity) == "NscChatMessages");
                                var composer = surface.Scene.Nodes.Single(n => shell.Tree.Name(n.Entity) == "NscOnlineChatInput");
                                var scroll = shell.Tree.GetComponent<XsrUiScroll>(viewport.Entity)!;
                                AssertTrue(shell.Tree.GetComponent<XsrUiScrollGesture>(viewport.Entity) is not null);
                                AssertTrue(shell.Renderer.TryGetScrollSnapshot(viewport.Entity, out var snapshot));
                                double maximum = snapshot.ContentHeight - snapshot.ViewportHeight;
                                AssertTrue(maximum > 360);
                                void Position(double offset)
                                {
                                    scroll.OffsetY = offset;
                                    shell.Tree.MarkDirty(viewport.Entity, XsrUiDirtyKinds.Layout);
                                    surface.CommitScene();
                                    // Scrolling creates fresh controls for rows entering the viewport. Arrange
                                    // them before synchronous capture, as the next native frame would.
                                    surface.UpdateLayout();
                                    AssertEqual(composer.Rect, surface.Scene!.Nodes.Single(n => n.Entity == composer.Entity).Rect);
                                }
                                if (name == "online-chat-long")
                                {
                                    Position(0);
                                    using var touch = new SidecarPreviewTouch(window, surface);
                                    var point = new XsrUiPoint(viewport.Rect.X + viewport.Rect.Width / 2, viewport.Rect.Y + viewport.Rect.Height * .8);
                                    touch.Drag(point);
                                    AssertTrue(scroll.OffsetY > 30);
                                    Position(maximum);
                                    AssertTrue(shell.Renderer.PointerScroll(point, -90));
                                    surface.CommitScene();
                                    AssertTrue(scroll.OffsetY < maximum - 10);
                                    using var frame = new RenderTargetBitmap(new PixelSize(width, 700), new Vector(96, 96));
                                    for (int i = 0; i < 12; i++)
                                    {
                                        Position(i * maximum / 12);
                                        frame.Render(surface);
                                        frame.Save(Path.Combine(output, $"chat-scroll-{i}-{width}-{(dark ? "dark" : "light")}.png"), PngBitmapEncoderOptions.Default);
                                    }
                                    Position(maximum);
                                }
                                else Position(maximum * .36);
                            }
                            using var bitmap = new RenderTargetBitmap(new PixelSize(width, 700), new Vector(96, 96));
                            bitmap.Render(surface);
                            string stem = $"{name}-{width}-{(dark ? "dark" : "light")}";
                            bitmap.Save(Path.Combine(output, stem + ".png"), PngBitmapEncoderOptions.Default);
                            File.WriteAllLines(Path.Combine(output, stem + ".txt"), surface.Scene!.Nodes.Select(n => $"{shell.Tree.Name(n.Entity)} | {n.Rect} | {n.Text}"));
                            if (accountsOnly)
                            {
                                bool switching = name == "account-switch", busy = name == "account-sync-busy";
                                var actions = surface.Scene.Nodes.Where(n =>
                                    shell.Tree.GetComponent<XsrUiCommandBinding>(n.Entity)?.Command.Value == "nsc.sync.action").ToArray();
                                string[] expectedActions = switching ? ["connect"] : busy || name == "account-sync"
                                    ? ["now", "favorites", "profiles"] : [];
                                if (actions.Length != expectedActions.Length ||
                                    expectedActions.Any(action => !actions.Any(n => shell.Renderer.ReadIntentArgument(n.Entity) == action)))
                                    warnings.Add(stem + " has unexpected cloud actions.");
                                foreach (var node in actions)
                                {
                                    var box = node.Rect;
                                    string? argument = shell.Renderer.ReadIntentArgument(node.Entity);
                                    if (argument is "favorites" or "profiles" && node.IsChecked != (argument == "favorites" || busy))
                                        warnings.Add(stem + " has the wrong toggle state for " + argument);
                                    if (argument is "favorites" or "profiles" && node.Role != XsrUiSemanticRole.Switch)
                                        warnings.Add(stem + " does not use a native sync switch.");
                                    if (node.IsEnabled == busy || box.X < 0 || box.X + box.Width > width + .5 ||
                                        box.Y < 0 || box.Y + box.Height > 700.5 || box.Width < 32 || box.Height < 18)
                                        warnings.Add(stem + " has an inaccessible cloud action at " + box);
                                }
                                if (switching && !surface.Scene.Nodes.Any(n => n.Text == AccountSwitchMessage))
                                    warnings.Add(stem + " does not show the merge notice.");
                                if (actions.Length > 0 && surface.Scene.Nodes.Any(n =>
                                    shell.Tree.GetComponent<XsrUiCommandBinding>(n.Entity)?.Command.Value == "nsc.account.refresh"))
                                    warnings.Add(stem + " duplicates the account refresh action.");
                            }
                            if (name == "online-fast-port")
                            {
                                var field = FindByKey(shell, surface.Scene, "NscOnlineWorldPort");
                                var submit = surface.Scene.Nodes.Single(n =>
                                    shell.Tree.GetComponent<XsrUiCommandBinding>(n.Entity)?.Command.Value == "nsc.online.host.port");
                                AssertTrue(submit.IsEnabled && field.Rect.Width >= 140 && field.Rect.X + field.Rect.Width <= submit.Rect.X);
                                AssertTrue(submit.Rect.X + submit.Rect.Width <= width);
                            }
                            if (name.StartsWith("online-voice-", StringComparison.Ordinal))
                            {
                                var buttons = surface.Scene.Nodes.Where(n =>
                                    shell.Tree.GetComponent<XsrUiCommandBinding>(n.Entity)?.Command.Value == "nsc.online.voice").ToArray();
                                var actions = buttons.Select(n => shell.Renderer.ReadIntentArgument(n.Entity)).ToArray();
                                AssertTrue(buttons.All(n => n.IsEnabled && n.Rect.Width >= 60 && n.Rect.Height >= 24 &&
                                    n.Rect.X >= 0 && n.Rect.X + n.Rect.Width <= width && n.Rect.Y >= 0 && n.Rect.Y + n.Rect.Height <= 700));
                                AssertEqual(name == "online-voice-compact" ? 1 : 2, buttons.Length);
                                AssertTrue(actions.Contains(name == "online-voice-listen" ? "talk" : "mute"));
                                AssertEqual(name != "online-voice-compact", actions.Contains("leave"));
                            }
                            if (storeOnly) AssertStorePreview(shell, surface.Scene, name);
                            if (name == "online-share")
                            {
                                var item = FindByKey(shell, surface.Scene, "NscShareItem.1.Pick");
                                var submit = FindByKey(shell, surface.Scene, "NscShareSubmit");
                                var cancel = FindByKey(shell, surface.Scene, "NscShareCancel");
                                AssertTrue(item.IsSelected && submit.IsEnabled && cancel.IsEnabled);
                                AssertEqual("row-1", shell.Renderer.ReadIntentArgument(item.Entity));
                                AssertEqual("row-1", shell.Renderer.ReadIntentArgument(submit.Entity));
                                AssertEqual("share-dialog", shell.Renderer.ReadIntentArgument(cancel.Entity));
                                AssertTrue(FindByKey(shell, surface.Scene, "NscShareItem.4.Pick").Rect.Y < submit.Rect.Y);
                            }
                            if (name.StartsWith("online-clone", StringComparison.Ordinal))
                            {
                                foreach (string option in ClonePreviewOptions)
                                {
                                    var choice = FindByKey(shell, surface.Scene, "NscChoose" + option);
                                    AssertEqual("nsc.online.clone.option", shell.Tree.GetComponent<XsrUiCommandBinding>(choice.Entity)?.Command.Value);
                                    AssertEqual(option.ToLowerInvariant(), shell.Renderer.ReadIntentArgument(choice.Entity));
                                    AssertEqual(option != "Worlds" || name != "online-clone-restricted", choice.IsEnabled);
                                }
                                var submit = FindByKey(shell, surface.Scene, "NscCloneSubmit");
                                AssertTrue(submit.IsEnabled);
                                AssertEqual("preview-ticket", shell.Renderer.ReadIntentArgument(submit.Entity));
                                AssertEqual(name == "online-clone-ask" ? "发送申请" : "开始克隆", submit.Text);
                            }
                            if (name == "online-guest")
                            {
                                var actions = surface.Scene.Nodes.Where(n => n.IsEnabled)
                                    .Select(n => shell.Tree.GetComponent<XsrUiCommandBinding>(n.Entity)?.Command.Value).ToArray();
                                AssertTrue(actions.Contains("nsc.online.room.create") && actions.Contains("nsc.online.room.join"));
                                AssertFalse(actions.Contains("nsc.online.section") || actions.Contains("nsc.online.refresh"));
                            }
                            if (name is "online-host" or "online-joined")
                                AssertTrue(surface.Scene.Nodes.Any(n => n.Text == "U/TU0H-QLKA-KKCY-G3BT"));
                            if (name == "account-overview")
                            {
                                var button = surface.Scene!.Nodes.Single(n => shell.Tree.GetComponent<XsrUiCommandBinding>(n.Entity)?.Command.Value == "nsc.account.section"
                                    && shell.Renderer.ReadIntentArgument(n.Entity) == "overview");
                                AssertEqual("账户概览", button.Text);
                                AssertTrue(button.IsEnabled && button.IsSelected && button.Rect.Width >= 72);
                            }
                            if (name == "market-list")
                            {
                                var category = surface.Scene!.Nodes.Single(n => shell.Tree.GetComponent<XsrUiCommandBinding>(n.Entity)?.Command.Value == "nsc.market.navigate"
                                    && shell.Renderer.ReadIntentArgument(n.Entity) == "theme");
                                var track = shell.Tree.GetComponent<XsrUiSegmentedTrack>(shell.Tree.Parent(category.Entity))!;
                                AssertEqual(category.Entity, track.Selected);
                                AssertTrue(category.IsSelected);
                                if (session.Mirror!.Store.TryResolve(XsrSemanticId.Parse("nsc.market.detail.ready"), out _))
                                {
                                    var firstRow = surface.Scene.Nodes.Single(n => shell.Tree.Name(n.Entity) == "NscMarketRow0");
                                    var nextRow = surface.Scene.Nodes.Single(n => shell.Tree.Name(n.Entity) == "NscMarketRow1");
                                    AssertTrue(Math.Abs(nextRow.Rect.Y - firstRow.Rect.Y - 112) < .1);
                                    var search = surface.Scene.Nodes.Single(n => shell.Tree.Name(n.Entity) == "NscMarketSearch");
                                    double lastTab = surface.Scene.Nodes.Where(n => shell.Tree.GetComponent<XsrUiCommandBinding>(n.Entity)?.Command.Value == "nsc.market.navigate")
                                        .Max(n => n.Rect.X + n.Rect.Width);
                                    AssertTrue(search.Rect.X - lastTab is > 0 and < 40);
                                }
                            }
                            if (name == "market-detail")
                            {
                                var heading = surface.Scene!.Nodes.Single(n => shell.Tree.Name(n.Entity) == "NscMarketDetailTitle");
                                AssertEqual("社区主题 1", heading.Text!);
                                AssertTrue(surface.Scene.Nodes.Any(n => n.Text == "柔和的色彩，轻盈的玻璃质感。"));
                            }
                            if (assistantOnly)
                            {
                                var nodes = surface.Scene!.Nodes;
                                string target = name switch
                                {
                                    "assistant-entry" => "AssistantSettingsEntry",
                                    "assistant-copied" or "assistant-pairing" => "NexaMcpCancel",
                                    "assistant-settings" => "NexaMcpRevoke",
                                    "assistant-manual" => "NexaMcpCopy",
                                    _ => "NexaMcpContinue"
                                };
                                var rect = nodes.Single(n => shell.Tree.Name(n.Entity) == target).Rect;
                                AssertTrue(rect.Width > 24 && rect.Height > 24 && rect.X >= 0 && rect.Y >= 0
                                    && rect.X + rect.Width <= width + 1 && rect.Y + rect.Height <= 701);
                                if (name is "assistant-copied" or "assistant-pairing")
                                {
                                    AssertTrue(nodes.Any(n => n.Text == "等待助手连接"));
                                    AssertFalse(nodes.Any(n => n.Text == "已配对"));
                                }
                                if (name == "assistant-settings")
                                {
                                    AssertTrue(nodes.Any(n => n.Text == "已配对"));
                                    AssertFalse(nodes.Any(n => n.Text == "等待助手连接"));
                                }
                                if (name is "assistant" or "assistant-enabled")
                                {
                                    AssertTrue(nodes.Any(n => n.Text == "让您的助手帮你管理"));
                                    AssertTrue(nodes.Any(n => shell.Tree.Name(n.Entity) == "HostSetupFooter"));
                                }
                            }
                            if (name.StartsWith("onboarding", StringComparison.Ordinal) &&
                                surface.Scene!.Nodes.Any(n => shell.Tree.Name(n.Entity) == "HostSetupForm"))
                            {
                                var nodes = surface.Scene.Nodes;
                                var frame = nodes.Single(n => shell.Tree.Name(n.Entity) == "HostSetupFrame").Rect;
                                if (setupOnly)
                                {
                                    AssertTrue(frame.X >= 16 && frame.X + frame.Width <= width - 16);
                                    AssertTrue(Math.Abs(width - 2 * frame.X - frame.Width) < 2);
                                }
                                AssertFalse(nodes.Any(n => shell.Tree.Name(n.Entity) == "NexaMcLoginCard"));
                                var footer = nodes.Single(n => shell.Tree.Name(n.Entity) == "HostSetupFooter").Rect;
                                var form = nodes.Single(n => shell.Tree.Name(n.Entity) == "HostSetupForm").Rect;
                                AssertTrue(form.Y + form.Height <= footer.Y && footer.Y + footer.Height <= 701);
                                AssertTrue(nodes.Any(n => shell.Tree.Name(n.Entity) == "HostSetupBack"));
                                AssertEqual(name != "onboarding-sync", nodes.Any(n => shell.Tree.Name(n.Entity) == "NexaMcContinue"));
                            }
                            else if (name is "onboarding" or "onboarding-device-code")
                            {
                                var card = surface.Scene!.Nodes.Single(n => shell.Tree.Name(n.Entity) == "NexaMcLoginCard").Rect;
                                var content = surface.Scene.Nodes.Single(n => shell.Tree.Name(n.Entity) == "NexaMcLoginContent").Rect;
                                AssertTrue(content.X >= card.X + 16 && content.Y >= card.Y + 16);
                                AssertTrue(content.X + content.Width <= card.X + card.Width - 16);
                            }
                            if (name is "account-device-code" or "onboarding-device-code")
                            {
                                var code = surface.Scene!.Nodes.Single(n => shell.Tree.Name(n.Entity) == "NexaMcDeviceCode");
                                AssertEqual("ABCD-EFGH", code.Text!);
                                AssertTrue(shell.Tree.GetComponent<XsrUiVisualStyle>(code.Entity)!.Foreground.Alpha > 0);
                                using var touch = new SidecarPreviewTouch(window, surface);
                                var button = surface.Scene.Nodes.Single(n => shell.Tree.Name(n.Entity) == "NexaMcCopyDeviceCode");
                                AssertTrue(copied is null);
                                touch.Tap(new(button.Rect.X + button.Rect.Width / 2, button.Rect.Y + button.Rect.Height / 2));
                                AssertEqual("ABCD-EFGH", copied!); copied = null;
                                AssertTrue(opened is null); // Obtaining/copying a code never launches a browser.
                                var link = surface.Scene.Nodes.Single(n => shell.Tree.GetComponent<XsrUiCommandBinding>(n.Entity)?.Command.Value == "ui.sidecar.link.open");
                                touch.Tap(new(link.Rect.X + link.Rect.Width / 2, link.Rect.Y + link.Rect.Height / 2));
                                AssertEqual("https://pcln.top/device", opened!.AbsoluteUri); opened = null;
                            }
                            if (name is "account-overview" or "market-list")
                            {
                                string key = name == "account-overview" ? "NexaMcAccountSectionScroll" : "NscMarketList";
                                var viewport = surface.Scene!.Nodes.Single(n => shell.Tree.Name(n.Entity) == key);
                                var scroll = shell.Tree.GetComponent<XsrUiScroll>(viewport.Entity)!;
                                AssertTrue(shell.Tree.GetComponent<XsrUiScrollGesture>(viewport.Entity) is not null);
                                double before = scroll.OffsetY;
                                using var touch = new SidecarPreviewTouch(window, surface);
                                touch.Drag(new(viewport.Rect.X + viewport.Rect.Width / 2, viewport.Rect.Y + viewport.Rect.Height * .8));
                                AssertTrue(scroll.OffsetY > before + 30);
                                scroll.OffsetY = 0;
                                shell.Tree.MarkDirty(viewport.Entity, XsrUiDirtyKinds.Layout);
                            }
                            if (name is "online-chat" or "online-group" or "online-temporary" &&
                                session.Mirror!.Store.TryResolve(XsrSemanticId.Parse("nsc.online.chat.scope"), out _))
                            {
                                string key = name == "online-temporary" ? "NscTemporaryDraft" : "NscOnlineChatInput";
                                var field = FindByKey(shell, surface.Scene!, key).Entity;
                                var draft = shell.Tree.GetComponent<XsrUiTextInput>(field)!;
                                AssertTrue(shell.Renderer.Focus(field, false));
                                surface.CommitScene();
                                void Enter(KeyModifiers modifiers = KeyModifiers.None) =>
                                    surface.RaiseEvent(new KeyEventArgs
                                    {
                                        RoutedEvent = InputElement.KeyDownEvent,
                                        Key = Key.Enter,
                                        KeyModifiers = modifiers
                                    });
                                void Type(string text) => surface.RaiseEvent(new TextInputEventArgs
                                {
                                    RoutedEvent = InputElement.TextInputEvent,
                                    Text = text
                                });
                                Type("出发");
                                shell.Renderer.SetTextPreedit(field, "ma");
                                Enter();
                                AssertEqual("出发", draft.ReadDraft());
                                shell.Renderer.SetTextPreedit(field, null);
                                Type("吗");
                                Enter(KeyModifiers.Shift);
                                AssertEqual("出发吗", draft.ReadDraft());
                                Enter();
                                AssertEqual("", draft.ReadDraft());
                                AssertEqual(field, shell.Renderer.Focused);
                                Type("我在车站");
                                AssertEqual("我在车站", draft.ReadDraft());
                                shell.Renderer.SetTextInputValue(field, "");
                            }
                            window.Content = null;
                        }
                }
            }
        });
    }
    private static void SetChatHistory(Action<string, string> set, bool visible)
    {
        string[] lines =
        [
            "北站这边已经铺到桥头了。", "我在南岸，能看到桥墩。", "留两格给信号灯吧。", "好，顺便把站台挑高一格。",
            "我去仓库找铜锭和石砖。", "有个箱子在楼梯背面，里面还有铁轨。", "找到了，刚好够用！", "港口那边要不要留换乘口？",
            "留一个吧，等第二条线通了就能直接换车。", "我把地图挂在检票口旁边了。", "西侧隧道还有多长？", "差不多三十格。挖开的时候小心，右边紧挨着水。",
            "我先放灯笼。", "最后一个桥墩也好了。", "收到，我从村庄这边发一辆空车过来。", "看到矿车了！",
            "跑完全程一分二十秒。", "明天试试带箱子的矿车？", "可以，先把分岔口的红石接好。", "我在北站等你。"
        ];
        for (int i = 0; i < lines.Length; i++)
        {
            string prefix = $"nsc.online.chat.message.{i + 5}.";
            bool mine = i % 2 == 1;
            set(prefix + "key", visible ? "message-" + (i + 5) : "");
            set(prefix + "header", visible ? "true" : "false");
            set(prefix + "self", mine ? "true" : "false");
            set(prefix + "initial", mine ? "星" : "山");
            set(prefix + "author", mine ? "星尘" : "山谷铁路施工队 · 计划与调度");
            set(prefix + "time", $"12-19 20:{i:00}");
            set(prefix + "body", visible ? lines[i] : "");
            set(prefix + "visible", visible ? "true" : "false");
        }
    }

    private sealed class SidecarPreviewTouch : IDisposable
    {
        private readonly Window _window;
        private readonly AvaloniaUiSceneSurface _surface;
        private readonly TouchDevice _device = NewDevice();
        private readonly IInputRoot _root;
        private ulong _time = 1000;
        private int _presses;
        internal SidecarPreviewTouch(Window window, AvaloniaUiSceneSurface surface)
        {
            _window = window; _surface = surface;
            IInputRoot? root = null;
            var probe = new Control { IsHitTestVisible = false };
            probe.AttachedToVisualTree += (_, args) => root = args.PresentationSource as IInputRoot;
            surface.Children.Add(probe); surface.Children.Remove(probe);
            _root = root ?? throw new InvalidOperationException("Missing native input root.");
            window.AddHandler(InputElement.PointerPressedEvent, Pressed, handledEventsToo: true);
        }
        internal void Tap(XsrUiPoint point)
        { int before = _presses; Send(RawPointerEventType.TouchBegin, point); AssertEqual(before + 1, _presses); Send(RawPointerEventType.TouchEnd, point); }
        internal void Drag(XsrUiPoint point)
        {
            Send(RawPointerEventType.TouchBegin, point);
            Send(RawPointerEventType.TouchUpdate, point with { Y = point.Y - 80 });
            Send(RawPointerEventType.TouchEnd, point with { Y = point.Y - 80 });
        }
        private void Send(RawPointerEventType type, XsrUiPoint point)
        {
            var native = _surface.TranslatePoint(new Point(point.X, point.Y), _window)!.Value;
            Input(_window.PlatformImpl!)!(NewEvent(_device, _time += 20, _root, type, native, RawInputModifiers.None, 1));
            Dispatcher.UIThread.RunJobs(); _surface.CommitScene();
        }
        private void Pressed(object? sender, PointerPressedEventArgs args)
        {
            if (args.Pointer.Type == PointerType.Touch) _presses++;
        }
        public void Dispose()
        { _window.RemoveHandler(InputElement.PointerPressedEvent, Pressed); CloseDevice(_device); }
        [UnsafeAccessor(UnsafeAccessorKind.Constructor)] private static extern TouchDevice NewDevice();
        [UnsafeAccessor(UnsafeAccessorKind.Constructor)] private static extern RawTouchEventArgs NewEvent(IInputDevice device, ulong timestamp, IInputRoot root, RawPointerEventType type, Point position, RawInputModifiers modifiers, long id);
        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Input")] private static extern Action<RawInputEventArgs>? Input(ITopLevelImpl impl);
        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Dispose")] private static extern void CloseDevice(TouchDevice device);
    }

}
