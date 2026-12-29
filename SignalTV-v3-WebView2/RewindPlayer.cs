using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace SignalTV;

// The portal owns authorization. This separate private document has no account
// interface and receives only the current authorized HTTPS playback URL.
internal sealed partial class DinboxPortal
{
    private WebView2? rewindView;
    private WebReading? rewind;
    private bool tryRewind;
    private sealed record WebReading(long time, uint width, uint height, int state, int lost, long frames,
        double buffer, double history, bool behind, double delay, string codec, int errors, int status,
        int selected, WebAudio[] audio);
    internal bool TimeShifted => LivePaused || StartOverItem != null || rewind is { behind: true } or { state: 4 };
    internal double? RewindSeconds => StartOverItem == null ? null : rewind?.history;
    internal event Action? StatsRequested;
    private static string LibraryText(string file)
    {
        using var stream = typeof(DinboxPortal).Assembly.GetManifestResourceStream("Player." + file)
            ?? throw new InvalidOperationException("Missing WebView2 media component");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private (long Time,int State,uint Width,uint Height)? IndependentSample() =>
        heldLive ?? (rewind is { } r ? (r.time,r.state,r.width,r.height) : nativeVideo?.Sample());

    private void CloseRewind()
    {
        rewind = null;
        if (rewindView is not { } old) return;
        rewindView = null;
        viewport.Children.Remove(old);
        old.Dispose();
        FitBrowser();
    }

    private async Task<bool> OpenRewindAsync(Uri uri, PausePreparation? preparation = null)
    {
        var view = new WebView2 {
            DefaultBackgroundColor = System.Drawing.Color.Black,
            CreationProperties = new CoreWebView2CreationProperties {
#if DINBOX_STANDALONE
                BrowserExecutableFolder = Standalone.BrowserFolder(),
#endif
                UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SignalTV","RewindBrowser"),
                IsInPrivateModeEnabled = true,
                AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required"
            }
        };
        bool Current() => preparation == null ? rewindView == view : pausePreparation == preparation && preparation.View == view;
        if (preparation == null) rewindView = view;
        else
        {
            preparation.View = view;
            // A hidden WebView2 can defer decoding until it is shown. Keep
            // it mounted at the corner without taking focus or input.
            view.Width = view.Height = 1;
            view.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            view.VerticalAlignment = System.Windows.VerticalAlignment.Top;
            view.IsHitTestVisible = view.Focusable = false;
        }
        viewport.Children.Add(view);
        viewport.UpdateLayout();
        FitBrowser();
        try
        {
            await view.EnsureCoreWebView2Async().WaitAsync(TimeSpan.FromSeconds(8));
            if (!Current()) return false;
            var core = view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.NewWindowRequested += (_,e)=>e.Handled=true;
            core.DownloadStarting += (_,e)=>e.Cancel=true;
            core.PermissionRequested += (_,e)=>e.State=CoreWebView2PermissionState.Deny;
            core.WebMessageReceived += (_,e)=>
            {
                if (rewindView != view || !inPlayer || e.Source != "about:blank") return;
                switch (e.WebMessageAsJson)
                {
                    case "\"fullscreen\"": ToggleNativeFullscreen?.Invoke(); break;
                    case "\"stats\"": StatsRequested?.Invoke(); break;
                    case "\"ended\"": if (StartOverItem != null) RecordingEnded?.Invoke(); break;
                    case "\"live\"": if (StartOverItem != null) ReturnLiveRequested?.Invoke(); break;
                    case "\"pause\"": if (StartOverItem == null) PauseRequested?.Invoke(); break;
                    case "\"timeline\"": if (StartOverItem == null) TimelineRequested?.Invoke(); break;
                    case "\"rewind\"": if (StartOverItem == null) StepBackRequested?.Invoke(); break;
                }
            };
            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool initial = true;
            core.NavigationStarting += (_,e)=>
            {
                // NavigateToString can start with a data: URI and commit as about:blank.
                if (!initial || (e.Uri != "about:blank" && !e.Uri.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase))) e.Cancel=true;
                initial=false;
            };
            core.NavigationCompleted += (_,e)=>loaded.TrySetResult(e.IsSuccess);
            core.AddWebResourceRequestedFilter("https://*/*.ts*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += SupplySegment;
            core.NavigateToString(LibraryText("rewind.html"));
            if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5)) || !Current()) return false;
            await core.ExecuteScriptAsync(LibraryText("hls.min.js")).WaitAsync(TimeSpan.FromSeconds(5));
            if (!Current()) return false;
            await ApplyWebVolumeAsync(view);
            if (!Current()) return false;
            var point = preparation?.Point;
            var slot = (point?.Item ?? StartOverItem) is { } programme ?
                new { start = programme.Start, end = programme.End, back = point == null ? backSeconds : 0,
                    resume = point == null ? resumeAt : point.Timestamp - programme.Start, prepare = point != null } : null;
            var ok = await core.ExecuteScriptAsync("start("+JsonSerializer.Serialize(uri.AbsoluteUri)+","+
                JsonSerializer.Serialize(slot)+")").WaitAsync(TimeSpan.FromSeconds(4));
            if (ok != "true" || !Current()) return false;
            if (preparation != null) return true;
            Health.Write("decoder-open player=WebView2-Rewind transport=https");
            if (owner.IsActive) view.Focus();
            return true;
        }
        catch (Exception e)
        {
            if (view == rewindView) Health.Write($"rewind-start-failed type={e.GetType().Name}");
            return false;
        }
    }

    private async Task PollRewind(WebView2 view)
    {
        try
        {
            string json=await view.CoreWebView2.ExecuteScriptAsync("sample()").WaitAsync(TimeSpan.FromSeconds(3));
            if (view != rewindView) return;
            rewind = JsonSerializer.Deserialize<WebReading>(json) ?? throw new InvalidDataException();
        }
        catch (Exception)
        {
            if (view != rewindView) return;
            rewind = new(0,0,0,7,0,0,0,0,false,0,"",1,0,-1,[]);
        }
    }

    private async Task<bool> ChooseRewindAudio(WebView2 view,int id)
    {
        try
        {
            return await view.CoreWebView2.ExecuteScriptAsync(
                $"if(h.audioTracks[{id}]){{h.audioTrack={id};true}}else false")=="true" && rewindView==view;
        }
        catch (Exception) { return false; }
    }

    private async Task<bool> StartIndependentAsync(string source,LivePlaylist playlist)
    {
        browserDownload?.Dispose();
        browserDownload=null;
        CloseRewind();
        if (tryRewind && nativeVideo==null && playlist.Resolve(source) is { Scheme:"https" } uri)
        {
            var ownerWatch = recovery;
            if (await OpenRewindAsync(uri)) return true;
            if (recovery!=ownerWatch || closed) return false;
            CloseRewind();
            tryRewind=false;
            Health.Write("rewind-fallback reason=Unavailable player=VLC");
        }
        if (StartOverItem != null) return false;
        return await StartNativeAsync(source,playlist);
    }
}
