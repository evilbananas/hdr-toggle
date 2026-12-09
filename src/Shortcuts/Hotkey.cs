using System.Runtime.InteropServices;
using static HdrToggle.Native;

namespace HdrToggle;

/// <summary>The custom shortcut, registered with Windows the normal way (RegisterHotKey).</summary>
internal sealed class HotkeyWindow : NativeWindow, IDisposable
{
    private const int Id = 1;
    private static readonly IntPtr HWND_MESSAGE = new(-3);
    private bool _registered;

    public event Action? Pressed;

    public HotkeyWindow() => CreateHandle(new CreateParams { Caption = "HdrToggle.Hotkey", Parent = HWND_MESSAGE });

    /// <summary>Replaces the current shortcut. Null or empty removes it.</summary>
    /// <returns>Null on success, otherwise a message for the user.</returns>
    public string? Register(string? text)
    {
        Unregister();
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!Hotkey.TryParse(text, out uint mods, out uint vk))
            return $"\"{text}\" isn't a shortcut HDR Toggle understands. Use something like Ctrl+Alt+H.";
        if (mods == (MOD_WIN | MOD_ALT) && vk == 'B')
            return "Win + Alt + B has its own setting; turn on UseWinAltB instead.";

        if (!RegisterHotKey(Handle, Id, mods | MOD_NOREPEAT, vk))
        {
            int err = Marshal.GetLastWin32Error();
            return err == ERROR_HOTKEY_ALREADY_REGISTERED
                ? $"{text} is already used by another app or by Windows. Pick a different shortcut."
                : $"Could not set up {text} (error {err}).";
        }
        _registered = true;
        return null;
    }

    private void Unregister()
    {
        if (_registered) UnregisterHotKey(Handle, Id);
        _registered = false;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && (int)m.WParam == Id) Pressed?.Invoke();
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        Unregister();
        DestroyHandle();
    }
}

internal static class Hotkey
{
    private static readonly Dictionary<string, Keys> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Esc"] = Keys.Escape, ["PgUp"] = Keys.PageUp, ["PgDn"] = Keys.PageDown, ["Del"] = Keys.Delete,
        ["Ins"] = Keys.Insert, ["Up"] = Keys.Up, ["Down"] = Keys.Down, ["Left"] = Keys.Left, ["Right"] = Keys.Right,
    };

    /// <summary>Parses "Ctrl+Alt+H", "Win+Shift+F9" and so on. Needs a modifier unless the key is F1–F24.</summary>
    public static bool TryParse(string text, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;

        foreach (var p in parts[..^1])
        {
            switch (p.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= MOD_CONTROL; break;
                case "alt": modifiers |= MOD_ALT; break;
                case "shift": modifiers |= MOD_SHIFT; break;
                case "win" or "windows": modifiers |= MOD_WIN; break;
                default: return false;
            }
        }

        string keyName = parts[^1];
        Keys key;
        if (keyName.Length == 1 && char.IsAsciiDigit(keyName[0])) key = Keys.D0 + (keyName[0] - '0');
        else if (Names.TryGetValue(keyName, out var named)) key = named;
        else if (!Enum.TryParse(keyName, ignoreCase: true, out key) || (key & Keys.Modifiers) != 0 || key == Keys.None) return false;

        bool isFunctionKey = key is >= Keys.F1 and <= Keys.F24;
        if (modifiers == 0 && !isFunctionKey) return false;
        vk = (uint)key;
        return true;
    }
}
