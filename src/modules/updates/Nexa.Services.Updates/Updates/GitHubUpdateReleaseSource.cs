using System.Net;

namespace Nexa.Services.Updates;

/// <summary>Independent publisher fetch: no caller URLs, credentials or tool paths.</summary>
public sealed class GitHubUpdateReleaseSource(HttpClient client) : IUpdateReleaseSource, IUpdateDeltaSource
{
    private static readonly string[] Repositories = [LauncherRepository.Url, LauncherRepository.UpdatesUrl, LauncherRepository.ArchivedUrl, LauncherRepository.LegacyUrl, LauncherRepository.HistoricalUrl];
    async Task<(byte[] Index, byte[] Signature)> IUpdateDeltaSource.ReadDeltaIndexAsync(string version, CancellationToken token)
    {
        UpdateHighWaterJournal.ParseVersion(version);
        return (await ReadBoundedAsync(version, "Nexa-Delta.json", token).ConfigureAwait(false),
            await ReadBoundedAsync(version, "Nexa-Delta.json.asc", token).ConfigureAwait(false));
    }
    public async Task<(byte[] Manifest, byte[] Signature)> ReadReleaseAsync(string version, CancellationToken token)
    {
        UpdateHighWaterJournal.ParseVersion(version);
        byte[] manifest = await ReadBoundedAsync(version, "Nexa-Release.json", token).ConfigureAwait(false);
        byte[] signature = await ReadBoundedAsync(version, "Nexa-Release.json.asc", token).ConfigureAwait(false);
        return (manifest, signature);
    }

    // Keep a policy and its proof on the exact catalog origin and tag. No
    // repository fallback, caller-supplied URLs or binary package downloads.
    internal async Task<byte[]> ReadPolicyAssetAsync(string repository, string tag,
        GitHubUpdateDiscovery.AssetInfo asset, CancellationToken token)
    {
        if (repository != LauncherRepository.Url && repository != LauncherRepository.UpdatesUrl)
            throw new InvalidDataException("更新策略来源无效。");
        UpdateHighWaterJournal.ParseVersion(tag.StartsWith('v') ? tag[1..] : tag);
        int limit = asset.Name switch
        {
            RequiredUpdatePolicy.Name => 1024,
            RequiredUpdatePolicy.Name + ".asc" or "Nexa-Release.json.asc" => 128 * 1024,
            "Nexa-Release.json" => 1024 * 1024,
            _ => throw new InvalidDataException("更新策略文件名无效。"),
        };
        if (asset.Size <= 0 || asset.Size > limit) throw new InvalidDataException("更新策略文件长度无效。");
        var uri = new Uri(repository + "/releases/download/" + tag + "/" + asset.Name);
        using var response = await SendAssetAsync(uri, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] bytes = new byte[(int)asset.Size];
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (await input.ReadAsync(new byte[1], token).ConfigureAwait(false) != 0)
            throw new InvalidDataException("更新策略文件超出声明长度。");
        return bytes;
    }
    public Task<Stream> OpenPackageAsync(string version, string name, CancellationToken token)
    {
        UpdateHighWaterJournal.ParseVersion(version);
        if (!name.StartsWith("Nexa-" + version + "-", StringComparison.Ordinal) || name.Any(c => c < 32 || "/\\:?&#".Contains(c)))
            throw new InvalidDataException("发布包名称无效。");
        return OpenAsync(version, name, token);
    }
    private async Task<Stream> OpenAsync(string version, string name, CancellationToken token)
    {
        foreach (string repository in Repositories)
            foreach (string tag in new[] { "v" + version, version })
            {
                HttpResponseMessage response = await SendAssetAsync(new Uri(repository + "/releases/download/" + tag + "/" + name), token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound) { response.Dispose(); continue; }
                try { response.EnsureSuccessStatusCode(); return new ResponseStream(await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false), response); }
                catch { response.Dispose(); throw; }
            }
        throw new FileNotFoundException("GitHub 发布缺少更新文件。");
    }
    private async Task<HttpResponseMessage> SendAssetAsync(Uri uri, CancellationToken token)
    {
        for (int redirects = 0; ; redirects++)
        {
            token.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("NexaCL-Update/1.0");
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            try
            {
                if (redirects >= 5 || response.Headers.Location is not { } location
                    || !Uri.TryCreate(uri, location, out var next) || next.Scheme != Uri.UriSchemeHttps
                    || next.Port != 443 || next.UserInfo.Length != 0 || next.Fragment.Length != 0
                    || next.IdnHost is not ("github.com" or "release-assets.githubusercontent.com"
                        or "objects.githubusercontent.com" or "github-releases.githubusercontent.com"))
                    throw new HttpRequestException("更新发布文件的重定向地址无效或次数超限。", null, response.StatusCode);
                uri = next;
            }
            finally { response.Dispose(); }
        }
    }

    private async Task<byte[]> ReadBoundedAsync(string version, string name, CancellationToken token)
    {
        using Stream input = await OpenAsync(version, name, token).ConfigureAwait(false);
        using var output = new MemoryStream();
        byte[] buffer = new byte[8192]; int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        { if (count > 1024 * 1024 - output.Length) throw new InvalidDataException("发布封套超过限制。"); output.Write(buffer, 0, count); }
        return output.ToArray();
    }
    private sealed class ResponseStream(Stream stream, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => stream.CanRead; public override bool CanWrite => false; public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => stream.ReadAsync(buffer, cancellationToken);
        public override void Flush() => throw new NotSupportedException(); public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { stream.Dispose(); response.Dispose(); } base.Dispose(disposing); }
    }
}
