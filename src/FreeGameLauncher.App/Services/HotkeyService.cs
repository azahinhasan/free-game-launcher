using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace FreeGameLauncher.App.Services;

/// <summary>A global shortcut through RegisterHotKey on the main window.</summary>
public sealed class HotkeyService(Action pressed) : IDisposable
{
    const int Id = 0x4647, WmHotkey = 0x0312;
    HwndSource? source;
    bool registered;

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public void Attach(IntPtr hwnd)
    {
        source = HwndSource.FromHwnd(hwnd);
        source.AddHook((IntPtr _, int msg, IntPtr wParam, IntPtr _, ref bool handled) =>
        {
            if (msg == WmHotkey && wParam.ToInt32() == Id) { pressed(); handled = true; }
            return IntPtr.Zero;
        });
    }

    public static bool TryParse(string? text, out KeyGesture? gesture)
    {
        gesture = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        try { gesture = (KeyGesture?)new KeyGestureConverter().ConvertFromInvariantString(text); }
        catch (Exception) { return false; }
        return gesture is not null && gesture.Modifiers != ModifierKeys.None;
    }

    /// <summary>Registers the shortcut, or clears it when text is empty. False when taken by another app or invalid.</summary>
    public bool Set(string? text)
    {
        if (source is null) return false;
        if (registered) { UnregisterHotKey(source.Handle, Id); registered = false; }
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!TryParse(text, out var g)) return false;
        uint mods = 0x4000; // MOD_NOREPEAT
        if (g!.Modifiers.HasFlag(ModifierKeys.Alt)) mods |= 1;
        if (g.Modifiers.HasFlag(ModifierKeys.Control)) mods |= 2;
        if (g.Modifiers.HasFlag(ModifierKeys.Shift)) mods |= 4;
        if (g.Modifiers.HasFlag(ModifierKeys.Windows)) mods |= 8;
        registered = RegisterHotKey(source.Handle, Id, mods, (uint)KeyInterop.VirtualKeyFromKey(g.Key));
        return registered;
    }

    public void Dispose()
    {
        if (registered && source is not null) UnregisterHotKey(source.Handle, Id);
    }
}
