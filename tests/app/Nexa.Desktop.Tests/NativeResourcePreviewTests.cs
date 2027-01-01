using System.Globalization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Nexa.Desktop.Ui;
using Nexa.Services.Minecraft;
using Nexa.Services.Minecraft.Management;
using Nexa.Services.Resources;
using Nexa.Services.Settings;
using Nexa.Xsr;
using Nexa.Xsr.Renderer;
using Nexa.Xsr.Renderer.Backend.Avalonia;
using Nexa.Xsr.Runtime;

namespace Nexa.Desktop.Tests;

internal static partial class Program
{
    private static readonly string[] PreviewResourceNames = ["流畅渲染", "内存优化", "光照修复", "视距优化", "加载加速", "界面增强", "资源索引", "方块工具", "世界辅助", "性能观测"];
    private static readonly string[] PreviewResourceDescriptions =
    [
        "优化区块渲染，减少快速移动时的画面卡顿。", "压缩重复的方块数据，降低大型整合包的内存占用。", "改善阴影边界，修复洞穴入口的亮度闪烁。",
        "在远处保留地形轮廓，按距离调整细节。", "让世界加载更快，支持在后台预读常用资源。", "为物品栏和工具提示增加快捷操作。"
    ];
    private static readonly string[] PreviewResourceGames = ["1.21.1"], PreviewResourceLoaders = ["Fabric"];
    private static int RunNativeResourcePreview(string theme, string outputDirectory) =>
        RunNativeResourcePreviewAsync(theme, Path.GetFullPath(outputDirectory)).GetAwaiter().GetResult();

    private static async Task<int> RunNativeResourcePreviewAsync(string theme, string outputDirectory)
    {
        if (theme is not ("light" or "dark")) throw new ArgumentException("Preview theme must be light or dark.", nameof(theme));
        Directory.CreateDirectory(outputDirectory);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        XsrUiThemeMode mode = theme == "dark" ? XsrUiThemeMode.Dark : XsrUiThemeMode.Light;
        await using var startup = await AvaloniaUiStartupSession.StartWithAppearanceAsync([], disableHardwareAcceleration: true,
            new AvaloniaUiStartupAppearance(mode, ReducedMotion: false), cancellationToken: timeout.Token);
        NativeResourcePreviewHarness? harness = null;
        DefaultPreviewTheme? previewTheme = null;
        AvaloniaUiShellWindow? window = null;
        AvaloniaUiSceneSurface? surface = null;
        Task<int>? nativeLifetime = null;
        Pointer? pointer = null;
        var actions = new AvaloniaUiPlatformActions();
        actions.SetDesktopPolicy(new(TrayEnabled: false));
        int outcome = 1;
        try
        {
            await startup.InvokeAsync(async () =>
            {
                harness = new();
                var policy = harness.Fixture.Foundation.Host.SettingsPolicy;
                AssertTrue(policy.Set(new("general.language", SettingsLayer.Global, new(SettingsOverrideMode.Custom, "zh-Hans"))).IsSuccess);
                AssertTrue(policy.Set(new("appearance.theme-mode", SettingsLayer.Global, new(SettingsOverrideMode.Custom, theme == "dark" ? "1" : "0"))).IsSuccess);
                previewTheme = await DefaultPreviewTheme.LoadAsync(harness.Fixture, actions);
                pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
            }, timeout.Token);
            var h = harness!;
            await startup.PrepareShellAsync(h.Fixture.Shell, actions, timeout.Token);
            await startup.WarmUpShellAsync(h.Fixture.Shell, timeout.Token);
            nativeLifetime = Task.Run(() => AvaloniaUiShellHost.Run(h.Fixture.Shell, platformActions: actions));
            await Eventually(() =>
            {
                if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop
                    || desktop.MainWindow is not AvaloniaUiShellWindow nativeWindow || !nativeWindow.IsVisible) return false;
                window = nativeWindow;
                surface = nativeWindow.GetVisualDescendants().OfType<AvaloniaUiSceneSurface>().Single();
                nativeWindow.UpdateLayout(); surface.CommitScene();
                return surface.Scene is { Count: > 0 } && surface.Scene.Nodes.Any(node => node.ProgressRing is not null);
            });
            var nativeSurface = surface!;
            var nativeWindow = window!;
            XsrUiEntityId list = h.Page.Find("ResourceList");
            await startup.InvokeAsync(() => AssertEqual(theme == "dark", h.Fixture.Shell.Renderer.ColorScheme.IsDark), timeout.Token);
            await CaptureStage("initial-loading");
            await startup.InvokeAsync(() => h.Complete(0, hasMore: true), timeout.Token);
            await Eventually(() => h.Rows.Length > 0 && nativeSurface.Scene!.Nodes.Any(n =>
                n.Entity == h.Page.Find("ResourceQuickDownload.Preview00") && n.Text == "更新"));
            await CaptureStage("list-initial");
            await startup.InvokeAsync(() => Click(h.Page.Find("ResourceCurrentInstance")), timeout.Token);
            await Eventually(() => nativeSurface.Scene!.Nodes.Any(n => h.Fixture.Shell.Tree.Name(n.Entity) == "ResourceFilterOption.1"));
            await CaptureStage("target");
            await startup.InvokeAsync(() => Click(h.Page.Find("ResourceFilterOption.Follow")), timeout.Token);
            await Eventually(() => nativeSurface.Scene!.Nodes.All(n => h.Fixture.Shell.Tree.Name(n.Entity) != "ResourceFilterOption.1"));
            double originalWidth = 0;
            await startup.InvokeAsync(() => { originalWidth = nativeWindow.Width; nativeWindow.Width = 800; nativeWindow.UpdateLayout(); nativeSurface.CommitScene(); }, timeout.Token);
            await CaptureStage("list-narrow");
            await startup.InvokeAsync(() => { nativeWindow.Width = originalWidth; nativeWindow.UpdateLayout(); nativeSurface.CommitScene(); }, timeout.Token);
            await ScrollUntilPage(1);
            await CaptureStage("append-loading");
            double firstOffset = 0;
            XsrUiEntityId firstAnchor = default;
            await startup.InvokeAsync(() =>
            {
                firstOffset = Snapshot().OffsetY;
                firstAnchor = h.Rows.Last();
                AssertEqual(2, h.Reads.Count);
                h.Complete(1, hasMore: true);
            }, timeout.Token);
            await Eventually(() => h.Fixture.Shell.Tree.GetComponent<XsrUiInput>(h.Page.Find("ResourceNext"))!.Enabled);
            await startup.InvokeAsync(() =>
            {
                AssertTrue(h.Rows.Contains(firstAnchor)); AssertClose(firstOffset, Snapshot().OffsetY);
                AssertEqual(2, h.Reads.Count);
            }, timeout.Token);
            await CaptureStage("appended");
            await ScrollUntilPage(2);
            await CaptureStage("next-loading");
            double secondOffset = 0;
            XsrUiEntityId secondAnchor = default;
            await startup.InvokeAsync(() =>
            {
                secondOffset = Snapshot().OffsetY; secondAnchor = h.Rows.Last();
                h.Reads[2].Reply.SetResult(XsrResult.Failure<ResourceSearchResult>(new(XsrErrorKind.Rejected,
                    XsrSemanticId.Parse("fixture.preview.resource.offline"), "Controlled unavailable provider")));
            }, timeout.Token);
            await Eventually(() => h.Fixture.Shell.Tree.GetComponent<XsrUiInput>(h.Page.Find("ResourceNext"))!.Enabled);
            await CaptureStage("failed");
            await startup.InvokeAsync(() =>
            {
                AssertEqual(3, h.Reads.Count); AssertTrue(h.Rows.Contains(secondAnchor)); AssertClose(secondOffset, Snapshot().OffsetY);
                Click(h.Page.Find("ResourceNext"));
            }, timeout.Token);
            await Eventually(() => h.Reads.Count == 4);
            await CaptureStage("retry-loading");
            await startup.InvokeAsync(() =>
            {
                AssertEqual(h.Reads[2].Query, h.Reads[3].Query);
                h.Complete(3, hasMore: false);
            }, timeout.Token);
            await Eventually(() => !h.Fixture.Shell.Tree.GetComponent<XsrUiInput>(h.Page.Find("ResourceNext"))!.Enabled
                && Snapshot().ContentHeight > Snapshot().ViewportHeight * 2);
            await CaptureStage("retry-success");
            await startup.InvokeAsync(() =>
            {
                AssertTrue(h.Rows.Contains(secondAnchor)); AssertClose(secondOffset, Snapshot().OffsetY);
                AssertTrue(h.Reads.Select(read => read.Query.Page).SequenceEqual(NativeResourceExpectedPages));
                var scene = nativeSurface.Scene!;
                var details = scene.Nodes.First(node => h.Fixture.Shell.Tree.Name(node.Entity).StartsWith("ResourceDetails.", StringComparison.Ordinal)
                    && node.Rect.Y >= scene.Nodes.Single(item => item.Entity == list).Rect.Y
                    && node.Rect.Y + node.Rect.Height <= scene.Nodes.Single(item => item.Entity == list).Rect.Y + Snapshot().ViewportHeight);
                Click(details.Entity);
            }, timeout.Token);
            await Eventually(() => h.Fixture.Shell.Stage.Navigation.Current == h.Page.DetailPage
                && nativeSurface.Scene!.Nodes.Any(node => node.Text?.Contains("MIT · 受控预览资料", StringComparison.Ordinal) == true));
            await CaptureStage("detail");
            await startup.InvokeAsync(() => Click(h.Page.Find("ResourceSourceMirror")), timeout.Token);
            await CaptureStage("detail-mirror");
            await startup.InvokeAsync(() =>
            {
                var back = nativeSurface.Scene!.Nodes.Single(node => h.Fixture.Shell.Tree.Name(node.Entity) == "TitleBack");
                Click(back.Entity);
            }, timeout.Token);
            await Eventually(() => h.Fixture.Shell.Stage.Navigation.Current == h.Page.Page);
            await startup.InvokeAsync(() =>
            {
                AssertTrue(h.Rows.Contains(secondAnchor)); AssertClose(secondOffset, Snapshot().OffsetY);
                AssertEqual(4, h.Reads.Count);
            }, timeout.Token);
            await CaptureStage("back");
            await startup.InvokeAsync(() =>
            {
                h.Page.ConfigureCatalogSources(() => (true, true));
                Click(h.Page.Find("ResourceOrder.1"));
            }, timeout.Token);
            await Eventually(() => h.Reads.Count == 6);
            await startup.InvokeAsync(h.CompleteDownloadOrder, timeout.Token);
            await Eventually(() => h.Rows.Length == 6 && nativeSurface.Scene!.Nodes.Any(n =>
                n.Text?.Contains(ResourcesPageController.FormatDownloads(850_000), StringComparison.Ordinal) == true));
            await startup.InvokeAsync(() =>
            {
                AssertEqual("ResourceProject.Preview00", h.Fixture.Shell.Tree.Name(h.Rows[0]));
                AssertEqual("ResourceProject.Preview01", h.Fixture.Shell.Tree.Name(h.Rows[1]));
            }, timeout.Token);
            await CaptureStage("ranked");
            await startup.InvokeAsync(() =>
            {
                var capsule = nativeSurface.Scene!.Nodes.Single(n => n.Entity == h.Page.Find("ResourceQuickDownload.Preview03"));
                AssertTrue(capsule.VisualStyle.HoverExpand);
                AssertTrue(h.Fixture.Shell.Renderer.PointerMoved(new(capsule.Rect.X + capsule.Rect.Width / 2, capsule.Rect.Y + capsule.Rect.Height / 2)));
            }, timeout.Token);
            await Eventually(() => nativeSurface.Scene!.Nodes.Any(n => n.Entity == h.Page.Find("ResourceQuickDownload.Preview03")
                && n.IsHovered && n.Rect.Width > n.Rect.Height));
            await CaptureStage("install");
            await startup.InvokeAsync(() => Click(h.Page.Find("ResourceLayout")), timeout.Token);
            await Eventually(() => h.Rows.Length == 6 && h.Fixture.Shell.Renderer.TryGetVirtualLayoutMetrics(list, out var m)
                && m.Kind == XsrUiVirtualLayoutKind.Waterfall);
            await CaptureStage("tiles");
            await startup.InvokeAsync(() => AssertEqual(6, h.Reads.Count), timeout.Token);
            outcome = 0;

            XsrUiScrollSnapshot Snapshot()
            {
                AssertTrue(h.Fixture.Shell.Renderer.TryGetScrollSnapshot(list, out var snapshot));
                return snapshot;
            }

            async Task ScrollUntilPage(int page)
            {
                // Intermediate committed frames show actual scrolling rather than a single jump.
                while (true)
                {
                    bool admitted = false;
                    await startup.InvokeAsync(() =>
                    {
                        var bounds = nativeSurface.Scene!.Nodes.Single(node => node.Entity == list).Rect;
                        var point = nativeSurface.TranslatePoint(new Point(bounds.X + 24, bounds.Y + 24), nativeWindow)!.Value;
                        nativeSurface.RaiseEvent(new PointerWheelEventArgs(nativeSurface, pointer!, nativeWindow, point, 0,
                            default, KeyModifiers.None, new Vector(0, -3)));
                        nativeSurface.CommitScene();
                        admitted = h.Reads.Any(read => read.Query.Page == page);
                    }, timeout.Token);
                    if (admitted) return;
                    await Task.Delay(55, timeout.Token);
                }
            }

            void Click(XsrUiEntityId entity)
            {
                var bounds = nativeSurface.Scene!.Nodes.Single(node => node.Entity == entity).Rect;
                var point = nativeSurface.TranslatePoint(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), nativeWindow)!.Value;
                var press = new PointerPressedEventArgs(nativeSurface, pointer!, nativeWindow, point, 0,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None);
                nativeSurface.RaiseEvent(press); AssertTrue(press.Handled);
                var release = new PointerReleasedEventArgs(nativeSurface, pointer!, nativeWindow, point, 1,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left);
                nativeSurface.RaiseEvent(release); AssertTrue(release.Handled);
            }

            async Task CaptureStage(string stage)
            {
                // Navigation can admit the destination before the native transition has painted it.
                if (stage is "detail" or "back" or "ranked" or "tiles" or "detail-mirror" or "install")
                    await Eventually(() => AvaloniaUiRuntimeDiagnostics.Capture().ActiveMotionTracks == 0);
                string? marker = null;
                await startup.InvokeAsync(() =>
                {
                    nativeSurface.CommitScene(); nativeWindow.UpdateLayout();
                    PixelPoint origin = nativeWindow.PointToScreen(default);
                    int width = (int)Math.Ceiling(nativeWindow.ClientSize.Width * nativeWindow.RenderScaling);
                    int height = (int)Math.Ceiling(nativeWindow.ClientSize.Height * nativeWindow.RenderScaling);
                    using var frame = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96 * nativeWindow.RenderScaling, 96 * nativeWindow.RenderScaling));
                    frame.Render(nativeWindow);
                    frame.Save(Path.Combine(outputDirectory, stage + ".png"), PngBitmapEncoderOptions.Default);
                    marker = string.Join('\t', stage, origin.X.ToString(CultureInfo.InvariantCulture), origin.Y.ToString(CultureInfo.InvariantCulture),
                        width.ToString(CultureInfo.InvariantCulture), height.ToString(CultureInfo.InvariantCulture), theme) + "\n";
                }, timeout.Token);
                string path = Path.Combine(outputDirectory, "resource-preview.marker.tsv");
                string temporary = path + ".tmp";
                await File.WriteAllTextAsync(temporary, marker!, timeout.Token); File.Move(temporary, path, overwrite: true);
                Console.WriteLine("RESOURCE_PREVIEW_STAGE\t" + marker!.TrimEnd());
                // This is preview choreography after capture, not a test timing assertion.
                await Task.Delay(800, timeout.Token);
            }

            async Task Eventually(Func<bool> condition)
            {
                while (true)
                {
                    bool ready = false;
                    await startup.InvokeAsync(() => { surface?.CommitScene(); ready = condition(); }, timeout.Token);
                    if (ready) return;
                    await Task.Delay(10, timeout.Token);
                }
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
        {
            Console.Error.WriteLine("FAIL: native resource preview\n" + error); outcome = 1;
        }
        finally
        {
            if (previewTheme is not null) await previewTheme.DisposeAsync();
            if (!startup.Completion.IsCompleted)
                await Dispatcher.UIThread.InvokeAsync(() => { window?.Close(); harness?.Dispose(); pointer?.Dispose(); });
            else { harness?.Dispose(); pointer?.Dispose(); }
            if (nativeLifetime is not null) AssertEqual(0, await nativeLifetime.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        Console.WriteLine(outcome == 0 ? "PASS: native resource preview with controlled fixture data and native render captures." : "FAIL: resource preview did not complete.");
        return outcome;
    }

    private sealed class NativeResourcePreviewHarness : IDisposable
    {
        internal LaunchPageFixture Fixture { get; } = new(new ImmediateInstanceSource([]));
        internal List<ContinuousResourceRead> Reads { get; } = [];
        internal ResourcesPageController Page { get; }
        private readonly Dictionary<string, ResourceProject> _projects = new(StringComparer.Ordinal);
        internal XsrUiEntityId[] Rows => ResourceCards(Fixture.Shell, Page.Find("ResourceList"));

        internal NativeResourcePreviewHarness()
        {
            var queries = new XsrQueryRouterBuilder();
            queries.Register<ResourceSearchQuery, ResourceSearchResult>(ResourceCatalogContract.Search, async (query, token) =>
            {
                var read = new ContinuousResourceRead(query, token); Reads.Add(read); return await read.Reply.Task;
            });
            queries.Register<ResourceDetailQuery, ResourceDetail>(ResourceCatalogContract.Detail, (query, _) =>
            {
                var project = _projects[query.ProjectId];
                ResourceVersion[] versions = [new("preview-stable", "稳定预览版本 1.3.0", "1.3.0", "正式版", PreviewResourceGames, PreviewResourceLoaders, "2026-10-09", project.Website)
                    { Provider = ResourceProvider.Modrinth, ProjectId = project.Id, File = new("sample.jar", "https://cdn.modrinth.com/data/" + project.Id + "/versions/V1/sample.jar", 100, null, new string('a', 128)) },
                    new("preview-beta", "测试预览版本 1.4.0", "1.4.0", "Beta", PreviewResourceGames, PreviewResourceLoaders, "2026-10-08", project.Website)];
                return ValueTask.FromResult(XsrResult.Success(new ResourceDetail(project, "MIT · 受控预览资料", versions)
                { Notice = "此处使用受控测试目录资料，不代表在线资源站响应。" }));
            });
            var installed = new ResourceInstalledFile(new(ResourceProvider.Modrinth, "Preview00"), "v1", "render.jar", new('a', 128), true);
            var disabled = new ResourceInstalledFile(new(ResourceProvider.Modrinth, "Preview01"), "v1", "memory.jar.disabled", new('b', 128), false);
            var current = new ResourceInstalledFile(new(ResourceProvider.Modrinth, "Preview02"), "v1", "light.jar", new('c', 128), true);
            var context = new ResourceInstanceContext("1.21.1", "fabric", [installed, disabled, current], null)
            { ModFiles = [new(installed.FileName, 100, 1), new(disabled.FileName, 100, 2), new(current.FileName, 100, 3)] };
            queries.Register<ResourceInstanceQuery, ResourceInstanceContext>(ResourceCatalogContract.Instance,
                (_, _) => ValueTask.FromResult(XsrResult.Success(context)));
            queries.Register<ResourceContentOnlineBatchQuery, ResourceContentOnlineBatch>(ResourceCatalogContract.ContentOnlineBatch, (query, _) =>
            {
                ResourceVersion version = new("v2", "v2", "v2", "Release", PreviewResourceGames, PreviewResourceLoaders, "", "")
                { ProjectId = installed.Source.ProjectId, File = new("new.jar", "https://example.invalid/new.jar", 128, null, new('d', 128)) };
                ResourceContentOnline update = new(null, "v1", [], null) { InstalledFiles = [installed], UpdateAvailable = true, UpdateVersion = version };
                var matches = query.Files.Where(file => file.Name == installed.FileName).Select(file => new ResourceContentOnlineMatch(file, update)).ToArray();
                return ValueTask.FromResult(XsrResult.Success(new ResourceContentOnlineBatch(matches)));
            });
            var commands = new XsrCommandRouterBuilder();
            commands.Register<InstanceModEnabledCommand>(InstanceManagementContract.SetModEnabled, (_, _) => throw new InvalidOperationException());
            commands.Register<ResourceContentUpdateCommand>(ResourceCatalogContract.UpdateContent, (_, _) => throw new InvalidOperationException());
            var router = commands.Build(new NoopDispatchObserver());
            MinecraftLibrarySnapshot library = new(1, [], Path.GetTempPath(),
                [Instance("1.21.1 Fabric"), Instance("1.20.1 Forge"), Instance("26.1")], "1.21.1 Fabric", false);
            Page = new(Fixture.Shell, Fixture.Intents, queries.Build(new NoopDispatchObserver()), Fixture.Store, _ => { }, regionalPolicy: new("CN"), inlineTranslations: true);
            Page.ConfigureInstallTargets(() => library, router);
            Page.ConfigureDownloads(router, () => throw new InvalidOperationException(), Fixture.Feedback);
            Fixture.Controller.ResourcesPage = Page.Page;
            Fixture.Shell.Renderer.ReducedMotion = false;
            Emit(Fixture.Intents, "ui.navigation.community");
            Fixture.Shell.Render(new(1100, 700));
            AssertEqual(1, Reads.Count);
        }

        internal void CompleteDownloadOrder()
        {
            // Two providers answer out of order. Only a verified cross-reference
            // moves the second Modrinth row ahead of the first.
            var first = _projects["Preview00"] with
            {
                Slug = "iris",
                Downloads = 460_000,
                Sources = [new(ResourceProvider.Modrinth, "Preview00")]
            };
            var companion = first with
            {
                Id = "455508",
                Slug = "irisshaders",
                Downloads = 390_000,
                Sources = [new(ResourceProvider.CurseForge, "455508")]
            };
            var single = _projects["Preview01"] with { Downloads = 650_000 };
            ResourceProject[] mr = [single, first, _projects["Preview02"] with { Downloads = 382_000 },
                _projects["Preview03"] with { Downloads = 240_000, Sources = [new(ResourceProvider.Modrinth, "Preview03")] },
                _projects["Preview04"] with { Downloads = 130_000 }, _projects["Preview05"] with { Downloads = 51_000 }];
            AssertEqual(ResourceProvider.Modrinth, Reads[4].Query.Provider!.Value);
            AssertEqual(ResourceProvider.CurseForge, Reads[5].Query.Provider!.Value);
            Reads[5].Reply.SetResult(XsrResult.Success(new ResourceSearchResult([companion], 1, 0) { HasMore = false }));
            Reads[4].Reply.SetResult(XsrResult.Success(new ResourceSearchResult(mr, mr.Length, 0) { HasMore = false }));
        }

        internal void Complete(int readIndex, bool hasMore)
        {
            int page = Reads[readIndex].Query.Page;
            var projects = Enumerable.Range(page * ResourceCatalogContract.PageSize, ResourceCatalogContract.PageSize).Select(index =>
            {
                string id = "Preview" + index.ToString("D2", CultureInfo.InvariantCulture);
                var project = new ResourceProject(id, PreviewResourceNames[index % PreviewResourceNames.Length] + " · " + (index + 1).ToString("D2", CultureInfo.InvariantCulture),
                    PreviewResourceDescriptions[index % PreviewResourceDescriptions.Length], "Nexa", 42000 + index * 1731, "https://example.invalid/resource-preview/" + id)
                {
                    Sources = index % 3 == 0 ? [new(ResourceProvider.Modrinth, id), new(ResourceProvider.CurseForge, (1000 + index).ToString(CultureInfo.InvariantCulture))]
                        : [new(ResourceProvider.Modrinth, id)],
                    Kind = ResourceKind.Mod
                };
                _projects[id] = project; return project;
            }).ToArray();
            Reads[readIndex].Reply.SetResult(XsrResult.Success(new ResourceSearchResult(projects, 60, page) { HasMore = hasMore }));
        }

        public void Dispose() { Page.Dispose(); Fixture.Dispose(); }
    }
}
