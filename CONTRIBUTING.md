# Contributing

For a bug fix, go ahead and open a pull request. For anything else, please open an issue first so we can agree on it
before you spend time on the code.

This covers building and releasing HDR Toggle. For installing and using it, see the [README](README.md).

## Setup

You need Windows 11 and the .NET 10 SDK. Building the installer also needs Inno Setup 6:

```powershell
winget install Microsoft.DotNet.SDK.10
winget install JRSoftware.InnoSetup
```

## Building and running

```powershell
dotnet build
```

In VS Code, F5 builds and starts the tray app. The second launch configuration runs `--list`, which prints the
connected monitors, their HDR state and whether the settings include them, then exits without changing anything.

Outside VS Code, start `src\bin\Debug\net10.0-windows10.0.22000.0\HdrToggle.exe`. Only one copy runs at a time; starting it
again opens the settings window of the copy that's running, so close an installed copy first.

The app's settings and log are in `%APPDATA%\HDRToggle`.

CI builds every push to `main` and every pull request.

For checking the HDR switch without the tray, the exe also has a command-line mode:

```powershell
HdrToggle.exe --list                 # monitors, their HDR state and whether the settings include them
HdrToggle.exe --hdr on 1             # turn HDR on for Display 1 (or off, or "all", or a settings id)
HdrToggle.exe --toggle               # what the shortcut does, using settings.json
HdrToggle.exe --only "LG TV"         # include only this saved monitor, matched by id or name prefix
```

`--only` hands the change to the running copy over a named pipe (`CommandPipe.cs`) when there is one, since the tray
app saves its in-memory settings on every change and would overwrite an edit made behind its back.

## Building the installer

```powershell
./build-installer.ps1
```

This writes `dist\HDRToggle-Setup-<version>.exe`, with the version taken from `<Version>` in `src\HdrToggle.csproj`. The
installer doesn't include the .NET runtime. It downloads the .NET Desktop Runtime during setup if the PC doesn't have
it.

## Updating the screenshots

```powershell
dotnet run --file tools/screenshot.cs
```

This opens the settings window and the tray panel with made-up monitors and captures each in light and dark mode to
`docs\settings-light.png`, `docs\settings-dark.png`, `docs\flyout-light.png` and `docs\flyout-dark.png`. A plain
background covers the screens while it runs. Keep the mouse away from the windows.

## Releasing

Commit everything on `main`, then run:

```powershell
./release.ps1 <x.y.z>
```

You can also pass `patch`, `minor` or `major` to bump from the current version. The script:

1. Stops if there are uncommitted changes, you're not on `main`, or the tag already exists.
2. Builds the app and stops if the build fails.
3. Sets `<Version>` in `src\HdrToggle.csproj`.
4. Commits the change as `Bump version to v<x.y.z>` and creates the tag `v<x.y.z>`.
5. Pushes the commit and the tag to GitHub.

The tag starts the [release workflow](.github/workflows/release.yml), which checks that the tag matches the csproj
version, builds the installer and creates a GitHub release with it attached.

## Updating the icon

```powershell
dotnet run --file tools/make-icon.cs -- split
```

This writes `src\app.ico` and `icon-preview.png`, which shows every size on a dark and a light taskbar. The icon is Color
Profile Keeper's monitor with HDR Toggle's own screen. `split` is the current design; `ramp` draws the brightness ramp
that was the other option. Rebuild the app afterwards to pick up the new icon. Explorer caches program icons, so the
exe can show the old one in File Explorer for a while.
