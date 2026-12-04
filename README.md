![QuickLook icon](https://user-images.githubusercontent.com/1687847/29485863-8cd61b7c-84e2-11e7-97d5-eacc2ba10d28.png)

# QuickLook.Plugin.CADImport

This plugin allows [QuickLook](https://github.com/QL-Win/QuickLook) to preview CAD file formats.

## Supported extensions

The following file extensions are treated as CAD files.

- dwg - AutoCAD Binary Drawing Format
- dxf - AutoCAD Drawing Exchange Format
- plt - Hewlett-Packard Graphics Language
- cgm - Computer Graphics Metafile

## Usage

1. Scroll mouse wheel to zoom in/out.
2. Double left click to reset the scaling.
3. Press and drag the middle mouse button to pan the view (default).
4. In the QuickLook title-bar three-dot menu, select **Pan: Left/Middle/Right mouse button** to change the pan button. The selected button is marked and the preference is saved.

The title-bar menu requires a menu-enabled build and a compatible QuickLook host (verified against the QuickLook 4.6.0 source API). In legacy builds without the menu, the same preference can be changed while QuickLook is closed by editing `<PanButton>Middle</PanButton>` inside `<Settings>` in `QuickLook.Plugin.CADImport.config` in QuickLook's user-data directory. Valid values are `Left`, `Middle` and `Right`.

## Building with the title-bar menu

The pinned QuickLook.Common submodule does not expose `IMoreMenu`. To compile the native menu against QuickLook 4.6.0, use its installed or extracted `QuickLook.Common.dll` instead. In a Windows Developer PowerShell, from the repository root, generate the existing version/metadata files and build the plugin project:

```powershell
powershell -ExecutionPolicy Bypass -File .\Scripts\update-version.ps1
msbuild .\QuickLook.Plugin.CADImport\QuickLook.Plugin.CADImport.csproj /restore /p:Configuration=Release "/p:QuickLookCommonPath=C:\path\to\QuickLook\QuickLook.Common.dll"
```

Use a DLL from a compatible QuickLook installation and do not distribute it with the plugin. Omitting `QuickLookCommonPath` retains the original submodule-based build without the title-bar menu.

## Licenses

![GPL-v3](https://www.gnu.org/graphics/gplv3-127x51.png)

This project references many other open-source projects. See [here](https://github.com/QL-Win/QuickLook/wiki/On-the-Shoulders-of-Giants) for the full list.

All source codes are licensed under [GPL-3.0](https://opensource.org/licenses/GPL-3.0).

If you want to make any modification on these source codes while keeping new codes not protected by GPL-3.0, please contact me for a sublicense instead.

