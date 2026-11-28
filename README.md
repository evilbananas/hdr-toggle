# HDR Toggle

A Windows 11 tray app that turns HDR on and off for the monitors you pick, all at once, with one click or a keyboard shortcut. Monitors are matched by EDID, so the app keeps switching the right ones when they move to another port.

Click the tray icon for a small panel with a big HDR button and a checkbox for each monitor. The settings window, opened from the panel's gear or by starting the app again, is where you set a shortcut and choose what runs at sign-in.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/flyout-dark.png">
  <img alt="The tray panel with HDR on for two monitors" src="docs/flyout-light.png" width="360">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/settings-dark.png">
  <img alt="The settings window with four monitors" src="docs/settings-light.png" width="760">
</picture>

## Problems it fixes

- Turning HDR on in Windows Settings takes several clicks for each monitor.
- Windows' own Win + Alt + B shortcut comes from Xbox Game Bar, and it decides which displays to switch.
- With two HDR monitors, they can end up one on and one off. HDR Toggle turns every picked monitor on unless all of them already are, in which case it turns them all off.
- You want a shortcut of your own that also works in full-screen games.

## Win + Alt + B

HDR Toggle can take over Win + Alt + B, but only when Xbox Game Bar isn't installed. Game Bar answers that shortcut itself, in a way Windows doesn't let other apps block, so with both installed each would switch HDR on every press. While Game Bar is installed the option stays off, and the settings window offers to remove Game Bar for you. You can reinstall Game Bar from the Microsoft Store at any time; HDR Toggle then hands the shortcut back to it.

## Install

Run `HDRToggle-Setup-<version>.exe`. It installs for your account only, with no admin prompt, and installs the .NET Desktop Runtime if it's missing. Start with Windows is ticked by default.

Settings are kept in `%APPDATA%\HDRToggle\settings.json`, next to the log.

## Works with Color Profile Keeper

Windows often drops a monitor's color profile when HDR is switched. [Color Profile Keeper](https://github.com/evilbananas/color-profile-keeper) puts the SDR and HDR profiles back each time, so the two apps work well together.

## License

GPL-3.0-or-later. You can use, change and share the app under the GNU General Public License, version 3 or any later version. See [LICENSE](LICENSE).
