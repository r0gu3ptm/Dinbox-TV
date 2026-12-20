using System.Globalization;
using System.IO;
using System.Net.Http;

namespace SignalTV;

// The two Digi 24 HD muxers use different PTS origins and independent HLS
// sequence numbers. Locate a candidate by UTC, then verify the actual video
// before assigning consecutive local sequence numbers to the missing pieces.
internal static class ArchiveBridge
{
    internal static bool Plain(LiveManifest m) =>
        m.Pieces.All(p => p.Duration == 6 && p.Url.Scheme == "https") &&
        !m.Lines.Any(l => l.StartsWith("#EXT-X-DISCONTINUITY", StringComparison.Ordinal));

    internal static int Overlap(LiveManifest from, LiveManifest to)
    {
        if (!Plain(from) || !Plain(to) || from.FirstUtc() is not double start ||
            to.FirstUtc() is not double first) return -1;
        double index = (start + 6 * (from.Pieces.Length - 1) - first) / 6;
        int nearest = (int)Math.Round(index);
        return nearest >= 0 && nearest < to.Pieces.Length && Math.Abs(nearest-index) < 0.5 ? nearest : -1;
    }

    internal static LiveManifest Append(LiveManifest prior, IEnumerable<LiveManifest.Piece> pieces)
    {
        var tail = prior.Pieces.Concat(pieces).ToArray();
        int skip = Math.Max(0, tail.Length - 7);
        var sequence = prior.Sequence()!.Value + skip;
        var utc = prior.FirstUtc()!.Value + 6 * skip;
        List<string> lines = ["#EXTM3U", "#EXT-X-VERSION:3", "#EXT-X-TARGETDURATION:6",
            "#EXT-X-MEDIA-SEQUENCE:" + sequence.ToString(CultureInfo.InvariantCulture),
            "#EXT-X-PROGRAM-DATE-TIME:" + DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(utc*1000)).ToString("O")];
        List<LiveManifest.Piece> result = [];
        for (int i = skip; i < tail.Length; i++)
        {
            lines.Add("#EXTINF:6,");
            result.Add(tail[i] with { Line = lines.Count });
            lines.Add(tail[i].Url.AbsoluteUri);
        }
        return new(lines.ToArray(), result.ToArray());
    }
}

internal sealed partial class LocalHls
{
    internal sealed class LinkRequest(bool live, CancellationToken token)
    {
        internal bool Live => live;
        internal CancellationToken Token => token;
        internal readonly TaskCompletionSource<string?> Response = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal volatile bool AllowBridge = false;
    internal bool PortalOnArchive { get; set; }
    internal volatile bool Bridging;
    private LinkRequest? request;
    internal LinkRequest? TakeRequest() => Interlocked.Exchange(ref request, null);
    internal Action<string>? Report { get; set; }
    private Uri? recording;
    private TransportClock? alignment;
    private double recordingStart;
    internal TimeProvider BridgeClock { get; set; } = TimeProvider.System;
    private long bridgeStart;
    private double nextLive;
    private int archiveCount;
    private bool servingArchive;
    private bool triedBridge;
    private double Elapsed => BridgeClock.GetElapsedTime(bridgeStart).TotalSeconds;

    private async Task<(Uri Url, LiveManifest List)?> Link(bool live, CancellationToken token)
    {
        var pending = new LinkRequest(live, token);
        Interlocked.Exchange(ref request, pending);
        string? source = await pending.Response.Task.WaitAsync(token);
        if (source == null || new LivePlaylist(false).Resolve(source) is not { Scheme: "https" } url ||
            !LiveManifest.Eligible(url)) return null;
        int status = 0;
        var text = await Load(url, token, s => status = s, network);
        if (text != null && LiveManifest.SingleVariant(url, text) is { } child)
        {
            url = child;
            text = await Load(url, token, s => status = s, network);
        }
        Report?.Invoke($"archive-bridge-link live={live} http={status}");
        if (text == null || LiveManifest.Parse(url, text, !live) is not { } list ||
            !ArchiveBridge.Plain(list) || list.FirstUtc() == null) return null;
        return (url, list);
    }

    private async Task<bool> Matches(LiveManifest.Piece other, CancellationToken token)
    {
        var previous = latest.Pieces[^1];
        var expected = fetch.Request(previous.Url, previous);
        if (expected == null) return false;
        var data = await expected.WaitAsync(token);
        using var response = await network.GetAsync(other.Url, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode != System.Net.HttpStatusCode.OK) return false;
        await response.Content.LoadIntoBufferAsync(16*1024*1024, token);
        var candidate = await response.Content.ReadAsByteArrayAsync(token);
        if (previous.Alignment == null)
        {
            alignment = TransportClock.Learn(data, candidate);
            return alignment != null;
        }
        return previous.Alignment.Convert(data) is { } converted && candidate.AsSpan().SequenceEqual(converted);
    }

    private async Task<byte[]?> Bridge(CancellationToken token)
    {
        try
        {
            if (!Bridging)
            {
                triedBridge = true;
                bridgeStart = BridgeClock.GetTimestamp();
                nextLive = 36;
                Bridging = true;
                archiveCount = 0;
                alignment = null;
                Report?.Invoke("archive-bridge-start http=402");
                var archive = await Link(false, token);
                if (archive == null) return Abandon("no-recording");
                var list = archive.Value.List;
                int n = ArchiveBridge.Overlap(latest, list);
                if (n < 0 || !await Matches(list.Pieces[n], token)) return Abandon("archive-mismatch");
                recording = archive.Value.Url;
                recordingStart = list.FirstUtc()!.Value;
                Report?.Invoke("archive-bridge-match edge=archive");
                return Extend(list,n);
            }
            if (Elapsed > 90) return Abandon("timeout");
            if (Elapsed >= nextLive)
            {
                nextLive = Elapsed + 12;
                var live = await Link(true,token);
                if (live != null)
                {
                    var list = live.Value.List;
                    var seq = list.Sequence();
                    var end = latest.Sequence() + latest.Pieces.Length - 1;
                    if (seq != null && end >= seq && end - seq < list.Pieces.Length)
                    {
                        int n = (int)(end - seq)!.Value;
                        if (Math.Abs(list.FirstUtc()!.Value + 6*n - latest.FirstUtc()!.Value -
                            6*(latest.Pieces.Length-1)) < 0.1 && await Matches(list.Pieces[n],token))
                        {
                            origin = live.Value.Url;
                            playlistStatus = 200;
                            Bridging = false;
                            recording = null;
                            Report?.Invoke($"archive-bridge-return matched=true segments={archiveCount} seconds={archiveCount*6}");
                            return Rewrite(ArchiveBridge.Append(latest,list.Pieces.Skip(n+1)));
                        }
                    }
                    Report?.Invoke("archive-bridge-wait reason=live-overlap");
                }
            }
            var text = await Load(recording!,token,null,network);
            if (text == null || LiveManifest.Parse(recording!,text,true) is not { } more ||
                more.FirstUtc() != recordingStart || !ArchiveBridge.Plain(more)) return Abandon("archive-unavailable");
            var offset = (int)Math.Round((latest.FirstUtc()!.Value + 6*(latest.Pieces.Length-1) - recordingStart)/6);
            if (offset < 0 || offset >= more.Pieces.Length) return Abandon("archive-window");
            return Extend(more,offset);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or InvalidDataException)
        { return Abandon(ex.GetType().Name); }
    }

    private byte[] Extend(LiveManifest list, int index)
    {
        // The last DVR entry can describe a segment still being written.
        // Never get ahead of the normal live window.
        var now = BridgeClock.GetUtcNow().ToUnixTimeMilliseconds()/1000d;
        double end = latest.FirstUtc()!.Value + 6*latest.Pieces.Length;
        int count = Math.Min(list.Pieces.Length-index-1, Math.Max(0,(int)Math.Floor((now-end-4)/6)));
        if (count == 0) return Rewrite(latest);
        count = Math.Min(count, 3); // retain the previous four pieces in the sliding window
        var next = ArchiveBridge.Append(latest,list.Pieces.Skip(index+1).Take(count)
            .Select(p => p with { Alignment = alignment }));
        archiveCount += count;
        Report?.Invoke($"archive-bridge-append count={count} total={archiveCount}");
        return Rewrite(next);
    }

    private byte[]? Abandon(string reason)
    {
        Bridging = false;
        recording = null;
        Report?.Invoke("archive-bridge-failed reason=" + reason);
        return null;
    }
}
