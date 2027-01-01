# NXML, NSS, and presentation

`src/rendering/` contains the semantic Renderer, NXML compiler/runtime, platform contracts, and backends. Product pages, dynamic fragments, components, styles, and localization reside in `src/app/Nexa.Desktop/Ui/`. Managed development and the released `nexa-ui` use the same product interface.

NXML defines structure, identity, roles, bindings, and intents. NSS defines styling. Renderer reads versioned state without resolving concrete services. Controllers project state, bind intents, and observe asynchronous completion; render paths never synchronously wait for IPC or IO.

The compiler checks component declarations, catalogs, and generated tables. Runtime control types are not inferred through reflection. Host-private IR and public extension UI contracts have separate versions; internal object layouts are not stable ABIs.

Layout, virtualization, and hit testing share generation-matched metrics and geometry. Scroll anchors, clipping, keyboard order, accessibility, and visible bounds must agree. Resources, input, animation, and native windows have explicit scopes. Closing a window promptly cancels work and retires resources asynchronously without waiting on the UI thread.

Distribute UI resources with the runtime. Verify light/dark themes, narrow windows, keyboard/controller navigation, failures, and actual native windows. See [themes](themes.md) and [Sidecar](sidecar.md).

## Preview the shipping theme

Use the packaged default Liuli theme (`Themes/BuiltIn`, `nexa.builtin`) for
desktop and hosted Sidecar previews, including screenshots shared for review.
Choose the light or dark mode through settings. Load the actual package before
rendering and keep its native resources attached throughout the capture.
`DefaultPreviewTheme` checks the active package, compiled styles, and native
generation. If a check fails, fix the preview before sharing it. Use separate,
clearly labeled captures for intentional alternate-theme or fallback tests.

## Launcher interaction review

The Host owns page titles, back navigation and the active page stack, including Market and online subpages. Keep one primary action per section. An icon-only button needs a localized accessible name and a pointer or keyboard hint. Pair progress, selection and errors with shape or text so that color alone never carries the state. Keep confirmation, consent, device-code and destructive-action warnings visible.

The desktop and built-in theme use the same settings values and intents. Boolean rows expose switches, including inverted settings and instance overrides. Keep enum choices explicit. Measure translated labels before placing fixed-width actions. When changing the resource filter layout, keep the hit region and the scrolling viewport aligned. Launch progress belongs to the selected attempt, including when another instance runs in the background. These projections do not change the Sidecar protocol or the saved settings format.

After building `tests/app/Nexa.Desktop.Tests` in Release, run these probes from the repository root in a desktop session. Use an empty output directory for each pass.

```powershell
$desktopTests = 'tests/app/Nexa.Desktop.Tests/bin/Release/net10.0/Nexa.Desktop.Tests.dll'
dotnet $desktopTests --native-launch-preview .artifacts/review/launch
dotnet $desktopTests --native-wardrobe-setup-preview .artifacts/review/wardrobe
foreach ($mode in 'light', 'dark') {
    dotnet $desktopTests --native-theme-pages-preview $mode ".artifacts/review/pages-$mode"
    dotnet $desktopTests --native-resource-preview $mode ".artifacts/review/resources-$mode"
    dotnet $desktopTests --native-screenshot-render-preview $mode ".artifacts/review/screenshots-$mode"
}
```

Compare the same window size and theme across revisions. The probes render the actual controls with fixture data. The screenshot render probe exercises the gallery without starting a recorder. For hosted pages, pass a matching exported Sidecar UI fixture and a separate output directory to `--sidecar-ui-preview`. These checks do not sign in, validate transfers against a live service, or publish screenshots.
