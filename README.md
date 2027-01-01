# HDR Toggle

A Windows 11 tray app that turns HDR on and off for the monitors you pick, all at once, with one click or a keyboard shortcut. Monitors are matched by EDID, so the app keeps switching the right ones when they move to another port.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/settings-dark.png">
  <img alt="The settings window with four monitors" src="docs/settings-light.png" width="700">
</picture>

## Tray panel

Left-click the tray icon to open a card with a button that toggles HDR on the monitors you've set up. The card also shows which shortcuts are configured.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/flyout-dark.png">
  <img alt="The tray panel with HDR on for one monitor" src="docs/flyout-light.png" width="360">
</picture>

## Win + Alt + B

HDR Toggle can take over Win + Alt + B, but only when Xbox Game Bar isn't installed. Game Bar answers that shortcut itself, in a way Windows doesn't let other apps block, so with both installed each would switch HDR on every press. While Game Bar is installed the option stays off, and the settings window offers to remove Game Bar for you. You can reinstall Game Bar from the Microsoft Store at any time; HDR Toggle then hands the shortcut back to it.

Without Game Bar, Windows still tries to open it when you press the Xbox button on a controller, and asks you to find an app for an `ms-gamebar` link in the Microsoft Store. HDR Toggle registers a handler that does nothing for those links while Game Bar is gone, and removes it when Game Bar is reinstalled. The handler stays if you uninstall HDR Toggle.

## Install

### Manual

Download `HDRToggle-Setup-<version>.exe` from the [latest release](https://github.com/evilbananas/hdr-toggle/releases/latest).

### Winget

Open a **Terminal** or **PowerShell** and run the below command:

   ```
   winget install evilbananas.HDRToggle
   ```

### Settings file

Settings are kept in `%APPDATA%\HDRToggle\settings.json`, next to the log.

## Command line

`HdrToggle.exe` is in `%LOCALAPPDATA%\Programs\HDRToggle`, which isn't on your PATH. It takes one of these options:

```
HdrToggle --list                                   list monitors, their HDR state and whether settings include them
HdrToggle --hdr on|off <id|display number|all>     switch one monitor, or every HDR monitor
HdrToggle --toggle                                 do what the shortcut does
HdrToggle --only <name|id>                         include one saved monitor and leave out the others
```

`--only` takes a monitor's id or the start of its name, such as `"LG TV"`, and works for monitors that aren't connected. If the tray app is running, the change goes through the tray app, so it isn't overwritten the next time the tray app saves. Exit codes are 0 for success, 1 for a failure and 2 for a bad option.

## Works with Color Profile Keeper

Windows often drops a monitor's color profile when HDR is switched. [Color Profile Keeper](https://github.com/evilbananas/color-profile-keeper) puts the SDR and HDR profiles back each time, so the two apps work well together.

## License

GPL-3.0-or-later. You can use, change and share the app under the GNU General Public License, version 3 or any later version. See [LICENSE](LICENSE).
