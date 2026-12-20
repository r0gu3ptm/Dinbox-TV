using System.Text.Json;

namespace SignalTV;

internal sealed partial class DinboxPortal
{
    // Called by the existing watch loop. It remains the only consumer of
    // pending portal links. Closing the player or changing tune cancels the
    // request, including while the guide or a link is outstanding.
    private async Task SupplyBridgeAsync(LocalHls.LinkRequest request, LiveRecovery watch, LocalHls relay, int starts)
    {
        int page = generation;
        bool Valid() => !closed && inPlayer && recovery == watch && generation == page &&
            !LivePaused && !RefreshingWithVideo && nativeVideo?.LiveRelay == relay &&
            !request.Token.IsCancellationRequested && StartOverItem == null && currentReplay == null;
        try
        {
            if (!Valid() || channels.FirstOrDefault(c => c.Key == service.ToString() && !c.ParentalControl) is not { } channel)
                return;
            watch.Links.Cancel();
            if (!request.Live)
            {
                var items = await ReadArchiveAsync(channel, null, watch);
                if (!Valid() || ArchiveEntry.Current(items ?? [], (long)UtcSeconds) is not { } item ||
                    !await RequestRecordingAsync(item)) return;
            }
            else if (!(IndependentVideo ? await RecoverIndependentAsync(starts, true) :
                await ReturnFromBridgeAsync(starts))) return;
            if (!Valid()) return;
            relay.PortalOnArchive = !request.Live;
            nativeMode = NativeMode.Portal;
            string? candidate = null;
            int settle = 0;
            for (int i = 0; i < 30; i++)
            {
                await Task.Delay(250, request.Token);
                if (!Valid()) return;
                var json = await PlayerResultAsync(ReadLive);
                if (!Valid() || json is null or "null" or "false" ||
                    JsonSerializer.Deserialize<Reading>(json) is not
                    { native:true, pin:false, prompt:false, expired:false, rejected:false, failed:false } reading) return;
                // A bookmark can issue a provisional resume URL immediately
                // before the chosen full-programme source replaces it.
                if (reading.pending != null)
                {
                    candidate = reading.pending;
                    settle = request.Live || reading.sources > 1 ? 0 : 4;
                }
                if (candidate == null || settle-- > 0) continue;
                request.Response.TrySetResult(candidate);
                Health.Write($"archive-bridge-source live={request.Live} sources={reading.sources} decoder=kept timeMs={previousPosition}");
                return;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or JsonException)
        { if (Valid()) Health.Write($"archive-bridge-portal-error type={ex.GetType().Name}"); }
        finally { request.Response.TrySetResult(null); }
    }

    private Task<bool> ReturnFromBridgeAsync(int starts, bool renewal = true) => RunPlayerAsync($$"""
        const id = {{service}};
        const old = window[Symbol.for('SignalTV.live')];
        if (activePopup() || !old?.native || old.id !== id || display.getCurrentScreenName() !== 'player' ||
            Number(screen.getChannel()?.id)!==id || screen.getChannel()?.is_parent_control) return false;
        if (app.player.isActive()) app.player.stop();
        if (activePopup() || !screen.resetCategory(id) || Number(screen.getChannel()?.id)!==id ||
            screen.getChannel()?.is_parent_control || activePopup()) return false;
        const allowNative = true;
        {{ConfigureLive}}
        session.sources = {{starts}};
        session.renewOnly = {{(renewal ? "true" : "false")}};
        screen.playChannel(false);
        return true;
        """);
}
