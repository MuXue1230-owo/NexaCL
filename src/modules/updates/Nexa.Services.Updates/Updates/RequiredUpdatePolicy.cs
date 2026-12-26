using System.Security.Cryptography;
using System.Text.Json;

namespace Nexa.Services.Updates;

/// <summary>A required update needs a second signed statement tied to the original release bytes.</summary>
internal static class RequiredUpdatePolicy
{
    internal const string Name = "Nexa-Update-Policy.json";

    internal static async Task<bool> AdmitAsync(HttpClient http, IUpdateSignatureVerifier verifier, NexaUpdateQuery query,
        string version, string portableFormat, string repository, string tag, JsonElement assets,
        GitHubUpdateDiscovery.AssetInfo installer, GitHubUpdateDiscovery.AssetInfo portable, CancellationToken token)
    {
        if (LauncherBuildIdentity.Parse(version).Channel != query.Channel
            || !assets.EnumerateArray().Any(asset => asset.GetProperty("name").GetString() == Name))
            return false;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var source = new GitHubUpdateReleaseSource(http);
            var policy = GitHubUpdateDiscovery.Asset(repository, assets, tag, Name);
            var signature = GitHubUpdateDiscovery.Asset(repository, assets, tag, Name + ".asc");
            var release = GitHubUpdateDiscovery.Asset(repository, assets, tag, "Nexa-Release.json");
            var releaseSignature = GitHubUpdateDiscovery.Asset(repository, assets, tag, "Nexa-Release.json.asc");
            Task<byte[]> Read(GitHubUpdateDiscovery.AssetInfo item) => source.ReadPolicyAssetAsync(repository, tag, item, budget.Token);
            byte[] statement = await Read(policy).ConfigureAwait(false);
            using var content = new MemoryStream(statement, writable: false);
            using var detached = new MemoryStream(await Read(signature).ConfigureAwait(false), writable: false);
            await verifier.VerifyAsync(content, detached, budget.Token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(statement, new JsonDocumentOptions { MaxDepth = 2 });
            var root = document.RootElement;
            // Exactly six distinct mandatory members. Unknown or duplicate keys cannot pass.
            if (root.EnumerateObject().Count() != 6 || root.GetProperty("schemaVersion").GetInt32() != 1
                || root.GetProperty("product").GetString() != "nexacl" || !root.GetProperty("required").GetBoolean()
                || root.GetProperty("version").GetString() != version || root.GetProperty("channel").GetString() != query.Channel)
                return false;
            string? expected = root.GetProperty("manifestSha256").GetString();
            byte[] manifest = await Read(release).ConfigureAwait(false);
            if (expected != Convert.ToHexStringLower(SHA256.HashData(manifest))) return false;
            // The protected helper independently enforces its durable high-water mark during installation.
            var identity = new UpdateBuildIdentity(query.CurrentVersion, query.RuntimeIdentifier, "nativeaot-self-contained", "Release");
            var verified = await VerifiedReleasePackage.VerifyAsync(manifest, await Read(releaseSignature).ConfigureAwait(false),
                identity, query.Channel, query.CurrentVersion, portableFormat, verifier, budget.Token).ConfigureAwait(false);
            if (verified.Version != version || verified.Name != portable.Name || verified.Size != portable.Size) return false;
            using var signed = JsonDocument.Parse(manifest);
            var packages = signed.RootElement.GetProperty("assets");
            return Matches(packages, installer) && Matches(packages, portable);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
        {
            // Missing proof, inaccessible crypto and an expired fetch budget all
            // retain normal optional discovery and never grant install authority.
            return false;
        }
    }

    private static bool Matches(JsonElement packages, GitHubUpdateDiscovery.AssetInfo asset)
    {
        foreach (var item in packages.EnumerateArray())
            if (item.GetProperty("name").GetString() == asset.Name)
                return item.GetProperty("size").GetInt64() == asset.Size
                    && (asset.Digest is null || asset.Digest == "sha256:" + item.GetProperty("sha256").GetString());
        return false;
    }
}
