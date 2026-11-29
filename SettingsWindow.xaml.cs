using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using DpiChangedEventArgs = System.Windows.DpiChangedEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using Screen = System.Windows.Forms.Screen;

namespace HdrToggle;

/// <summary>One monitor card: a connected monitor, or a saved one that isn't connected.</summary>
internal sealed class MonitorRow : INotifyPropertyChanged
{
    private bool _enabled, _expanded;

    /// <summary>The settings key: the saved entry's, or the live monitor's when it has none yet.</summary>
    public required string Id { get; init; }
    public MonitorInfo? Live { get; init; }
    public required string Name { get; init; }
    public required string Identity { get; init; }

    public bool Enabled
    {
        get => _enabled;
        set { _enabled = value; Changed(nameof(Enabled)); Changed(nameof(IsDimmed)); Changed(nameof(Detail)); Changed(nameof(DetailKind)); }
    }

    public bool Expanded
    {
        get => _expanded;
        set { _expanded = value; Changed(nameof(Expanded)); }
    }

    public bool NoHdr => Live is { Active: true, HdrSupported: false };
    public bool CanEnable => !NoHdr;
    public bool CanIdentify => Live is { Active: true };
    public bool CanForget => Live is null;
    public bool IsDimmed => !Enabled || Live is not { Active: true };

    public string Subtitle => Live switch
    {
        null => "Not connected",
        { Active: false } => "Turned off in Windows display settings",
        { HdrSupported: false } m => $"{m.DisplayName} · No HDR support",
        var m => $"{m.DisplayName} · {m.ColorModeText}",
    };

    public string Detail =>
        NoHdr ? "This monitor doesn't support HDR"
        : !Enabled ? "Left alone when you switch HDR"
        : Live is null ? "Switched with the others once it's connected"
        : !Live.Active ? "Switched with the others once it's turned back on in Windows"
        : "Switched when you switch HDR";

    public string DetailKind => !NoHdr && Enabled ? "Ok" : "Info";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal partial class SettingsWindow : Window
{
    private readonly IAppHost _host;
    private readonly ObservableCollection<MonitorRow> _rows = [];
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private bool _recording;

    /// <summary>
    /// The tray runs a WinForms message loop, which also pumps WPF windows. WPF still needs an Application
    /// object for the Fluent theme resources; it is created once and never Run.
    /// </summary>
    public static void EnsureWpf()
    {
        if (System.Windows.Application.Current is not null) return;
        var app = new System.Windows.Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
            ThemeMode = ThemeMode.System,
        };
        // After the theme, so the shared styles can build on its control styles.
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/HdrToggle;component/Styles.xaml") });
    }

    public SettingsWindow(IAppHost host)
    {
        _host = host;
        InitializeComponent();
        RowsList.ItemsSource = _rows;
        _host.StateChanged += Refresh;
        Refresh();
    }

    // Game Bar may have been installed or removed from the Store while the window was in the background.
    private void Window_Activated(object? sender, EventArgs e) => _host.CheckGameBar();

    private void Window_Closed(object? sender, EventArgs e)
    {
        _host.StateChanged -= Refresh;
        if (_recording) _host.SuspendShortcuts(false);
    }

    /// <summary>Reads everything again: monitors, HDR state, shortcuts and switches.</summary>
    public void Refresh()
    {
        var live = _host.Monitors();
        RefreshRows(live);
        RefreshToggle(live);
        RefreshShortcuts();
        StartupSwitch.IsChecked = Startup.IsEnabled();
        NotifySwitch.IsChecked = _host.Settings.NotifyOnToggle;
        LastText.Text = _host.Last is { } last
            ? $"HDR turned {(last.TurnedOn ? "on" : "off")} at {last.When:HH:mm} ({last.Source})"
            : "HDR not switched since the app started";
    }

    private void RefreshRows(List<MonitorInfo> live)
    {
        foreach (var r in _rows.Where(r => r.Expanded)) _expanded.Add(r.Id);
        foreach (var r in _rows.Where(r => !r.Expanded)) _expanded.Remove(r.Id);

        var entries = _host.Settings.Monitors.Select(kv => (Id: kv.Key, Config: kv.Value)).ToList();
        var matched = MonitorMatcher.Assign(entries, live, e => e.Id, e => e.Config.Model, e => e.Config.LastDevicePath);
        var entryOf = MonitorMatcher.ByMonitor(matched);

        var rows = new List<MonitorRow>();
        foreach (var m in live)
        {
            bool saved = entryOf.TryGetValue(m, out var e);
            rows.Add(new MonitorRow
            {
                Id = saved ? e.Id : m.Id,
                Live = m,
                Name = m.Label,
                Identity = m.IdentityText,
                Enabled = saved && e.Config.Enabled && !(m.Active && !m.HdrSupported),
            });
        }
        foreach (var saved in entries.Where(x => !matched.ContainsKey(x)))
        {
            rows.Add(new MonitorRow
            {
                Id = saved.Id,
                Name = saved.Config.FriendlyName.Length > 0 ? saved.Config.FriendlyName : saved.Id,
                Identity = saved.Config.Identity,
                Enabled = saved.Config.Enabled,
            });
        }

        // On the desktop first (by display number), then connected but off the desktop, then not connected.
        rows = rows.OrderBy(r => r.Live is null ? 2 : r.Live.Active ? 0 : 1)
            .ThenBy(r => r.Live is { DisplayNumber: > 0 } m ? m.DisplayNumber : int.MaxValue)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // With a single monitor there's nothing to choose between, so show its details straight away.
        bool expandOnly = rows.Count == 1 && _rows.Count == 0;
        foreach (var r in rows) r.Expanded = expandOnly || _expanded.Contains(r.Id);

        _rows.Clear();
        foreach (var r in rows) _rows.Add(r);
        EmptyState.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshToggle(List<MonitorInfo> live)
    {
        var included = HdrSwitcher.IncludedLive(_host.Settings, live);
        bool allOn = !HdrSwitcher.WouldTurnOn(included);
        ToggleText.Text = allOn ? "Turn HDR off" : "Turn HDR on";
        // Blue while HDR is on for every included monitor, gray otherwise: the same rule as the flyout's tile.
        // Clearing (not setting null) lets the theme's normal button style apply again.
        if (allOn) ToggleButton.Style = (Style)FindResource("AccentButtonStyle");
        else ToggleButton.ClearValue(StyleProperty);
        ToggleButton.IsEnabled = included.Count > 0 && !_host.Switching;
        ToggleButton.ToolTip = included.Count == 0 ? "Turn on at least one connected monitor below" : null;
    }

    private void RefreshShortcuts()
    {
        if (!_recording) ShowKeys(_host.Settings.Hotkey?.Split('+'));
        ClearButton.Visibility = _host.Settings.Hotkey is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;

        bool gameBar = _host.GameBarInstalled;
        GameBarRow.Visibility = gameBar ? Visibility.Visible : Visibility.Collapsed;
        ReinstallGameBarText.Visibility = gameBar ? Visibility.Collapsed : Visibility.Visible;
        WinAltBSwitch.IsEnabled = !gameBar;
        WinAltBSwitch.IsChecked = _host.Settings.UseWinAltB && !gameBar;
    }

    private void ShowKeys(IEnumerable<string>? keys)
    {
        var list = keys?.Where(k => k.Length > 0).ToList() ?? [];
        KeysList.ItemsSource = list;
        KeysList.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoKeysText.Visibility = list.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowError(string? message)
    {
        ErrorText.Text = message ?? "";
        ErrorText.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static MonitorRow RowOf(object sender) => (MonitorRow)((FrameworkElement)sender).DataContext;

    // ---------- Monitors ----------

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        ToggleButton.IsEnabled = false; // until the switch finishes and the host refreshes the window
        _host.ToggleHdr("settings window");
    }

    private void Enabled_Click(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        ShowError(_host.SetIncluded(row.Id, row.Live, row.Enabled));
    }

    private void Forget_Click(object sender, RoutedEventArgs e) => ShowError(_host.Forget(RowOf(sender).Id));

    private void Expand_Click(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        row.Expanded = !row.Expanded;
    }

    private void Header_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // The switch and the chevron handle their own clicks.
        if (e.OriginalSource is DependencyObject d && FindParent<CheckBox>(d) is null && FindParent<Button>(d) is null)
            RowOf(sender).Expanded ^= true;
    }

    private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var p = d; p is not null; p = VisualTreeHelper.GetParent(p))
            if (p is T t) return t;
        return null;
    }

    private void Identify_Click(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        if (row.Live is { Active: true } m) IdentifyOverlay.Show(m, row.Name);
    }

    // ---------- Shortcuts ----------

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        if (_recording) StopRecording(null);
        else StartRecording();
    }

    private void StartRecording()
    {
        _recording = true;
        _host.SuspendShortcuts(true); // so pressing the current shortcut doesn't switch HDR
        RecordButton.Content = "Press keys…";
        ShowKeys(null);
        NoKeysText.Text = "Waiting";
        ShowHint("Press the shortcut you want. Esc cancels.", warn: false);
    }

    private void StopRecording(string? message, bool warn = false)
    {
        _recording = false;
        _host.SuspendShortcuts(false);
        RecordButton.Content = "Change";
        NoKeysText.Text = "Not set";
        ShowHint(message, warn);
        RefreshShortcuts();
    }

    private void ShowHint(string? message, bool warn)
    {
        ShortcutHint.Text = message ?? "";
        ShortcutHint.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        ShortcutHint.SetResourceReference(ForegroundProperty, warn ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_recording)
        {
            if (e.Key == Key.Escape) Close();
            return;
        }
        e.Handled = true;

        var key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, _ => e.Key };
        var mods = HeldModifiers();
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            ShowKeys(mods);
            return;
        }
        if (key == Key.Escape && mods.Count == 0)
        {
            StopRecording(null);
            return;
        }

        string text = string.Join("+", mods.Append(KeyName(key)));
        if (!Hotkey.TryParse(text, out uint modBits, out uint vk))
        {
            ShowKeys(null);
            ShowHint("Use Ctrl, Alt, Shift or Win with another key, or a function key on its own.", warn: true);
            return;
        }
        if (modBits == (Native.MOD_WIN | Native.MOD_ALT) && vk == 'B')
        {
            StopRecording(_host.GameBarInstalled
                ? "Win + Alt + B is Game Bar's HDR shortcut. See the option below."
                : "Win + Alt + B has its own switch below.", warn: true);
            return;
        }

        string? problem = _host.SetHotkey(text);
        StopRecording(problem ?? "Saved", warn: problem is not null);
    }

    /// <summary>Held modifiers, in the order Windows writes them.</summary>
    private static List<string> HeldModifiers()
    {
        var mods = new List<string>();
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) mods.Add("Win");
        if (Keyboard.IsKeyDown(Key.LeftCtrl) || Keyboard.IsKeyDown(Key.RightCtrl)) mods.Add("Ctrl");
        if (Keyboard.IsKeyDown(Key.LeftAlt) || Keyboard.IsKeyDown(Key.RightAlt)) mods.Add("Alt");
        if (Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift)) mods.Add("Shift");
        return mods;
    }

    /// <summary>The name Hotkey.TryParse reads back: "H", "5", "F9", "PageUp" and so on.</summary>
    private static string KeyName(Key key)
    {
        var k = (Keys)KeyInterop.VirtualKeyFromKey(key);
        return k is >= Keys.D0 and <= Keys.D9 ? ((char)('0' + (k - Keys.D0))).ToString() : k.ToString();
    }

    private void ClearShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (_recording) StopRecording(null);
        string? problem = _host.SetHotkey(null);
        ShowHint(problem, warn: problem is not null);
        RefreshShortcuts();
    }

    private void WinAltB_Click(object sender, RoutedEventArgs e)
    {
        ShowError(_host.SetUseWinAltB(WinAltBSwitch.IsChecked == true));
        RefreshShortcuts();
    }

    private async void RemoveGameBar_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            "This uninstalls Xbox Game Bar for your account, including Win + G and its recording shortcuts. " +
            "You can reinstall it from the Microsoft Store.\n\nRemove Game Bar?",
            "Remove Game Bar", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        RemoveGameBarButton.IsEnabled = false;
        RemoveGameBarButton.Content = "Removing…";
        string? problem = await _host.RemoveGameBarAsync();
        RemoveGameBarButton.Content = "Remove Game Bar";
        RemoveGameBarButton.IsEnabled = true;
        ShowError(problem);
        RefreshShortcuts();
    }

    private void ReinstallGameBar_Click(object sender, RoutedEventArgs e)
    {
        // Game Bar's Store page. The window notices the reinstall when it's next focused (Window_Activated).
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "ms-windows-store://pdp/?productid=9NZKPSTSNW4P") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write($"Could not open the Microsoft Store: {ex.Message}");
            ShowError("Windows couldn't open the Microsoft Store. Search for \"Game Bar\" there instead.");
        }
    }

    // ---------- General ----------

    private void Startup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Startup.Set(StartupSwitch.IsChecked == true);
            ShowError(null);
        }
        catch (Exception ex)
        {
            Log.Write($"Could not change Start with Windows: {ex.Message}");
            ShowError($"Could not change Start with Windows: {ex.Message}");
        }
        StartupSwitch.IsChecked = Startup.IsEnabled();
    }

    private void Notify_Click(object sender, RoutedEventArgs e) =>
        ShowError(_host.SetNotifyOnToggle(NotifySwitch.IsChecked == true));

    // settings.json is in the same folder as the log, so this one button covers both, as in Color Profile Keeper.
    private void ShowLog_Click(object sender, RoutedEventArgs e)
    {
        try { Log.ShowInExplorer(); }
        catch (Exception ex) { ShowError($"Could not show the log file: {ex.Message}"); }
    }

    // ---------- Window height ----------
    // The window sizes its height to the cards (SizeToContent="Height"), so it grows as cards expand and shrinks as
    // they collapse. WPF turns that off by itself once the user resizes the window, which leaves their size alone.
    // Limits on that growth: no taller than MaxAutoHeight, nor than the screen it's on (the ScrollViewer takes over
    // from there), and moved up when growing would push its bottom below the taskbar.

    /// <summary>Tallest the window makes itself, in DIPs.</summary>
    private const double MaxAutoHeight = 1000;

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        ShowTitleIcon();
        FitToScreen(move: false);
    }

    // The title bar is drawn by the window itself (see WindowChrome in the XAML), so it needs the icon too.
    private void ShowTitleIcon() =>
        TitleIcon.Source = AppIcon.ToImageSource((int)Math.Ceiling(16 * VisualTreeHelper.GetDpi(this).DpiScaleX));

    // With custom chrome, a maximized window reaches past the screen by its resize border on each side; pad it back in.
    private void Window_StateChanged(object? sender, EventArgs e)
    {
        var b = SystemParameters.WindowResizeBorderThickness;
        Root.Margin = WindowState == WindowState.Maximized
            ? new Thickness(b.Left + 4, b.Top + 4, b.Right + 4, b.Bottom + 4) // plus the padded border Windows adds
            : new Thickness(0);
    }

    private void Window_LocationChanged(object? sender, EventArgs e) => FitToScreen(move: false);

    private void Window_DpiChanged(object sender, DpiChangedEventArgs e)
    {
        ShowTitleIcon();
        FitToScreen(move: false);
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Only follow growth the window did itself; a user's resize already ends inside the screen.
        if (e.HeightChanged && SizeToContent == SizeToContent.Height)
            Dispatcher.BeginInvoke(() => FitToScreen(move: true), System.Windows.Threading.DispatcherPriority.Background);
        else if (SizeToContent != SizeToContent.Height)
            FitToScreen(move: false);
    }

    private void FitToScreen(bool move)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        // Win32 and WinForms work in physical pixels; WPF sizes are in DIPs.
        var work = Screen.FromHandle(hwnd).WorkingArea;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
        double max = work.Height / scale;
        if (SizeToContent == SizeToContent.Height) max = Math.Min(max, MaxAutoHeight);
        if (Math.Abs(MaxHeight - max) > 0.5) MaxHeight = max;

        if (!move || !IsLoaded) return; // before the first show, CenterScreen places it after sizing
        if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out var frame,
                System.Runtime.InteropServices.Marshal.SizeOf<Native.RECT>()) != 0) return;
        if (frame.Bottom <= work.Bottom) return;

        // Up by the overflow, but never past the top of the work area.
        int dy = Math.Max(work.Bottom - frame.Bottom, work.Top - frame.Top);
        Native.GetWindowRect(hwnd, out var r);
        Native.SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top + dy, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }
}
