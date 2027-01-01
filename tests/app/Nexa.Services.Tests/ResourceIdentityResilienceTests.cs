using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Nexa.Services.Resources;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private static async ValueTask ResourceIdentityMalformedProviderPreservesHealthySource()
    {
        string root = CreateTempDirectory();
        try
        {
            string instance = ResourceInstanceFixture(root);
            string directory = Path.Combine(instance, "mods"); Directory.CreateDirectory(directory);
            byte[] bytes = "a b\r\nc"u8.ToArray();
            await File.WriteAllBytesAsync(Path.Combine(directory, "fixture.jar"), bytes);
            string sha512 = Convert.ToHexString(SHA512.HashData(bytes)).ToLowerInvariant();
            byte[] unknown = ResourceJar("not-on-modrinth");
            string local = Path.Combine(directory, "unknown.jar.disabled");
            await File.WriteAllBytesAsync(local, unknown);
            string other = Convert.ToHexStringLower(SHA512.HashData(unknown));
            foreach (string malformed in new[] { "null", "{}", "{\"id\":2}", "{\"project_id\":\"?\",\"id\":\"A\"}",
                "{\"id\":\"X\",\"project_id\":\"Y\",\"files\":[{\"hashes\":{\"sha512\":\"invalid\"}}]}" })
            {
                int calls = 0;
                using var http = new HttpClient(new ResourceHttp(request =>
                {
                    calls++;
                    AssertTrue(request.RequestUri!.AbsolutePath.EndsWith("/version_files", StringComparison.Ordinal));
                    AssertFalse(request.Headers.Contains("x-api-key"));
                    string body = new JsonObject
                    {
                        [sha512] = new JsonObject { ["project_id"] = "ValidProject", ["id"] = "ValidVersion" },
                        [other] = JsonNode.Parse(malformed)
                    }.ToJsonString();
                    return new(HttpStatusCode.OK) { Content = new StringContent(body) };
                }));
                using var identities = new ResourceInstanceService(new(http, "obsolete"));
                var context = await identities.ReadAsync(new(root, "fixture"), default);
                AssertEqual(1, calls);
                AssertEqual(ResourceProvider.Modrinth, context.Installed.Single().Source.Provider);
                AssertEqual("ValidProject", context.Installed.Single().Source.ProjectId);
                var stamp = context.ModFiles.Single(item => item.Name == context.Installed.Single().FileName);
                AssertEqual((long)bytes.Length, stamp.Size);
                AssertEqual(File.GetLastWriteTimeUtc(Path.Combine(directory, stamp.Name)).Ticks, stamp.ModifiedUtcTicks);
                AssertTrue(context.Notice is not null && !context.Notice.Contains(malformed, StringComparison.Ordinal));
                AssertTrue((await File.ReadAllBytesAsync(local)).SequenceEqual(unknown));
            }
            foreach (string malformed in new[] { "[]", "null", "not-json" })
            {
                using var http = new HttpClient(new ResourceHttp(_ => new(HttpStatusCode.OK) { Content = new StringContent(malformed) }));
                using var identities = new ResourceInstanceService(new(http));
                var context = await identities.ReadAsync(new(root, "fixture"), default);
                AssertEqual(0, context.Installed.Count); AssertTrue(context.Notice is not null);
            }
            using var cancelled = new CancellationTokenSource();
            using var cancellationHttp = new HttpClient(new ResourceHttp(request =>
            {
                AssertTrue(request.RequestUri!.AbsolutePath.EndsWith("/version_files", StringComparison.Ordinal));
                cancelled.Cancel();
                return new(HttpStatusCode.OK) { Content = new StringContent("{}") };
            }));
            bool propagated = false;
            try { await new ResourceInstanceService(new(cancellationHttp, "")).ReadAsync(new(root, "fixture"), cancelled.Token); }
            catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { propagated = true; }
            AssertTrue(propagated);
        }
        finally { Directory.Delete(root, true); }
    }
}
