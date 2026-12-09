// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// The Windows display scale a window is at, where 1.5 is 150%. A size meant for 100% is
/// multiplied by this before it goes to AppWindow, which works in physical pixels.
/// </summary>
internal static class DisplayScale
{
    /// <summary>The DPI Windows calls 100%.</summary>
    private const double DefaultDpi = 96.0;

    /// <summary>The scale of <paramref name="handle"/>'s display, or 1 if Windows cannot say.</summary>
    public static double Of(IntPtr handle)
    {
        uint dpi = GetDpiForWindow(handle);

        return dpi > 0 ? dpi / DefaultDpi : 1.0;
    }

    /// <summary>
    /// The scale of the display holding a point in screen pixels, or 1 if Windows cannot say.
    ///
    /// For a window that has to be sized before it is shown: a hidden window's own DPI is the
    /// display it was created on, which need not be the one it is about to be shown on.
    /// </summary>
    public static double AtPoint(int x, int y)
    {
        IntPtr monitor = MonitorFromPoint(new NativePoint { X = x, Y = y }, MonitorDefaultToNearest);

        return monitor != IntPtr.Zero
            && GetDpiForMonitor(monitor, MonitorDpiEffective, out uint dpiX, out _) == 0
            && dpiX > 0
                ? dpiX / DefaultDpi
                : 1.0;
    }

    private const uint MonitorDefaultToNearest = 2;

    private const int MonitorDpiEffective = 0;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    /// <summary>
    /// DllImport rather than the source-generated LibraryImport: the generator emits unsafe
    /// code, and this project does not allow it.
    /// </summary>
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint pt, uint dwFlags);

    [System.Runtime.InteropServices.DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}
