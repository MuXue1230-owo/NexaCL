using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Nexa.Sidecar.Host.Data;
using Nexa.Xsr;
using Nexa.Xsr.Runtime;

namespace Nexa.Mcp.Sidecar;

internal sealed record ToolReply(JsonNode? Data, string? Error = null)
{
    internal static ToolReply Failed(string code) => new(null, code);
    internal static ToolReply Accepted() => new(new JsonObject { ["accepted"] = true });
}

internal sealed partial class BusinessTools
{
    internal sealed record Tool(uint Route, bool Query, string Name, string Description, JsonElement Schema,
        Func<LauncherClient, JsonElement, CancellationToken, ValueTask<ToolReply>> Call);

    private readonly Dictionary<string, Tool> _tools = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, bool> _routes = new() { [254] = true, [255] = true, [511] = true, [2047] = true, [2303] = true };
    internal IEnumerable<Tool> All => _tools.Values;
    internal static BusinessTools Instance { get; } = new();
    internal bool Allows(uint route, bool query) => _routes.TryGetValue(route, out bool actual) && actual == query;
    internal bool TryFind(string name, out Tool tool) => _tools.TryGetValue(name, out tool!);

    private BusinessTools()
    {
        State("status", "Get current launcher service revisions and selected game instance.");
        State("versions", "List registered folders, installed Minecraft instances, IDs and paths.");
        State("accounts", "List public Minecraft profiles, sign-in phase and available characters. No credentials.");
        State("processes", "List Minecraft sessions with state, session ID, instance ID and exit status.");
        State("install_catalog", "Read available builds after nexa_minecraft_install_catalog_read. Optional filters and paging.");
        Register(ToolJson.Default);
        Register(EffectsJson.Default);
        Register(ThemeOptionsJson.Default);
        Register(ThemeActivationJson.Default);
    }

    private void State(string key, string description)
    {
        string name = "nexa_" + key;
        var schema = key == "install_catalog"
            ? """{"type":"object","properties":{"gameVersion":{"type":"string"},"loader":{"type":"string"},"offset":{"type":"integer"},"limit":{"type":"integer"}},"required":[],"additionalProperties":false}"""
            : """{"type":"object","properties":{},"required":[],"additionalProperties":false}""";
        _tools.Add(name, new(254, true, name, description, Shape(schema), async (business, args, ct) =>
        {
            ToolInput.Validate(JsonNode.Parse(args.GetRawText()), _tools[name].Schema);
            var state = await business.Business.ReadStateAsync(ct).ConfigureAwait(false);
            return state.IsSuccess ? new(Project(state.Value, key, args)) : ToolReply.Failed(state.Error!.Code.Value);
        }));
    }

    private static JsonElement Shape(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static string Name(string semantic) => "nexa_" + semantic.Replace('.', '_').Replace('-', '_');

    private void Command<T>(uint id, string semantic, string description, string json, JsonTypeInfo<T> input)
        where T : notnull
    {
        _routes.Add(id, false);
        var name = Name(semantic);
        var schema = Shape(json);
        var route = XsrSemanticId.Parse(semantic);
        _tools.Add(name, new(id, false, name, description, schema, async (business, args, ct) =>
        {
            var value = ToolInput.Parse(args, schema, input);
            if (value is ResourceModInstallCommand install && (install.ExpectedPlanFingerprint is not { Length: 64 } fingerprint
                || !fingerprint.All(char.IsAsciiHexDigitUpper))) throw new JsonException();
            var domain = await business.ResolveAsync(id, ct).ConfigureAwait(false);
            if (domain == null || !domain.Commands.TryResolve(route, out var command)) return ToolReply.Failed("xsr.route_not_found");
            var result = await domain.Commands.Dispatch(command, value, cancellationToken: ct).Completion.ConfigureAwait(false);
            return result.IsSuccess ? ToolReply.Accepted() : ToolReply.Failed(result.Error!.Code.Value);
        }));
    }

    private void Query<T, TResult>(uint id, string semantic, string description, string json,
        JsonTypeInfo<T> input, JsonTypeInfo<TResult> output) where T : notnull
    {
        _routes.Add(id, true);
        var name = Name(semantic);
        var schema = Shape(json);
        var route = XsrSemanticId.Parse(semantic);
        _tools.Add(name, new(id, true, name, description, schema, async (business, args, ct) =>
        {
            var value = ToolInput.Parse(args, schema, input);
            var domain = await business.ResolveAsync(id, ct).ConfigureAwait(false);
            if (domain == null || !domain.Queries.TryResolve(route, out var query)) return ToolReply.Failed("xsr.route_not_found");
            var result = await domain.Queries.QueryAsync<T, TResult>(query, value, TimeSpan.FromMinutes(5),
                cancellationToken: ct).ConfigureAwait(false);
            if (!result.IsSuccess) return ToolReply.Failed(result.Error!.Code.Value);
            var data = JsonSerializer.SerializeToNode(result.Value, output);
            if (result.Value is ResourceInstallPlan plan && data is JsonObject review)
                review["expectedPlanFingerprint"] = PlanFingerprint(plan.Versions);
            Redact(data);
            return new(data);
        }));
    }

    // ResourceInstallPlanIdentity over the public Sidecar DTO. The install service recomputes it
    // before writing anything. The integration test submits this value to the real resource owner.
    private static string PlanFingerprint(IReadOnlyList<ResourceVersion> versions)
    {
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(1); writer.Write(versions.Count);
            foreach (var version in versions)
            {
                writer.Write((int)version.Provider); writer.Write(version.ProjectId); writer.Write(version.Id);
                writer.Write(version.File is not null);
                if (version.File is { } file)
                {
                    writer.Write(file.Name); writer.Write(file.Url); writer.Write(file.Size);
                    writer.Write(file.Sha1 ?? ""); writer.Write(file.Sha512 ?? "");
                }
            }
        }
        return Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length))));
    }

    // Output from external repositories, instance files and user settings is untrusted data.
    private static void Redact(JsonNode? data)
    {
        if (data is JsonArray array)
        {
            foreach (var item in array) Redact(item);
        }
        else if (data is JsonObject fields)
        {
            if (fields["key"] is JsonValue key && key.TryGetValue<string>(out var setting) && Sensitive(setting))
                fields.Remove("value");
            for (int i = fields.Count - 1; i >= 0; i--)
            {
                var pair = fields.GetAt(i);
                if (Sensitive(pair.Key) || pair.Key is "authServer" or "skinAddress" or "capeAddress"
                    or "gameArguments" or "jvmArguments" or "windowTitle" or "svgIcon" or "logo")
                    fields.RemoveAt(i);
                else Redact(pair.Value);
            }
        }
    }

    private static bool Sensitive(string key) =>
        key.Contains("password", StringComparison.OrdinalIgnoreCase)
        || key.Contains("token", StringComparison.OrdinalIgnoreCase)
        || key.Contains("credential", StringComparison.OrdinalIgnoreCase)
        || key.Contains("secret", StringComparison.OrdinalIgnoreCase)
        || key.Contains("privatekey", StringComparison.OrdinalIgnoreCase)
        || key.Contains("apikey", StringComparison.OrdinalIgnoreCase);

    private static JsonObject Project(SidecarPublicState state, string key, JsonElement args)
    {
        switch (key)
        {
            case "versions":
                var library = state.Library;
                var instances = new JsonArray();
                foreach (var item in library?.Instances ?? [])
                    instances.Add((JsonNode)new JsonObject { ["id"] = item.Id, ["instanceDirectory"] = item.DirectoryPath, ["gameVersion"] = item.VersionId });
                var folders = new JsonArray();
                foreach (var folder in library?.Directories ?? [])
                    folders.Add((JsonNode)new JsonObject { ["path"] = folder.Path, ["name"] = folder.Name, ["selectedInstanceId"] = folder.SelectedInstanceId });
                return new()
                {
                    ["revision"] = library?.Revision,
                    ["rootDirectory"] = library?.RootDirectory,
                    ["selectedInstanceId"] = library?.SelectedInstanceId,
                    ["loading"] = library?.IsLoading,
                    ["directories"] = folders,
                    ["instances"] = instances
                };
            case "accounts":
                var accounts = new JsonArray();
                foreach (var account in state.Accounts ?? [])
                    accounts.Add((JsonNode)new JsonObject
                    {
                        ["index"] = account.Index,
                        ["username"] = account.Username,
                        ["kind"] = account.Kind.ToString(),
                        ["uuid"] = account.Uuid
                    });
                var characters = new JsonArray();
                foreach (var choice in state.Characters ?? [])
                    characters.Add((JsonNode)new JsonObject { ["username"] = choice.Username, ["uuid"] = choice.Uuid });
                return new()
                {
                    ["rosterRevision"] = state.AccountsRevision,
                    ["profiles"] = accounts,
                    ["characters"] = characters,
                    ["generation"] = state.Login?.Generation,
                    ["phase"] = state.Login?.Phase.ToString()
                };
            case "processes":
                var processes = new JsonArray();
                foreach (var game in state.Processes ?? [])
                    processes.Add((JsonNode)new JsonObject
                    {
                        ["sessionId"] = game.SessionId,
                        ["instanceId"] = game.InstanceId,
                        ["state"] = game.State.ToString(),
                        ["startedAt"] = game.StartedAt,
                        ["exitCode"] = game.ExitCode
                    });
                return new() { ["revision"] = state.ProcessesRevision, ["processes"] = processes };
            case "install_catalog":
                var version = args.TryGetProperty("gameVersion", out var v) ? v.GetString() : null;
                var loader = args.TryGetProperty("loader", out var l) ? l.GetString() : null;
                int start = args.TryGetProperty("offset", out var offset) ? offset.GetInt32() : 0;
                int limit = args.TryGetProperty("limit", out var size) ? size.GetInt32() : 50;
                if (start < 0 || limit is < 1 or > 200) throw new JsonException();
                var catalogs = new JsonArray();
                foreach (var catalog in state.Install?.Catalogs ?? [])
                {
                    if (version != null && version != catalog.GameVersion) continue;
                    if (loader != null && !string.Equals(loader, catalog.Loader.ToString(), StringComparison.OrdinalIgnoreCase)) continue;
                    var builds = new JsonArray();
                    foreach (var build in catalog.Versions.Skip(start).Take(limit))
                        builds.Add((JsonNode)new JsonObject
                        {
                            ["id"] = build.Id,
                            ["detail"] = build.Detail,
                            ["stable"] = build.Stable,
                            ["warning"] = build.Warning,
                            ["releasedAt"] = build.ReleasedAt
                        });
                    catalogs.Add((JsonNode)new JsonObject
                    {
                        ["gameVersion"] = catalog.GameVersion,
                        ["loader"] = catalog.Loader?.ToString(),
                        ["loading"] = catalog.Loading,
                        ["stale"] = catalog.IsStale,
                        ["failed"] = !string.IsNullOrEmpty(catalog.Error),
                        ["total"] = catalog.Versions.Count,
                        ["versions"] = builds
                    });
                }
                return new() { ["revision"] = state.InstallRevision, ["catalogs"] = catalogs };
            default:
                return new()
                {
                    ["libraryRevision"] = state.LibraryRevision,
                    ["selectedInstanceId"] = state.Library?.SelectedInstanceId,
                    ["accountRevision"] = state.AccountsRevision,
                    ["processesRevision"] = state.ProcessesRevision,
                    ["installRevision"] = state.InstallRevision,
                    ["settingsRevision"] = state.SettingsRevision
                };
        }
    }
}

internal sealed class DispatchObserver : IXsrDispatchObserver
{
    public static DispatchObserver Instance { get; } = new();
    public void OnCompleted(XsrDispatchObservation observation) { }
}
