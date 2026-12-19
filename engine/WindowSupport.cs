using System;
using System.Runtime.InteropServices;
using System.Windows;

namespace AppRecipes;

/// <summary>Where App Recipes windows open, and the console window they replace.</summary>
static class WindowSupport
{
    /// <summary>Place the window when it is created, and keep it from taking the focus on the rightmost monitor.</summary>
    public static void SetUp(Window window)
    {
        if (OnRightmostMonitor) window.ShowActivated = false;
        window.SourceInitialized += (_, _) => Place(window);
    }

    /// <summary>
    /// Open on the monitor under the mouse pointer, centred in its usable
    /// area, with a size that fits that monitor at its own scaling: at most
    /// 960 by 680 device-independent units, and less on a small monitor.
    /// We place the window twice, because moving it to a monitor with
    /// another scaling makes Windows rescale it once on arrival.
    /// </summary>
    static void Place(Window window)
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        GetCursorPos(out var cursor);
        var monitor = OnRightmostMonitor ? RightmostMonitor() : MonitorFromPoint(cursor, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return;
        var scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1.0;

        var work = info.Work;
        var workWidth = (work.Right - work.Left) / scale;
        var workHeight = (work.Bottom - work.Top) / scale;
        var width = Math.Max(window.MinWidth, Math.Min(960, workWidth * 0.9));
        var height = Math.Max(window.MinHeight, Math.Min(680, workHeight * 0.85));
        var pixelWidth = (int)(width * scale);
        var pixelHeight = (int)(height * scale);
        var left = work.Left + (work.Right - work.Left - pixelWidth) / 2;
        var top = work.Top + (work.Bottom - work.Top - pixelHeight) / 2;
        for (var i = 0; i < 2; i++)
            SetWindowPos(handle, IntPtr.Zero, left, top, pixelWidth, pixelHeight, SwpNoZOrder | SwpNoActivate);
    }

    /// <summary>
    /// True when the environment variable APPRECIPES_MONITOR is "rightmost".
    /// Then the window opens on the rightmost monitor and does not take the
    /// focus, for screenshots while the person uses another screen.
    /// </summary>
    public static bool OnRightmostMonitor =>
        string.Equals(Environment.GetEnvironmentVariable("APPRECIPES_MONITOR"), "rightmost", StringComparison.OrdinalIgnoreCase);

    static IntPtr RightmostMonitor()
    {
        var best = IntPtr.Zero;
        var bestLeft = int.MinValue;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref NativeRect bounds, IntPtr __) =>
        {
            if (bounds.Left > bestLeft)
            {
                bestLeft = bounds.Left;
                best = monitor;
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    delegate bool MonitorCallback(IntPtr monitor, IntPtr deviceContext, ref NativeRect bounds, IntPtr data);

    [DllImport("user32.dll")]
    static extern bool EnumDisplayMonitors(IntPtr deviceContext, IntPtr clip, MonitorCallback callback, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    struct NativePoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    const uint MonitorDefaultToNearest = 2;
    const uint SwpNoZOrder = 0x0004;
    const uint SwpNoActivate = 0x0010;

    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll")]
    static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("kernel32.dll")]
    static extern bool FreeConsole();

    /// <summary>Close the console window that Windows gives a console program started by a double-click. Our windows replace it.</summary>
    public static void DetachConsole() => FreeConsole();
}
