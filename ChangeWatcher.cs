using System.Runtime.InteropServices;
using static HdrToggle.Native;

namespace HdrToggle;

internal enum ChangeSource { Display, Device, Resume }

/// <summary>
/// Event-driven, zero-polling watcher, delivered on the UI thread:
///  - WM_DISPLAYCHANGE: desktop layout, resolution, monitor added/removed from the desktop, HDR switched.
///  - WM_DEVICECHANGE (monitor interface): cable plugged/unplugged, including monitors not on the desktop.
///  - WM_POWERBROADCAST resume: monitors often renegotiate after sleep.
/// The hidden window is a top-level window (not HWND_MESSAGE), because message-only windows
/// do not receive broadcast messages like WM_DISPLAYCHANGE.
/// </summary>
internal sealed class ChangeWatcher : NativeWindow, IDisposable
{
    private IntPtr _devNotify;

    public event Action<ChangeSource>? Changed;

    public ChangeWatcher()
    {
        CreateHandle(new CreateParams { Caption = "HdrToggle.Watcher" });

        var filter = new DEV_BROADCAST_DEVICEINTERFACE
        {
            dbcc_size = Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
            dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
            dbcc_classguid = GUID_DEVINTERFACE_MONITOR,
        };
        _devNotify = RegisterDeviceNotification(Handle, ref filter, DEVICE_NOTIFY_WINDOW_HANDLE);
        if (_devNotify == IntPtr.Zero)
            Log.Write($"RegisterDeviceNotification failed ({Marshal.GetLastWin32Error()}); relying on WM_DISPLAYCHANGE only.");
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_DISPLAYCHANGE:
                Changed?.Invoke(ChangeSource.Display);
                break;
            case WM_DEVICECHANGE when (int)m.WParam is DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE:
                Changed?.Invoke(ChangeSource.Device);
                break;
            case WM_POWERBROADCAST when (int)m.WParam == PBT_APMRESUMEAUTOMATIC:
                Changed?.Invoke(ChangeSource.Resume);
                break;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_devNotify != IntPtr.Zero) { UnregisterDeviceNotification(_devNotify); _devNotify = IntPtr.Zero; }
        DestroyHandle();
    }
}
