using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Nexa.Services.Composition.Sidecars;
using Nexa.Services.Resources;
using Nexa.Xsr;
using Nexa.Xsr.Runtime;

namespace Nexa.Mcp.Sidecar.Tests;

internal static partial class Program
{
    // Only the repository is simulated. Files still go through the planner, staging, hash check
    // and the launcher's local JAR importer. All HTTP requests terminate at this handler.
    private sealed class ResourceFixture : HttpMessageHandler, IResourceCatalogSource, IResourceFileSource
    {
        private readonly byte[] _jar = Jar();
        internal bool AddedDependency { get; set; }
        internal int Downloads { get; private set; }

        private static byte[] Jar()
        {
            using MemoryStream zip = new();
            using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, true))
            using (var entry = archive.CreateEntry("fabric.mod.json").Open())
                entry.Write("""{"id":"fixture","version":"1.0.0","depends":{}}"""u8);
            return zip.ToArray();
        }

        private ResourceVersion Version(string id) =>
            new(id + "1", id, "1.0.0", "release", ["1.21.1"], ["fabric"], "", "https://modrinth.com/project/" + id)
            {
                ProjectId = id,
                File = new(id + ".jar", "https://cdn.modrinth.com/data/" + id + ".jar", _jar.Length, null,
                    Convert.ToHexString(SHA512.HashData(_jar))),
                Dependencies = AddedDependency && id == "fixture" ? [new("extra", "extra1", "required")] : []
            };
        public Task<ResourceSearchResult> SearchAsync(ResourceSearchQuery query, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<ResourceDetail> DetailAsync(ResourceDetailQuery query, CancellationToken token) =>
            Task.FromResult(new ResourceDetail(new(query.ProjectId, query.ProjectId, "", "", 0,
                "https://modrinth.com/project/" + query.ProjectId), "", [Version(query.ProjectId)]));
        public Task<ResourceVersion?> ReadVersionAsync(ResourceDownloadCommand command, CancellationToken token) =>
            Task.FromResult<ResourceVersion?>(Version(command.VersionId == "extra1" ? "extra" : "fixture"));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith(".jar", StringComparison.Ordinal))
            {
                Downloads++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_jar) });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(path.EndsWith("version_files", StringComparison.Ordinal) ? "{}" : """{"data":{"exactMatches":[]}}""")
            });
        }

        internal void Bind(SidecarBusinessApi api, ResourceInstanceService instances, ResourceModInstallService mods)
        {
            XsrQueryRouterBuilder queries = new();
            queries.Register<ResourceModPlanQuery, ResourceInstallPlan>(ResourceCatalogContract.PlanMod, async (query, ct) =>
                XsrResult.Success(await new ResourceDependencyPlanner(this).PreviewAsync(query.Command,
                    await instances.ReadAsync(query.Command.Instance, ct), ct)));
            XsrCommandRouterBuilder commands = new();
            commands.Register<ResourceModInstallCommand>(ResourceCatalogContract.InstallMod, async (command, ct) =>
            {
                try { await mods.InstallAsync(command, ct); return XsrResult.Success(); }
                catch (IOException error)
                {
                    if (!AddedDependency || !error.Message.Contains("plan changed", StringComparison.Ordinal)) throw;
                    StaleRejected = true;
                    return XsrResult.Failure(new XsrError(XsrErrorKind.Rejected,
                        XsrSemanticId.Parse("resources.install.failed"), error.Message));
                }
            });
            api.Bind("catalog", commands.Build(DispatchObserver.Instance), queries.Build(DispatchObserver.Instance));
        }
        internal bool StaleRejected { get; private set; }
        internal void VerifyInstalled(string game)
        {
            var path = Path.Combine(game, "versions", "1.21.1", "mods", "fixture.jar");
            Check(Downloads == 1 && File.ReadAllBytes(path).SequenceEqual(_jar), "Verified mod missing on disk.");
        }
    }
}
