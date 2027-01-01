using Nexa.Xsr.Renderer;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private static string? StorePreviewMarker(string name) => name switch
    {
        "store-signed-out" => "获取设备码",
        "store-home" => "暮光时钟",
        "store-no-plugin" => "组件未连接，请修复后重启。",
        "store-library" => "已加载 1 / 1",
        "store-unavailable" => "插件已获取。恢复插件组件后刷新详情再安装。",
        "store-ready" => "下载并安装",
        "store-claim" => "免费获取",
        _ => null,
    };

    // Mount the exported Market package as the only Sidecar. State samples replace cloud I/O.
    private static async Task PreviewStoreWithoutPlugin(XsrUiShell shell, Action<string, string> set,
        Action<string, string?> activate, Func<string, Task> capture, Func<string, string, Task> tap)
    {
        void Market(string key, string value = "true") => set("nsc.market." + key, value);
        await capture("onboarding");
        activate("ui.sidecar.onboarding.continue", null);
        activate("ui.sidecar.page.open", "#NexaMcMarketPage");
        AssertEqual("NexaMcMarketPage", shell.Tree.Name(shell.Stage.Navigation.Current));
        await capture("store-signed-out");
        set("nsc.account.signed_in", "true"); set("nsc.account.name", "Nexa 玩家"); set("nsc.auth.can.submit", "true");
        Market("home"); Market("ready"); Market("plugin.count", "浏览插件 · 2 款"); Market("theme.count", "浏览主题 · 1 款");
        Market("overview.notice", ""); Market("overview.error", "false");
        Market("feature.0.visible"); Market("feature.0.name", "暮光时钟");
        Market("feature.0.summary", "把本地时间和游戏时长放在一起。");
        Market("feature.0.meta", "插件 · 社区创作者 · 免费"); Market("feature.0.target", "#NscMarketDetailPage?argument=clock");
        await capture("store-home");
        Market("plugin.issue"); Market("plugin.status", "组件未连接，请修复后重启。");
        await capture("store-no-plugin");
        await tap("已获取", "#NscMarketCatalogPage?argument=owned");
        AssertEqual("NscMarketCatalogPage", shell.Tree.Name(shell.Stage.Navigation.Current));
        Market("home", "false"); Market("list"); Market("title", "已获取的插件"); Market("page.label", "已加载 1 / 1");
        Market("library.selected"); Market("plugin.selected", "false"); Market("theme.selected", "false");
        Market("item.0.visible"); Market("item.0.name", "暮光时钟"); Market("item.0.summary", "把本地时间和游戏时长放在一起。");
        Market("item.0.meta", "社区创作者 · 已获取 · 暂无评分"); Market("item.0.target", "#NscMarketDetailPage?argument=clock");
        await capture("store-library");
        await tap("暮光时钟", "#NscMarketDetailPage?argument=clock");
        AssertEqual("NscMarketDetailPage", shell.Tree.Name(shell.Stage.Navigation.Current));
        Market("plugin.issue", "false"); Market("detail.visible"); Market("detail.busy", "false"); Market("detail.ready"); Market("detail.theme", "false");
        Market("url", "https://pcln.top/store/plugins/clock");
        Market("title", "暮光时钟"); Market("subtitle", "把本地时间和游戏时长放在一起。");
        Market("meta", "社区创作者 · 1.0.0"); Market("delivery.info", "插件 · example.clock · 1.0.0");
        Market("description", "在桌面显示当前时间和本次游戏时长。"); Market("reviews", "暂无评价。");
        Market("security", "SHA-256  " + new string('a', 64));
        Market("install.allowed", "false"); Market("install.label", "下载并安装");
        Market("install.hint", "插件已获取。恢复插件组件后刷新详情再安装。");
        await capture("store-unavailable");
        Market("install.allowed"); Market("install.hint", "安装前会校验插件签名，并请你确认所需权限。");
        await capture("store-ready");
        Market("install.allowed", "false"); Market("claim.available"); Market("claim.product", "base");
        Market("install.hint", "未连接插件组件。可先免费获取，恢复组件后刷新详情再安装。");
        await capture("store-claim");
        activate("ui.page.back", null);
        AssertEqual("NscMarketCatalogPage", shell.Tree.Name(shell.Stage.Navigation.Current));
        activate("ui.page.back", null);
        AssertEqual("NexaMcMarketPage", shell.Tree.Name(shell.Stage.Navigation.Current));
    }

    private static void AssertStorePreview(XsrUiShell shell, XsrUiScene scene, string name)
    {
        bool HasAction(string command) => scene.Nodes.Any(n => n.IsEnabled && n.IsClickable
            && shell.Tree.GetComponent<XsrUiCommandBinding>(n.Entity)?.Command.Value == command);
        if (name is "store-home" or "store-signed-out" or "store-no-plugin")
        {
            var manager = FindByKey(shell, scene, "NscMarketPluginManage");
            AssertTrue(manager.IsClickable && manager.IsEnabled && HasAction("nsc.market.plugin.manage"));
            var destination = name == "store-signed-out" ? FindByKey(shell, scene, "NexaMcLoginCard")
                : scene.Nodes.Single(n => n.IsClickable && shell.Renderer.ReadIntentArgument(n.Entity) == "#NscMarketCatalogPage?argument=plugin");
            AssertTrue(manager.Rect.Y + manager.Rect.Height <= destination.Rect.Y);
            AssertEqual(name != "store-signed-out", scene.Nodes.Any(n => n.IsClickable
                && shell.Renderer.ReadIntentArgument(n.Entity) == "#NscMarketCatalogPage?argument=owned"));
            if (name == "store-no-plugin") AssertTrue(scene.Nodes.Any(n => n.Text?.Contains("未连接", StringComparison.Ordinal) == true));
        }
        if (name == "store-library")
        {
            var tab = scene.Nodes.Single(n => n.IsClickable && n.IsSelected
                && shell.Tree.GetComponent<XsrUiCommandBinding>(n.Entity)?.Command.Value == "nsc.market.navigate");
            AssertEqual("owned", shell.Renderer.ReadIntentArgument(tab.Entity));
            var search = FindByKey(shell, scene, "NscMarketSearch");
            AssertTrue(search.Rect.X >= tab.Rect.X + tab.Rect.Width && search.Rect.Width >= 72);
        }
        if (name is "store-ready" or "store-unavailable" or "store-claim")
        {
            AssertTrue(HasAction("nsc.market.plugin.manage"));
            AssertEqual(name == "store-ready", HasAction("nsc.market.install"));
            AssertEqual(name == "store-claim", HasAction("nsc.market.acquire"));
            if (name == "store-claim") AssertEqual("base", shell.Renderer.ReadIntentArgument(FindByKey(shell, scene, "NscMarketClaim").Entity));
        }
    }
}
