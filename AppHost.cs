namespace HdrToggle;

internal sealed record LastToggle(DateTime When, bool TurnedOn, string Source);

/// <summary>What the settings window and the flyout need from the tray app, which owns the settings and the shortcuts.</summary>
internal interface IAppHost
{
    AppSettings Settings { get; }

    /// <summary>The last time HDR was switched while the app ran, or null.</summary>
    LastToggle? Last { get; }

    /// <summary>HDR is being switched right now; a second press is ignored until it's done.</summary>
    bool Switching { get; }

    bool GameBarInstalled { get; }

    /// <summary>Win + Alt + B is being caught right now (the setting is on and Game Bar isn't installed).</summary>
    bool WinAltBActive { get; }

    /// <summary>Something the windows show changed: monitors, HDR state, settings, or Game Bar.</summary>
    event Action? StateChanged;

    /// <summary>The connected monitors. The windows ask for them here, so tools/screenshot.cs can show made-up ones.</summary>
    List<MonitorInfo> Monitors();

    void ToggleHdr(string source);

    /// <summary>Includes or leaves out a monitor when HDR is switched. <paramref name="live"/> is null for one that isn't connected.</summary>
    /// <returns>Null on success, otherwise a message for the user.</returns>
    string? SetIncluded(string id, MonitorInfo? live, bool included);

    /// <summary>Forgets a monitor that isn't connected.</summary>
    string? Forget(string id);

    /// <summary>Sets the custom shortcut (null removes it). If Windows refuses it, the old one stays.</summary>
    string? SetHotkey(string? hotkey);

    string? SetUseWinAltB(bool on);

    string? SetNotifyOnToggle(bool on);

    /// <summary>While the settings window records a shortcut, no shortcut may switch HDR.</summary>
    void SuspendShortcuts(bool suspended);

    Task<string?> RemoveGameBarAsync();

    /// <summary>Looks again for Game Bar, in case it was installed or removed while the app ran.</summary>
    void CheckGameBar();

    void ShowSettings();
}
