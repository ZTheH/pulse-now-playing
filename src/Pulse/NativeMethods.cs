using System;
using System.Runtime.InteropServices;

namespace Pulse;

/// <summary>
/// Window-style tweaks that WPF does not expose:
///   - click-through, so the overlay never intercepts the mouse
///   - no-activate, so it never steals focus from a game or editor
///   - tool-window, so it stays out of Alt-Tab and the taskbar
/// </summary>
internal static class NativeMethods
{
    private const int GWL_EXSTYLE = -20;

    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW  = 0x00000080;
    private const int WS_EX_NOACTIVATE  = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private static IntPtr GetWindowLongAuto(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

    private static void SetWindowLongAuto(IntPtr hWnd, int nIndex, IntPtr value)
    {
        if (IntPtr.Size == 8) SetWindowLongPtr64(hWnd, nIndex, value);
        else SetWindowLong32(hWnd, nIndex, value.ToInt32());
    }

    public static void MakeOverlayWindow(IntPtr hWnd, bool clickThrough)
    {
        if (hWnd == IntPtr.Zero) return;

        try
        {
            long style = GetWindowLongAuto(hWnd, GWL_EXSTYLE).ToInt64();

            style |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            if (clickThrough) style |= WS_EX_TRANSPARENT;
            else style &= ~(long)WS_EX_TRANSPARENT;

            SetWindowLongAuto(hWnd, GWL_EXSTYLE, new IntPtr(style));
        }
        catch
        {
            // Cosmetic only; a failure here still leaves a working overlay.
        }
    }
}
