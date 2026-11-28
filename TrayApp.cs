namespace HdrToggle;

/// <summary>
/// The tray icon and everything behind it: the shortcuts, the menu and the HDR switch itself.
/// For now a left click switches HDR; once the flyout exists, a left click will open it instead.
/// </summary>
internal sealed class TrayApp : ApplicationContext
{
    // Display changes arrive in bursts while Windows settles a new layout; act once after it goes quiet.
    private const int DebounceMs = 750;

    private readonly AppSettings _settings = AppSettings.Load();
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _toggleItem, _startupItem;
    private readonly ToolStripSeparator _monitorsEnd;
    private readonly List<ToolStripItem> _monitorItems = [];
    private readonly ChangeWatcher _watcher;
    private readonly HotkeyWindow _hotkey = new();
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = DebounceMs };
    private WinAltBHook? _winAltB;
    private bool _switching;

    public TrayApp()
    {
        _toggleItem = new ToolStripMenuItem("Turn HDR on", null, (_, _) => ToggleHdr("tray menu")) { Font = new Font(SystemFonts.MenuFont!, FontStyle.Bold) };
        _startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup());
        _monitorsEnd = new ToolStripSeparator();

        _menu = new ContextMenuStrip();
        _menu.Items.Add(_toggleItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("Monitors") { Enabled = false });
        _menu.Items.Add(_monitorsEnd);
        _menu.Items.Add(_startupItem);
        _menu.Items.Add("Open settings file", null, (_, _) => OpenSettingsFile());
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
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleHdr("tray icon"); };

        _hotkey.Pressed += () => ToggleHdr("shortcut");
        _debounce.Tick += (_, _) => { _debounce.Stop(); UpdateTooltip(); };
        _watcher = new ChangeWatcher();
        _watcher.Changed += source =>
        {
            if (source == ChangeSource.Device) MonitorSerials.Invalidate();
            _debounce.Stop();
            _debounce.Start();
        };

        Log.Write("Started.");
        if (_settings.IsNew)
        {
            _settings.AddConnectedHdrMonitors(Displays.Enumerate());
            TrySave();
        }
        ApplyShortcuts();
        UpdateTooltip();
    }

    /// <summary>Registers the custom shortcut and starts or stops the Win + Alt + B hook to match the settings.</summary>
    private void ApplyShortcuts()
    {
        if (_hotkey.Register(_settings.Hotkey) is { } problem)
        {
            Log.Write($"Shortcut: {problem}");
            ShowNotification("Shortcut not set", problem);
        }
        else if (_settings.Hotkey is { Length: > 0 } hk) Log.Write($"Shortcut {hk} registered.");

        if (_settings.UseWinAltB && _winAltB is null)
        {
            _winAltB = new WinAltBHook(() => ToggleHdr("Win + Alt + B"));
            if (_winAltB.Installed) Log.Write("Catching Win + Alt + B.");
            else
            {
                _winAltB.Dispose();
                _winAltB = null;
                ShowNotification("Win + Alt + B not taken over", "Windows didn't allow HDR Toggle to watch the keyboard. Game Bar still handles it.");
            }
        }
        else if (!_settings.UseWinAltB && _winAltB is not null)
        {
            _winAltB.Dispose();
            _winAltB = null;
            Log.Write("Win + Alt + B handed back to Game Bar.");
        }
    }

    private async void ToggleHdr(string source)
    {
        if (_switching) return; // a second press while Windows is still switching modes would undo the first
        _switching = true;
        ToggleResult result;
        try
        {
            var snapshot = _settings.SnapshotMonitors();
            result = await Task.Run(() => HdrSwitcher.Toggle(snapshot));
        }
        catch (Exception ex)
        {
            Log.Write($"Switching HDR failed: {ex}");
            ShowNotification("Couldn't switch HDR", ex.Message);
            return;
        }
        finally { _switching = false; }

        if (result.Problem is { } problem)
        {
            Log.Write($"HDR not switched ({source}): {problem}");
            ShowNotification("HDR not switched", problem);
            return;
        }

        string state = result.TurnedOn ? "on" : "off";
        Log.Write($"HDR {state} ({source}): {string.Join(", ", result.Changed)}" +
            (result.Failed.Count > 0 ? $"; failed: {string.Join(", ", result.Failed)}" : ""));

        if (result.Failed.Count > 0)
            ShowNotification($"Couldn't turn HDR {state} everywhere",
                $"{string.Join(", ", result.Failed)} didn't switch. Check that HDR is allowed in Windows display settings.");
        else if (_settings.NotifyOnToggle)
            ShowNotification($"HDR {state}", string.Join(", ", result.Changed));

        UpdateTooltip();
    }

    /// <summary>Fills the menu's monitor list from what's connected now, and the toggle and startup items.</summary>
    private void RefreshMenu()
    {
        foreach (var item in _monitorItems) { _menu.Items.Remove(item); item.Dispose(); }
        _monitorItems.Clear();

        var live = Displays.Enumerate();
        int at = _menu.Items.IndexOf(_monitorsEnd);
        foreach (var m in live.Where(m => m.Active))
        {
            string text = m.HdrSupported ? $"{m.Label}    {m.DisplayName} · {m.ColorModeText}" : $"{m.Label}    {m.DisplayName} · no HDR";
            var item = new ToolStripMenuItem(text)
            {
                Enabled = m.HdrSupported,
                Checked = m.HdrSupported && _settings.Find(m, live)?.Enabled == true,
            };
            item.Click += (_, _) => SetIncluded(m, live, !item.Checked);
            _menu.Items.Insert(at++, item);
            _monitorItems.Add(item);
        }

        var included = IncludedLive(live);
        _toggleItem.Text = included.Count > 0 && included.All(m => m.HdrOn) ? "Turn HDR off" : "Turn HDR on";
        _toggleItem.Enabled = included.Count > 0;
        _toggleItem.ShortcutKeyDisplayString = _settings.Hotkey ?? (_settings.UseWinAltB ? "Win+Alt+B" : null);
        _startupItem.Checked = Startup.IsEnabled();
    }

    private void SetIncluded(MonitorInfo m, List<MonitorInfo> live, bool included)
    {
        _settings.Remember(m, live).Enabled = included;
        TrySave();
        UpdateTooltip();
    }

    private List<MonitorInfo> IncludedLive(List<MonitorInfo> live) =>
        live.Where(m => m.Active && m.HdrSupported && _settings.Find(m, live)?.Enabled == true).ToList();

    private void UpdateTooltip()
    {
        try
        {
            var included = IncludedLive(Displays.Enumerate());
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
            Log.Write($"Could not show a toast notification ({ex.GetType().Name} 0x{ex.HResult:X8}: {ex}); showing a balloon tip instead.");
            _tray.ShowBalloonTip(5000, title, text, ToolTipIcon.Info);
        }
    }

    private void TrySave()
    {
        try { _settings.Save(); }
        catch (Exception ex)
        {
            Log.Write($"Could not save settings: {ex.Message}");
            ShowNotification("Settings not saved", ex.Message);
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
    }

    private void OpenSettingsFile()
    {
        if (!File.Exists(AppSettings.FilePath)) TrySave();
        try { Log.ShowFile(AppSettings.FilePath); }
        catch (Exception ex) { ShowNotification("Couldn't show the settings file", ex.Message); }
    }

    private void ShowLog()
    {
        try { Log.ShowInExplorer(); }
        catch (Exception ex) { ShowNotification("Couldn't show the log file", ex.Message); }
    }

    protected override void ExitThreadCore()
    {
        Log.Write("Exiting.");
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
