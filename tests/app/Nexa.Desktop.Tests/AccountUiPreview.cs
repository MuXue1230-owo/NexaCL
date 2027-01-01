namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private const string SignOutTitle = "退出此启动器？";
    private const string SignOutDetails = "将清除此启动器保存的登录信息，其他设备上的登录不受影响。";
    private const string AccountSwitchMessage = "此处已连接其他账户。连接后将合并本机与当前账户的数据。";
    private const string AccountLastSync = "上次同步  12-26 09:20";

    // Snapshots are recompiled asynchronously. Wait for content unique to the
    // destination view before capturing the first frame at either viewport.
    private static string AccountPreviewMarker(string name) => name switch
    {
        "account-signed-out" => "获取设备码",
        "account-device-code" => "ABCD-EFGH",
        "account-overview" => "6200 Exp",
        "account-profile" => "spruce_demo",
        "account-sync" => AccountLastSync,
        "account-sync-busy" => "正在同步…",
        "account-switch" => AccountSwitchMessage,
        "account-local" => "退出此启动器",
        "account-signout" => SignOutTitle + "\n\n" + SignOutDetails,
        _ => throw new InvalidOperationException("No account marker for " + name)
    };

    // Drive the published state of the real Sidecar document. The fixture has
    // no account service and uses no OS credential, clipboard or browser.
    private static async Task CaptureAccountViews(Action<string, string> set, Func<string, Task> capture)
    {
        void Account(string name, string value) => set("nsc.account." + name, value);
        void Sync(string name, string value) => set("nsc.sync." + name, value);
        void Section(string name, string title)
        {
            foreach (string key in new[] { "overview", "profile", "sync", "local" })
                Account("view." + key, key == name ? "true" : "false");
            Account("section.title", title);
        }

        Account("signed_in", "false");
        set("nsc.auth.can.submit", "true");
        set("nsc.auth.remember.checked", "true");
        set("nsc.auth.message", "");
        set("nsc.auth.message.visible", "false");
        await capture("account-signed-out");
        set("nsc.device.idle", "false");
        set("nsc.device.waiting", "true");
        set("nsc.device.code", "ABCD-EFGH");
        set("nsc.device.status", "等待确认");
        await capture("account-device-code");
        set("nsc.device.waiting", "false");
        set("nsc.device.code", "");
        set("nsc.device.status", "");

        Account("signed_in", "true");
        Account("busy", "false");
        Account("notice.visible", "false");
        Account("section.ready", "true");
        Account("name", "云杉");
        Account("handle", "spruce_demo");
        Account("email", "spruce@example.invalid");
        Account("id", "100042");
        Account("level.title", "探索者 · 账户 Lv3");
        Account("level.experience", "6200 Exp");
        Account("level.next", "距离 Lv4 还需 3800 Exp · 累计目标 10000 Exp");
        Account("level.activity", "今日经验 42 Exp · 连续启动 7 天 · 最长 12 天\nMinecraft 36.5 小时 · 启动器 48.0 小时");
        Account("level.sync", "活动已同步 · 经验以服务器记录为准");
        Account("level.rules", "每日登录 20 Exp · 每日首次启动游戏 30 Exp\n游戏在线每 1 分钟 1 Exp · 启动器在线每 5 分钟 1 Exp\n每日上限 500 Exp · 日期按 Asia/Shanghai 计算");
        for (int i = 0; i < 7; i++)
        {
            Account($"level.badge.{i}.visible", "true");
            Account($"level.badge.{i}.text", $"社区铭牌 {i + 1} · 未获得\n参与社区活动以解锁");
        }
        Section("overview", "账户概览");
        await capture("account-overview");
        Section("profile", "个人资料");
        await capture("account-profile");

        Section("sync", "云同步");
        Sync("connected", "true");
        Sync("busy", "false");
        Sync("ready", "true");
        Sync("favorites", "true");
        Sync("profiles", "false");
        Sync("status", AccountLastSync);
        await capture("account-sync");
        Sync("profiles", "true");
        Sync("busy", "true");
        Sync("ready", "false");
        Sync("status", "正在同步…");
        await capture("account-sync-busy");

        Account("name", "白桦");
        Account("handle", "birch_demo");
        Account("email", "birch@example.invalid");
        Account("id", "100043");
        Sync("busy", "false");
        Sync("ready", "true");
        Sync("favorites", "false");
        Sync("profiles", "false");
        Sync("connected", "false");
        Sync("status", AccountSwitchMessage);
        await capture("account-switch");

        Section("local", "此启动器");
        Account("storage", "登录信息仅保存在此设备上。");
        await capture("account-local");
    }
}
