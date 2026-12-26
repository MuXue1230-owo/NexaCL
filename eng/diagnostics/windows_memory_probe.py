"""Measure the launcher PID at a visible, idle Windows home screen. No working-set trimming."""

import argparse
import ctypes
from ctypes import wintypes
import json
import mmap
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "release"))
from smoke_native_ui import windows_window


class ProcessMemoryCountersEx(ctypes.Structure):
    _fields_ = [("cb", wintypes.DWORD), ("faults", wintypes.DWORD)] + [
        (name, ctypes.c_size_t) for name in ("peak", "resident", "peakPaged", "paged",
                                           "peakNonPaged", "nonPaged", "pagefile", "peakPagefile", "private")
    ]


class MemoryStatus(ctypes.Structure):
    _fields_ = [("length", wintypes.DWORD), ("load", wintypes.DWORD)] + [
        (name, ctypes.c_ulonglong) for name in ("physical", "freePhysical", "limit", "freeCommit",
                                               "addressSpace", "availableAddressSpace", "extended")
    ]


def product_version(executable):
    # CI and prerelease identities require diagnostics even in safe mode.
    # Check the actual launcher identity before a test process can be started.
    library = ctypes.WinDLL("version", use_last_error=True)
    library.GetFileVersionInfoSizeW.argtypes = [wintypes.LPCWSTR, ctypes.POINTER(wintypes.DWORD)]
    library.GetFileVersionInfoSizeW.restype = wintypes.DWORD
    library.GetFileVersionInfoW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p]
    library.VerQueryValueW.argtypes = [ctypes.c_void_p, wintypes.LPCWSTR, ctypes.POINTER(ctypes.c_void_p),
                                       ctypes.POINTER(wintypes.UINT)]
    size = library.GetFileVersionInfoSizeW(str(executable), None)
    if not 0 < size <= 1024 * 1024:
        raise ValueError("Missing or invalid launcher version information")
    data = ctypes.create_string_buffer(size)
    if not library.GetFileVersionInfoW(str(executable), 0, size, data):
        raise ctypes.WinError(ctypes.get_last_error())
    pointer, count = ctypes.c_void_p(), wintypes.UINT()
    if not library.VerQueryValueW(data, r"\VarFileInfo\Translation", ctypes.byref(pointer), ctypes.byref(count)) or count.value < 4:
        raise ValueError("Missing launcher version translation")
    locale, codepage = (ctypes.c_ushort * 2).from_address(pointer.value)
    key = fr"\StringFileInfo\{locale:04x}{codepage:04x}\ProductVersion"
    if not library.VerQueryValueW(data, key, ctypes.byref(pointer), ctypes.byref(count)) or not 0 < count.value <= 128:
        raise ValueError("Missing launcher product version")
    return ctypes.wstring_at(pointer.value, count.value).rstrip("\0")


def test_environment():
    """Do not pass through signing, account, diagnostic or runtime-tuning variables."""
    allowed = ("SYSTEMROOT", "SYSTEMDRIVE", "WINDIR", "COMSPEC", "PATH", "PATHEXT",
               "TEMP", "TMP", "DOTNET_ROOT", "USERPROFILE", "APPDATA", "LOCALAPPDATA",
               "PROGRAMFILES", "PROGRAMFILES(X86)", "PROGRAMDATA", "NUMBER_OF_PROCESSORS",
               "PROCESSOR_ARCHITECTURE")
    return {name: os.environ[name] for name in allowed if name in os.environ}


def sample(pid):
    # Only the launched process. Shared library pages count toward total residency,
    # but Windows Task Manager's private working set excludes shareable pages.
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
    kernel.OpenProcess.restype = wintypes.HANDLE
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]
    kernel.K32GetProcessMemoryInfo.argtypes = [wintypes.HANDLE, ctypes.POINTER(ProcessMemoryCountersEx), wintypes.DWORD]
    kernel.K32QueryWorkingSet.argtypes = [wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD]
    handle = kernel.OpenProcess(0x400 | 0x10, False, pid)
    if not handle:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        status = MemoryStatus()
        status.length = ctypes.sizeof(status)
        if not kernel.GlobalMemoryStatusEx(ctypes.byref(status)):
            raise ctypes.WinError(ctypes.get_last_error())
        counters = ProcessMemoryCountersEx()
        counters.cb = ctypes.sizeof(counters)
        if not kernel.K32GetProcessMemoryInfo(handle, ctypes.byref(counters), counters.cb):
            raise ctypes.WinError(ctypes.get_last_error())
        capacity = counters.resident // mmap.PAGESIZE + 4096
        for _ in range(3):
            pages = (ctypes.c_size_t * (capacity + 1))()
            if kernel.K32QueryWorkingSet(handle, pages, ctypes.sizeof(pages)):
                # PSAPI_WORKING_SET_BLOCK.Shared is bit 8 of each entry.
                private = sum((pages[i] & (1 << 8)) == 0 for i in range(1, pages[0] + 1))
                return dict(privateWorkingSet=private * mmap.PAGESIZE, workingSet=counters.resident,
                            peakWorkingSet=counters.peak, privateCommit=counters.private,
                            availablePhysical=status.freePhysical, availableCommit=status.freeCommit)
            if ctypes.get_last_error() != 24:  # ERROR_BAD_LENGTH if the working set grew.
                raise ctypes.WinError(ctypes.get_last_error())
            capacity *= 2
        raise RuntimeError("The working set kept growing during sampling")
    finally:
        kernel.CloseHandle(handle)


def prepare_offline_payload(payload, output, network_fixture):
    source = payload.resolve(strict=True)
    if output.resolve().is_relative_to(source) or any((source / name).exists() for name in (
            "settings", "logs", "profiles", ".nexa", ".minecraft", "NexaCL.install")):
        raise ValueError("Use a fresh local build and a separate output folder")
    if not (source / "nexa-ui.dll").is_file() or not (source / "nexa-network.dll").is_file():
        raise ValueError("A NativeAOT module build is required")
    fixture = network_fixture.resolve(strict=True) / "nexa-network.dll"
    if not fixture.is_file() or b"nexa_memory_offline_fixture_v1\0" not in fixture.read_bytes():
        raise ValueError("Only the offline Network test owner is admitted")
    directory = output / "launcher"
    shutil.copytree(source, directory, ignore=shutil.ignore_patterns("*.pdb", "*.pfx", "*.key", "nexa-network.dll"))
    shutil.copyfile(fixture, directory / "nexa-network.dll")
    return directory


def probe(payload, output, network_fixture):
    # A fresh test profile enters the real shell. Explicitly disabling the tray
    # makes WM_CLOSE an ordinary exit without answering a user's first-close prompt.
    executable = payload.resolve(strict=True) / "Nexa.Desktop.exe"
    if not executable.is_file():
        raise FileNotFoundError("Expected a freshly built Windows launcher")
    version = product_version(executable)
    if not re.fullmatch(r"2\.[0-9]+\.[0-9]+", version):
        raise ValueError("Use a local stable-channel test build without required diagnostic uploads")
    output.mkdir(parents=True, exist_ok=False)
    executable = prepare_offline_payload(payload, output, network_fixture) / "Nexa.Desktop.exe"
    data = output.resolve() / "data"
    settings = data / "settings"
    settings.mkdir(parents=True)
    minecraft = data / ".minecraft"
    minecraft.mkdir()
    library = dict(SchemaVersion=1, ActiveDirectory=str(minecraft),
                   Directories=[dict(Path=str(minecraft), SelectedInstanceId="", Name="")])
    layers = {"version": 1, "global": {"updates.auto-check": {"mode": "Custom", "value": "false"}}, "instances": {}}
    (settings / "settings.json").write_text(json.dumps(dict(
        schemaVersion=1, booleanOptions=dict(UiTrayEnabled=False, TelemetryExperienceProgram=False),
        textOptions=dict(MinecraftLibrary=json.dumps(library), NexaSettingsLayers=json.dumps(layers))
    )), encoding="utf-8")
    report = dict(mode="safe-mode", unit="bytes", version=version, sidecars=False,
                  runtime="NativeAOT", transport="offline-fixture", samples=[])
    with (output / "process.log").open("wb") as log:
        process = subprocess.Popen([str(executable), "--safe-mode"], cwd=output, stdout=log, stderr=subprocess.STDOUT,
                                   env={**test_environment(), "NEXA_DATA_DIR": str(data)})
        try:
            deadline = time.monotonic() + 90
            while time.monotonic() < deadline:
                if process.poll() is not None:
                    raise RuntimeError(f"Launcher exited before presenting the main window ({process.returncode})")
                close = windows_window(process.pid)
                if close:
                    break
                time.sleep(.1)
            else:
                raise TimeoutError("Launcher window not visible")
            visible = time.monotonic()
            for second in (0, 5, 15, 30, 45, 60):
                time.sleep(max(0, visible + second - time.monotonic()))
                if process.poll() is not None or not windows_window(process.pid):
                    raise RuntimeError("Launcher closed or hid its main window before all samples were collected")
                reading = dict(seconds=round(time.monotonic() - visible, 2), **sample(process.pid))
                report["samples"].append(reading)
                print(json.dumps(reading), flush=True)
            close()
            if process.wait(timeout=30) != 0:
                raise RuntimeError(f"Launcher shutdown failed ({process.returncode})")
        finally:
            if process.poll() is None:
                process.terminate()
                process.wait(timeout=10)
    counts = (output / "memory-transport.log").read_text(encoding="utf-8").splitlines()
    if not counts or any(not re.fullmatch(r"necessary=[1-9][0-9]* unexpected=0", line) for line in counts):
        raise ValueError("Expected only necessary telemetry at the offline transport")
    report["necessaryEvents"] = sum(int(line.split()[0].split("=")[1]) for line in counts)
    (output / "memory.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    if sys.platform != "win32":
        raise SystemExit("Use a Windows host with an interactive desktop")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--payload", type=Path, required=True, help="Fresh local NativeAOT publish directory")
    parser.add_argument("--network-fixture", type=Path, required=True, help="Offline owner directory from publish_memory_fixture.py")
    parser.add_argument("--output", type=Path, required=True, help="A new folder for isolated profile and metrics")
    args = parser.parse_args()
    probe(args.payload, args.output, args.network_fixture)
