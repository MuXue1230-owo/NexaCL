"""Build a local Windows Network owner with no outgoing launcher HTTP transport."""

import argparse
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "eng/release"))
from publish_launcher import stable_ui_properties


def publish(directory, rid):
    if directory.exists():
        raise FileExistsError("Use a new directory for the offline test owner")
    network = ROOT / "src/modules/network"
    source = (network / "Nexa.Services.Network/Network/NetworkHttpClientPool.cs").read_text(encoding="utf-8")
    hook = "_factory = factory;"
    if source.count(hook) != 1:
        raise ValueError("Review network pool initialization before running a memory test")
    source = source.replace(hook, "_factory = static (_, _) => new OfflineMemoryTransport();")
    directory.mkdir(parents=True)
    with tempfile.TemporaryDirectory(dir=directory) as tmp:
        staging = Path(tmp)
        (staging / "NetworkHttpClientPool.cs").write_text(source, encoding="utf-8")
        shutil.copyfile(Path(__file__).with_name("OfflineMemoryTransport.cs"), staging / "OfflineMemoryTransport.cs")
        targets = staging / "Memory.targets"
        targets.write_text("""<Project>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'Nexa.Native.Network'">
    <Compile Remove="../Nexa.Services.Network/Network/NetworkHttpClientPool.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)NetworkHttpClientPool.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)OfflineMemoryTransport.cs" />
  </ItemGroup>
</Project>""", encoding="utf-8")
        # Use a separate artifacts path so no release build can reuse the test image.
        subprocess.run(["dotnet", "publish", str(network / "Nexa.Native.Network"), "-c", "Release",
                        "-r", rid, "-m:1", "-nr:false", "-p:PublishAot=true", "-p:StripSymbols=true",
                        "-p:UseSharedCompilation=false", "-p:IlcSingleThreaded=true", "-p:BuildInParallel=false",
                        "--artifacts-path", str(staging / "build"), "--output", str(staging / "out"),
                        "-p:CustomAfterMicrosoftCommonTargets=" + str(targets), *stable_ui_properties([])],
                       cwd=ROOT, check=True)
        owner = staging / "out/Nexa.Native.Network.dll"
        if b"nexa_memory_offline_fixture_v1\0" not in owner.read_bytes():
            raise ValueError("The test-only Network owner was not selected")
        shutil.copyfile(owner, directory / "nexa-network.dll")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", required=True, type=Path, help="New directory outside all shipping payloads")
    parser.add_argument("--rid", required=True, choices=("win-x64", "win-arm64"))
    args = parser.parse_args()
    publish(args.output.resolve(), args.rid)
