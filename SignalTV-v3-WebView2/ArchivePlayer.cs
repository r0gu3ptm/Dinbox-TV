using System.Text.Json;

namespace SignalTV;

internal sealed partial class DinboxPortal
{
    private int archiveRequest;
    private readonly SemaphoreSlim archiveReader = new(1, 1);
    internal event Action<Channel, bool>? ReplayConfirmed;
    private ArchiveEntry? currentReplay;
    internal event Action<Channel, ArchiveEntry>? ReplaySourceChanged;

    // Dinbox supplies a per-channel list. The individual rows can have channel_id = -1.
    // Keep the portal objects in the WebView and return only the guide fields we display.
    internal Task<ArchiveEntry[]?> ArchiveAsync(Channel channel) => ReadArchiveAsync(channel, null);

    private async Task<ArchiveEntry[]?> ReadArchiveAsync(Channel channel, ArchiveEntry? fallbackFor, LiveRecovery? fromLive = null)
    {
        // Dinbox maintains a single programme list. Serialize guide, archive and SD reads.
        int page = generation;
        await archiveReader.WaitAsync();
        try { return page == generation ? await ReadProgrammeListAsync(channel, fallbackFor, fromLive) : null; }
        finally { archiveReader.Release(); }
    }

    private async Task<ArchiveEntry[]?> ReadProgrammeListAsync(Channel channel, ArchiveEntry? fallbackFor, LiveRecovery? fromLive)
    {
        bool ValidContext() => !closed && (fromLive != null ? inPlayer && recovery == fromLive && !RefreshingWithVideo :
            fallbackFor == null ? !inPlayer :
            inPlayer && recovery == null && ReferenceEquals(currentReplay, fallbackFor));
        if (!ValidContext() || channel.ParentalControl || !channels.Contains(channel) ||
            !int.TryParse(channel.ServiceId, out int id) || id <= 0) return null;
        int page = generation, request = ++archiveRequest;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long start = fromLive == null ? now - 7 * 86400 :
            Math.Max(now - 7 * 86400, Math.Min(now - 86400, fallbackFor?.Start ?? now));
        bool started = await RunPlayerAsync($$"""
            const data = app.data;
            if (activePopup() || !data?.requestProgramList) return false;
            const key = Symbol.for('SignalTV.archive');
            const batch = window[key] = {id:{{id}}, request:{{request}}, result:null};
            data.requestProgramList({cid:batch.id, time_from:{{start}}, time_to:{{now}}}, error => {
                if (window[key] !== batch) return;
                batch.result = false;
                if (String(error) !== '0') return;
                const items = data.getProgramList();
                if (!Array.isArray(items)) return;
                batch.result = items.filter(t => t.has_record && t.has_subscription && !t.blocked &&
                    (Number(t.channel_id) === batch.id || Number(t.channel_id) === -1))
                    .map(t => ({Id:Number(t.id), Start:Number(t.begin_time), End:Number(t.end_time),
                        Title:String(t.name || ''), Description:String(t.description || '').slice(0,1500)}));
            });
            return true;
            """);
        if (!started) return null;
        for (int i = 0; i < 50; i++)
        {
            await Task.Delay(200);
            if (!ValidContext() || page != generation || request != archiveRequest) return null;
            var json = await PlayerResultAsync($$"""
                const batch = window[Symbol.for('SignalTV.archive')];
                return batch?.request === {{request}} ? batch.result : false;
                """);
            if (json == "null") continue;
            if (json is null or "false" || json.Length > 8 * 1024 * 1024 || page != generation ||
                request != archiveRequest || !ValidContext()) return null;
            try
            {
                return JsonSerializer.Deserialize<ArchiveEntry[]>(json)?.Where(p => fromLive != null
                    ? p.InProgress(now) || (fallbackFor?.Id == p.Id && p.Available(now))
                    : p.Available(now) || (fallbackFor?.InProgress(now) == true && p.InProgress(now)))
                    .DistinctBy(p => p.Id).OrderByDescending(p => p.Start).ToArray();
            }
            catch (JsonException) { return null; }
        }
        return null;
    }

    private static string ReplayScript(ArchiveEntry item, bool detectMissingDvr) => $$"""
        const batch = window[Symbol.for('SignalTV.archive')];
        if (batch?.id !== id || !Array.isArray(batch.result) ||
            !batch.result.some(t => t.Id === {{item.Id}} && t.Start === {{item.Start}})) return false;
        const program = app.data.getProgramList()?.find(t => Number(t.id) === {{item.Id}} &&
            Number(t.begin_time) === {{item.Start}} && Number(t.end_time) === {{item.End}});
        if (!program?.has_record || !program.has_subscription || program.blocked || screen.getChannel()?.is_parent_control)
            return false;
        window[Symbol.for('SignalTV.live')]?.dispose();
        screen.setProgram(program);
        batch.missingDvr = false;
        const hls = app.device.hls;
        if ({{(detectMissingDvr ? "true" : "false")}} && hls?.on && hls?.off) {
            // Retries of the outgoing HD playlist may arrive after the SD tune.
            // Associate errors only with a manifest loaded for this player selection.
            let manifest = null;
            const path = value => {
                if (!value) return null;
                try {
                    const url = new URL(value, document.baseURI);
                    return url.hostname + url.pathname;
                } catch { return null; }
            };
            const loading = (_, e) => { manifest = path(e.url); };
            const detach = () => {
                hls.off('hlsManifestLoading', loading);
                hls.off('hlsError', onError);
            };
            // React only to explicit DVR failures on this programme's playlist.
            const onError = (_, e) => {
                if (!['levelLoadError', 'manifestLoadError'].includes(e?.details) || e.response?.code !== 400 ||
                    window[Symbol.for('SignalTV.archive')] !== batch ||
                    app.player.getMode() !== app.player.MODE_TVARCHIVE ||
                    Number(screen.getChannel()?.id) !== id || screen.getProgram() !== program) return;
                const xhr = e.networkDetails;
                const failed = path(e.context?.url || e.url || e.response?.url || xhr?.responseURL);
                if (!manifest || !failed || (failed !== manifest &&
                    !failed.startsWith(manifest.slice(0, manifest.lastIndexOf('/') + 1)))) return;
                const message = xhr && (!xhr.responseType || xhr.responseType === 'text')
                    ? xhr.responseText : e.response.text;
                if (typeof message === 'string' &&
                    ['No DVR configured', 'No DVR segments found'].includes(message.trim())) {
                    batch.missingDvr = true;
                    detach();
                }
            };
            hls.on('hlsManifestLoading', loading);
            hls.on('hlsError', onError);
            setTimeout(detach, 17000);
        }
        screen.playProgram(false);
        """;

    private async Task CheckReplayAsync(Channel selected, ArchiveEntry requested, int page, double position = 0)
    {
        bool Active() => !closed && inPlayer && page == generation && recovery == null &&
            ReferenceEquals(currentReplay, requested);
        var id = int.Parse(selected.ServiceId!);
        int programId = requested.Id;
        bool switched = false;
        string failure = "Replay hasn’t started. Return to the guide to try another recording.";
        int remaining = 16;
        while (remaining-- > 0)
        {
            await Task.Delay(1000);
            if (!Active()) return;
            var state = await PlayerResultAsync($$"""
                if (Number(screen.getChannel()?.id) !== {{id}} ||
                    Number(screen.getProgram()?.id) !== {{programId}}) return false;
                const video = app.device.hls?.media || document.querySelector('video');
                if (app.player.getMode() !== app.player.MODE_TVARCHIVE) return 'waiting';
                const missing = window[Symbol.for('SignalTV.archive')]?.missingDvr;
                if (missing) window[failedArchive] = {id:{{programId}}, until:performance.now() + 20000};
                if (activePopup()) return 'waiting';
                // WebView2 can still show buffered frames from the previous recording.
                if (missing) return 'noDvr';
                return video?.videoWidth > 0 && video.currentTime > 0 && video.readyState >= 2 ? 'playing' : 'waiting';
                """);
            if (!Active()) return;
            if (state == "\"playing\"")
            {
                if (position > 0)
                {
                    bool sought = await RunPlayerAsync($$"""
                        if (activePopup() || app.player.getMode() !== app.player.MODE_TVARCHIVE ||
                            Number(screen.getChannel()?.id) !== {{id}} || Number(screen.getProgram()?.id) !== {{programId}})
                            return false;
                        const media = app.device.hls?.media || document.querySelector('video');
                        if (!media || !Number.isFinite(media.duration) || media.duration <= 0) return false;
                        media.currentTime = Math.min({{JsonSerializer.Serialize(position)}}, Math.max(0, media.duration-.5));
                        return true;
                        """);
                    if (!Active()) return;
                    if (!sought) LiveNotice?.Invoke("This recording opened without a seekable timeline.");
                }
                // Live resume should use the HD channel the viewer originally chose.
                ReplayConfirmed?.Invoke(selected, switched);
                VideoStarted?.Invoke(selected.Key);
                return;
            }
            if (state == "\"noDvr\"")
            {
                if (switched)
                {
                    await RunPlayerAsync($$"""
                        if (!activePopup() && app.player.getMode() === app.player.MODE_TVARCHIVE &&
                            Number(screen.getProgram()?.id) === {{programId}}) app.player.stop();
                        return true;
                        """);
                    if (!Active()) return;
                    failure = "Dinbox has no recording for this programme on either feed.";
                    break;
                }
                failure = $"This recording is unavailable on {selected.Name}. No matching SD feed was found.";
                var other = ArchiveEntry.Alternative(selected, channels);
                if (other == null || !int.TryParse(other.ServiceId, out int nextId) || nextId <= 0) break;
                LiveNotice?.Invoke($"HD archive unavailable. Checking {other.Name} for the same programme…");
                var recordings = await ReadArchiveAsync(other, requested);
                if (!Active()) return;
                LiveNotice?.Invoke("");
                failure = recordings == null ? $"Couldn’t check the {other.Name} archive." :
                    $"No matching recording was available on {other.Name}.";
                var match = requested.Match(recordings ?? [], DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                if (match == null || !channels.Contains(selected) || ArchiveEntry.Alternative(selected, channels) != other) break;
                failure = $"Couldn’t start the {other.Name} replay. Try another programme.";
                bool started = await RunPlayerAsync($$"""
                    if (activePopup() || display.getCurrentScreenName() !== 'player' ||
                        app.player.getMode() !== app.player.MODE_TVARCHIVE ||
                        Number(screen.getChannel()?.id) !== {{id}} || Number(screen.getProgram()?.id) !== {{programId}})
                        return false;
                    const id = {{nextId}};
                    if (!screen.resetCategory(id) || Number(screen.getChannel()?.id) !== id) return false;
                    {{ReplayScript(match, true)}}
                    return true;
                    """);
                if (!Active()) return;
                if (!started) break;
                switched = true;
                id = nextId;
                programId = match.Id;
                ReplaySourceChanged?.Invoke(other, match);
                remaining = 16;
                continue;
            }
            if (state != "\"waiting\"") return;
        }
        LiveNotice?.Invoke(failure);
        await Task.Delay(5000);
        if (Active()) LiveNotice?.Invoke("");
    }
}
