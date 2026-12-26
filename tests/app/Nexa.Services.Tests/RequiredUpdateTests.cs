using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nexa.Services.Updates;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private sealed class RequiredUpdateTransport(string repository) : HttpMessageHandler
    {
        internal const string Version = "2.0.0.alpha.6";
        internal const string Policy = "Nexa-Update-Policy.json";
        internal const string Release = "Nexa-Release.json";
        internal readonly Dictionary<string, byte[]> Files = [];
        internal readonly List<string> Reads = [];
        internal Action<JsonObject>? ChangeCatalog;
        internal int TargetPage;
        internal int CatalogReads;
        internal HttpStatusCode AssetStatus = HttpStatusCode.OK;
        internal string PolicyText = "";
        internal readonly byte[] Manifest = ReleaseManifestFixture();
        private readonly string _prefix = repository + "/releases/download/v" + Version + "/";

        internal void Seed(Func<byte[], string> sign, string? text = null)
        {
            PolicyText = text ?? new JsonObject
            {
                ["schemaVersion"] = 1,
                ["product"] = "nexacl",
                ["version"] = Version,
                ["channel"] = "alpha",
                ["required"] = true,
                ["manifestSha256"] = Convert.ToHexStringLower(SHA256.HashData(Manifest)),
            }.ToJsonString();
            Files[Policy] = Encoding.UTF8.GetBytes(PolicyText);
            Files[Policy + ".asc"] = Encoding.ASCII.GetBytes(sign(Files[Policy]));
            Files[Release] = Manifest;
            Files[Release + ".asc"] = Encoding.ASCII.GetBytes(sign(Manifest));
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.RequestUri!.Host == "api.github.com")
            {
                if (repository == LauncherRepository.UpdatesUrl && !request.RequestUri.AbsolutePath.Contains("NexaCL-Update/", StringComparison.Ordinal))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                var target = DistributionRelease(Version, repository);
                target["required"] = true; // untrusted routing data
                var assets = target["assets"]!.AsArray();
                foreach (var asset in assets) asset!["size"] = "publisher fixture package\n"u8.Length;
                foreach (var file in Files)
                    assets.Add((JsonNode)new JsonObject { ["name"] = file.Key, ["size"] = file.Value.Length, ["browser_download_url"] = _prefix + file.Key });
                ChangeCatalog?.Invoke(target);
                var retired = DistributionRelease("2.0.0.alpha.5", repository);
                retired["assets"] = new JsonArray();
                var rows = new JsonArray(retired);
                bool first = request.RequestUri.Query == "?per_page=10&page=1";
                if (!first) AssertEqual("?per_page=10&page=2", request.RequestUri.Query);
                if (TargetPage == 0 || TargetPage == (first ? 1 : 2)) rows.Add((JsonNode)target);
                if (TargetPage != 0 && first)
                    while (rows.Count < 10) rows.Add((JsonNode)new JsonObject { ["draft"] = true });
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(rows.ToJsonString()) };
                if (TargetPage != 0 && first)
                    response.Headers.TryAddWithoutValidation("Link", "<https://untrusted.invalid/>; rel=\"next\"");
                CatalogReads++;
                return Task.FromResult(response);
            }
            string url = request.RequestUri.AbsoluteUri;
            Reads.Add(url);
            if (request.Method != HttpMethod.Get || !url.StartsWith(_prefix, StringComparison.Ordinal)
                || !Files.TryGetValue(url[_prefix.Length..], out var fileBytes))
                throw new InvalidOperationException("Only declared proofs may be downloaded");
            return Task.FromResult(new HttpResponseMessage(AssetStatus) { Content = new ByteArrayContent(fileBytes) });
        }
    }

    private static async ValueTask RequiredUpdateAdmitsOnlySignedNewerRelease()
    {
        var key = GenerateSigningKey();
        foreach (string repository in new[] { LauncherRepository.Url, LauncherRepository.UpdatesUrl })
        {
            using var transport = new RequiredUpdateTransport(repository) { TargetPage = repository == LauncherRepository.Url ? 1 : 2 };
            transport.Seed(bytes => key.Sign(bytes));
            using var http = new HttpClient(transport);
            var service = new NexaUpdateService(http) { ReleaseVerifier = new UpdateGpgVerifier(key.ArmoredKey, key.Fingerprint) };
            foreach (string rid in new[] { "win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64" })
            {
                transport.Reads.Clear();
                transport.CatalogReads = 0;
                var result = await service.CheckAsync(new("2.0.0.alpha.4", rid, "alpha"));
                AssertTrue(result.IsSuccess && result.Value!.Offer?.IsRequired == true);
                AssertEqual(2, transport.CatalogReads);
                AssertEqual(4, transport.Reads.Count);
                AssertTrue(transport.Reads.All(url => url.StartsWith(repository + "/releases/download/v2.0.0.alpha.6/Nexa-", StringComparison.Ordinal)));
            }
            transport.Reads.Clear();
            foreach (var query in new NexaUpdateQuery[]
            {
                new("2.0.0.alpha.6", "win-x64", "alpha"), new("2.0.0.alpha.7", "win-x64", "alpha"),
                new("2.0.0.alpha.5", "win-x64", "stable"), new("2.0.0.alpha.5", "win-x64", "beta"),
                new("2.0.0.ci.abcdef", "win-x64", "alpha"),
            })
                AssertFalse((await service.CheckAsync(query)).Value!.Offer?.IsRequired == true);
            AssertEqual(0, transport.Reads.Count);
        }
    }

    private static async ValueTask RequiredUpdateIgnoresInvalidProof()
    {
        const string policy = RequiredUpdateTransport.Policy, release = RequiredUpdateTransport.Release;
        var key = GenerateSigningKey();
        using var transport = new RequiredUpdateTransport(LauncherRepository.Url);
        using var http = new HttpClient(transport);
        var query = new NexaUpdateQuery("2.0.0.alpha.5", "win-x64", "alpha");
        var service = new NexaUpdateService(http) { ReleaseVerifier = new UpdateGpgVerifier(key.ArmoredKey, key.Fingerprint) };
        async Task Optional()
        {
            var result = await service.CheckAsync(query);
            AssertTrue(result.IsSuccess && result.Value!.Offer is { IsRequired: false });
        }
        await Optional();
        transport.Seed(bytes => key.Sign(bytes));
        AssertFalse((await new NexaUpdateService(http).CheckAsync(query)).Value!.Offer!.IsRequired);
        AssertEqual(0, transport.Reads.Count);
        string valid = transport.PolicyText;
        foreach (var invalid in new[]
        {
            valid.Replace("alpha.6", "alpha.7"), valid.Replace("\"alpha\"", "\"stable\""),
            valid.Replace("true", "false"), valid.Replace("nexacl", "other"),
            valid.Replace("manifestSha256\":\"", "manifestSha256\":\"00"),
            valid.Replace("{", "{\"required\":true,"), valid.Replace("{", "{\"unexpected\":1,"),
            new string(' ', 1025),
        })
        {
            transport.Seed(bytes => key.Sign(bytes), invalid);
            await Optional();
        }
        foreach (string name in new[] { policy, policy + ".asc", release, release + ".asc" })
        {
            transport.Seed(bytes => key.Sign(bytes));
            transport.Files[name] = "tampered"u8.ToArray();
            await Optional();
            transport.Files.Remove(name);
            await Optional();
        }
        transport.Seed(bytes => key.Sign(bytes));
        transport.ChangeCatalog = row => row["assets"]![0]!["size"] = 999;
        await Optional();
        transport.ChangeCatalog = row => row["assets"]![1]!["digest"] = "sha256:" + new string('0', 64);
        await Optional();
        transport.ChangeCatalog = row => row["assets"]!.AsArray().Single(a => a!["name"]!.GetValue<string>() == policy)!
            ["browser_download_url"] = "https://untrusted.invalid/policy";
        transport.Reads.Clear();
        await Optional();
        AssertEqual(0, transport.Reads.Count);
        transport.ChangeCatalog = null;
        transport.AssetStatus = HttpStatusCode.ServiceUnavailable;
        await Optional();
        transport.AssetStatus = HttpStatusCode.OK;
        AssertTrue((await service.CheckAsync(query)).Value!.Offer!.IsRequired);
    }
}
