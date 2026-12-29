using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace SignalTV;

// Optional VLC 3.x video surface for UHD on Windows systems without browser HEVC.
// Resolve only a known x64 library, never an arbitrary DLL in the working directory.
internal sealed partial class NativeVideo : HwndHost
{
#if DINBOX_STANDALONE
    private static readonly string Library = Path.Combine(AppContext.BaseDirectory, "Player", "libvlc.dll");
#else
    private static readonly string Library = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VideoLAN", "VLC", "libvlc.dll");
#endif
    private static readonly Lazy<IntPtr> Engine = new(CreateEngine);
    private IntPtr surface, player, activeMedia;
    internal event Action? DoubleClicked;
    internal static bool Available => Engine.Value != IntPtr.Zero;

    private static IntPtr CreateEngine()
    {
        if (!File.Exists(Library)) return IntPtr.Zero;
        try
        {
            var dll = NativeLibrary.Load(Library, typeof(NativeVideo).Assembly,
                DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32);
            NativeLibrary.SetDllImportResolver(typeof(NativeVideo).Assembly,
                (name, _, _) => name == "libvlc" ? dll : IntPtr.Zero);
            if (Marshal.PtrToStringAnsi(libvlc_get_version())?.StartsWith("3.") != true) return IntPtr.Zero;
            string[] options = ["--ignore-config", "--quiet", "--no-media-library", "--no-video-title-show",
                "--no-sub-autodetect-file", "--network-caching=6000", "--live-caching=6000"];
            return libvlc_new(options.Length, options);
        }
        catch (Exception) { return IntPtr.Zero; }
    }

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        const int child = 0x40000000 | 0x10000000;
        var host = CreateWindowEx(0, "STATIC", "", child | 0x02000000 | 0x100, 0, 0, 1, 1,
            parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        // A disabled child lets the parent handle double clicks over VLC's video output.
        surface = CreateWindowEx(0, "STATIC", "", child | 0x08000000, 0, 0, 1, 1,
            host, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return new HandleRef(this, host);
    }

    protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0005 && surface != IntPtr.Zero)
            MoveWindow(surface, 0, 0, (int)(lParam & 65535), (int)((lParam >> 16) & 65535), true);
        if (msg == 0x0203)
        {
            handled = true;
            Dispatcher.InvokeAsync(() => DoubleClicked?.Invoke());
        }
        return IntPtr.Zero;
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        Stop();
        surface = IntPtr.Zero;
        DestroyWindow(hwnd.Handle);
    }

    private LocalHls? relay;
    private CancellationTokenSource? opening;
    internal double? ProgrammeTime(long milliseconds) => relay?.FirstUtc + milliseconds / 1000d;
    internal int ManifestStatus { get; private set; }
    internal string? DownloadSummary => relay?.Summary;
    internal LocalHls? LiveRelay => relay;
    internal async Task<bool> PlayAsync(string source, LivePlaylist playlist, PlaybackLog health, bool adaptive)
    {
        if (surface == IntPtr.Zero || !Available || playlist.Resolve(source) is not { } mediaUri) return false;
        health.Write($"decoder-open player=VLC transport={mediaUri.Scheme} fallback={mediaUri.Scheme == "http"}");
        Stop();
        ManifestStatus = 0;
        Transport = mediaUri.Scheme.ToUpperInvariant();
        if (adaptive)
        {
            using var attempt = new CancellationTokenSource();
            opening = attempt;
            int result = 0;
            var local = await LocalHls.OpenAsync(mediaUri, attempt.Token, code => result = code);
            if (attempt.IsCancellationRequested) { local?.Dispose(); return false; }
            opening = null;
            ManifestStatus = result;
            if (result >= 400) health.Write($"playlist-error transport={mediaUri.Scheme} http={result}");
            relay = local;
            if (local != null) health.Write("adaptive-start player=VLC");
        }
        var media = libvlc_media_new_location(Engine.Value, (relay?.Address ?? mediaUri).AbsoluteUri);
        if (media == IntPtr.Zero) return false;
        player = libvlc_media_player_new_from_media(media);
        if (player == IntPtr.Zero) { libvlc_media_release(media); return false; }
        activeMedia = media;
        libvlc_media_player_set_hwnd(player, surface);
        libvlc_video_set_mouse_input(player, 0);
        libvlc_video_set_key_input(player, 0);
        ApplyVolume();
        return libvlc_media_player_play(player) == 0;
    }

    // Keep the native window inside the picture. The black WPF viewport then
    // owns the margins instead of VLC's theme-dependent Windows background.
    private double aspect;
    private (uint Width, uint Height) dimensions;

    private void SetAspect(double value)
    {
        if (value == aspect || !double.IsFinite(value) || value < 0) return;
        aspect = value;
        InvalidateArrange();
    }

    protected override System.Windows.Size ArrangeOverride(System.Windows.Size available) =>
        NativeFrame.Fit(available, aspect);

    internal (long Time, int State, uint Width, uint Height) Sample()
    {
        if (volumePending) ApplyVolume();
        if (player == IntPtr.Zero) return (0, 0, 0, 0);
        libvlc_video_get_size(player, 0, out uint w, out uint h);
        if (w > 0 && h > 0 && dimensions != (w, h))
        {
            dimensions = (w, h);
            SetAspect((double)w / h);
            nextTrackPoll = 0;
        }
        return (libvlc_media_player_get_time(player), libvlc_media_player_get_state(player), w, h);
    }

    // Request only VLC's child surface, even if another application covers it.
    // Never read the desktop, portal, browser controls or another window.
    internal BitmapSource? Snapshot()
    {
        if (surface == IntPtr.Zero || !IsVisible || !GetClientRect(surface, out var size) ||
            size.Width < 16 || size.Height < 16) return null;
        var src = GetDC(surface);
        if (src == IntPtr.Zero) return null;
        var dc = CreateCompatibleDC(src);
        var bmp = CreateCompatibleBitmap(src, size.Width, size.Height);
        var old = SelectObject(dc, bmp);
        try
        {
            const uint clientOnlyWithFullContent = 3;
            if (old == IntPtr.Zero || !PrintWindow(surface, dc, clientOnlyWithFullContent)) return null;
            return NativeFrame.Capture(bmp, size.Width, size.Height);
        }
        catch (Exception e) when (e is COMException or ArgumentException or InvalidOperationException)
        {
            return null; // Capture is optional. Keep the player running.
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(dc, old);
            DeleteObject(bmp);
            DeleteDC(dc);
            ReleaseDC(surface, src);
        }
    }

    internal void Stop()
    {
        opening?.Cancel();
        opening = null;
        Transport = "";
        VideoCodec = "";
        dimensions = default;
        SetAspect(0);
        AudioTracks = [];
        nextTrackPoll = 0;
        relay?.Dispose();
        relay = null;
        if (player == IntPtr.Zero) return;
        var old = player;
        player = IntPtr.Zero;
        volumePending = false;
        libvlc_media_player_stop(old);
        libvlc_media_player_release(old);
        libvlc_media_release(activeMedia);
        activeMedia = IntPtr.Zero;
    }

    [DllImport("user32")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("gdi32")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32")] private static extern bool DeleteObject(IntPtr bitmap);
    [DllImport("gdi32")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("user32")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("user32")] private static extern bool GetClientRect(IntPtr hwnd, out System.Drawing.Rectangle rect);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(int ex, string cls,
        string title, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr data);
    [DllImport("user32")] private static extern bool MoveWindow(IntPtr hwnd, int x, int y, int w, int h, bool redraw);
    [DllImport("user32")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("libvlc")] private static extern IntPtr libvlc_get_version();
    [DllImport("libvlc")] private static extern IntPtr libvlc_new(int count, string[] args);
    [DllImport("libvlc")] private static extern IntPtr libvlc_media_new_location(IntPtr engine, string uri);
    [DllImport("libvlc")] private static extern void libvlc_media_release(IntPtr media);
    [DllImport("libvlc")] private static extern IntPtr libvlc_media_player_new_from_media(IntPtr media);
    [DllImport("libvlc")] private static extern void libvlc_media_player_set_hwnd(IntPtr player, IntPtr hwnd);
    [DllImport("libvlc")] private static extern void libvlc_video_set_mouse_input(IntPtr player, int enabled);
    [DllImport("libvlc")] private static extern void libvlc_video_set_key_input(IntPtr player, int enabled);
    [DllImport("libvlc")] private static extern int libvlc_media_player_play(IntPtr player);
    [DllImport("libvlc")] private static extern long libvlc_media_player_get_time(IntPtr player);
    [DllImport("libvlc")] private static extern int libvlc_media_player_get_state(IntPtr player);
    [DllImport("libvlc")] private static extern int libvlc_video_get_size(IntPtr player, int index, out uint w, out uint h);
    [DllImport("libvlc")] private static extern void libvlc_media_player_stop(IntPtr player);
    [DllImport("libvlc")] private static extern void libvlc_media_player_release(IntPtr player);
}
