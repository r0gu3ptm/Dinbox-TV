namespace SignalTV;

internal sealed record PlaybackInfo(string Player = "", string Transport = "", uint Width = 0,
    uint Height = 0, string Codec = "", TransferSample Transfer = default, double? Rate = null,
    double? Buffer = null, int? Lost = null, bool Moving = false, bool Buffering = false,
    bool Confirmed = false, int Selected = -1, AudioOption[]? Audio = null);

internal sealed partial class DinboxPortal
{
    internal PlaybackInfo CurrentInfo { get; private set; } = new();
    internal string ArchiveRecoveryStatus => nativeVideo?.LiveRelay?.RecoveryStatus ?? "Standard reconnect";
    internal bool PlaylistMissing { get; private set; }
    internal int Reconnects { get; private set; }
    internal string AuthStatus { get; private set; } = "Active";

    private void UpdateInfo(Reading sample, bool moving, bool buffering, bool confirmed)
    {
        if (LivePaused) { CurrentInfo = CurrentInfo with { Moving=false, Buffering=false }; return; }
        if (nativeVideo is { } video)
        {
            var state = video.Sample();
            var stats = video.Inspect();
            CurrentInfo = new("VLC", video.Transport, state.Width, state.Height, video.VideoCodec,
                video.Transfer, stats.Mbps, video.Buffer(state.Time), stats.Lost, moving, buffering,
                confirmed, video.SelectedAudio, video.AudioTracks);
            return;
        }
        if (sample.native && rewind == null) return;
        if (rewind is { } web)
            sample = sample with {audio=web.audio,selected=web.selected,width=web.width,height=web.height,lost=web.lost};
        var audio = new List<AudioOption>();
        foreach (var track in sample.audio ?? [])
        {
            string tag = AudioOption.Tag(track.lang);
            string label = string.IsNullOrWhiteSpace(track.label) || track.label.Contains("://")
                ? $"Track {audio.Count+1}" : track.label;
            audio.Add(new(track.id, label, tag, audio.Count(t => t.Language == tag)));
        }
        CurrentInfo = new(rewind == null ? "WebView" : "WebView2", "HTTPS", sample.width, sample.height, rewind?.codec ?? "",
            browserDownload?.Sample ?? default, null, rewind?.buffer ?? sample.buffer, sample.lost, moving,
            buffering, confirmed, sample.selected, audio.ToArray());
    }

    internal Task<bool> ChooseAudioAsync(AudioOption track)
    {
        if (closed || !inPlayer || currentReplay != null || recovery == null ||
            CurrentInfo.Audio?.Contains(track) != true) return Task.FromResult(false);
        if (nativeVideo != null) return Task.FromResult(nativeVideo.SelectAudio(track.Id));
        if (rewindView != null) return ChooseRewindAudio(rewindView,track.Id);
        return RunPlayerAsync($$"""
            const s = window[Symbol.for('SignalTV.live')], h = app.device?.hls;
            if (!s || s.native || s.id !== {{service}} || activePopup() ||
                display.getCurrentScreenName() !== 'player' || !h?.audioTracks?.[{{track.Id}}]) return false;
            h.audioTrack = {{track.Id}};
            return true;
            """);
    }
}
