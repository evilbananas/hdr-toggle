namespace HdrToggle;

/// <summary>
/// The tray icon and everything behind it: settings, shortcuts, the HDR switch, and the flyout and settings window.
/// A left click opens the flyout; the right-click menu has the same actions plus Settings and Exit.
/// </summary>
internal sealed class TrayApp : ApplicationContext, IAppHost
{
    // Display changes arrive in bursts while Windows settles a new layout; act once after it goes quiet.
    private const int DebounceMs = 750;

    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _toggleItem, _startupItem;
    private readonly ToolStripSeparator _monitorsEnd;
    private readonly List<ToolStripItem> _monitorItems = [];
    private readonly ChangeWatcher _watcher;
    private readonly HotkeyWindow _hotkey = new();
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = DebounceMs };
    private readonly EventWaitHandle _showSettings = new(false, EventResetMode.AutoReset, Program.ShowSettingsEventName);
    private readonly RegisteredWaitHandle _showSettingsWait;
    private readonly CommandPipe _commands;
    private WinAltBHook? _winAltB;
    private bool _suspended;
    private SettingsWindow? _settingsWindow;
    private Flyout? _flyout;

    public AppSettings Settings { get; } = AppSettings.Load();
    public LastToggle? Last { get; private set; }
    public bool Switching { get; private set; }
    public bool GameBarInstalled { get; private set; }
    public bool WinAltBActive => _winAltB is not null;
    public event Action? StateChanged;
    public List<MonitorInfo> Monitors() => Displays.Enumerate();

    public TrayApp()
    {
        _toggleItem = new ToolStripMenuItem("Turn HDR on", null, (_, _) => ToggleHdr("tray menu"));
        _startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup());
        _monitorsEnd = new ToolStripSeparator();

        _menu = new ContextMenuStrip();
        _menu.Items.Add(new ToolStripMenuItem("Settings…", null, (_, _) => ShowSettings()) { Font = new Font(_menu.Font, FontStyle.Bold) });
        _menu.Items.Add(_toggleItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("Monitors") { Enabled = false });
        _menu.Items.Add(_monitorsEnd);
        _menu.Items.Add(_startupItem);
        _menu.Items.Add("Show log file", null, (_, _) => ShowLog());
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Exit", null, (_, _) => ExitThread());
        _menu.Opening += (_, _) => RefreshMenu();

        _tray = new NotifyIcon
        {
            Icon = AppIcon.Create(SystemInformation.SmallIconSize.Width),
            Text = "HDR Toggle",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowFlyout(); };

        _hotkey.Pressed += () => ToggleHdr("shortcut");
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            CheckGameBar();
            UpdateTooltip();
            StateChanged?.Invoke();
        };
        _watcher = new ChangeWatcher();
        _watcher.Changed += source =>
        {
            if (source == ChangeSource.Device) MonitorSerials.Invalidate();
            _debounce.Stop();
            _debounce.Start();
        };

        // A second launch of the exe sets this event; show the settings on the UI thread.
        var ui = SynchronizationContext.Current!;
        _showSettingsWait = ThreadPool.RegisterWaitForSingleObject(_showSettings,
            (_, _) => ui.Post(_ => ShowSettings(), null), null, Timeout.Infinite, executeOnlyOnce: false);

        Log.Write("Started.");
        if (Settings.IsNew)
        {
            Settings.AddConnectedHdrMonitors(Displays.Enumerate());
            Save();
        }
        // Commands from the command line, such as --only, run here so this copy's settings stay the ones on disk.
        _commands = new CommandPipe(ui, RunCommand);

        GameBarInstalled = GameBar.IsInstalled();
        GameBar.SilenceLinks(!GameBarInstalled);
        if (GameBarInstalled && Settings.UseWinAltB)
            Log.Write("Game Bar is installed, so Win + Alt + B is left to it.");
        if (ApplyShortcuts() is { } problem) ShowNotification("Shortcut not set", problem);
        UpdateTooltip();
    }

    // ---------- Shortcuts ----------

    /// <summary>Registers the custom shortcut and starts or stops the Win + Alt + B hook to match the settings.</summary>
    /// <returns>Null when everything asked for is in place, otherwise a message for the user.</returns>
    private string? ApplyShortcuts()
    {
        if (_suspended) return null;

        string? problem = _hotkey.Register(Settings.Hotkey);
        if (problem is not null) Log.Write($"Shortcut: {problem}");

        bool wantHook = Settings.UseWinAltB && !GameBarInstalled;
        if (wantHook && _winAltB is null)
        {
            _winAltB = new WinAltBHook(() => ToggleHdr("Win + Alt + B"));
            if (_winAltB.Installed) Log.Write("Catching Win + Alt + B.");
            else
            {
                _winAltB.Dispose();
                _winAltB = null;
                problem ??= "Windows didn't allow HDR Toggle to watch for Win + Alt + B.";
            }
        }
        else if (!wantHook && _winAltB is not null)
        {
            _winAltB.Dispose();
            _winAltB = null;
            Log.Write("Stopped catching Win + Alt + B.");
        }
        return problem;
    }

    public void SuspendShortcuts(bool suspended)
    {
        if (_suspended == suspended) return;
        _suspended = suspended;
        if (suspended)
        {
            _hotkey.Register(null);
            _winAltB?.Dispose();
            _winAltB = null;
        }
        else ApplyShortcuts();
    }

    public string? SetHotkey(string? hotkey)
    {
        string? old = Settings.Hotkey;
        // Try it with Windows straight away, so a shortcut another app holds is refused while the user is looking.
        if (_hotkey.Register(hotkey) is { } problem)
        {
            _hotkey.Register(_suspended ? null : old);
            return problem;
        }
        if (_suspended) _hotkey.Register(null);

        Settings.Hotkey = string.IsNullOrWhiteSpace(hotkey) ? null : hotkey;
        Log.Write(Settings.Hotkey is null ? "Shortcut removed." : $"Shortcut set to {Settings.Hotkey}.");
        return Save() ?? Changed();
    }

    public string? SetUseWinAltB(bool on)
    {
        if (on && GameBarInstalled)
            return "Remove Xbox Game Bar first. It switches HDR on Win + Alt + B too, and Windows doesn't let other apps stop it.";
        Settings.UseWinAltB = on;
        string? problem = Save() ?? ApplyShortcuts();
        Changed();
        return problem;
    }

    public void CheckGameBar()
    {
        bool installed = GameBar.IsInstalled();
        if (installed == GameBarInstalled) return;
        GameBarInstalled = installed;
        Log.Write(installed ? "Game Bar was installed." : "Game Bar was removed.");
        GameBar.SilenceLinks(!installed);
        ApplyShortcuts();
        Changed(); // an open settings window shows or hides the Game Bar row
        if (installed && Settings.UseWinAltB)
            ShowNotification("Win + Alt + B handed back to Game Bar",
                "Xbox Game Bar is installed again. It switches HDR on Win + Alt + B itself, so HDR Toggle stopped using that shortcut.");
    }

    public async Task<string?> RemoveGameBarAsync()
    {
        string? problem = await GameBar.RemoveAsync();
        CheckGameBar();
        Changed();
        return problem;
    }

    // ---------- Switching HDR ----------

    public async void ToggleHdr(string source)
    {
        if (Switching) return; // a second press while Windows is still switching modes would undo the first
        Switching = true;
        Changed();
        ToggleResult result;
        (string Title, string Text)? failure = null;
        try
        {
            var snapshot = Settings.SnapshotMonitors();
            result = await Task.Run(() => HdrSwitcher.Toggle(snapshot));
        }
        catch (Exception ex)
        {
            Log.Write($"Switching HDR failed: {ex}");
            failure = ("Couldn't switch HDR", ex.Message);
            return;
        }
        finally
        {
            Switching = false;
            Changed();
            if (failure is { } f) ReportProblem(f.Title, f.Text);
        }

        if (result.Problem is { } problem)
        {
            Log.Write($"HDR not switched ({source}): {problem}");
            ReportProblem("HDR not switched", problem);
            return;
        }

        string state = result.TurnedOn ? "on" : "off";
        Log.Write($"HDR {state} ({source}): {string.Join(", ", result.Changed)}" +
            (result.Failed.Count > 0 ? $"; failed: {string.Join(", ", result.Failed)}" : ""));
        Last = new LastToggle(DateTime.Now, result.TurnedOn, source);

        UpdateTooltip();
        Changed();

        if (result.Failed.Count > 0)
            ReportProblem($"Couldn't turn HDR {state} everywhere",
                $"{string.Join(", ", result.Failed)} didn't switch. Check that HDR is allowed in Windows display settings.");
        // The flyout's tile already shows the new state, and the toast would pop up on top of it.
        else if (Settings.NotifyOnToggle && source != "flyout")
            ShowNotification($"HDR {state}", string.Join(", ", result.Changed));
    }

    /// <summary>
    /// A toast, and the same message under the flyout's tile while it's open, since the toast can cover the tile.
    /// Called after Changed(), so the flyout has refreshed before the message goes in.
    /// </summary>
    private void ReportProblem(string title, string text)
    {
        ShowNotification(title, text);
        if (_flyout is { IsVisible: true }) _flyout.ShowProblem($"{title}: {text}");
    }

    // ---------- Monitors and options ----------

    private CommandResult RunCommand(string command, string argument)
    {
        if (command != IncludeOnlyCommand.Name) return new(2, Error: $"Unknown command \"{command}\".");
        var result = IncludeOnlyCommand.Run(Settings, argument, Save);
        UpdateTooltip();
        Changed();
        return result;
    }

    public string? SetIncluded(string id, MonitorInfo? live, bool included)
    {
        var config = Settings.Monitors.GetValueOrDefault(id);
        if (config is null && live is not null) config = Settings.Remember(live, Displays.Enumerate());
        if (config is null) return "That monitor isn't in the settings any more.";
        config.Enabled = included;
        Log.Write($"{config.FriendlyName}: {(included ? "included" : "left out")}.");
        return Save() ?? Changed();
    }

    public string? Forget(string id)
    {
        if (Settings.Monitors.Remove(id)) Log.Write($"Forgot monitor {id}.");
        return Save() ?? Changed();
    }

    public string? SetNotifyOnToggle(bool on)
    {
        Settings.NotifyOnToggle = on;
        return Save() ?? Changed();
    }

    private string? Save()
    {
        try
        {
            Settings.Save();
            return null;
        }
        catch (Exception ex)
        {
            Log.Write($"Could not save settings: {ex.Message}");
            return $"Settings not saved: {ex.Message}";
        }
    }

    /// <summary>Tells the windows to redraw. Returns null so callers can end with <c>return Save() ?? Changed();</c>.</summary>
    private string? Changed()
    {
        StateChanged?.Invoke();
        return null;
    }

    // ---------- Windows ----------

    public void ShowSettings()
    {
        CheckGameBar();
        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == System.Windows.WindowState.Minimized)
                _settingsWindow.WindowState = System.Windows.WindowState.Normal;
            _settingsWindow.Activate();
            return;
        }
        SettingsWindow.EnsureWpf();
        _settingsWindow = new SettingsWindow(this);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        // A WPF window on a WinForms message loop needs this for keyboard input (Tab, typing, accelerators).
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(_settingsWindow);
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void ShowFlyout()
    {
        if (_flyout is null)
        {
            SettingsWindow.EnsureWpf();
            _flyout = new Flyout(this);
            System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(_flyout);
        }
        if (!_flyout.IsVisible) CheckGameBar();
        _flyout.Toggle();
    }

    // ---------- Tray ----------

    /// <summary>Fills the menu's monitor list from what's connected now, and the toggle and startup items.</summary>
    private void RefreshMenu()
    {
        foreach (var item in _monitorItems) { _menu.Items.Remove(item); item.Dispose(); }
        _monitorItems.Clear();

        var live = Displays.Enumerate();
        int at = _menu.Items.IndexOf(_monitorsEnd);
        foreach (var m in live.Where(m => m.Active))
        {
            var config = Settings.Find(m, live);
            var item = new ToolStripMenuItem(m.HdrSupported ? m.Label : $"{m.Label} (no HDR)")
            {
                Enabled = m.HdrSupported,
                Checked = m.HdrSupported && config?.Enabled == true,
                ShortcutKeyDisplayString = m.HdrSupported ? $"{m.DisplayName} · {m.ColorModeText}" : m.DisplayName,
            };
            item.Click += (_, _) => SetIncluded(config is null ? m.Id : Settings.Monitors.First(kv => kv.Value == config).Key, m, !item.Checked);
            _menu.Items.Insert(at++, item);
            _monitorItems.Add(item);
        }

        var included = HdrSwitcher.IncludedLive(Settings, live);
        _toggleItem.Text = HdrSwitcher.WouldTurnOn(included) ? "Turn HDR on" : "Turn HDR off";
        _toggleItem.Enabled = included.Count > 0 && !Switching;
        _toggleItem.ShortcutKeyDisplayString = Settings.Hotkey ?? (WinAltBActive ? "Win+Alt+B" : null);
        _startupItem.Checked = Startup.IsEnabled();
    }

    private void UpdateTooltip()
    {
        try
        {
            var included = HdrSwitcher.IncludedLive(Settings, Displays.Enumerate());
            string text = included.Count == 0 ? "No monitors picked"
                : included.All(m => m.HdrOn) ? "HDR on"
                : included.Any(m => m.HdrOn) ? "HDR on for some monitors"
                : "HDR off";
            // NotifyIcon.Text is limited to 127 characters.
            string full = $"HDR Toggle\n{text}";
            _tray.Text = full.Length > 127 ? full[..127] : full;
        }
        catch (Exception ex) { Log.Write($"Could not read monitor state: {ex.Message}"); }
    }

    private void ShowNotification(string title, string text)
    {
        try
        {
            if (Toast.Show(title, text) is { } off) Log.Write($"Notification \"{title}\" not shown: notifications are off in Windows ({off}).");
        }
        catch (Exception ex)
        {
            Log.Write($"Could not show a toast notification ({ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}); showing a balloon tip instead.");
            _tray.ShowBalloonTip(5000, title, text, ToolTipIcon.Info);
        }
    }

    private void ToggleStartup()
    {
        try { Startup.Set(!Startup.IsEnabled()); }
        catch (Exception ex)
        {
            Log.Write($"Could not change Start with Windows: {ex.Message}");
            ShowNotification("Start with Windows not changed", ex.Message);
        }
        Changed();
    }

    private void ShowLog()
    {
        try { Log.ShowInExplorer(); }
        catch (Exception ex) { ShowNotification("Couldn't show the log file", ex.Message); }
    }

    protected override void ExitThreadCore()
    {
        Log.Write("Exiting.");
        _showSettingsWait.Unregister(null);
        _showSettings.Dispose();
        _commands.Dispose();
        _settingsWindow?.Close();
        _flyout?.Close();
        _winAltB?.Dispose();
        _hotkey.Dispose();
        _watcher.Dispose();
        _debounce.Dispose();
        _tray.Visible = false;
        _tray.Icon?.Dispose();
        _tray.Dispose();
        _menu.Dispose();
        base.ExitThreadCore();
    }
}
