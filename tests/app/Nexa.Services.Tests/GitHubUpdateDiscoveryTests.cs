using System.Net;
using System.Text.Json.Nodes;
using Nexa.Services.Updates;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private static JsonObject DistributionRelease(string version, string repository = LauncherRepository.Url)
    {
        string tag = "v" + version;
        JsonArray assets = [];
        foreach (string rid in new[] { "win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64" })
        {
            string[] formats = rid.StartsWith("win-", StringComparison.Ordinal) ? ["setup.exe", "portable.zip"]
                : rid.StartsWith("osx-", StringComparison.Ordinal) ? ["dmg", "portable.tar.gz"] : ["AppImage", "portable.tar.gz"];
            foreach (string format in formats)
            {
                string name = "Nexa-" + version + "-" + rid + "." + format;
                assets.Add((JsonNode)new JsonObject
                {
                    ["name"] = name,
                    ["size"] = 123,
                    ["browser_download_url"] = repository + "/releases/download/" + tag + "/" + name
                });
            }
        }
        return new()
        {
            ["tag_name"] = tag,
            ["draft"] = false,
            ["prerelease"] = version.Contains(".alpha.", StringComparison.Ordinal)
            || version.Contains(".beta.", StringComparison.Ordinal),
            ["html_url"] = repository + "/releases/tag/" + tag,
            ["assets"] = assets
        };
    }

    private static async ValueTask DedicatedUpdateDiscoverySelectsChannelsPlatformsAndNewerVersions()
    {
        using var handler = new DistributionDiscoveryHandler();
        using var http = new HttpClient(handler);
        var service = new NexaUpdateService(http);
        var draft = DistributionRelease("2.0.0.beta.3"); draft["draft"] = true;
        JsonArray releases = new(
            DistributionRelease("2.0.0.beta.1"),
            DistributionRelease("2.0.0.alpha.9"),
            draft,
            DistributionRelease("2.0.0.beta.2"));
        handler.Body = releases.ToJsonString();
        foreach (string rid in new[] { "win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64" })
            foreach (string channel in new[] { "alpha", "beta" })
            {
                var checkedRelease = await service.CheckAsync(new("2.0.0.alpha.7", rid, channel));
                AssertTrue(checkedRelease.IsSuccess);
                AssertEqual("2.0.0.beta.2", checkedRelease.Value!.Offer!.Version);
                AssertTrue(checkedRelease.Value.Offer.InstallerUrl.StartsWith(LauncherRepository.Url + "/releases/download/v2.0.0.beta.2/", StringComparison.Ordinal));
                AssertTrue(checkedRelease.Value.Offer.PortableUrl.EndsWith(rid.StartsWith("win-", StringComparison.Ordinal) ? ".portable.zip" : ".portable.tar.gz", StringComparison.Ordinal));
            }
        AssertEqual(0, handler.LegacyCalls);
        var stableOnly = await service.CheckAsync(new("2.0.0.alpha.7", "win-x64", "stable"));
        AssertTrue(stableOnly.IsSuccess); AssertTrue(stableOnly.Value!.Offer is null);
        AssertEqual(0, handler.LegacyCalls);
        releases.Add((JsonNode)DistributionRelease("2.0.0")); handler.Body = releases.ToJsonString();
        foreach (string channel in new[] { "alpha", "beta", "stable" })
            AssertEqual("2.0.0", (await service.CheckAsync(new("2.0.0.alpha.7", "win-x64", channel))).Value!.Offer!.Version);
        AssertTrue((await service.CheckAsync(new("2.0.0", "win-x64", "stable"))).Value!.Offer is null);
    }

    private static async ValueTask DedicatedUpdateDiscoveryCurrentReleaseDoesNotCallUnavailableLegacyApi()
    {
        using var handler = new DistributionDiscoveryHandler
        {
            Body = new JsonArray(DistributionRelease("2.0.0.alpha.8")).ToJsonString(),
            LegacyStatus = HttpStatusCode.ServiceUnavailable,
        };
        using var http = new HttpClient(handler);
        var service = new NexaUpdateService(http);
        foreach (string version in new[] { "2.0.0.alpha.8", "2.0.0.alpha.9" })
            foreach (string rid in new[] { "win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64" })
            {
                var result = await service.CheckAsync(new(version, rid, "alpha"));
                AssertTrue(result.IsSuccess);
                AssertTrue(result.Value!.Offer is null);
            }
        AssertEqual(0, handler.LegacyCalls);
        foreach (string body in new[] { "[]", new JsonArray(DistributionRelease("2.0.0.alpha.8")).ToJsonString() })
            foreach (string channel in new[] { "alpha", "beta", "stable" })
            {
                handler.Body = body;
                var result = await service.CheckAsync(new("2.0.0.alpha.8", "win-x64", channel));
                AssertTrue(result.IsSuccess);
                AssertTrue(result.Value!.Offer is null);
            }
        AssertEqual(0, handler.LegacyCalls);
    }

    private static async ValueTask DedicatedUpdateDiscoveryRejectsUntrustedMetadataWithoutFallback()
    {
        using var handler = new DistributionDiscoveryHandler();
        using var http = new HttpClient(handler);
        var service = new NexaUpdateService(http);
        foreach (Action<JsonObject> corrupt in new Action<JsonObject>[]
        {
            release => release["html_url"] = "https://github.com/another/project/releases/tag/v2.0.0.beta.1",
            release => release["html_url"] = LauncherRepository.UpdatesUrl + "/releases/tag/v2.0.0.beta.1",
            release => release["assets"]![0]!["browser_download_url"] = LauncherRepository.UpdatesUrl + "/releases/download/v2.0.0.beta.1/Nexa-2.0.0.beta.1-win-x64.setup.exe",
            release => release["prerelease"] = false,
            release => release["assets"]![0]!["browser_download_url"] = "https://example.com/setup.exe",
            release => release["assets"]![0]!["size"] = 0,
            release => release["assets"]!.AsArray().RemoveAt(1),
            release => release["assets"]!.AsArray().Add(release["assets"]![0]!.DeepClone()),
        })
        {
            var release = DistributionRelease("2.0.0.beta.1"); corrupt(release);
            handler.Body = new JsonArray(release).ToJsonString();
            AssertFalse((await service.CheckAsync(new("2.0.0.alpha.7", "win-x64", "alpha"))).IsSuccess);
        }
        foreach (HttpStatusCode status in new[] { HttpStatusCode.Forbidden, HttpStatusCode.InternalServerError })
        {
            handler.Status = status;
            AssertFalse((await service.CheckAsync(new("2.0.0.alpha.7", "win-x64", "alpha"))).IsSuccess);
        }
        handler.Status = HttpStatusCode.OK;
        handler.Body = new string(' ', 4 * 1024 * 1024 + 1);
        AssertFalse((await service.CheckAsync(new("2.0.0.alpha.7", "win-x64", "alpha"))).IsSuccess);
        AssertEqual(0, handler.LegacyCalls);
        AssertEqual(0, handler.MirrorCalls);
        handler.Status = HttpStatusCode.NotFound;
        handler.MirrorBody = new JsonArray(DistributionRelease("2.0.0.alpha.36", LauncherRepository.UpdatesUrl)).ToJsonString();
        var mirror = await service.CheckAsync(new("2.0.0.alpha.35", "win-x64", "alpha"));
        AssertTrue(mirror.IsSuccess);
        AssertTrue(mirror.Value!.Offer!.InstallerUrl.StartsWith(LauncherRepository.UpdatesUrl + "/releases/download/v2.0.0.alpha.36/", StringComparison.Ordinal));
        AssertEqual(1, handler.MirrorCalls);
        AssertEqual(0, handler.LegacyCalls);
        handler.MirrorBody = null;
        AssertTrue((await service.CheckAsync(new("2.0.0.alpha.7", "win-x64", "alpha"))).IsSuccess);
        AssertEqual(2, handler.MirrorCalls);
        AssertEqual(1, handler.LegacyCalls);
    }

    private static async ValueTask DedicatedUpdateDiscoveryPinsBoundedPages()
    {
        var query = new NexaUpdateQuery("2.0.0.alpha.35", "win-x64", "alpha");
        const string path = "https://api.github.com/repos/MuXue1230-owo/NexaCL/releases?per_page=10&page=";

        static HttpResponseMessage Page(string version, int count = 10, int padding = 0, bool more = true)
        {
            var rows = new JsonArray(DistributionRelease(version));
            while (rows.Count < count) rows.Add((JsonNode)new JsonObject { ["draft"] = true });
            var response = new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(new string(' ', padding) + rows.ToJsonString()) };
            if (more) response.Headers.TryAddWithoutValidation("Link", "<https://untrusted.invalid/?page=42>; rel=\"next\"");
            return response;
        }

        // More than 4 MiB in aggregate. A fourth page must never be requested.
        using (var pages = new CatalogPageHandler(n => Page("2.0.0.alpha." + (35 + n), padding: 1_400_000)))
        using (var http = new HttpClient(pages))
        {
            var result = await new NexaUpdateService(http).CheckAsync(query);
            AssertEqual("2.0.0.alpha.38", result.Value!.Offer!.Version);
            AssertTrue(pages.Reads.SequenceEqual(new[] { path + "1", path + "2", path + "3" }));
        }
        using (var single = new CatalogPageHandler(_ => Page("2.0.0.alpha.36", more: false)))
        using (var http = new HttpClient(single))
        {
            AssertTrue((await new NexaUpdateService(http).CheckAsync(query)).IsSuccess);
            AssertEqual(path + "1", single.Reads.Single());
        }
        foreach (var failure in new Func<HttpResponseMessage>[]
        {
            () => new HttpResponseMessage(HttpStatusCode.NotFound),
            () => new HttpResponseMessage(HttpStatusCode.Forbidden),
            () => Page("2.0.0.alpha.37", count: 11),
            () => Page("2.0.0.alpha.37", padding: 4 * 1024 * 1024),
        })
        {
            using var pages = new CatalogPageHandler(n => n == 1 ? Page("2.0.0.alpha.36") : failure());
            using var http = new HttpClient(pages);
            AssertFalse((await new NexaUpdateService(http).CheckAsync(query)).IsSuccess);
            AssertTrue(pages.Reads.SequenceEqual(new[] { path + "1", path + "2" }));
        }
    }

    private sealed class CatalogPageHandler(Func<int, HttpResponseMessage> page) : HttpMessageHandler
    {
        internal readonly List<string> Reads = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Reads.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(page(Reads.Count));
        }
    }

    private sealed class DistributionDiscoveryHandler : HttpMessageHandler
    {
        internal string Body = "[]";
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal int LegacyCalls, MirrorCalls;
        internal string? MirrorBody;
        internal HttpStatusCode LegacyStatus = HttpStatusCode.NoContent;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            AssertTrue(request.Headers.Authorization is null);
            if (request.RequestUri!.Host == "api.github.com")
            {
                AssertEqual("?per_page=10&page=1", request.RequestUri.Query);
                AssertTrue(request.Headers.UserAgent.Count > 0);
                if (request.RequestUri.AbsolutePath == "/repos/MuXue1230-owo/NexaCL-Update/releases")
                {
                    MirrorCalls++;
                    return Task.FromResult(MirrorBody is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                        : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(MirrorBody) });
                }
                AssertEqual("/repos/MuXue1230-owo/NexaCL/releases", request.RequestUri.AbsolutePath);
                return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Body) });
            }
            AssertEqual("https://api.pcln.top/v2/updates/latest", request.RequestUri.GetLeftPart(UriPartial.Path));
            LegacyCalls++;
            return Task.FromResult(new HttpResponseMessage(LegacyStatus));
        }
    }
}
