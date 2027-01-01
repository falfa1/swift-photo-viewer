# Swift Photo Viewer

A fast photo viewer with a built-in photo editor, for Windows 10 and 11.

## Install

Run `dist/SwiftPhotoSetup.exe`. It installs for the current user, without an administrator password.
To use it on another PC, copy that one file there and run it.

To update, run the new setup. It finds the installed version, replaces it in the same folder and keeps your
settings, even while the viewer is open. It never puts an older version over a newer one.

`dist/SwiftPhoto.exe` is the program on its own. It also runs without installing, for example from a USB stick.

Switches for setting up many PCs: `SwiftPhotoSetup.exe /S` installs silently, `/desktop` adds a desktop
shortcut, `"/D=C:\Some Folder"` picks the folder. To remove it, use Windows Settings > Apps.

## The editor

Press **E** in the viewer, or open a `.psd` or `.sphoto` file. It has its own window and process, so the
viewer starts as fast as before. Press F1 in the editor for the shortcuts.

- **Layers:** 26 blend modes, opacity, masks, clipping, adjustment layers, and effects (shadow, glow, stroke, bevel)
- **Selecting:** rectangle, ellipse, lasso, magic wand, selection brush, color range, subject, feather, grow
- **Painting and retouching:** brush, pencil, eraser, gradient, bucket, clone, healing, red eye, dodge, burn,
  sponge, blur, smudge, liquify, history brush, and removing things with content-aware fill
- **Text, shapes, crop, straighten, free transform, distort**
- **17 adjustments** (levels, curves, hue and saturation, ...) and **39 filters** (blurs, sharpening, noise, artistic, ...)
- **Auto corrections:** auto contrast, tone, colour, equalize, and **Convert film negative** — turns a scanned colour
  negative into a positive in one click, inverting it and removing the orange film tint. Choose Auto (balanced),
  Kodak 400 (warm), Fujifilm 400 (cool) or Cool blue for the look you want (Image menu)
- **Files:** opens photos, Photoshop files and its own `.sphoto` projects; saves those plus JPEG, PNG, TIFF and BMP

Save as `.sphoto` to keep everything editable. In Photoshop files, text becomes pixels and adjustment layers
are merged into the layers below.

Not included: generative AI, pens and paths, layer groups, smart objects, CMYK and 16-bit editing, actions,
pen pressure. Layer effects become their own layers and do not follow later changes.

Unsaved work is copied to `%LOCALAPPDATA%\SwiftPhoto\recovery` while you edit and offered again after a crash.

## Build

    powershell -ExecutionPolicy Bypass -File build.ps1          # add -Tests for the test programs

It uses the C# compiler that is part of Windows, so there is nothing to download.

## How it is put together

| File | Role |
|---|---|
| `src/ViewerForm.cs`, `ViewerForm.Chrome.cs` | The window: photos, zoom, toolbar, filmstrip, input |
| `src/Renderer.cs` | Draws the photo on all CPU cores, without the graphics driver's 3D features |
| `src/DecodeService.cs` | Starts, feeds and replaces the helper processes that open photo files |
| `src/Decoder.cs` | What runs inside a helper: file in, pixels out through shared memory |
| `src/Editor/Document.cs`, `Compositor.cs` | The picture: unchanging snapshots that share tiles, so undo is instant; blending |
| `src/Editor/Ops.cs`, `Brush.cs`, `Adjust.cs`, `Filters.cs`, `Select.cs`, `Cut.cs`, `Patch.cs`, `Geometry.cs` | Everything that changes pixels |
| `src/Editor/Files.cs`, `Recovery.cs` | Projects, Photoshop files, photos, safety copies |
| `src/Editor/EditorForm.cs`, `Commands.cs`, `Canvas.cs`, `Panels.cs`, `Ui.cs` | The editor's window, menus and tools |
| `setup/Setup.cs` | Installer and uninstaller |

If something goes wrong, details are in `%LOCALAPPDATA%\SwiftPhoto\log.txt`.

## Tests

    bash run-tests.sh <work folder>                    # viewer and editor: features, corrupt files, random use, speed
    obj\Scaling.exe <viewer exe> <photo> <output folder>   # no cut-off text at 100% to 300% display scaling
    tests/ui.ps1, tests/install.ps1, tests/upgrade.ps1     # drive the real window, the installer and updates

## License

MIT. See [LICENSE](LICENSE).
