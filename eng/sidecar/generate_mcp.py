"""Generate typed adapters only for reviewed Host operations. No reflection or JSON on the service wire."""
import argparse
import json
import re
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1] / "src/sidecar"
SOURCE = ROOT / "Nexa.Sidecar.Host.Contracts/BusinessData.Generated.cs"
TARGET = ROOT / "Nexa.Mcp.Sidecar/BusinessTools.Generated.cs"
# A new Host route never becomes a tool implicitly. Raw logs, OS remediation and theme blobs are excluded.
TOOLS = """
256 accounts.login.cancel Cancel the active sign-in by generation.
257 accounts.login.choose-character Choose a character returned by nexa_accounts during sign-in.
258 accounts.login.start Start offline profile creation or device sign-in. The user authorizes in NexaCL. Never request a password or code.
259 accounts.wardrobe.read Read the current Minecraft profile, wardrobe identity and available cosmetics.
260 accounts.wardrobe.set_cape Choose a cape for the specified wardrobe identity or clear with null.
261 accounts.wardrobe.upload_skin Apply an approved base64 PNG skin to the specified wardrobe identity.
262 accounts.wardrobe.validate_skin Validate an approved local PNG skin file.
263 accounts.remove-profile Remove a profile locally. Verify index and roster revision with nexa_accounts first.
264 accounts.select-profile Select a Minecraft account from nexa_accounts.
265 accounts.sign-out Sign out the chosen Minecraft account. Verify its index and roster revision first.
266 minecraft.install.catalog.read Load Minecraft versions, or loader builds for a specific game version. Read results via nexa_install_catalog.
267 minecraft.install.eligibility Check compatibility of a game version and loader/add-on selection before installing.
268 setup.instance-backups.capture Create an instance backup with a label.
269 setup.instance-backups.export Export a named instance backup to a user-approved path.
270 setup.instance-backups.import Import an approved local backup into an instance.
271 setup.instance-backups.offline Check whether a backup can be used offline.
272 setup.instance-backups.prune Delete backups only after reviewing a pruning preview and its revision.
273 setup.instance-backups.prune.preview Preview backup retention changes and reclaimable storage without deleting.
274 setup.instance-backups.read List instance backups and their retention policy.
275 setup.instance-backups.restore Restore one backup to a specified destination.
276 setup.instance-backups.retention.set Change instance backup retention.
277 minecraft.instance.content.integrity Check a content file using the size and modified ticks from instance management.
278 minecraft.instance.identity.query Read instance name, description, tags, icon and server policy.
279 minecraft.instance.identity.save Save complete instance identity and server policy using its current revision.
280 minecraft.instance.content.clear-trash Permanently empty reviewed trash entries for an instance.
281 minecraft.instance.management.query Inspect an instance directory from nexa_versions. Lists installed mods, worlds, content and optional trash or updates.
282 minecraft.instance.content.remove Move a selected content entry to trash after checking size and timestamp.
283 minecraft.instance.content.restore Restore a trash entry by ID.
284 minecraft.instance.content.rollback-update Roll back a content update transaction.
285 minecraft.instance.mod.set-enabled Enable or disable a mod using the instance listing's exact file name, size and modified ticks.
286 minecraft.instance.modpack.export Export selected categories to a user-approved modpack file. Check export preview first.
287 minecraft.instance.modpack.export-preview Preview exportable content and categories.
288 minecraft.instance.resource-pack.set Update activation and order of a resource pack.
289 minecraft.instance.servers.read Read the Minecraft server list and its revision.
290 minecraft.instance.servers.save Replace the instance server list using its expected revision.
291 minecraft.instance.servers.status Check one saved server's status.
292 minecraft.instance.world.copy Copy an existing world into a new world directory.
293 minecraft.instance.world.read Read world metadata and data packs.
294 minecraft.instance.world.rename Change the display name of a world.
295 minecraft.instance.world.datapack.set-order Set enabled world data packs in order.
296 minecraft.instance.world.health.read Check world health.
297 minecraft.world.snapshots.capture Capture a world snapshot.
298 minecraft.world.snapshots.restore-new Restore a world snapshot under a new name.
299 java.runtime.manual.install Install a previewed Java runtime. Set acceptLicense only if the user explicitly accepted its license.
300 java.runtime.manual.preview Preview a Java runtime installation before acceptance.
301 java.runtime.manual.status Read the receipt for a Java runtime preview.
302 java.runtime.archive.install Install a verified Java archive selected by the user.
303 java.runtime.registry.manage Manage a registered Java runtime.
304 java.runtime.inventory.read List available and managed Java runtimes and the registry revision.
305 minecraft.lan.discover Listen for LAN Minecraft games for a bounded interval.
309 minecraft.folder.inspect Inspect a local Minecraft folder before adding it.
310 minecraft.install.edit Read an existing installation's components and edit fingerprint.
311 minecraft.install.recovery.apply Recover or discard an interrupted installation using its revision.
312 minecraft.install.recovery.list List recoverable installations in known roots.
313 minecraft.install.run Install Minecraft or edit an installation with selected loader and add-ons. Use catalog and eligibility first.
314 minecraft.library.directory Register or select a Minecraft folder. Pass add=true to add it.
315 minecraft.library.forget Forget a folder without deleting its files.
316 minecraft.library.refresh Rescan Minecraft installations. Read the result with nexa_versions.
317 minecraft.library.rename Change the display name of a registered folder.
318 minecraft.library.select Select an existing game instance by root and ID.
319 minecraft.jar.import Import a local user-approved JAR with a verified SHA-256 digest.
320 minecraft.process.interact Request orderly shutdown of a game session from nexa_processes.
321 minecraft.process.metrics Read game session performance counters.
323 minecraft.start Start an installed game using IDs from nexa_versions and nexa_accounts. Check nexa_processes for status.
324 resources.catalog.changelog Read the changelog for a specific source and version.
325 resources.content.online Resolve online metadata for a local content entry.
326 resources.content.online-batch Resolve online metadata for several local content entries.
327 resources.catalog.detail Read a project's available versions using its projectId and sources from search.
328 resources.favorites.set Save or remove a project in favorites.
329 resources.favorites.read List favorite resources and current revision.
330 resources.mod.install Install an approved mod and dependencies using the fingerprint returned by nexa_resources_mod_plan.
331 resources.mod.plan Review the resolved files and dependencies with the user. Pass expectedPlanFingerprint to nexa_resources_mod_install after approval.
332 resources.catalog.search Search for Minecraft resources by keyword, game version and loader. Page starts at zero.
333 resources.content.update Update an installed resource to a chosen version.
334 settings.launch-profile.temporary.begin Start temporary per-instance launch overrides.
335 settings.launch-profile.temporary.end End temporary launch overrides.
336 settings.launch-profile.query Read launch profiles and their revision for an instance.
337 settings.launch-profile.save Save a named launch profile for an instance.
338 settings.launch-profile.select Select or clear the launch profile for an instance.
339 settings.policy.batch Apply reviewed settings mutations using the current revision.
340 settings.effective.query Read effective settings and their sources for a scope.
341 settings.policy.preview Preview proposed settings changes without persisting them.
342 themes.catalogue List installed themes.
343 themes.current Read active theme and option values.
344 themes.options.export Export options of a theme by source identity.
346 minecraft.library.clone Clone an instance into a specified root.
347 minecraft.library.delete Delete the selected installation. Verify root and revision. Personal data is retained by default.
""".strip().splitlines()

EXTRA = {
    "Effects": """
512 accounts.launch.eligibility Check whether a selected account can launch, using its roster revision.
513 accounts.session.refresh Refresh an existing authorized account session without revealing tokens.
514 java.executable.inspect Inspect a user-selected Java executable.
515 java.selection.resolve Resolve the Java runtime selected for an instance.
516 java.requirements.read Read the required Java version range for an instance.
517 platform.power.read Check current platform power state for running Minecraft.
518 minecraft.preflight.analyze Analyze launch prerequisites and blocking issues for an installed instance.
519 settings.definitions.read List supported settings keys, validation rules and application timing.
520 settings.override.validate Validate a proposed setting override before preview and application.
521 minecraft.process.cancel Cancel the specified Minecraft session. Confirm the risk of losing unsaved progress.
522 minecraft.world.snapshots.read List snapshots available for a world.
""",
    "ThemeActivation": """
2304 themes.activation.commit Apply an installed theme with verified source and current revision.
""",
    "ThemeOptions": """
2048 themes.options.save Save reviewed theme options by package and revision.
2049 themes.options.reset Reset an installed theme's options to their defaults.
2050 themes.options.import Import compatible options for an installed theme using its current revision.
""",
}


def fields(name):
    args, body = RECORDS[name]
    for field in re.split(r", (?![^<>]*>)", args) if args else ():
        decl, sep, default = field.partition(" = ")
        kind, prop = decl.rsplit(" ", 1)
        yield kind, prop, not sep
    for kind, prop in re.findall(r"public required (.*?) (\w+) \{ get; init; \}", body):
        # Generated DTOs use required init members even for optional domain defaults.
        yield kind, prop, name == "InstanceIdentityFields"


def schema(kind):
    if kind.endswith("?"):
        return {"anyOf": [schema(kind[:-1]), {"type": "null"}]}
    if kind.startswith("Nullable<"):
        return schema(kind[9:-1] + "?")
    if kind in ENUMS:
        choices = ENUMS[kind]
        if kind == "AccountLoginProvider":
            choices = ["Offline", "Microsoft", "LittleSkin"]
        if kind == "MinecraftProcessInteraction":
            choices = ["RequestClose"]
        return {"type": "string", "enum": choices}
    if kind.startswith("IReadOnlyList<"):
        return {"type": "array", "items": schema(kind[len("IReadOnlyList<"):-1]), "maxItems": 4096}
    if kind.startswith("IReadOnlyDictionary<String, "):
        return {"type": "object", "additionalProperties": schema(kind[len("IReadOnlyDictionary<String, "):-1])}
    if kind in ("String", "Uri", "Guid", "Byte[]"):
        info = {"type": "string"}
        if kind == "Guid":
            info["format"] = "uuid"
        if kind == "Byte[]":
            info["contentEncoding"] = "base64"
        return info
    if kind == "Boolean":
        return {"type": "boolean"}
    if kind == "Int32":
        return {"type": "integer"}
    if kind == "Int64":
        return {"type": ["integer", "string"], "pattern": "^-?[0-9]{1,19}$"}
    if kind == "Double":
        return {"type": "number"}
    props, required = {}, []
    for field, prop, mandatory in fields(kind):
        if prop == "Password":
            continue
        key = prop[0].lower() + prop[1:]
        info = schema(field)
        if mandatory:
            required.append(key)
        elif "public required " + field + " " + prop + " {" in RECORDS[kind][1]:
            if field.endswith("?") or field.startswith("Nullable<"):
                info["default"] = None
            elif field == "Boolean":
                info["default"] = prop in ("MirrorFirst", "RetainUserData")
            elif field == "String":
                info["default"] = ""
            elif field.startswith("IReadOnlyList<"):
                info["default"] = []
            elif field in ENUMS:
                info["default"] = ENUMS[field][0]
            else:
                raise ValueError(f"Missing default for {kind}.{prop} {field}")
        props[key] = info
    return {"type": "object", "properties": props, "required": required, "additionalProperties": False}


def generate(section, tools):
    global RECORDS, ENUMS
    source = SOURCE.parent / section / SOURCE.name
    catalog = section.lower() if section else "business"
    DATA = re.sub(r"global::[A-Za-z0-9_.]+\.", "", source.read_text(encoding="utf-8"))
    RECORDS = {name: (args, body) for name, args, body in re.findall(
        r"public (?:sealed |readonly )?record (?:struct )?(\w+)\(([^\n]*)\)\n\{\n(.*?)^\}",
        DATA, re.MULTILINE | re.DOTALL)}
    ENUMS = {name: re.findall(r"^\s*(\w+) =", body, re.MULTILINE)
             for name, body in re.findall(r"public enum (\w+) : \w+\n\{\n(.*?)^\}", DATA, re.MULTILINE | re.DOTALL)}
    operations = json.loads((HERE / f"host-{catalog}.json").read_text(encoding="utf-8"))["operations"]
    by_id = {op["id"]: op for op in operations}
    rows, types = [], set()
    for entry in tools:
        number, semantic, description = entry.split(" ", 2)
        op = by_id.pop(int(number))
        if op["semantic"] != semantic:
            raise ValueError("Re-review renamed Host operation " + number)
        kind = op["input"]
        types.add(kind)
        action = "Command"
        args = "json." + kind
        if op["kind"] == "query":
            types.add(op["output"])
            action = "Query"
            args += ", json." + op["output"]
        shape = schema(kind)
        if semantic == "resources.mod.install":
            # The Host also serves interactive clients. Require review on the assistant path.
            shape["properties"]["expectedPlanFingerprint"] = {"type": "string", "pattern": "^[A-F0-9]{64}$"}
            shape["required"].append("expectedPlanFingerprint")
        data = json.dumps(shape, separators=(",", ":"))
        rows.append(f'        {action}({number}, "{semantic}", "{description}", """{data}""", {args});')
    code = """// <auto-generated by eng/sidecar/generate_mcp.py/>
#nullable enable
using Nexa.Sidecar.Host.Data;
using System.Text.Json.Serialization;

namespace Nexa.Mcp.Sidecar;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    NumberHandling = JsonNumberHandling.AllowReadingFromString,
    Converters = [typeof(ExactLongConverter), typeof(ImageSummaryConverter)])]
""" + "\n".join(f"[JsonSerializable(typeof({kind}))]" for kind in sorted(types)) + """
internal sealed partial class ToolJson : JsonSerializerContext;

internal sealed partial class BusinessTools
{
    private void Register(ToolJson json)
    {
""" + "\n".join(rows) + """
    }
}
"""
    if section:
        code = code.replace("ToolJson", section + "Json").replace("Host.Data;", "Host." + section + ".Data;")
    return code


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--check", action="store_true")
    check = parser.parse_args().check
    for family, lines in [("", TOOLS), *((key, value.strip().splitlines()) for key, value in EXTRA.items())]:
        text = generate(family, lines)
        path = TARGET if not family else TARGET.with_name(family + "Tools.Generated.cs")
        if check:
            if not path.exists() or path.read_text(encoding="utf-8") != text:
                raise SystemExit("Run eng/sidecar/generate_mcp.py to refresh " + path.name)
        else:
            path.write_text(text, encoding="utf-8", newline="\n")
