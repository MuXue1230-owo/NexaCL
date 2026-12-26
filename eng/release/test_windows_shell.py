import unittest
import xml.etree.ElementTree as ET
from pathlib import Path
from build_windows_shell import manifest, PACKAGE, CLSID

ROOT = Path(__file__).resolve().parents[2]

class WindowsShellTests(unittest.TestCase):
    def test_sparse_package_exposes_one_zip_flyout_and_matching_native_class(self):
        for arch in ("x64", "arm64"):
            tree = ET.fromstring(manifest(arch, 'CN=Nexa & Test'))
            identity = tree.find('{*}Identity')
            self.assertEqual(PACKAGE, identity.attrib['Name'])
            self.assertEqual('CN=Nexa & Test', identity.attrib['Publisher'])
            self.assertEqual(arch, identity.attrib['ProcessorArchitecture'])
            self.assertEqual('true', tree.find('.//{*}AllowExternalContent').text)
            item = tree.findall('.//{*}ItemType')
            self.assertEqual(['.zip'], [entry.attrib['Type'] for entry in item])
            self.assertEqual(CLSID, tree.find('.//{*}Class').attrib['Id'])
            self.assertEqual(CLSID, tree.find('.//{*}Verb').attrib['Clsid'])
            self.assertEqual(r'ShellIntegration\Nexa.ExplorerCommand.dll', tree.find('.//{*}Class').attrib['Path'])
            self.assertEqual('Nexa.Desktop.exe', tree.find('.//{*}Application').attrib['Executable'])

    def test_all_user_installers_register_each_user_and_remove_owned_identity(self):
        wix = ET.parse(ROOT / 'eng/release/windows.wxs')
        values = wix.findall('.//{*}RegistryValue')
        self.assertTrue(any(v.get('Name') == 'StubPath' and v.get('Value', '').endswith('--register') for v in values))
        cleanup = wix.find('.//{*}CustomAction[@Id="RemoveNativeExplorerPackage"]')
        self.assertEqual('no', cleanup.get('Impersonate'))
        self.assertIn('--unregister-all', cleanup.get('ExeCommand'))
        inno = (ROOT / 'eng/release/windows.iss').read_text(encoding='utf-8')
        self.assertIn('runasoriginaluser', inno)
        self.assertIn('--unregister-all', inno)

    def test_optional_trust_never_enables_developer_mode_or_installs_a_root(self):
        for relative in ('eng/release/windows.iss', 'eng/release/windows.wxs', 'src/platform/Nexa.ExplorerCommand/Registration.cpp'):
            source = (ROOT / relative).read_text(encoding='utf-8')
            for forbidden in ('AllowDevelopmentWithoutDevLicense', 'Import-PfxCertificate', 'Root\\Certificates'):
                self.assertNotIn(forbidden, source)
        native = (ROOT / 'src/platform/Nexa.ExplorerCommand/CertificateTrust.h').read_text()
        self.assertIn('L"TrustedPeople"', native)
        self.assertNotIn('L"Root"', native)
        self.assertIn('NEXA_SHELL_CERT_SHA256', native)
        wix = ET.parse(ROOT / 'eng/release/windows.wxs')
        explorer = wix.find('.//{*}Feature[@Id="ExplorerIntegration"]')
        self.assertEqual('200', explorer.get('Level'))
        self.assertIn('all users', explorer.get('Title'))
        self.assertIn('Trusted People', explorer.get('Description'))
        self.assertEqual({'Value': '1', 'Condition': 'UILevel = 5'}, explorer.find('{*}Level').attrib)
        self.assertEqual('rollback', wix.find('.//{*}CustomAction[@Id="RollbackShellTrust"]').get('Execute'))
        inno = (ROOT / 'eng/release/windows.iss').read_text()
        task = next(line for line in inno.splitlines() if line.startswith('Name: "explorerintegration"'))
        self.assertNotIn('unchecked', task)
        self.assertIn('all users', task)
        self.assertIn('Check: OfferExplorer', task)
        self.assertIn('Result := not WizardSilent;', inno)
        self.assertIn("Pos('/tasks=', Arg) = 1", inno)
        self.assertIn("Pos(',explorerintegration,'", inno)
        self.assertIn("not OfferExplorer or not WizardIsTaskSelected('explorerintegration')", inno)

    def test_welcome_and_finish_launch_are_interactive_and_user_context(self):
        inno = (ROOT / 'eng/release/windows.iss').read_text()
        self.assertIn('DisableWelcomePage=no', inno)
        self.assertIn('DisableDirPage=no', inno)
        self.assertIn('Filename: "{app}\\NexaCL.install"', inno)
        setup, launch = [line for line in inno.splitlines() if line.startswith('Filename: "{app}\\Nexa.Desktop.exe"')]
        self.assertIn('--configure-storage', setup)
        for flag in ('waituntilterminated', 'skipifsilent', 'runasoriginaluser'):
            self.assertIn(flag, setup)
        self.assertNotIn('postinstall', setup)
        for flag in ('postinstall', 'skipifsilent', 'runasoriginaluser'):
            self.assertIn(flag, launch)
        wix = ET.parse(ROOT / 'eng/release/windows.wxs')
        self.assertEqual('WixUI_FeatureTree', wix.find('.//{*}WixUI').get('Id'))
        self.assertEqual('INSTALLFOLDER', wix.find('.//{*}Feature[@Id="Launcher"]').get('ConfigurableDirectory'))
        self.assertEqual('NexaCL.install', wix.find('.//{*}IniFile[@Id="InstallationKind"]').get('Name'))
        self.assertEqual('yes', wix.find('.//{*}CustomAction[@Id="LaunchNexaCL"]').get('Impersonate'))
        configure = wix.find('.//{*}CustomAction[@Id="ConfigureStorage"]')
        self.assertEqual('yes', configure.get('Impersonate'))
        self.assertEqual('check', configure.get('Return'))
        self.assertIn('--configure-storage', configure.get('ExeCommand'))
        events = {p.get('Value'): p for p in wix.findall('.//{*}Publish')}
        self.assertEqual('UILevel = 5 AND NOT Installed', events['ConfigureStorage'].get('Condition'))
        self.assertLess(int(events['ConfigureStorage'].get('Order')), int(events['LaunchNexaCL'].get('Order')))
        self.assertTrue(any(p.get('Value') == 'LaunchNexaCL' and 'NOT Installed' in p.get('Condition', '') for p in wix.findall('.//{*}Publish')))

if __name__ == '__main__':
    unittest.main()
