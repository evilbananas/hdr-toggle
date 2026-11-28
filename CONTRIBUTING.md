# Contributing

For a bug fix, go ahead and open a pull request. For anything else, please open an issue first so we can agree on it
before you spend time on the code.

This covers building HDR Toggle. For installing and using it, see the [README](README.md).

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

Then start `bin\Debug\net10.0-windows10.0.22000.0\HdrToggle.exe`. Only one copy runs at a time; starting it again opens
the settings window of the copy that's running, so close an installed copy first.

The app's settings and log are in `%APPDATA%\HDRToggle`.

For checking the HDR switch without the tray, the exe also has a command-line mode:

```powershell
HdrToggle.exe --list                 # monitors, their HDR state and whether the settings include them
HdrToggle.exe --hdr on 1             # turn HDR on for Display 1 (or off, or "all", or a settings id)
HdrToggle.exe --toggle               # what the shortcut does, using settings.json
```

## Building the installer

```powershell
./build-installer.ps1
```

This writes `dist\HDRToggle-Setup-<version>.exe`, with the version taken from `<Version>` in `HdrToggle.csproj`. The
installer doesn't include the .NET runtime. It downloads the .NET Desktop Runtime during setup if the PC doesn't have
it.

## Updating the icon

```powershell
dotnet run --file tools/make-icon.cs -- split
```

This writes `app.ico` and `icon-preview.png`, which shows every size on a dark and a light taskbar. The icon is Color
Profile Keeper's monitor with HDR Toggle's own screen. `split` is the current design; `ramp` draws the brightness ramp
that was the other option. Rebuild the app afterwards to pick up the new icon. Explorer caches program icons, so the
exe can show the old one in File Explorer for a while.
