# Brand assets

Product brand-image sources live here. `eng/build/ArtworkResources.props` embeds them into Artwork; callers use their existing logical identities. Preserve image permissions and resource names when generating and distributing assets.

## Application and installer icons

Keep `Assets/icon.ico`, `Assets/icon.png`, the original SVGs and the two
512-pixel exports unchanged when adjusting a badge. From the repository
root run the following command with .NET 10 to generate the distribution
resources and a preview of the actual frames.

```sh
dotnet run --file eng/assets/GenerateChannelIcons.cs -- --preview _tmp/icon-preview
```

The generator uses the existing per-size exports and draws independent
SkiaSharp paths without relying on fonts. At 16 and 24 pixels the badges
read A or B. Larger frames read ALPHA or BETA. Commit the generated
`Assets/Distribution` files alongside changes to the generator. Packaging
uses these files directly and does not run the artwork tools.

The bootstrap owns the executable icon and the loose PNG. The native
window, tray and splash choose their built-in light and dark images from
the admitted launcher version. Custom theme artwork keeps precedence.
Stable and CI use the original images. Windows shortcuts and Linux desktop
entries identify the application. Windows setup, uninstall entries and
the macOS installer pane use the tray and arrow artwork. File managers
may show their own generic icons for package containers.
