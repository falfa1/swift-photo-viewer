# Swift Photo Viewer

For Windows 10 and 11.

## Install

Run `dist/SwiftPhotoSetup.exe`. It installs for the current user, without an administrator password.
To use it on another PC, copy that one file there and run it.

`dist/SwiftPhoto.exe` is the program on its own. It also runs without installing, for example from a USB stick.

Switches for setting up many PCs: `SwiftPhotoSetup.exe /S` installs silently, `/desktop` adds a desktop
shortcut, `"/D=C:\Some Folder"` picks the folder. To remove it, use Windows Settings > Apps.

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
| `setup/Setup.cs` | Installer and uninstaller |

If something goes wrong, details are in `%LOCALAPPDATA%\SwiftPhoto\log.txt`.

## Tests

    bash run-tests.sh <work folder>                    # formats, corrupt files, killed helpers, speed
    obj\Scaling.exe <viewer exe> <photo> <output folder>   # no cut-off text at 100% to 300% display scaling
    tests/ui.ps1, tests/install.ps1                    # drive the real window and the real installer

## License

MIT. See [LICENSE](LICENSE).
