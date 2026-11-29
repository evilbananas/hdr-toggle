using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CheckBox = System.Windows.Controls.CheckBox;
using DpiChangedEventArgs = System.Windows.DpiChangedEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Screen = System.Windows.Forms.Screen;
using static HdrToggle.Native;

namespace HdrToggle;

internal sealed record FlyoutMonitor(string Id, MonitorInfo Live, string Name, string Detail, string State, bool Included, bool CanCheck);

/// <summary>
/// The panel the tray icon opens, like Quick Settings: a big HDR tile and the monitors to switch.
/// It is created once and hidden rather than closed, so it opens instantly.
/// </summary>
internal partial class Flyout : Window
{
    private const int MarginPx = 12; // from the taskbar and the screen edge, as Windows' own flyouts sit

    private readonly IAppHost _host;

    /// <summary>When it last hid itself because another window took focus.</summary>
    public DateTime HiddenAt { get; private set; }

    public Flyout(IAppHost host)
    {
        _host = host;
        InitializeComponent();
        _host.StateChanged += () => { if (IsVisible) Refresh(); };
    }

    /// <summary>Shows it above the tray on the screen the mouse is on, or hides it if it's open.</summary>
    public void Toggle()
    {
        if (IsVisible) { Hide(); return; }
        // The click on the tray icon took focus from the flyout, which hid it a moment ago: that click meant "close".
        if (DateTime.UtcNow - HiddenAt < TimeSpan.FromMilliseconds(300)) return;

        Refresh();
        Show();
        Anchor();
        Activate();
        Tile.Focus();
    }

    public void Refresh()
    {
        var live = _host.Monitors();
        var included = HdrSwitcher.IncludedLive(_host.Settings, live);
        int onCount = included.Count(m => m.HdrOn);

        Tile.IsEnabled = included.Count > 0 && !_host.Switching;
        bool allOn = included.Count > 0 && onCount == included.Count;
        Tile.Tag = allOn ? "On" : null;
        // White on the accent color in light mode, black in dark mode, as on Windows' own accent buttons.
        Tile.SetResourceReference(ForegroundProperty, allOn ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorPrimaryBrush");
        TileState.Text = included.Count == 0 ? "" : onCount == included.Count ? "On" : onCount > 0 ? "Mixed" : "Off";
        TileDetail.Text = included.Count == 0 ? "Pick a monitor below" : string.Join(", ", included.Select(m => m.Label));

        var entries = _host.Settings.Monitors.Select(kv => (Id: kv.Key, Config: kv.Value)).ToList();
        var matched = MonitorMatcher.Assign(entries, live, e => e.Id, e => e.Config.Model, e => e.Config.LastDevicePath);
        var entryOf = MonitorMatcher.ByMonitor(matched);
        MonitorList.ItemsSource = live.Where(m => m.Active).Select(m =>
        {
            bool saved = entryOf.TryGetValue(m, out var e);
            return new FlyoutMonitor(
                saved ? e.Id : m.Id, m, m.Label,
                m.HdrSupported ? m.DisplayName : $"{m.DisplayName} · No HDR support",
                m.HdrSupported ? (m.HdrOn ? "HDR on" : "HDR off") : "",
                saved && e.Config.Enabled && m.HdrSupported,
                m.HdrSupported);
        }).ToList();

        // The custom shortcut sits by the keyboard icon. Win + Alt + B goes on the right when there's a custom one too,
        // and takes the left spot when it's the only shortcut. "No shortcut" only when there's neither.
        var custom = _host.Settings.Hotkey?.Split('+').ToList() ?? [];
        string[]? winAltB = _host.WinAltBActive ? ["Win", "Alt", "B"] : null;
        var left = custom.Count > 0 ? custom : winAltB?.ToList() ?? [];
        HotkeyKeys.ItemsSource = left;
        HotkeyKeys.Visibility = left.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoHotkeyText.Visibility = left.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        WinAltBKeys.ItemsSource = custom.Count > 0 ? winAltB : null;
    }

    private void Tile_Click(object sender, RoutedEventArgs e)
    {
        Tile.IsEnabled = false; // until the switch finishes and the host refreshes the flyout
        _host.ToggleHdr("flyout");
    }

    private void Monitor_Click(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        var m = (FlyoutMonitor)box.DataContext;
        if (_host.SetIncluded(m.Id, m.Live, box.IsChecked == true) is { } problem) TileDetail.Text = problem;
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        _host.ShowSettings();
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (!IsVisible) return;
        HiddenAt = DateTime.UtcNow;
        Hide();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Hide();
    }

    // ---------- Look and placement ----------

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        // Mica, like the settings window. Acrylic would tint the panel with whatever is behind it, such as a full taskbar.
        int round = DWMWCP_ROUND, mica = DWMSBT_MAINWINDOW;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref mica, sizeof(int));
        ShowTitleIcon();
    }

    private void ShowTitleIcon() =>
        TitleIcon.Source = AppIcon.ToImageSource((int)Math.Ceiling(16 * VisualTreeHelper.GetDpi(this).DpiScaleX));

    // The list can grow or shrink while it's open (a monitor plugged in), and a move to another monitor can rescale it.
    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsVisible) Anchor();
    }

    private void Window_DpiChanged(object sender, DpiChangedEventArgs e) => ShowTitleIcon();

    /// <summary>Puts it in the corner by the tray, on whichever edge the taskbar is, in physical pixels.</summary>
    private void Anchor()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;

        var screen = Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        var work = screen.WorkingArea;
        var all = screen.Bounds;
        int gap = (int)Math.Round(MarginPx * VisualTreeHelper.GetDpi(this).DpiScaleX);

        int x = work.Right - w - gap, y = work.Bottom - h - gap; // taskbar at the bottom, or hidden
        if (work.Top > all.Top) y = work.Top + gap;               // taskbar at the top
        else if (work.Left > all.Left) x = work.Left + gap;       // taskbar on the left
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER);
    }
}
