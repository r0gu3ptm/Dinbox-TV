using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace SignalTV;

internal sealed partial class DinboxPortal
{
    // Configure only the portal's live instance, just before it loads each playlist.
    // The original loader stays in charge of VOD and is restored on exit.
    private const string ConfigureLive = """
        const liveKey = Symbol.for('SignalTV.live');
        delete window[leftLive];
        window[liveKey]?.dispose();
        const device = app.device, play = device.play;
        const config = device.hls?.config;
        const tuning = {
            liveSyncDurationCount: 5, maxBufferLength: 60, maxMaxBufferLength: 60,
            liveBackBufferLength: 30, manifestLoadingMaxRetry: 4,
            fragLoadingMaxRetry: 8, fragLoadingMaxRetryTimeout: 4000,
            levelLoadingMaxRetry: 6, levelLoadingMaxRetryTimeout: 4000
        };
        const original = config && Object.fromEntries(Object.keys(tuning).map(k => [k, config[k]]));
        const session = window[liveKey] = {
            id, pending: null, picture: null, lastFrames: 0, sampledStill: false,
            canRetryNative: false, startupError: false,
            menuLoss: false, lastTime: 0, stalledAt: 0, gapSkipped: false,
            sources: 0, networkErrors: 0, mediaErrors: 0, status: 0,
            remember(video, frames) {
                // Only the video element is copied. Never export its pixels or
                // retain any part of the portal, captions, dialogs or credentials.
                // Sample once more at the start of a stall, while the last
                // decoded frame may still be present in the video element.
                const still = frames === this.lastFrames;
                if ((frames > this.lastFrames || (frames && still && !this.sampledStill)) && video.readyState >= 2 &&
                    video.videoWidth && video.videoHeight && !video.mediaKeys) {
                    try {
                        const c = this.picture || document.createElement('canvas');
                        const w = Math.min(1280, video.videoWidth);
                        const h = Math.round(w * video.videoHeight / video.videoWidth);
                        if (c.width !== w || c.height !== h) { c.width = w; c.height = h; }
                        c.getContext('2d', {alpha:false}).drawImage(video, 0, 0, w, h);
                        this.picture = c;
                    } catch {} // A protected surface may not support drawing.
                }
                this.sampledStill = still;
                this.lastFrames = frames;
            },
            hold(enabled) {
                const c = this.picture;
                if (!c) return;
                if (!enabled) { c.remove(); return; }
                c.style.cssText = 'position:fixed;inset:0;width:100%;height:100%;object-fit:contain;background:black;z-index:2147483647;pointer-events:none';
                const host = document.fullscreenElement || document.documentElement;
                if (c.parentNode !== host) host.appendChild(c);
            },
            native: allowNative && !!config && typeof play === 'function' &&
                (nativeHd || (uhd && !window.MediaSource?.isTypeSupported('video/mp4; codecs="hvc1.1.6.L153.90"'))),
            dispose() {
                if (trackErrors) hls.off('hlsError', onError);
                this.hold(false);
                this.picture = null;
                if (device.play === playLive) device.play = play;
                if (config) Object.assign(config, original);
                this.pending = null;
                delete window[liveKey];
            }
        };
        // Keep just numerical counters, never an event object, response or link.
        const hls = device.hls, trackErrors = !!(hls?.on && hls?.off);
        function onError(_, event) {
            if (event?.type === 'networkError') {
                session.networkErrors++;
                const code = event.response?.code;
                if (event.fatal && !code && session.canRetryNative) session.startupError = true;
                if (Number.isInteger(code) && code >= 400 && code <= 599) session.status = code;
            } else if (event?.type === 'mediaError') session.mediaErrors++;
        }
        if (trackErrors) hls.on('hlsError', onError);
        function playLive(source) {
            if (display.getCurrentScreenName() === 'player' &&
                Number(screen.getChannel()?.id) === id && app.player.getMode() === app.player.MODE_LIVETV) {
                if (!source && session.native) return;
                if (source) {
                    session.sources++;
                    session.startupError = session.canRetryNative = false;
                    const target = new URL(source, document.baseURI);
                    const hlsUrl = ['http:', 'https:'].includes(target.protocol) && !target.username &&
                        !target.password && target.pathname.endsWith('.m3u8');
                    if (session.native && hlsUrl) {
                        session.pending = target.href;
                        return;
                    }
                    session.native = false;
                    if (target.protocol === 'http:') {
                        // Keep the browser on HTTPS. A browser startup failure
                        // can hand the next fresh playlist to the native player.
                        session.canRetryNative = allowNative && allowHttp && hlsUrl && !target.port;
                        target.protocol = 'https:';
                        arguments[0] = target.href;
                    }
                }
                if (config) Object.assign(config, tuning);
            }
            return play.apply(this, arguments);
        }
        if (config && typeof play === 'function') device.play = playLive;
        """;

    private const string ReadLive = """
        const session = window[Symbol.for('SignalTV.live')];
        if (!session) return null;
        const view = display.getCurrentScreenName();
        // Let the session timer handle expiry before a prompt can tear down VLC.
        if (session.native && isAuthorizationExpired(view)) return {expired:true};
        const channel = Number(screen.getChannel()?.id);
        const playing = view === 'player' && channel === session.id && app.player.getMode() === app.player.MODE_LIVETV;
        const menu = view === 'main' && (!channel || channel === session.id);
        if (!playing && !menu) {
            session.hold(false);
            return null;
        }
        // The portal sometimes returns to the main menu before it shows
        // the network dialog. Only that specific notice authorises re-entry.
        const notice = isNetworkNotice();
        if (notice) {
            dismissNetworkNotice();
            if (menu) session.menuLoss = true;
        }
        if (activePopup()) {
            session.hold(false);
            return {prompt:true};
        }
        if (menu) {
            if (session.menuLoss) return {failed:true, native:session.native, notice, sources:session.sources,
                network:session.networkErrors, media:session.mediaErrors, status:session.status};
            session.hold(false);
            return {menu:true};
        }
        session.menuLoss = false;
        if (session.native) {
            const pending = session.pending;
            session.pending = null;
            return {native:true, pending, notice, sources:session.sources};
        }
        const v = app.device.hls?.media || document.querySelector('video');
        if (!v) return {failed:session.startupError};
        const q = v.getVideoPlaybackQuality();
        const frames = q.totalVideoFrames - q.droppedVideoFrames;
        const advancing = v.currentTime > session.lastTime + 0.05 && !v.paused && !v.seeking;
        session.lastTime = v.currentTime;
        if (advancing || frames > session.lastFrames || v.paused || v.seeking || v.error) {
            session.stalledAt = 0;
            session.gapSkipped = false;
        } else if (frames > 0) {
            // Bridge a small discontinuity in already downloaded HLS media
            // before discarding the buffer and requesting a new playlist.
            session.stalledAt ||= performance.now();
            if (!session.gapSkipped && performance.now() - session.stalledAt > 1500) {
                for (let i=1; i<v.buffered.length; i++) {
                    const start = v.buffered.start(i);
                    if (v.currentTime >= v.buffered.end(i-1) - 0.15 && start > v.currentTime &&
                        start - v.currentTime <= 0.5 && v.buffered.end(i) - start > 0.2) {
                        session.gapSkipped = true;
                        v.currentTime = start + 0.05;
                        break;
                    }
                }
            }
        }
        if (v.error?.code === 4) session.hold(false);
        if (!v.error && !v.ended) session.remember(v, frames);
        let buffer = 0;
        for (let i=0; i<v.buffered.length; i++) {
            if (v.buffered.start(i) <= v.currentTime && v.buffered.end(i) >= v.currentTime)
                buffer = Math.round(v.buffered.end(i) - v.currentTime);
        }
        return { frames, advancing, buffer, notice, sources:session.sources,
            network:session.networkErrors, media:session.mediaErrors, status:session.status,
            paused: v.seeking || (v.paused && !v.ended && !v.error && v.readyState >= 2),
            failed: v.ended || v.error?.code === 2 || v.error?.code === 3 || (session.startupError && !frames),
            videoError: v.error?.code || 0, ended: v.ended, startupError: session.startupError,
            unsupported: v.error?.code === 4 };
        """;

    private sealed record Reading(bool native, string? pending = null, long frames = 0, bool paused = false,
        bool failed = false, bool prompt = false, bool unsupported = false, bool advancing = false,
        bool menu = false, bool notice = false, int sources = 0, int buffer = 0, int network = 0,
        int media = 0, int status = 0, int videoError = 0, bool ended = false, bool startupError = false,
        bool expired = false);

    // Mirror the browser player's stream-ready notification only after
    // the external decoder has produced a picture and advanced its clock.
    private const string NativeReady = """
        const live = window[Symbol.for('SignalTV.live')];
        if (!live?.native || live.id !== id || live.sources !== sourceNumber ||
            activePopup() || display.getCurrentScreenName() !== 'player' ||
            Number(screen.getChannel()?.id) !== live.id ||
            app.player.getMode() !== app.player.MODE_LIVETV ||
            typeof app.device.onStreamInfoReady !== 'function') return false;
        app.device.onStreamInfoReady();
        return true;
        """;
    private const string RetuneLive = """
        const session = window[Symbol.for('SignalTV.live')];
        if (!session || session.id !== id || activePopup()) return false;
        const view = display.getCurrentScreenName();
        const channel = Number(screen.getChannel()?.id);
        if (view === 'main' && session.menuLoss && (!channel || channel === id)) {
            if (app.player.isActive() && (channel !== id || app.player.getMode() !== app.player.MODE_LIVETV)) return false;
            if (!screen.resetCategory(id) || Number(screen.getChannel()?.id) !== id) return false;
            display.showScreen('player', true);
        } else if (view !== 'player' || channel !== id || app.player.getMode() !== app.player.MODE_LIVETV) {
            return false;
        }
        if (activePopup()) return false;
        if (app.player.isActive()) app.player.stop();
        if (!screen.resetCategory(id) || activePopup()) return false;
        if (session.canRetryNative && session.lastFrames === 0) {
            session.native = true;
            session.canRetryNative = false;
            session.hold(false);
        }
        screen.playChannel(false);
        return true;
        """;
    private NativeVideo? nativeVideo;
    // A navigation destroys the portal's JS player. The VLC HWND and decoder
    // stay attached to the visible player until the viewer leaves or VLC fails.
    private enum NativeMode { Portal, Refreshing, Independent }
    private NativeMode nativeMode;
    internal bool RefreshingWithVideo => nativeMode == NativeMode.Refreshing;
    internal bool IndependentVideo => nativeMode == NativeMode.Independent;
    private long refreshPosition, refreshStarted;
    private int refreshPage;
    internal bool HasNewCatalogue(Channel[] stations) =>
        generation > refreshPage && stations.Length > 0 && ReferenceEquals(channels, stations);

    internal bool BeginNativeRefresh(string key)
    {
        if (closed || !inPlayer || currentReplay != null || nativeVideo == null ||
            recovery == null || service.ToString() != key || previousPosition <= 0 ||
            nativeVideo.Sample() is not { State: 3, Width: > 0, Time: > 0 } info) return false;
        nativeMode = NativeMode.Refreshing;
        refreshPosition = info.Time;
        refreshStarted = Environment.TickCount64;
        refreshPage = generation;
        Health.Write($"background-refresh-start decoder=kept timeMs={info.Time}");
        return true;
    }

    internal void FinishNativeRefresh()
    {
        if (!RefreshingWithVideo || nativeVideo == null) return;
        nativeMode = NativeMode.Independent;
        var info = nativeVideo.Sample();
        Health.Write($"background-refresh-complete decoder=kept state={info.State} timeMs={info.Time} " +
            $"advancedMs={info.Time - refreshPosition} elapsedMs={Environment.TickCount64 - refreshStarted}");
    }

    // After renewal the portal stays idle. Only a genuine decoder failure or
    // stall needs a fresh stream. Re-enter through the normal authorized player.
    private Task<bool> RecoverIndependentAsync(int starts) => RunPlayerAsync($$"""
        const id = {{service}};
        if (display.getCurrentScreenName() !== 'main' || activePopup() ||
            !screen.resetCategory(id) || Number(screen.getChannel()?.id) !== id) return false;
        display.showScreen('player', true);
        if (activePopup()) return false;
        const allowNative = true, nativeHd = true, uhd = false, allowHttp = false;
        {{ConfigureLive}}
        session.sources = {{starts}};
        screen.playChannel(false);
        return true;
        """);
    private readonly Image frozenPicture = new() { IsHitTestVisible = false };
    private LiveRecovery? recovery;
    private long previousPosition;
    private int service;
    internal event Action<string>? LiveNotice;
    internal event Action? ToggleNativeFullscreen;

    private void StartMonitoring(int id, bool allowNative, bool allowHttp, bool nativeHd, Channel channel, TuneReason reason)
    {
        StopMonitoring("retuned");
        Health.Begin(channel, reason, allowHttp);
        adaptive = DownloadChoice.Enabled;
        service = id;
        previousPosition = 0;
        recovery = new LiveRecovery(Environment.TickCount64);
        _ = WatchLiveAsync(recovery, allowNative ? new LivePlaylist(allowHttp) : null,
            !allowNative && nativeHd);
    }

    private void StopMonitoring(string reason)
    {
        if (DownloadSummary is { } summary) Health.Write("adaptive-stop " + summary);
        adaptive = false;
        browserDownload?.Dispose();
        browserDownload = null;
        nativeMode = NativeMode.Portal;
        if (recovery != null) Health.Write($"monitor-stopped reason={reason}");
        recovery = null;
        frozenPicture.Source = null;
        viewport.Children.Remove(frozenPicture);
        LiveNotice?.Invoke("");
        if (nativeVideo == null) return;
        nativeVideo.Stop();
        viewport.Children.Remove(nativeVideo);
        nativeVideo.Dispose();
        nativeVideo = null;
        FitBrowser();
    }

    private Task<bool> StartNativeAsync(string source, LivePlaylist playlist)
    {
        browserDownload?.Dispose();
        browserDownload = null;
        if (nativeVideo == null)
        {
            nativeVideo = new NativeVideo();
            FitBrowser();
            nativeVideo.DoubleClicked += () => ToggleNativeFullscreen?.Invoke();
            viewport.Children.Add(nativeVideo);
            viewport.UpdateLayout();
        }
        return nativeVideo.PlayAsync(source, playlist, Health, adaptive);
    }

    private void UpdateNativePicture(bool hold, bool moving)
    {
        if (nativeVideo is not { } video) return;
        if (hold && frozenPicture.Source != null)
        {
            if (frozenPicture.Parent == null) viewport.Children.Add(frozenPicture);
            video.Visibility = Visibility.Hidden;
        }
        else
        {
            bool wasHidden = video.Visibility != Visibility.Visible;
            video.Visibility = Visibility.Visible;
            if (frozenPicture.Parent != null) viewport.Children.Remove(frozenPicture);
            if (moving && !wasHidden && video.Snapshot() is { } frame)
                frozenPicture.Source = frame;
        }
    }

    private async Task WatchLiveAsync(LiveRecovery watch, LivePlaylist? playlist, bool missingNativeHd)
    {
        try
        {
            bool confirmed = false;
            int starts = 0, acknowledged = 0;
            bool awaitingSource = false, atMenu = false;
            long nextProgress = watch.Started + 60000;
            await Task.Delay(350);
            while (!closed && recovery == watch && inPlayer)
            {
                var json = nativeMode == NativeMode.Portal ? await PlayerResultAsync(ReadLive) : null;
                if (closed || recovery != watch || !inPlayer) return;
                // Discard a late response from the pre-refresh document.
                var reading = nativeMode != NativeMode.Portal ? new Reading(true, sources: starts) :
                    json is null or "null" or "false" ? null : JsonSerializer.Deserialize<Reading>(json);
                if (reading is { expired: true })
                {
                    await Task.Delay(350);
                    continue;
                }
                if (reading is { } sample)
                {
                    if (sample.prompt || sample.unsupported)
                    {
                        // Never retry through a PIN, sign-in, entitlement or codec prompt.
                        StopMonitoring(sample.prompt ? "portal-prompt" : "unsupported-codec");
                        if (missingNativeHd && sample.unsupported && !sample.prompt)
                            LiveNotice?.Invoke("E! HD requires 64-bit VLC 3.x for alternative playback. Restart Dinbox TV after installing VLC.");
                        return;
                    }
                    if (sample.menu)
                    {
                        if (!atMenu) Health.Write("portal-returned-to-menu");
                        atMenu = true;
                        // Wait for a possible late error without resuming a
                        // channel the user has deliberately left.
                        LiveNotice?.Invoke("");
                        await Task.Delay(900);
                        continue;
                    }
                    if (atMenu) Health.Write("portal-left-menu");
                    atMenu = false;
                    bool paused = sample.paused, failed = sample.failed;
                    int state = -1;
                    uint width = 0, height = 0;
                    bool newSource = sample.sources > starts;
                    if (newSource)
                    {
                        string trigger = awaitingSource ? "after-retune" : starts == 0 ? "initial" : "portal";
                        Health.Write($"source-received trigger={trigger} player={(sample.native ? "VLC" : "WebView")} starts={sample.sources}");
                        awaitingSource = false;
                        starts = sample.sources;
                    }
                    bool duplicateSource = false;
                    bool waitingForFirstPicture = false;
                    long position = sample.frames;
                    if (playlist != null && sample.native)
                    {
                        if (sample.pending != null)
                        {
                            // A portal retry may arrive while VLC is playing smoothly.
                            // Only replace a working decoder after a real interruption.
                            var current = nativeVideo?.Sample();
                            duplicateSource = current is { } infoNow &&
                                watch.KeepNativeDecoder(Environment.TickCount64, infoNow.State,
                                    infoNow.Width > 0 && infoNow.Time > previousPosition);
                            if (duplicateSource) Health.Write("duplicate-source-skipped decoder=kept");
                            else
                            {
                                bool opened = await StartNativeAsync(sample.pending, playlist);
                                if (closed || recovery != watch || !inPlayer) return;
                                if (!opened)
                                {
                                    Health.Write("decoder-open-failed player=VLC");
                                    failed = true;
                                }
                            }
                        }
                        if (nativeVideo != null)
                        {
                            var info = nativeVideo.Sample();
                            state = info.State;
                            width = info.Width;
                            height = info.Height;
                            position = info.Width > 0 ? info.Time : 0;
                            paused = info.State == 4;
                            failed |= info.State is 5 or 6 or 7;
                            waitingForFirstPicture = info.Width == 0 && previousPosition <= 0;
                        }
                    }
                    bool firstPicture = !confirmed && !failed && !paused && position > previousPosition && previousPosition > 0;
                    if (firstPicture)
                    {
                        confirmed = true;
                        VideoStarted?.Invoke(service.ToString());
                    }
                    // A WebView decoder reset or a backgrounded window can
                    // zero its frame counter while the media clock keeps going.
                    failed |= sample.native && previousPosition > 0 && position <= 0 && !paused;
                    bool moving = (sample.advancing || position > previousPosition) && !failed && !paused;
                    bool held = watch.HoldPicture;
                    long now = Environment.TickCount64;
                    bool exhausted = watch.Exhausted;
                    int attempts = watch.Attempts;
                    bool retry = watch.Sample(now, moving, paused, failed, RefreshingWithVideo);
                    // Log independent events even when they occur on the same poll.
                    // Never serialize Reading, which also holds a signed link.
                    void Record(string action)
                    {
                        string metrics = sample.native
                            ? $"player=VLC state={state} size={width}x{height} timeMs={position}"
                            : $"player=WebView frames={position} buffer={sample.buffer}s networkErrors={sample.network} mediaErrors={sample.media} http={sample.status} videoError={sample.videoError} ended={sample.ended} startupError={sample.startupError}";
                        Health.Write($"{action} {metrics} starts={starts} attempt={watch.Attempts}");
                    }
                    if (sample.notice) Record("network-notice");
                    if (firstPicture) Record("playback-confirmed");
                    if ((firstPicture || now >= nextProgress || retry) && DownloadSummary is { } stats)
                        Health.Write("adaptive-stats " + stats);
                    if (held != watch.HoldPicture) Record(watch.HoldPicture ? "buffering" : "picture-released");
                    if (retry)
                    {
                        string cause = !failed ? "no-progress" : sample.notice ? "network-notice" :
                            sample.startupError ? "hls-startup-error" : sample.ended ? "media-ended" :
                            sample.videoError != 0 ? "media-error" : state switch
                            {
                                5 => "vlc-stopped", 6 => "vlc-ended", 7 => "vlc-error",
                                _ when sample.native && previousPosition > 0 && position <= 0 => "clock-reset",
                                _ => "player-failure"
                            };
                        string action = failed ? "decoder-retry" : confirmed ? "stalled-retry" : "startup-timeout";
                        Record($"{action} cause={cause} phase={(confirmed ? "playing" : "startup")}");
                    }
                    if (attempts > 0 && watch.Attempts == 0 && moving && !firstPicture) Record("recovery-confirmed");
                    if (!exhausted && watch.Exhausted) Record("recovery-exhausted");
                    if (now >= nextProgress)
                    {
                        Record(moving ? "progress" : paused ? "paused" : "no-progress");
                        nextProgress = now + 60000;
                    }
                    // An HTTPS startup can time out without VLC reporting an
                    // error. Either way, request a fresh link for this tune.
                    if (retry && nativeVideo?.DownloadSummary != null)
                    {
                        // An upstream TLS success followed by a local delivery
                        // problem must not trigger an HTTP downgrade.
                        adaptive = false;
                        Health.Write("adaptive-bypass reason=RetryDirect");
                    }
                    else if (retry && waitingForFirstPicture && playlist != null)
                    {
                        playlist.OnStartupFailure();
                        if (playlist.Blocked)
                        {
                            StopMonitoring("https-startup-failed-fallback-disabled");
                            LiveNotice?.Invoke("HTTPS playback failed. HTTP fallback is off. You can change it under Playback in the TV guide.");
                            return;
                        }
                    }
                    if (retry && !confirmed && missingNativeHd)
                    {
                        StopMonitoring("native-player-unavailable");
                        LiveNotice?.Invoke("E! HD could not start in the browser. Install 64-bit VLC 3.x and restart Dinbox TV to try the alternative player.");
                        return;
                    }
                    previousPosition = position;
                    if (sample.native && moving && acknowledged != starts && nativeMode == NativeMode.Portal)
                    {
                        acknowledged = starts;
                        await RunPlayerAsync($"const id = {service}, sourceNumber = {starts};\n" + NativeReady);
                        if (closed || recovery != watch || !inPlayer) return;
                    }
                    if (sample.native) UpdateNativePicture(watch.HoldPicture, moving);
                    else if (held != watch.HoldPicture || retry)
                    {
                        await RunPlayerAsync($$"""
                            const live = window[Symbol.for('SignalTV.live')];
                            if (!live || live.id !== {{service}}) return false;
                            live.hold({{(watch.HoldPicture ? "true" : "false")}} && !activePopup() &&
                                (live.menuLoss || (display.getCurrentScreenName() === 'player' && Number(screen.getChannel()?.id) === live.id)));
                            return true;
                            """);
                        if (closed || recovery != watch || !inPlayer) return;
                    }
                    LiveNotice?.Invoke(watch.Message);
                    if (retry && !RefreshingWithVideo)
                    {
                        // Re-enter the normal player for a fresh authorised tune. Never reuse a saved link.
                        bool independent = IndependentVideo;
                        awaitingSource = independent ? await RecoverIndependentAsync(starts) :
                            await RunPlayerAsync($"const id = {service};\n" + RetuneLive);
                        if (closed || recovery != watch || !inPlayer) return;
                        if (independent && awaitingSource && IndependentVideo) nativeMode = NativeMode.Portal;
                        Health.Write($"retune-request accepted={awaitingSource} attempt={watch.Attempts}");
                    }
                }
                else if (json == "null" && Environment.TickCount64 - watch.Started > 3000)
                {
                    StopMonitoring("portal-player-gone");
                    return;
                }
                await Task.Delay(watch.Attempts > 0 && !watch.Exhausted ? 450 : 900);
            }
        }
        catch (Exception error)
        {
            if (recovery != watch || closed) return;
            StopMonitoring($"monitor-error type={error.GetType().Name}");
            LiveNotice?.Invoke("Playback monitor stopped. Retry this channel.");
        }
    }
}
