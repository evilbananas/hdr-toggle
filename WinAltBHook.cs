using System.Runtime.InteropServices;
using static HdrToggle.Native;

namespace HdrToggle;

/// <summary>
/// Catches Win + Alt + B before Windows sees it. Windows (Explorer) holds that shortcut and starts Game Bar,
/// which switches HDR its own way; a low-level keyboard hook runs earlier than hotkey handling, so swallowing
/// the B press here means Game Bar is never started and only our monitors change.
///
/// The hook runs on its own thread with its own message loop. Windows calls the hook for every key press in
/// the session and drops hooks that answer slowly, so it must never wait on the UI thread, which can be busy
/// switching HDR.
///
/// Limitation: Windows doesn't pass keys typed into a program running as administrator to a hook in a
/// program that isn't, so the shortcut falls through to Game Bar in those windows.
/// </summary>
internal sealed class WinAltBHook : IDisposable
{
    private const int VK_B = 0x42, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_MENU = 0x12, VK_CONTROL = 0x11, VK_SHIFT = 0x10;

    // An unassigned key. Sending it while Win and Alt are held tells Windows they were used with another key,
    // so releasing Win doesn't open Start and releasing Alt doesn't focus the active window's menu bar.
    private const ushort MaskKey = 0xE8;

    private readonly SynchronizationContext _ui;
    private readonly Action _pressed;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private LowLevelKeyboardProc? _proc; // referenced here so the GC never collects the delegate Windows calls
    private IntPtr _hook;
    private uint _threadId;
    private bool _swallowingB;

    public WinAltBHook(Action pressed)
    {
        _ui = SynchronizationContext.Current ?? throw new InvalidOperationException("Create on the UI thread.");
        _pressed = pressed;
        _thread = new Thread(Run) { IsBackground = true, Name = "Win+Alt+B hook" };
        _thread.Start();
        _ready.Wait();
    }

    /// <summary>False if Windows refused the hook; the reason is in the log.</summary>
    public bool Installed => _hook != IntPtr.Zero;

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        PeekMessage(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE); // creates this thread's message queue for PostThreadMessage
        _proc = HookProc;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) Log.Write($"Could not install the Win + Alt + B keyboard hook (error {Marshal.GetLastWin32Error()}).");
        _ready.Set();
        if (_hook == IntPtr.Zero) return;

        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var key = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if (key.vkCode == VK_B && (key.flags & LLKHF_INJECTED) == 0)
            {
                bool down = (int)wParam is WM_KEYDOWN or WM_SYSKEYDOWN;
                if (down)
                {
                    if (_swallowingB) return 1; // auto-repeat while B is held: one switch per press
                    if ((IsDown(VK_LWIN) || IsDown(VK_RWIN)) && IsDown(VK_MENU) && !IsDown(VK_CONTROL) && !IsDown(VK_SHIFT))
                    {
                        _swallowingB = true;
                        SendMaskKey();
                        _ui.Post(_ => _pressed(), null);
                        return 1;
                    }
                }
                else if (_swallowingB)
                {
                    // The release of a B we swallowed, whatever order the modifiers came up in.
                    _swallowingB = false;
                    return 1;
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static void SendMaskKey()
    {
        var inputs = new INPUT[]
        {
            new() { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = MaskKey } } },
            new() { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = MaskKey, dwFlags = KEYEVENTF_KEYUP } } },
        };
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) != inputs.Length)
            Log.Write($"SendInput for the mask key failed (error {Marshal.GetLastWin32Error()}).");
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(TimeSpan.FromSeconds(2));
        _ready.Dispose();
    }
}
