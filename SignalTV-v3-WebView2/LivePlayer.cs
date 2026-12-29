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
            id, programme: 0, pending: null, picture: null, lastFrames: 0, sampledStill: false,
            startupError: false,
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
            native: allowNative && !!config && typeof play === 'function',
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
                if (event.fatal && !code && !session.native && !session.lastFrames) session.startupError = true;
                if (Number.isInteger(code) && code >= 400 && code <= 599) session.status = code;
            } else if (event?.type === 'mediaError') session.mediaErrors++;
        }
        if (trackErrors) hls.on('hlsError', onError);
        function playLive(source) {
            if (display.getCurrentScreenName() === 'player' &&
                Number(screen.getChannel()?.id) === id && (session.programme ?
                app.player.getMode() === app.player.MODE_TVARCHIVE && Number(screen.getProgram()?.id) === session.programme :
                app.player.getMode() === app.player.MODE_LIVETV)) {
                if (!source && session.native) return;
                if (source) {
                    session.sources++;
                    session.startupError = false;
                    const target = new URL(source, document.baseURI);
                    const hlsUrl = ['http:', 'https:'].includes(target.protocol) && !target.username &&
                        !target.password && target.pathname.endsWith('.m3u8');
                    if (session.native && session.programme && !hlsUrl) {session.startupError=true;return;}
                    if (session.native && hlsUrl) {
                        session.pending = target.href;
                        if (session.waitForRecording && session.sources === 1)
                            session.settleUntil = performance.now() + 1500;
                        return;
                    }
                    if (session.renewOnly) { session.rejected = true; return; }
                    session.native = false;
                    if (target.protocol === 'http:') {
                        // HTTP fallback is handled only by LivePlaylist in VLC.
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
        const pin = pinPanel(display.getCurrentPopupScreenName());
        if (pin?.getClientRects?.().length && display.getLengthOfPopupHistory?.() === 1 &&
            /parental|pin\s*code|enter\s*pin/i.test(pin.innerText || '')) return {pin:true};
        const channel = Number(screen.getChannel()?.id);
        // The portal can offer an old bookmark when opening the same recording.
        // Load the full timeline so the new, explicit selection remains authoritative.
        if (session.programme && session.native && !session.supplied && (!session.sources || session.pending) && view === 'player' &&
            channel === session.id && Number(screen.getProgram()?.id) === session.programme &&
            display.getCurrentPopupScreenName() === 'popup' && display.getLengthOfPopupHistory?.() === 1) {
            const box = app.popupScreen?.getSelfObject?.();
            const options = box ? Array.from(box.querySelectorAll('li')).filter(e=>e.getClientRects().length) : [];
            if (options.length === 2 &&
                !box.querySelector('input,textarea,[contenteditable=true]') &&
                /^You stopped at the \d{1,3}:\d\d:\d\d\s*Continue watching\s*Start from the beginning$/.test(box.innerText.trim()) &&
                options[0].innerText.trim() === 'Continue watching' &&
                options[1].innerText.trim() === 'Start from the beginning') {
                // The close animation may outlast a fast DVR poll. Never
                // answer twice or hide an unrelated popup.
                if (session.bookmarkAnswered) {
                    if (performance.now() - session.answeredAt < 2000) return {native:true,sources:0};
                    return {prompt:true};
                }
                session.bookmarkAnswered = true;
                session.bookmarkScreen = app.popupScreen;
                session.answeredAt = performance.now();
                options[1].click();
                // As with a reconnect notice, the portal can leave "popup" as
                // the current name after closing an empty, unstacked dialog.
                window[dismissedNotice] = app.popupScreen;
                return {native:true,sources:0};
            }
        }
        // The stack can empty before the bookmark animation clears its text.
        // Wait for the portal to finish closing it without clicking again or
        // using the provisional URL. Other prompts retain their normal checks.
        if (session.bookmarkAnswered && session.bookmarkScreen === app.popupScreen && !session.supplied &&
            view === 'player' && channel === session.id && Number(screen.getProgram()?.id) === session.programme &&
            display.getCurrentPopupScreenName() === 'popup' && display.getLengthOfPopupHistory?.() === 0) {
            const box = app.popupScreen?.getSelfObject?.();
            if (box && !box.querySelector('input,textarea,[contenteditable=true]') &&
                box.innerText.includes('Continue watching') && box.innerText.includes('Start from the beginning')) {
                if (app.popupScreen.popupMessageElement?.textContent?.trim() === '' &&
                    app.popupScreen.popupHeaderElement?.textContent?.trim() === '')
                    window[dismissedNotice] = app.popupScreen;
                else if (performance.now() - session.answeredAt < 2000) return {native:true,sources:0};
            }
        }
        const playing = view === 'player' && channel === session.id && (session.programme ?
            app.player.getMode() === app.player.MODE_TVARCHIVE && Number(screen.getProgram()?.id) === session.programme :
            app.player.getMode() === app.player.MODE_LIVETV);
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
            // A bookmark can produce a provisional link just before Dinbox
            // supplies the full recording. Keep checking for its prompt above.
            if (session.waitForRecording && session.sources === 1 && session.pending &&
                performance.now() < session.settleUntil) return {native:true,sources:0};
            const pending = session.pending;
            if (pending) session.supplied = true;
            session.pending = null;
            return {native:true, pending, notice, sources:session.sources, preparation:session.preparation || 0,
                renewal:!!session.renewOnly, rejected:!!session.rejected};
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
        const h = app.device.hls;
        const audio = Array.from(h?.audioTracks || []).slice(0,64).map((t,i)=>({
            id:i, label:String(t.name||'').slice(0,64), lang:String(t.lang||'').slice(0,16)
        }));
        return { frames, advancing, buffer, notice, sources:session.sources,
            width:v.videoWidth, height:v.videoHeight, lost:q.droppedVideoFrames,
            selected:h?.audioTrack ?? -1, audio,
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
        bool expired = false, bool pin = false, bool renewal = false, bool rejected = false,
        uint width = 0, uint height = 0, int? lost = null,
        int selected = -1, WebAudio[]? audio = null, int preparation = 0);
    private sealed record WebAudio(int id, string label, string lang);

    // Report a moving picture or a decoded, deliberately paused recording.
    private const string NativeReady = """
        const live = window[Symbol.for('SignalTV.live')];
        if (!live?.native || live.id !== id || live.sources !== sourceNumber ||
            activePopup() || display.getCurrentScreenName() !== 'player' ||
            Number(screen.getChannel()?.id) !== live.id ||
            (live.programme ? app.player.getMode() !== app.player.MODE_TVARCHIVE ||
                Number(screen.getProgram()?.id) !== live.programme : app.player.getMode() !== app.player.MODE_LIVETV) ||
            typeof app.device.onStreamInfoReady !== 'function') return false;
        if (live.readySource !== sourceNumber) {
            app.device.onStreamInfoReady();
            live.readySource = sourceNumber;
        }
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
        session.renewOnly = false;
        session.rejected = false;
        if (browserRetry) {
            session.native = false;
            session.pending = null;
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
        if (closed || !inPlayer || currentReplay != null || recovery == null || service.ToString() != key || previousPosition <= 0 ||
            IndependentSample() is not { State: 2 or 3 or 4, Width: > 0, Time: > 0 } info) return false;
        recovery.Links.Cancel();
        DiscardPause("refresh");
        nativeMode = NativeMode.Refreshing;
        AuthStatus = "Refreshing in background";
        refreshPosition = info.Time;
        refreshStarted = Environment.TickCount64;
        refreshPage = generation;
        Health.Write($"background-refresh-start decoder=kept timeMs={info.Time}");
        return true;
    }

    internal void FinishNativeRefresh()
    {
        if (!RefreshingWithVideo || IndependentSample() is not { } info) return;
        nativeMode = NativeMode.Independent;
        recovery?.Links.Arm(Environment.TickCount64);
        AuthStatus = $"Renewed at {DateTime.Now:HH:mm:ss} · decoder kept";
        Health.Write($"background-refresh-complete decoder=kept state={info.State} timeMs={info.Time} " +
            $"advancedMs={info.Time - refreshPosition} elapsedMs={Environment.TickCount64 - refreshStarted}");
    }

    // Re-enter through the normal authorized player after a background login.
    private Task<bool> RecoverIndependentAsync(int starts, bool renewal = false) => RunPlayerAsync($$"""
        const id = {{service}}, renewOnly = {{(renewal ? "true" : "false")}};
        if (renewOnly && (app.player.isActive() || !app.device.hls?.config ||
            typeof app.device.play !== 'function')) return false;
        if (display.getCurrentScreenName() !== 'main' || activePopup() ||
            !screen.resetCategory(id) || Number(screen.getChannel()?.id) !== id) return false;
        display.showScreen('player', true);
        if (activePopup()) return false;
        const allowNative = true;
        {{ConfigureLive}}
        session.sources = {{starts}};
        session.renewOnly = renewOnly;
        screen.playChannel(false);
        return true;
        """);
    private readonly Image frozenPicture = new() { IsHitTestVisible = false };
    private LiveRecovery? recovery;
    private long previousPosition;
    private int service;
    internal event Action<string>? LiveNotice;
    internal event Action? ToggleNativeFullscreen;

    private void StartMonitoring(int id, bool allowNative, bool allowHttp, Channel channel, TuneReason reason,
        ArchiveEntry? programme = null, int rewindBy = 0)
    {
        StopMonitoring("retuned");
        Health.Begin(channel, reason, allowHttp);
        CurrentInfo = new();
        PlaylistMissing = false;
        AuthStatus = reason == TuneReason.AuthorizationResume ? "Renewed · stream reopened" : "Active";
        if (reason is not (TuneReason.AutomaticQuality or TuneReason.QualityRollback or TuneReason.QualitySelection))
            Reconnects = 0;
        adaptive = DownloadChoice.Enabled;
        StartOverItem = programme;
        backSeconds = rewindBy;
        tryRewind = programme != null || WebRewind && allowNative && !channel.Name.Contains("4K",StringComparison.OrdinalIgnoreCase) &&
            !channel.Name.Contains("UHD",StringComparison.OrdinalIgnoreCase);
        service = id;
        previousPosition = 0;
        recovery = new LiveRecovery(Environment.TickCount64);
        _ = WatchLiveAsync(recovery, allowNative ? new LivePlaylist(allowHttp) : null,
            !allowNative && channel.Name == "E! HD",
            ArchiveBridge.Eligible(channel, allowNative, programme != null),
            programme == null && !channel.ParentalControl &&
            channel.Name.Trim().Equals("Digi 24 HD", StringComparison.OrdinalIgnoreCase));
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
        resumeStartup = null;
        DiscardPause("stopped");
        PausedPoint = null;
        heldLive = null;
        StartOverItem = null;
        LiveNotice?.Invoke("");
        ReleaseNative();
    }

    private void ReleaseNative()
    {
        CloseRewind();
        frozenPicture.Source = null;
        viewport.Children.Remove(frozenPicture);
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
            nativeVideo.SetVolume(outputVolume);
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

    // Retry once in the existing live view if the portal supplied no source.
    // Never stop the player or retry through a prompt or an explicit refusal.
    private const string RetryLink = """
        const live = window[Symbol.for('SignalTV.live')];
        if (!live?.native || !live.renewOnly || live.id !== id || live.programme ||
            live.pending || live.supplied || live.rejected || live.sources !== sourceNumber ||
            display.getCurrentScreenName() !== 'player' || activePopup() ||
            Number(screen.getChannel()?.id) !== id || app.player.getMode() !== app.player.MODE_LIVETV)
            return false;
        screen.playChannel(false);
        return true;
        """;

    private async Task RenewLinkAsync(LiveRecovery watch, LocalHls relay, string source)
    {
        string result;
        try { result = await relay.RenewAsync(source); }
        catch (Exception error) { result = "failed-" + error.GetType().Name; }
        if (!closed && recovery == watch && nativeVideo?.LiveRelay == relay)
            Health.Write($"stream-renewal-result result={result} decoder=kept timeMs={previousPosition}");
    }

    private async Task WatchLiveAsync(LiveRecovery watch, LivePlaylist? playlist, bool missingNativeHd, bool allowRecovery, bool renewLive)
    {
        try
        {
            bool confirmed = false;
            long pinStarted = 0;
            int missingPlaylists = 0;
            int starts = 0, acknowledged = 0;
            bool awaitingSource = false, atMenu = false;
            long nextProgress = watch.Started + 60000;
            LocalHls? renewing = null;
            long renewalDeadline = 0;
            await Task.Delay(350);
            while (!closed && recovery == watch && inPlayer)
            {
                if (allowRecovery && confirmed && nativeVideo?.LiveRelay is { Secure:true } activeRelay)
                {
                    activeRelay.Report ??= Health.Write;
                    activeRelay.AllowBridge = !RefreshingWithVideo && !LivePaused && !awaitingSource &&
                        renewing == null && watch.Attempts == 0 && !watch.Exhausted;
                    if (activeRelay.TakeRequest() is { } link)
                    {
                        await SupplyBridgeAsync(link,watch,activeRelay,starts);
                        if (closed || recovery != watch || !inPlayer) return;
                    }
                }
                var json = nativeMode == NativeMode.Portal ? await PlayerResultAsync(ReadLive) : null;
                if (closed || recovery != watch || !inPlayer) return;
                // Discard a late response from the pre-refresh document.
                var reading = nativeMode != NativeMode.Portal ? new Reading(true, sources: starts) :
                    json is null or "null" or "false" ? null : JsonSerializer.Deserialize<Reading>(json);
                // The portal can briefly have no screen during a request. Keep
                // sampling VLC, but never suppress an interactive portal prompt.
                if (renewing != null && (reading == null || reading is
                    { pending: null, prompt: false, pin: false, unsupported: false, expired: false }))
                {
                    if (nativeMode != NativeMode.Portal || Environment.TickCount64 >= renewalDeadline)
                    {
                        string reason = nativeMode != NativeMode.Portal ? "session-changed" :
                            reading == null ? "no-screen" : reading.menu ? "menu" :
                            reading.rejected ? "non-hls" : reading.notice ? "network" : "player-waiting";
                        Health.Write($"stream-renewal-result result=no-link reason={reason} attempt={watch.Links.Attempts} decoder=kept");
                        if (reading?.rejected == true) watch.Links.Cancel();
                        renewing = null;
                        if (nativeMode == NativeMode.Portal && (reading == null || reading.menu))
                            nativeMode = NativeMode.Independent;
                    }
                    reading = new Reading(true, sources: starts);
                }
                if (reading is { expired: true })
                {
                    await Task.Delay(350);
                    continue;
                }
                if (reading is { } sample)
                {
                    if (sample.pin)
                    {
                        if (pinStarted == 0) pinStarted = Environment.TickCount64;
                        await Task.Delay(350);
                        continue;
                    }
                    if (pinStarted > 0)
                    {
                        watch.DelayForPrompt(Environment.TickCount64 - pinStarted);
                        pinStarted = 0;
                    }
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
                        string trigger = renewing != null || sample.renewal ? "renewal" : awaitingSource ? "after-retune" : starts == 0 ? "initial" : "portal";
                        Health.Write($"source-received trigger={trigger} player={(sample.native ? (tryRewind ? "WebView2-Rewind" : "VLC") : "WebView")} starts={sample.sources}");
                        awaitingSource = false;
                        starts = sample.sources;
                    }
                    bool waitingForFirstPicture = false;
                    long position = sample.frames;
                    if (playlist != null && sample.native)
                    {
                        if (sample.pending != null)
                        {
                            // A portal retry may arrive while VLC is playing smoothly.
                            // Only replace a working decoder after a real interruption.
                            var current = IndependentSample();
                            bool duplicateSource = LivePaused || current is { } infoNow &&
                                watch.KeepNativeDecoder(Environment.TickCount64, infoNow.State,
                                    infoNow.Width > 0 && infoNow.Time > previousPosition);
                            if (LivePaused && sample.preparation != 0)
                            {
                                renewing = null;
                                WarmPause(sample.preparation, sample.pending);
                            }
                            else if (renewing != null || sample.renewal)
                            {
                                // A late renewal is still a candidate, never a decoder restart.
                                watch.Links.Cancel();
                                if (nativeVideo?.LiveRelay is { Secure: true } active &&
                                    (renewing == null || active == renewing) && !LivePaused && renewLive)
                                    _ = RenewLinkAsync(watch, active, sample.pending);
                                else Health.Write("stream-renewal-result result=cancelled");
                                renewing = null;
                            }
                            else if (nativeVideo?.LiveRelay is { PortalOnArchive:true })
                                Health.Write("archive-bridge-duplicate decoder=kept");
                            else if (duplicateSource) Health.Write("duplicate-source-skipped decoder=kept");
                            else
                            {
                                bool opened = await StartIndependentAsync(sample.pending, playlist);
                                if (closed || recovery != watch || !inPlayer) return;
                                missingPlaylists = nativeVideo?.ManifestStatus == 404 ? missingPlaylists + 1 : 0;
                                if (!opened)
                                {
                                    Health.Write("decoder-open-failed player=VLC");
                                    failed = true;
                                }
                            }
                        }
                        if (rewindView is { } player)
                        {
                            await PollRewind(player);
                            if (closed || recovery != watch || !inPlayer) return;
                        }
                        if (IndependentSample() is { } info)
                        {
                            state = info.State;
                            width = info.Width;
                            height = info.Height;
                            position = info.Width > 0 ? info.Time : 0;
                            paused = info.State == 4;
                            failed |= info.State is 5 or 6 or 7;
                            waitingForFirstPicture = info.Width == 0 && previousPosition <= 0;
                        }
                    }
                    if (LivePaused) { paused = true; failed = false; }
                    bool firstPicture = !confirmed && !failed && !paused && position > previousPosition && previousPosition > 0;
                    if (firstPicture)
                    {
                        resumeStartup = null;
                        confirmed = true;
                        VideoStarted?.Invoke(service.ToString());
                    }
                    // A WebView decoder reset or a backgrounded window can
                    // zero its frame counter while the media clock keeps going.
                    failed |= sample.native && previousPosition > 0 && position <= 0 && !paused;
                    bool moving = (sample.advancing || position > previousPosition || (rewind != null && position > 0 && position < previousPosition)) && !failed && !paused;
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
                            ? $"player={(rewind != null ? "WebView2-Rewind" : "VLC")} state={state} size={width}x{height} timeMs={position}"
                            : $"player=WebView frames={position} buffer={sample.buffer}s networkErrors={sample.network} mediaErrors={sample.media} http={sample.status} videoError={sample.videoError} ended={sample.ended} startupError={sample.startupError}";
                        Health.Write($"{action} {metrics} starts={starts} attempt={watch.Attempts}");
                    }
                    if (retry && confirmed) Reconnects++;
                    UpdateInfo(sample, moving, watch.HoldPicture, confirmed);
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
                    bool browserRetry = false;
                    if (retry && StartOverItem != null)
                    {
                        Health.Write($"start-over-ended http={rewind?.status ?? 0} confirmed={confirmed}");
                        if (!confirmed && !IndependentVideo && !RefreshingWithVideo)
                        {
                            if (resumeStartup == watch && rewind?.status is 401 or 403 or 410)
                            {
                                if (await RefreshResumeAsync(watch) || recovery != watch) return;
                            }
                            await TryPortalRecordingAsync(watch);
                            return;
                        }
                        LiveNotice?.Invoke("Programme playback stopped. Select Go live to resume the broadcast.");
                        return;
                    }
                    if (retry && !confirmed && missingPlaylists >= 2 && nativeVideo != null)
                    {
                        PlaylistMissing = true;
                        StopMonitoring("repeated-playlist-404");
                        CurrentInfo = new();
                        LiveNotice?.Invoke("Dinbox returned HTTP 404 twice. This channel is unavailable. Try again later or choose another channel.");
                        return;
                    }
                    if (retry && rewindView != null)
                    {
                        tryRewind = false;
                        Health.Write($"rewind-fallback reason=PlaybackFailure http={rewind?.status ?? 0} player=VLC");
                    }
                    else if (retry && nativeVideo?.DownloadSummary != null)
                    {
                        // An upstream TLS success followed by a local delivery
                        // problem must not trigger an HTTP downgrade.
                        adaptive = false;
                        Health.Write("adaptive-bypass reason=RetryDirect");
                    }
                    else if (retry && !confirmed && sample.native && playlist is { SecureOnly: true })
                    {
                        // A secure stream may require the portal's browser playback
                        // stack. Fall back once on startup, never during a refresh.
                        browserRetry = true;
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
                    if (sample.native) UpdateNativePicture(LivePaused || watch.HoldPicture, moving);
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
                    if (renewLive && confirmed && moving && !retry && !watch.HoldPicture &&
                        !RefreshingWithVideo && renewing == null && !awaitingSource &&
                        StartOverItem == null && currentReplay == null &&
                        nativeVideo?.LiveRelay is { Secure: true, Bridging: false } relay && watch.Links.Take(now))
                    {
                        int page = generation;
                        bool independent = IndependentVideo;
                        bool requested = independent ? await RecoverIndependentAsync(starts, renewal: true) :
                            await RunPlayerAsync($"const id = {service}, sourceNumber = {starts};\n" + RetryLink);
                        if (closed || recovery != watch || !inPlayer) return;
                        if (requested && page == generation && !RefreshingWithVideo && nativeVideo?.LiveRelay == relay)
                        {
                            renewing = relay;
                            renewalDeadline = Environment.TickCount64 + LinkRenewal.ResponseMs;
                            nativeMode = NativeMode.Portal;
                            Health.Write($"stream-renewal-request trigger=authorization attempt={watch.Links.Attempts} decoder=kept timeMs={position}");
                        }
                        else Health.Write($"stream-renewal-result result=unavailable attempt={watch.Links.Attempts} decoder=kept");
                    }
                    if (retry && !RefreshingWithVideo)
                    {
                        watch.Links.Cancel();
                        renewing = null;
                        // Re-enter the normal player for a fresh authorised tune. Never reuse a saved link.
                        bool independent = IndependentVideo;
                        awaitingSource = independent ? await RecoverIndependentAsync(starts) :
                            nativeVideo?.LiveRelay is { PortalOnArchive:true } ? await ReturnFromBridgeAsync(starts, false) :
                            await RunPlayerAsync($"const id = {service}, browserRetry = {(browserRetry ? "true" : "false")};\n" + RetuneLive);
                        if (closed || recovery != watch || !inPlayer) return;
                        if (awaitingSource && nativeVideo?.LiveRelay is { } activeAfterRetry)
                            activeAfterRetry.PortalOnArchive = false;
                        if (browserRetry && awaitingSource && !independent)
                        {
                            Health.Write("browser-fallback reason=NativeStartupFailed");
                            ReleaseNative();
                            previousPosition = 0;
                            adaptive = DownloadChoice.Enabled;
                        }
                        if (independent && awaitingSource && IndependentVideo) nativeMode = NativeMode.Portal;
                        Health.Write($"retune-request accepted={awaitingSource} attempt={watch.Attempts}");
                    }
                }
                else if (json == "null" && !LivePaused && Environment.TickCount64 - watch.Started > 3000)
                {
                    StopMonitoring("portal-player-gone");
                    return;
                }
                await Task.Delay(pausePreparation is { View: null } ? 150 :
                    watch.Attempts > 0 && !watch.Exhausted ? 450 : 900);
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
