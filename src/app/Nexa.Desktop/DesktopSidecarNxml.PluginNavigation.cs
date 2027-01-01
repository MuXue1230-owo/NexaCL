using Nexa.Desktop.Ui;
using Nexa.Sidecar.Protocol;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop;

internal sealed partial class DesktopSidecarNxml
{
    private sealed partial class Session
    {
        private const string PluginPackage = "Nexa.Plugin.Sidecar";
        private const string ManagerPrefix = "#PluginManager_";
        private sealed record PluginOpen(Guid Parent, Guid Manager, XsrUiEntityId Focus, Task Command);
        private PluginOpen? _pluginOpen;

        private static bool IsPluginManager(XsrNxmlModuleView module) =>
            module.PackageName == PluginPackage && module.Source.Operation == SidecarNxmlOperation.Page &&
            module.Source.Target.StartsWith(ManagerPrefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(module.Source.Target.AsSpan(ManagerPrefix.Length), "N", out _);

        // Remember a return address only while an actual user action is awaiting
        // the Plugin peer. Neither side can nominate a foreign page or command.
        private void ObservePluginOpen(Guid exposure, DesktopUiIntent intent, Task command)
        {
            if (intent.Command.Value is not ("nsc.market.plugin.manage" or "nexa.plugins.manage")) return;
            _pluginOpen = null;
            if (command.IsCompleted || _snapshot is null || !CanSubmit(intent) ||
                !_pages.TryGetValue(exposure, out var origin) || !origin.Owns(intent.Source) ||
                origin.Root != _shell.Stage.Navigation.Current) return;
            var module = _snapshot.Modules.FirstOrDefault(m => m.Exposure == exposure);
            if (module is null) return;
            if (intent.Command.Value == "nexa.plugins.manage")
            {
                if (IsPluginManager(module)) _pluginOpen = new(exposure, default, intent.Source, command);
                return;
            }
            if (module.PackageName != MarketPackage ||
                module.Source.Target is not ("#NexaMcMarketPage" or "#NexaMcAccountPage" or DetailTarget)) return;
            var managers = _snapshot.Modules.Where(IsPluginManager).Take(2).ToArray();
            if (managers.Length == 1 && _pages.ContainsKey(managers[0].Exposure))
                _pluginOpen = new(exposure, managers[0].Exposure, intent.Source, command);
        }

        private void ExpirePluginOpen()
        {
            if (_pluginOpen is { } request && (request.Command.IsCompleted ||
                !_pages.TryGetValue(request.Parent, out var origin) || origin.Root != _shell.Stage.Navigation.Current ||
                !_shell.Tree.IsAlive(request.Focus) || !origin.Owns(request.Focus))) _pluginOpen = null;
        }

        private bool TryPushPluginPage(Guid exposure, PageInstance page, string target)
        {
            ExpirePluginOpen();
            var navigation = _shell.Stage.Navigation;
            if (_pluginOpen is not { } request || navigation.Contains(page.Root) || IsSubpage(page)) return false;
            if (request.Manager != default)
            {
                if (request.Manager != exposure) return false;
            }
            else if (!_owner.Runtime.TryResolvePage(request.Parent, target, out var child) || child?.Exposure != exposure)
                return false;
            _pluginOpen = null;
            navigation.Push(page.Root, request.Focus);
            return true;
        }
    }
}
