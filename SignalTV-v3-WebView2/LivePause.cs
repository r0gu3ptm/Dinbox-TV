namespace SignalTV;

internal sealed partial class DinboxPortal
{
    internal sealed record ProgrammePoint(string Channel, LiveRecovery Watch, ArchiveEntry Item, double Timestamp);
    internal static double UtcSeconds => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000d;
    internal event Action? PauseRequested, TimelineRequested;
    internal ProgrammePoint? PausedPoint { get; private set; }
    internal bool LivePaused => PausedPoint != null;
    internal string? PauseError { get; private set; }
    private (long Time,int State,uint Width,uint Height)? heldLive;

    internal async Task<ProgrammePoint?> LiveProgrammeAsync(Channel station, bool pause)
    {
        PauseError = null;
        ProgrammePoint? Failed(string reason, string message)
        {
            Health.Write($"live-pause-failed reason={reason}");
            PauseError = message;
            return null;
        }
        if (!inPlayer || closed || recovery is not { } watch || station.ParentalControl ||
            station.Key != service.ToString() || StartOverItem != null || currentReplay != null ||
            RefreshingWithVideo || !channels.Contains(station)) return null;
        if (PausedPoint != null) return PausedPoint;
        int page = generation;
        var entries = await ReadArchiveAsync(station, null, watch);
        double now = UtcSeconds;
        if (page != generation || watch != recovery || closed || !inPlayer || RefreshingWithVideo ||
            ArchiveEntry.Current(entries ?? [], (long)now) is not { } item) return null;
        if (!pause) return new(station.Key, watch, item, now);

        // Only freeze after Dinbox confirms a subscribed recording. Releasing VLC
        // prevents a long pause from accumulating live segments in the background.
        // VLC can report Playing before its first picture and clock are ready.
        for (int i = 0; i < 30 && IndependentSample() is not { State: 3, Width: > 0, Time: > 0 }; i++)
        {
            await Task.Delay(100);
            if (page != generation || watch != recovery || closed || !inPlayer || RefreshingWithVideo) return null;
        }
        if (IndependentSample() is not { State: 3, Width: > 0, Time: > 0 } info)
            return Failed("player-not-ready", "The video isn’t ready to pause yet. Try again once it’s playing.");
        now = UtcSeconds;
        if (!item.InProgress((long)now)) return Failed("programme-changed", "The programme just changed. Try Pause again.");
        double? stamp;
        if (nativeVideo is { } video)
        {
            stamp = video.ProgrammeTime(info.Time);
            if (video.Snapshot() is { } picture) frozenPicture.Source = picture;
            if (frozenPicture.Source == null)
                return Failed("frame-capture", "Couldn’t freeze the video frame. Live TV is still playing. Try Pause again.");
            UpdateNativePicture(true, false);
            video.Stop();
        }
        else if (rewindView is { } view)
        {
            try
            {
                var result = await view.CoreWebView2.ExecuteScriptAsync("freezeLive()");
                if (view != rewindView || watch != recovery || result == "null" || closed || !inPlayer) return null;
                stamp = double.TryParse(result,System.Globalization.CultureInfo.InvariantCulture,out var date) && date > 0 ? date : null;
            }
            catch (Exception) { return null; }
        }
        else return null;

        // When a feed omits its programme timestamp the clock is approximate.
        var stamped = stamp is double t && double.IsFinite(t) && t <= now + 1 && t >= now - 180;
        double point = stamped ? Math.Min(now, stamp!.Value) : now - Math.Clamp(CurrentInfo.Buffer ?? 0, 0, 60);
        point = Math.Clamp(point, item.Start, item.End - 0.001);
        heldLive = (info.Time,4,info.Width,info.Height);
        PausedPoint = new(station.Key,watch,item,point);
        Health.Write($"live-paused fromStart={point-item.Start:F1} timestamp={(stamped ? "stream" : "estimated")}");
        _ = PreparePauseAsync(PausedPoint);
        return PausedPoint;
    }
}
