using Microsoft.Web.WebView2.Wpf;

namespace SignalTV;

internal sealed partial class DinboxPortal
{
    // The watch loop remains the only reader of pending portal links. The
    // preparation owns its hidden player until Resume transfers it to rewindView.
    private sealed class PausePreparation(ProgrammePoint point, int page, int ticket)
    {
        internal readonly ProgrammePoint Point = point;
        internal readonly int Page = page, Ticket = ticket;
        internal readonly long Started = Environment.TickCount64;
        internal WebView2? View;
        internal bool Opened;
        internal readonly TaskCompletionSource<bool> Buffered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private int pauseTicket;
    private PausePreparation? pausePreparation;
    private LiveRecovery? resumeStartup;

    // A valid playlist can stop authorizing its segments before the first
    // picture. Ask the signed-in portal once for the same verified programme.
    // The replacement watch is deliberately not armed for another retry.
    private async Task<bool> RefreshResumeAsync(LiveRecovery watch)
    {
        resumeStartup = null;
        if (StartOverItem is not { } item ||
            channels.FirstOrDefault(c => c.Key == service.ToString() && !c.ParentalControl) is not { } station)
            return false;
        var page = generation;
        var offset = resumeAt;
        bool Current() => recovery == watch && generation == page && !closed && inPlayer &&
            !RefreshingWithVideo && !IndependentVideo && StartOverItem == item && channels.Contains(station);
        var entries = await ReadArchiveAsync(station, item, watch);
        var now = (long)UtcSeconds;
        if (!Current() || entries?.Any(e => e.Matches(item) && (e.InProgress(now) || e.Available(now))) != true ||
            !await RequestRecordingAsync(item, waitForRecording: true) || !Current()) return false;
        StartMonitoring(service, true, false, station, TuneReason.StartOver, item);
        resumeAt = offset;
        Health.Write($"pause-resume refreshed fromStart={offset:F3}");
        return true;
    }

    private bool CurrentPause(PausePreparation p) =>
        pausePreparation == p && ReferenceEquals(PausedPoint, p.Point) &&
        recovery == p.Point.Watch && generation == p.Page && inPlayer && !closed &&
        !RefreshingWithVideo && StartOverItem == null && currentReplay == null;

    private void DiscardPause(string reason)
    {
        if (pausePreparation is not { } p) return;
        pausePreparation = null;
        p.Buffered.TrySetResult(false);
        if (p.View is { } view)
        {
            p.View = null;
            viewport.Children.Remove(view);
            view.Dispose();
        }
        Health.Write($"pause-discard reason={reason}");
    }

    private async Task PreparePauseAsync(ProgrammePoint point)
    {
        var p = pausePreparation = new PausePreparation(point, generation, ++pauseTicket);
        try
        {
            // LiveProgrammeAsync has just checked the current guide entry.
            // The portal rechecks the subscription and parental controls.
            bool accepted = await RequestRecordingAsync(point.Item, p.Ticket);
            if (!CurrentPause(p)) return;
            if (!accepted) { DiscardPause("unavailable"); return; }
            nativeMode = NativeMode.Portal;
            Health.Write("pause-prepare requested");
            await Task.Delay(TimeSpan.FromSeconds(12));
            if (!CurrentPause(p)) return;
            if (!p.Opened) { DiscardPause("timeout"); return; }
            // Bound memory and link age, even if the user leaves the TV paused.
            await Task.Delay(TimeSpan.FromSeconds(78));
            if (CurrentPause(p)) DiscardPause("aged");
        }
        catch (Exception) { if (CurrentPause(p)) DiscardPause("request-error"); }
    }

    private void WarmPause(int ticket, string source)
    {
        if (pausePreparation is not { View: null } p || p.Ticket != ticket || !CurrentPause(p)) return;
        if (new LivePlaylist(false).Resolve(source) is not { Scheme: "https" } uri)
        {
            DiscardPause("unsupported");
            return;
        }
        _ = LoadPauseAsync(p, uri);
    }

    private async Task LoadPauseAsync(PausePreparation p, Uri uri)
    {
        try
        {
            bool opened = await OpenRewindAsync(uri, p);
            if (!CurrentPause(p)) return;
            if (!opened) { DiscardPause("decoder"); return; }
            p.Opened = true;
            Health.Write($"pause-prepare decoder-open elapsedMs={Environment.TickCount64-p.Started}");
            // Dinbox otherwise treats a deliberate long pause as a failed tune
            // and keeps issuing new links. Report readiness only after decode.
            for (int i = 0; i < 24; i++)
            {
                await Task.Delay(350);
                if (!CurrentPause(p) || p.View?.CoreWebView2 is not { } core) return;
                var state = await core.ExecuteScriptAsync("preparedState()").WaitAsync(TimeSpan.FromSeconds(2));
                if (!CurrentPause(p) || state == "\"failed\"") return;
                if (state != "\"ready\"") continue;
                bool ready = await RunPlayerAsync($$"""
                    const s = window[Symbol.for('SignalTV.live')];
                    if (s?.preparation !== {{p.Ticket}} || s.pending || !s.supplied) return false;
                    const id = {{service}}, sourceNumber = s.sources;
                    {{NativeReady}}
                    """);
                if (CurrentPause(p))
                {
                    p.Buffered.TrySetResult(true);
                    if (ready) Health.Write("pause-prepare ready");
                }
                return;
            }
        }
        catch (Exception) { if (CurrentPause(p)) DiscardPause("load-error"); }
        finally { p.Buffered.TrySetResult(false); }
    }

    private async Task<bool> ResumePreparedAsync(PausePreparation p, Channel station)
    {
        var item = p.Point.Item;
        // A quick tap can arrive while Dinbox is still resolving a bookmark.
        // Join that request briefly instead of racing it with another one.
        if (!p.Buffered.Task.IsCompleted && CurrentPause(p))
            await Task.WhenAny(p.Buffered.Task, Task.Delay(3500));
        if (!CurrentPause(p) || !p.Opened || p.View is not { } view ||
            station.Key != p.Point.Channel || !item.InProgress((long)UtcSeconds) ||
            item.PositionAt(p.Point.Timestamp, UtcSeconds) is not double offset) return false;
        try
        {
            bool valid = await RunPlayerAsync($$"""
                const s = window[Symbol.for('SignalTV.live')], prog = screen.getProgram?.();
                return s?.preparation === {{p.Ticket}} && s.programme === {{item.Id}} &&
                    s.id === {{service}} && s.native && !s.pending && !activePopup() &&
                    display.getCurrentScreenName() === 'player' &&
                    app.player.getMode() === app.player.MODE_TVARCHIVE &&
                    Number(screen.getChannel()?.id) === s.id && !screen.getChannel()?.is_parent_control &&
                    Number(prog?.id) === s.programme && Number(prog.begin_time) === {{item.Start}} &&
                    Number(prog.end_time) === {{item.End}} && !!prog.has_record &&
                    !!prog.has_subscription && !prog.blocked;
                """);
            if (!CurrentPause(p)) return false;
            if (!valid) { Health.Write("pause-not-ready reason=portal"); return false; }
            Task<string> Eval(string js) => view.CoreWebView2.ExecuteScriptAsync(js).WaitAsync(TimeSpan.FromSeconds(1));
            string state = await Eval("preparedState()");
            if (!CurrentPause(p)) return false;
            if (state != "\"ready\"")
            {
                var http = await Eval("status");
                Health.Write($"pause-not-ready reason={(state == "\"waiting\"" ? "buffering" : "unavailable")} http={(int.TryParse(http, out int code) ? code : 0)}");
                return false;
            }
            if (await Eval("playPrepared()") != "true" || !CurrentPause(p)) return false;
            for (int i = 0; i < 20; i++)
            {
                var result = await Eval("fatal || v.error ? -1 : !v.paused && !v.seeking && v.readyState>=3 ? 1 : 0");
                if (!CurrentPause(p) || result == "-1") return false;
                if (result == "1")
                {
                    if (await Eval("v.muted=false;show();true") != "true" || !CurrentPause(p)) return false;
                    p.View = null;
                    pausePreparation = null;
                    StartMonitoring(service, true, false, station, TuneReason.StartOver, item);
                    resumeAt = offset;
                    resumeStartup = recovery;
                    rewindView = view;
                    view.Width = view.Height = double.NaN;
                    view.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                    view.VerticalAlignment = System.Windows.VerticalAlignment.Stretch;
                    view.IsHitTestVisible = view.Focusable = true;
                    FitBrowser();
                    if (owner.IsActive) view.Focus();
                    Health.Write($"pause-resume prepared fromStart={offset:F3} ageMs={Environment.TickCount64-p.Started}");
                    return true;
                }
                await Task.Delay(25);
                if (!CurrentPause(p)) return false;
            }
        }
        catch (Exception e) { Health.Write($"pause-resume failed type={e.GetType().Name}"); }
        return false;
    }
}
