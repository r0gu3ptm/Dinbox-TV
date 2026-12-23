using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace SignalTV;

internal static class NativeFrame
{
    internal static Size Fit(Size available, double aspect)
    {
        if (aspect <= 0 || !double.IsFinite(aspect)) return available;
        return new Size(Math.Min(available.Width, available.Height * aspect),
            Math.Min(available.Height, available.Width / aspect));
    }

    internal static BitmapSource Capture(IntPtr bitmap, int width, int height)
    {
        // WPF's HBITMAP path rejects a width-only resize. Pass both dimensions
        // and keep the video surface's aspect ratio, including letterboxing.
        const int limit = 1280;
        var options = width <= limit ? BitmapSizeOptions.FromEmptyOptions() :
            BitmapSizeOptions.FromWidthAndHeight(limit, Math.Max(1, (int)Math.Round(height * (double)limit / width)));
        var frame = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, options);
        frame.Freeze();
        return frame;
    }
}
