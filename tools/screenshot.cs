// Captures the settings window and the tray panel with made-up monitors, in light and dark mode, for the README.
// Run from the repo root:  dotnet run --file tools/screenshot.cs
// Writes docs/settings-light.png, docs/settings-dark.png, docs/flyout-light.png and docs/flyout-dark.png. The windows
// open on screen for a moment, since the capture includes the title bar and backdrop that only Windows draws. Nothing
// is saved or switched: the windows get a sample host with settings that exist only in memory, and nothing is clicked.
// The README shows the pictures at their pixel size, so the windows must open on a display at 100% scaling. At any
// other scaling the tool stops and writes nothing; a browser shrinking a 175% picture blurs the 16 px title icon.
// Based on Color Profile Keeper's tools/screenshot.cs. src/HdrToggle.csproj lets this assembly see its internal types.
#:project ../src/HdrToggle.csproj
#:property TargetFramework=net10.0-windows10.0.22000.0
#:property UseWPF=true
#:property UseWindowsForms=true
#:property PublishAot=false
#:property NoWarn=$(NoWarn);WPF0001

using System.Collections;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using HdrToggle;
using WpfApp = System.Windows.Application;

static class Program
{
    [STAThread]
    static void Main()
    {
        SetProcessDpiAwarenessContext(-4); // per-monitor v2, so window bounds and the screen copy agree
        Log.FilePath = Path.Combine(Path.GetTempPath(), "HdrToggle-screenshot.log"); // keep out of the real app's log
        Directory.CreateDirectory("docs");

        SettingsWindow.EnsureWpf(); // the Fluent theme and the app's shared styles
        var app = WpfApp.Current;
        var host = new SampleHost();
        var shots = new List<(string File, Bitmap Picture)>(); // saved only once every capture is at 100%
        // The windows' 1px border is partly see-through. Behind it goes GitHub's page color for that theme, so the
        // border looks in the README the way it does on screen, instead of showing whatever is on the desktop.
        foreach (var (theme, page, name) in new[] { (ThemeMode.Light, "#FFFFFF", "light"), (ThemeMode.Dark, "#0D1117", "dark") })
        {
            app.ThemeMode = theme;
            var backdrop = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true,
                Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFrom(page)!,
                Left = SystemParameters.VirtualScreenLeft, Top = SystemParameters.VirtualScreenTop,
                Width = SystemParameters.VirtualScreenWidth, Height = SystemParameters.VirtualScreenHeight,
            };
            backdrop.Show();

            var window = new SettingsWindow(host) { Topmost = true }; // nothing else may cover it during the screen copy
            window.StartupSwitch.IsChecked = true; // this PC's own start-up setting doesn't belong in the picture
            // Show one card's details, as Color Profile Keeper's screenshot does.
            var rows = (IList)typeof(SettingsWindow).GetField("_rows", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            ((MonitorRow)rows[0]!).Expanded = true;
            window.Show();
            Wait(TimeSpan.FromMilliseconds(1500)); // the backdrop and theme settle after the first frame
            shots.Add(($"docs/settings-{name}.png", Capture(window)));
            window.Close();

            var flyout = new Flyout(host) { Topmost = true };
            flyout.Refresh();
            flyout.Show();
            flyout.Left = SystemParameters.PrimaryScreenWidth / 2 - flyout.ActualWidth / 2;
            flyout.Top = SystemParameters.PrimaryScreenHeight / 2 - flyout.ActualHeight / 2;
            flyout.Activate(); // it hides itself when it loses focus
            Wait(TimeSpan.FromMilliseconds(1500));
            shots.Add(($"docs/flyout-{name}.png", Capture(flyout)));
            flyout.Close();

            backdrop.Close();
        }
        app.Shutdown();

        foreach (var (file, picture) in shots)
        {
            picture.Save(file, ImageFormat.Png);
            Console.WriteLine($"Wrote {file} ({picture.Width}x{picture.Height})");
        }
    }

    static Bitmap Capture(Window window)
    {
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleX;
        if (scale != 1)
        {
            Console.Error.WriteLine($"{window.GetType().Name} opened on a display at {scale:P0} scaling. Set the main display " +
                "to 100% (Settings > System > Display > Scale), or make a 100% display the main one, and run this again. " +
                "No pictures were written.");
            Environment.Exit(1);
        }

        var hwnd = new WindowInteropHelper(window).Handle;
        if (DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var r, Marshal.SizeOf<RECT>()) != 0)
            throw new InvalidOperationException("Couldn't read the window bounds");
        var bmp = new Bitmap(r.Right - r.Left, r.Bottom - r.Top, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);

        // The screen copy has whatever is behind the window's rounded corners; make those pixels transparent.
        const double radius = 8;
        for (int y = 0; y < radius; y++)
            for (int x = 0; x < radius; x++)
            {
                double dx = radius - x - 0.5, dy = radius - y - 0.5;
                if (dx * dx + dy * dy <= radius * radius) continue;
                foreach (var (px, py) in new[] { (x, y), (bmp.Width - 1 - x, y), (x, bmp.Height - 1 - y), (bmp.Width - 1 - x, bmp.Height - 1 - y) })
                    bmp.SetPixel(px, py, Color.Transparent);
            }
        return bmp;
    }

    static void Wait(TimeSpan time)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = time };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(nint value);
}

/// <summary>
/// Made-up monitors and settings for the pictures: an HDR monitor that's switched, with HDR on, a second HDR monitor
/// that's left alone, one without HDR, and a TV that's saved but not connected and left alone. Picking one monitor out of
/// several is the point of the app. Every change the windows ask for is ignored.
/// </summary>
sealed class SampleHost : IAppHost
{
    private readonly List<MonitorInfo> _monitors =
    [
        Monitor("OLED32Q", new EdidIdentity("ABC", 0x3201, "1A2B3C4D", "OLED32Q"), display: 1, hdr: true, hdrOn: true),
        Monitor("IPS27U", new EdidIdentity("XYZ", 0x2704, "9F8E7D6C", "IPS27U"), display: 2, hdr: true, hdrOn: false),
        Monitor("Office 24", new EdidIdentity("DEF", 0x2410, "55AA1234", "Office 24"), display: 3, hdr: false, hdrOn: false),
    ];

    public SampleHost()
    {
        Settings.Remember(_monitors[0], _monitors).Enabled = true;
        Settings.Monitors["TVC-6501"] = new MonitorConfig { FriendlyName = "Living room TV", Identity = "TVC 6501", Model = "TVC-6501", Enabled = false };
    }

    private static MonitorInfo Monitor(string name, EdidIdentity edid, int display, bool hdr, bool hdrOn) =>
        new(edid.Key, edid, $@"\\?\DISPLAY#{edid.Manufacturer}{edid.ProductCode:X4}#sample", name, Active: true,
            TargetAdapterId: default, TargetId: (uint)display, GdiName: $@"\\.\DISPLAY{display}", HdrSupported: hdr, HdrOn: hdrOn,
            AcmOn: false, HasHdrStateApi: true, SerialFromDriver: true, SourceId: (uint)(display - 1), ConnectorInstance: 0,
            DisplayNumber: display);

    public AppSettings Settings { get; } = new() { Hotkey = "Ctrl+Alt+H", UseWinAltB = true, NotifyOnToggle = true };
    public LastToggle? Last { get; } = new(DateTime.Today.AddHours(21).AddMinutes(14), true, "shortcut");
    public bool Switching => false;
    public bool GameBarInstalled => false;
    public bool WinAltBActive => true;
    public event Action? StateChanged { add { } remove { } }
    public List<MonitorInfo> Monitors() => _monitors;
    public void ToggleHdr(string source) { }
    public string? SetIncluded(string id, MonitorInfo? live, bool included) => null;
    public string? Forget(string id) => null;
    public string? SetHotkey(string? hotkey) => null;
    public string? SetUseWinAltB(bool on) => null;
    public string? SetNotifyOnToggle(bool on) => null;
    public void SuspendShortcuts(bool suspended) { }
    public Task<string?> RemoveGameBarAsync() => Task.FromResult<string?>(null);
    public void CheckGameBar() { }
    public void ShowSettings() { }
}
