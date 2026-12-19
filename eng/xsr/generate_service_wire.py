"""Generate service DTO codecs or check all Sidecar codecs with one generator build."""
import argparse
from dataclasses import dataclass
import json
from pathlib import Path
import subprocess
import tempfile
from xml.sax.saxutils import quoteattr

ROOT = Path(__file__).resolve().parents[2]


@dataclass(frozen=True)
class Schema:
    assembly: Path
    roots: Path
    output: Path
    namespace: str
    client: Path | None = None
    data_namespace: str = "Nexa.Sidecar.Host.Data"


def sidecar_schemas():
    catalogs = ROOT / "eng/sidecar"
    composition = ROOT / "src/app/Nexa.Services.Composition"
    host = composition / "Composition/Sidecars"
    client = ROOT / "src/sidecar/Nexa.Sidecar.Host.Contracts"
    protocol = ROOT / "src/sidecar/Nexa.Sidecar.Protocol"
    yield Schema(protocol / "bin/Release/net10.0/Nexa.Sidecar.Protocol.dll", catalogs / "ui-forms-roots.txt",
                 protocol / "Forms/FormWire.Generated.cs", "Nexa.Sidecar.Protocol.Forms.Wire")

    # Keep catalog, root list and both generated trees in one-to-one correspondence.
    specs = {path.stem: path for path in catalogs.glob("host-*.json")}
    roots = {path.stem.removesuffix("-roots"): path for path in catalogs.glob("host-*-roots.txt")}
    if "host-business" not in specs or specs.keys() != roots.keys():
        raise SystemExit("Missing base catalog or mismatched Host root lists: " + str(sorted(specs.keys() ^ roots.keys())))
    extensions = set()
    for key, catalog in sorted(specs.items()):
        extension = json.loads(catalog.read_text(encoding="utf-8")).get("extension", "")
        if key != "host-" + (extension or "business").lower() or extension in extensions:
            raise SystemExit(f"Invalid or duplicate Host extension in {catalog}")
        extensions.add(extension)
        assembly = "Nexa.Services.Composition.dll" if extension else "Nexa.Services.dll"
        namespace = "Nexa.Sidecar.Host" + ("." + extension if extension else "")
        yield Schema(composition / "bin/Release/net10.0" / assembly, roots[key],
                     host / extension / "BusinessWire.Generated.cs", namespace + ".Wire",
                     client / extension, namespace + ".Data")
    for tree in (host, client):
        expected = {tree / extension / "BusinessWire.Generated.cs" for extension in extensions}
        if set(tree.rglob("BusinessWire.Generated.cs")) != expected:
            raise SystemExit(f"Missing or orphaned generated Host codecs in {tree}")


def generate(generator, schema, check_dir):
    output = check_dir / "generated.cs" if check_dir else schema.output.resolve()
    output.parent.mkdir(parents=True, exist_ok=True)
    command = ["dotnet", generator, schema.assembly.resolve(), schema.roots.resolve(), output, schema.namespace]
    comparisons = [(output, schema.output)]
    if schema.client:
        client = check_dir / "client" if check_dir else schema.client.resolve()
        command.extend([client, schema.data_namespace])
        comparisons.extend((client / name, schema.client / name)
                           for name in ("BusinessData.Generated.cs", "BusinessWire.Generated.cs"))
    subprocess.run(command, check=True, cwd=ROOT)
    if check_dir:
        for generated, expected in comparisons:
            if not expected.is_file() or generated.read_text(encoding="utf-8") != expected.read_text(encoding="utf-8"):
                raise SystemExit(f"Stale DTO schema: {expected}. Regenerate and review the ABI change.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--check-sidecar", action="store_true", help="Check UI forms and every Host contract in Release")
    mode.add_argument("--assembly", type=Path)
    parser.add_argument("--roots", type=Path)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--check", action="store_true")
    parser.add_argument("--namespace", default="Nexa.Native.Services.Wire")
    parser.add_argument("--sidecar-contracts", type=Path, help="Emit independent DTOs and matching client codecs")
    parser.add_argument("--sidecar-data-namespace", default="Nexa.Sidecar.Host.Data")
    args = parser.parse_args()
    if args.check_sidecar:
        if args.roots or args.output or args.sidecar_contracts:
            parser.error("--check-sidecar uses the checked-in catalog paths")
        schemas = list(sidecar_schemas())
    else:
        if not args.roots or not args.output:
            parser.error("--assembly requires --roots and --output")
        schemas = [Schema(args.assembly, args.roots, args.output, args.namespace,
                          args.sidecar_contracts, args.sidecar_data_namespace)]

    with tempfile.TemporaryDirectory(prefix="nexa-service-wire-") as temporary:
        directory = Path(temporary)
        project = directory / "generator.csproj"
        source = quoteattr(str(ROOT / "eng/xsr/generate_service_wire.cs"))
        project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
                           '<OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>'
                           f'</PropertyGroup><ItemGroup><Compile Include={source} /></ItemGroup></Project>', encoding="utf-8")
        subprocess.run(["dotnet", "build", project, "-o", directory / "out", "-v:q"], check=True, cwd=ROOT)
        for index, schema in enumerate(schemas):
            # Run in independent processes so identically named DTOs cannot share a load context.
            check_dir = directory / str(index) if args.check_sidecar or args.check else None
            generate(directory / "out/generator.dll", schema, check_dir)


if __name__ == "__main__":
    main()
