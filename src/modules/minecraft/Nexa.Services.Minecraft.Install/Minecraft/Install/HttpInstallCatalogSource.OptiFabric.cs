using System.IO.Compression;
using System.Text.Json;
namespace Nexa.Services.Minecraft.Install;

public sealed partial class HttpInstallCatalogSource
{
    private async Task<IReadOnlyList<InstallCatalogVersion>> ReadOptiFabricAsync(string game, CancellationToken token)
    {
        var versions = await ReadCurseForgeAddonAsync(InstallLoader.OptiFabric, game, token).ConfigureAwait(false);
        if (versions.Count == 0) return [];
        using var direct = CatalogHttpFactory?.Invoke(false);
        using SemaphoreSlim gate = new(2);
        async Task<InstallCatalogVersion?> Read(InstallCatalogVersion version)
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!LiveCatalog && !CanUseMcim) return null;
                InstallDownload file = version.Downloads![0];
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using HttpResponseMessage response = await ReadLiveAddonFileAsync(direct ?? http, file.Url, timeout.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                const int maxBytes = 4 * 1024 * 1024;
                if (response.Content.Headers.ContentLength > maxBytes) throw new IOException("OptiFabric 文件过大。");
                await using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using MemoryStream memory = new();
                byte[] buffer = new byte[16384]; int read;
                while ((read = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    if (memory.Length + read > maxBytes) throw new IOException("OptiFabric 文件过大。");
                    memory.Write(buffer, 0, read);
                }
                memory.Position = 0;
                var integrity = await Nexa.Services.Files.ContentFingerprintReader.ReadAsync(memory, maxBytes, timeout.Token).ConfigureAwait(false);
                if (memory.Length != file.Size || !integrity.Sha1.Equals(file.Sha1, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("OptiFabric 文件校验失败。");
                memory.Position = 0;
                using ZipArchive archive = new(memory, ZipArchiveMode.Read);
                ZipArchiveEntry metadata = archive.GetEntry("fabric.mod.json") ?? throw new IOException("缺少 OptiFabric 模组元数据。");
                if (metadata.Length > 65536) throw new IOException("OptiFabric 元数据过大。");
                using Stream entry = metadata.Open();
                using JsonDocument json = await JsonDocument.ParseAsync(entry, cancellationToken: timeout.Token).ConfigureAwait(false);
                JsonElement root = json.RootElement;
                if (Text(root, "id") != "optifabric") throw new IOException("下载文件不是 OptiFabric 模组。");
                if (!root.TryGetProperty("depends", out JsonElement dependencies) && !root.TryGetProperty("requires", out dependencies))
                    throw new IOException("缺少 OptiFabric 依赖声明。");
                if (dependencies.TryGetProperty("minecraft", out JsonElement minecraft))
                {
                    bool allowed = minecraft.ValueKind == JsonValueKind.Array
                        ? minecraft.EnumerateArray().Any(item => InstallCompatibility.MatchesPredicate(game, item.GetString()))
                        : InstallCompatibility.MatchesPredicate(game, minecraft.GetString());
                    if (!allowed) return null;
                }
                string fabric = Text(dependencies, "fabricloader");
                if (fabric.Length == 0) throw new IOException("缺少 Fabric Loader 依赖声明。");
                return version with { Id = Text(root, "version"), FabricRequirement = fabric, Detail = "Fabric " + fabric };
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
            { return version with { Warning = "无法验证 OptiFabric 依赖，请重新获取版本信息。" }; }
            finally { gate.Release(); }
        }
        var results = await Task.WhenAll(versions.Select(Read)).ConfigureAwait(false);
        return Array.AsReadOnly(results.OfType<InstallCatalogVersion>().ToArray());
    }

    private static async Task<HttpResponseMessage> ReadLiveAddonFileAsync(HttpClient client, Uri original, CancellationToken token)
    {
        var current = original;
        for (int i = 0; i < 5; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd("NexaCL/2.0");
            request.Headers.CacheControl = new() { NoStore = true };
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            try
            {
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
                {
                    current = new Uri(current, next);
                    ResourceCatalogGateway.CheckFileRedirect(original, current);
                    response.Dispose();
                    continue;
                }
                if (response.RequestMessage?.RequestUri is { } final && final != original)
                    ResourceCatalogGateway.CheckFileRedirect(original, final);
                return response;
            }
            catch { response.Dispose(); throw; }
        }
        throw new InvalidDataException("附加组件下载重定向次数过多。");
    }
}
