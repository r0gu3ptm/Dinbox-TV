using System.Drawing;
using System.Runtime.InteropServices;

namespace SignalTV;

internal static class WindowPlacement
{
    // Both rectangles include the native frame and use the same monitor coordinates.
    // Only the preferred minimum and the small desktop margin are in WPF units.
    internal static (Rectangle Bounds, double MinWidth, double MinHeight) Fit(
        Rectangle work, Rectangle current, double scale, bool startup)
    {
        int margin = startup ? (int)Math.Round(12 * scale) : 0;
        int width = Math.Min(current.Width, Math.Max(1, work.Width - 2 * margin));
        int height = Math.Min(current.Height, Math.Max(1, work.Height - 2 * margin));
        int x = startup ? work.Left + (work.Width - width) / 2
                        : Math.Clamp(current.Left, work.Left, work.Right - width);
        int y = startup ? work.Top + (work.Height - height) / 2
                        : Math.Clamp(current.Top, work.Top, work.Bottom - height);
        return (new Rectangle(x, y, width, height),
            Math.Min(850, Math.Floor(width / scale)), Math.Min(620, Math.Floor(height / scale)));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Rectangle Bounds => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);

    internal static void FitWindow(System.Windows.Window window, IntPtr handle, bool startup)
    {
        if (window.WindowState != System.Windows.WindowState.Normal || !GetWindowRect(handle, out var rect)) return;
        const uint nearest = 2;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(handle, nearest), ref info) ||
            info.Work.Bounds.Width <= 0 || info.Work.Bounds.Height <= 0) return;

        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleX;
        var (bounds, minWidth, minHeight) = Fit(info.Work.Bounds, rect.Bounds, scale, startup);
        window.MinWidth = minWidth;
        window.MinHeight = minHeight;
        if (bounds == rect.Bounds) return;
        const uint noZOrder = 4, noActivate = 16;
        SetWindowPos(handle, IntPtr.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height, noZOrder | noActivate);
    }
}
