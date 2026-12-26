"""Exercise the packaged files and installer inputs without invoking any installer."""
from pathlib import Path
import shutil
import struct
import tempfile
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET

import package


class ProductIconTests(unittest.TestCase):
    def test_channels_have_distinct_frames_and_stable_and_ci_retain_the_original(self):
        self.assertEqual(package.ASSETS, package.launcher_icons("2.0.0"))
        self.assertEqual(package.ASSETS, package.launcher_icons("2.0.0.ci.abcdef"))
        with self.assertRaises(ValueError):
            package.launcher_icons("2.0.0.alpha.0")
        with self.assertRaises(ValueError):
            package.launcher_icons("../../beta")
        sets = [package.icon_frames(package.ASSETS / "icon.ico"),
                package.icon_frames(package.DISTRIBUTION / "installer.ico")]
        for channel in ("alpha", "beta"):
            folder = package.launcher_icons("2.0.0." + channel + ".1")
            self.assertEqual(package.DISTRIBUTION / channel, folder)
            frames = package.icon_frames(folder / "icon.ico")
            self.assertEqual(frames[256], (folder / "icon.png").read_bytes())
            for theme in ("light", "dark"):
                name = "neon-n-" + theme + ".png"
                image = (folder / name).read_bytes()
                self.assertEqual((512, 512), struct.unpack_from(">II", image, 16))
                self.assertNotEqual((package.ASSETS / "Brand" / name).read_bytes(), image)
            sets.append(frames)
        for size in (16, 24, 32, 48, 64, 128, 256):
            self.assertEqual(4, len({frames[size] for frames in sets}), size)

    def test_package_rejects_a_stale_launcher_icon_after_switching_channels(self):
        with tempfile.TemporaryDirectory() as directory:
            payload = Path(directory)
            (payload / "Assets").mkdir()
            for version in ("2.0.0.alpha.1", "2.0.0.beta.2", "2.0.0", "2.0.0.ci.abcdef"):
                shutil.copy2(package.launcher_icons(version) / "icon.png", payload / "Assets/icon.png")
                package.verify_launcher_icon(payload, version)
                different = "2.0.0" if ".alpha." in version else "2.0.0.alpha.1"
                with self.assertRaisesRegex(ValueError, "icon and release channel"):
                    package.verify_launcher_icon(payload, different)

    def test_windows_installer_resources_and_application_shortcuts_are_separate(self):
        root = Path(__file__).parent
        wix = ET.parse(root / "windows.wxs")
        icons = {entry.get("Id"): entry.get("SourceFile") for entry in wix.findall(".//{*}Icon")}
        self.assertEqual("$(var.IconPath)", icons["LauncherIcon"])
        self.assertEqual(r"$(var.InstallerAssets)\installer.ico", icons["InstallerIcon"])
        self.assertEqual("InstallerIcon", wix.find('.//{*}Property[@Id="ARPPRODUCTICON"]').get("Value"))
        shortcuts = wix.findall(".//{*}Shortcut")
        self.assertEqual({"StartMenu", "DesktopShortcutLink"}, {item.get("Id") for item in shortcuts})
        self.assertTrue(all(item.get("Icon") == "LauncherIcon" for item in shortcuts))
        setup = (root / "windows.iss").read_text(encoding="utf-8")
        self.assertIn(r"SetupIconFile={#InstallerAssets}\installer.ico", setup)
        self.assertIn("UninstallDisplayIcon={uninstallexe}", setup)
        self.assertEqual(2, setup.split("[Icons]")[1].split("[Registry]")[0].count(r'Filename: "{app}\Nexa.Desktop.exe"'))
        for tool, sizes in (("inno", ((164, 314), (55, 55))), ("wix", ((493, 312), (493, 58)))):
            for role, size in zip(("dialog", "banner"), sizes):
                name = f"{tool}-{role}.bmp"
                self.assertIn(name, setup if tool == "inno" else (root / "windows.wxs").read_text(encoding="utf-8"))
                bmp = (package.DISTRIBUTION / name).read_bytes()
                self.assertEqual(b"BM", bmp[:2])
                self.assertEqual(size, struct.unpack_from("<II", bmp, 18))
                self.assertEqual(24, struct.unpack_from("<H", bmp, 28)[0])
        for channel in ("alpha", "beta"):
            with tempfile.TemporaryDirectory(prefix="安装 日本語 Ω ") as directory:
                payload, work, output = [Path(directory) / name for name in ("payload", "work", "output")]
                for folder in (payload, work, output):
                    folder.mkdir()
                (work / "launcher.msi").write_bytes(b"inert test file")
                with patch("build_windows_shell.build"), patch.object(package, "required_tool", return_value="iscc"), \
                        patch.object(package, "run") as run, patch.object(package, "archive"):
                    package.windows(payload, output, work, "Nexa-test", "2.0.0." + channel + ".1", "2.0.0", "x64")
                inno, wix_args = [call.args for call in run.call_args_list]
                self.assertIn(f"/DInstallerAssets={package.DISTRIBUTION}", inno)
                self.assertIn(f"InstallerAssets={package.DISTRIBUTION}", wix_args)
                self.assertIn(f"IconPath={package.DISTRIBUTION / channel / 'icon.ico'}", wix_args)
