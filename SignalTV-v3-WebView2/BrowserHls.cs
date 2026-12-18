using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace SignalTV;

internal sealed partial class DinboxPortal
{
    private AdaptiveHls? browserDownload;
    private bool adaptive;
    internal string? DownloadSummary => nativeVideo?.DownloadSummary ?? browserDownload?.Summary();

    // WebView2 may not expose the body of a streaming response. Ask the
    // existing HLS player for its parsed live window when it needs a segment.
    private const string LiveFragments = """
        const s = window[Symbol.for('SignalTV.live')], h = app.device?.hls;
        if (!s || s.native || s.id !== id || h?.levels?.length !== 1 ||
            display.getCurrentScreenName() !== 'player' || activePopup()) return null;
        const level = h.levels[0].details || h.latestLevelDetails;
        const parts = level?.fragments;
        if (!level?.live || !parts?.length || parts.length > 64 || level.initSegment ||
            parts.some(p => p.encrypted || p.decryptdata?.method || p.byteRange?.length || p.gap)) return null;
        return parts.map(p => ({url:p.url, duration:p.duration}));
        """;

    private sealed record Fragment(string url, double duration);
    private async Task<LiveManifest?> BrowserWindowAsync(Uri origin)
    {
        var json = rewindView != null
            ? await rewindView.CoreWebView2.ExecuteScriptAsync("""
                (() => {
                    const level = h?.levels?.length === 1 && (h.levels[0].details || h.latestLevelDetails);
                    const parts = level?.fragments;
                    if (!level?.live || !parts?.length || parts.length > 64 || level.initSegment ||
                        parts.some(p => p.encrypted || p.decryptdata?.method || p.byteRange?.length || p.gap)) return null;
                    return parts.map(p => ({url:p.url, duration:p.duration}));
                })()
                """)
            : await PlayerResultAsync($"const id = {service};\n" + LiveFragments);
        if (json == null || json.Length > 262144 || !json.StartsWith('[')) return null;
        var parts = JsonSerializer.Deserialize<Fragment[]>(json);
        if (parts == null || parts.Length is 0 or > 64) return null;
        List<LiveManifest.Piece> pieces = [];
        foreach (var part in parts)
        {
            if (!Uri.TryCreate(part.url,UriKind.Absolute,out var uri) || !LiveManifest.Eligible(uri) ||
                uri.Scheme != origin.Scheme || uri.IdnHost != origin.IdnHost ||
                !uri.AbsolutePath.EndsWith(".ts",StringComparison.OrdinalIgnoreCase) ||
                !(part.duration > 0 && part.duration <= 60)) return null;
            pieces.Add(new(uri,part.duration,pieces.Count));
        }
        return pieces.Any(p=>p.Url.AbsoluteUri==origin.AbsoluteUri) ? new([],pieces.ToArray()) : null;
    }

    private async void SupplySegment(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (closed || !inPlayer || !adaptive || nativeVideo != null || recovery is not { } watch ||
            e.Request.Method != "GET" || e.Request.Headers.Contains("Range") ||
            !Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out var url) || url.Scheme!="https" ||
            !url.AbsolutePath.EndsWith(".ts",StringComparison.OrdinalIgnoreCase) || !LiveManifest.Eligible(url)) return;
        var target = (rewindView ?? browser).CoreWebView2;
        if (sender != target) return;
        CoreWebView2Deferral wait;
        try { wait = e.GetDeferral(); }
        catch (System.Runtime.InteropServices.COMException) { return; }
        catch (InvalidOperationException) { return; }
        try
        {
            var feed = await BrowserWindowAsync(url);
            if (feed == null || closed || recovery != watch || !adaptive || nativeVideo != null) return;
            if (browserDownload == null)
            {
                browserDownload = new AdaptiveHls(true);
                Health.Write("adaptive-start player=WebView");
            }
            var download = browserDownload;
            download.Update(feed);
            if (download.Request(url) is not { } pending) return;
            var bytes = await pending.WaitAsync(TimeSpan.FromSeconds(12));
            if (closed || browserDownload != download || target != (rewindView ?? browser).CoreWebView2) return;
            // Every upstream response, including each range, must allow *.
            e.Response = target.Environment.CreateWebResourceResponse(new MemoryStream(bytes,false),200,"OK",
                "Content-Type: video/mp2t\r\nCache-Control: no-store\r\nAccess-Control-Allow-Origin: *\r\nContent-Length: " + bytes.Length);
        }
        catch (Exception error)
        {
            // An unset response returns the original request to the browser.
            if (recovery == watch)
            {
                Health.Write($"adaptive-bypass player=WebView reason=DirectLoader error={error.GetType().Name} code={error.HResult:X}");
                adaptive = false;
                browserDownload?.Dispose();
                browserDownload = null;
            }
        }
        finally
        {
            // Dispose completes the deferral. Calling Complete as well is an error.
            try { wait.Dispose(); }
            catch (System.Runtime.InteropServices.COMException) { }
            catch (InvalidOperationException) { }
        }
    }
}
