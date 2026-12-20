using System.Globalization;
using System.IO;
using System.Net.Http;

namespace SignalTV;

// Live and archive muxers can use different PTS origins and independent HLS
// sequence numbers. Locate a candidate by UTC, then verify the actual video
// before assigning consecutive local sequence numbers to the missing pieces.
internal static class ArchiveBridge
{
    internal static bool Eligible(Channel channel, bool native, bool recording) =>
        native && !recording && !channel.ParentalControl &&
        int.TryParse(channel.ServiceId, out int id) && id > 0;

    internal static bool Candidate(LiveManifest live) =>
        live.Pieces.Length >= 2 && live.Sequence() is long sequence && sequence <= long.MaxValue - 128 &&
        live.FirstUtc() != null && Plain(live);

    internal static bool Plain(LiveManifest m) =>
        m.Pieces.All(p => p.Duration == 6 && p.Url.Scheme == "https") &&
        !m.Lines.Any(l => l.StartsWith("#EXT-X-DISCONTINUITY", StringComparison.Ordinal));

    // UTC is only a hint. The two feeds can be offset by more than one
    // segment. Check a bounded neighbourhood and require a full byte match.
    internal static IEnumerable<int> Candidates(LiveManifest live, LiveManifest archive)
    {
        if (!Candidate(live) || !Plain(archive) || live.FirstUtc() is not double start ||
            archive.FirstUtc() is not double first) yield break;
        double index = (start + 6 * (live.Pieces.Length - 1) - first) / 6;
        if (index < -2.5 || index > archive.Pieces.Length + 1.5) yield break;
        int nearest = (int)Math.Round(index);
        foreach (int i in new[] {nearest, nearest-1, nearest+1, nearest-2, nearest+2})
            if (i >= 0 && i < archive.Pieces.Length) yield return i;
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
    private int archiveCount, archiveEdge;
    private volatile string? recoveryState;
    internal string RecoveryStatus => recoveryState ?? (AllowBridge && Secure && ArchiveBridge.Candidate(latest)
        ? "Checks on interruption" : "Standard reconnect");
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
        int limit = live ? LiveManifest.LiveLimit : LiveManifest.ArchiveLimit;
        var text = await Load(url, token, s => status = s, network, limit);
        if (text != null && LiveManifest.SingleVariant(url, text) is { } child)
        {
            url = child;
            text = await Load(url, token, s => status = s, network, limit);
        }
        Report?.Invoke($"archive-bridge-link live={live} http={status}");
        if (text == null || LiveManifest.Parse(url, text, !live) is not { } list ||
            !ArchiveBridge.Plain(list) || list.FirstUtc() == null) return null;
        return (url, list);
    }

    private async Task<byte[]> ComparisonSegment(LiveManifest.Piece other, int expectedLength, CancellationToken token)
    {
        using var response = await network.GetAsync(other.Url, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode != System.Net.HttpStatusCode.OK)
            throw new HttpRequestException("Overlap segment unavailable.", null, response.StatusCode);
        if (response.Content.Headers.ContentLength is long length && length != expectedLength) return [];
        await response.Content.LoadIntoBufferAsync(16*1024*1024, token);
        return await response.Content.ReadAsByteArrayAsync(token);
    }

    private async Task<int> FindArchiveEdge(LiveManifest list, CancellationToken token)
    {
        var previous = latest.Pieces[^1];
        if (previous.Alignment != null || fetch.Request(previous.Url,previous) is not { } pending) return -1;
        var data = await pending.WaitAsync(token);
        foreach (int n in ArchiveBridge.Candidates(latest, list))
        {
            var candidate = await ComparisonSegment(list.Pieces[n], data.Length, token);
            alignment = TransportClock.Learn(data, candidate);
            if (alignment != null) return n;
        }
        return -1;
    }

    private async Task<bool> MatchesLive(LiveManifest.Piece other, CancellationToken token)
    {
        var previous = latest.Pieces[^1];
        if (previous.Alignment == null || fetch.Request(previous.Url,previous) is not { } pending) return false;
        var data = await pending.WaitAsync(token);
        var candidate = await ComparisonSegment(other, data.Length, token);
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
                recoveryState = "Checking recording…";
                Report?.Invoke("archive-bridge-start http=402");
                var archive = await Link(false, token);
                if (archive == null) return Abandon("no-recording");
                var list = archive.Value.List;
                int n = await FindArchiveEdge(list, token);
                if (n < 0) return Abandon("archive-mismatch");
                archiveEdge = n;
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
                            6*(latest.Pieces.Length-1)) < 0.1 && await MatchesLive(list.Pieces[n],token))
                        {
                            origin = live.Value.Url;
                            playlistStatus = 200;
                            recoveryState = $"Live restored · {archiveCount*6}s covered";
                            Bridging = false;
                            recording = null;
                            Report?.Invoke($"archive-bridge-return matched=true segments={archiveCount} seconds={archiveCount*6}");
                            return Rewrite(ArchiveBridge.Append(latest,list.Pieces.Skip(n+1)));
                        }
                    }
                    Report?.Invoke("archive-bridge-wait reason=live-overlap");
                }
            }
            var text = await Load(recording!,token,null,network,LiveManifest.ArchiveLimit);
            if (text == null || LiveManifest.Parse(recording!,text,true) is not { } more ||
                more.FirstUtc() != recordingStart || !ArchiveBridge.Plain(more)) return Abandon("archive-unavailable");
            // Keep the verified index, even when the two programme clocks
            // disagree. Re-rounding the timestamp can skip or repeat a piece.
            var offset = archiveEdge + archiveCount;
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
        recoveryState = $"Using archive · {archiveCount*6}s";
        Report?.Invoke($"archive-bridge-append count={count} total={archiveCount}");
        return Rewrite(next);
    }

    private byte[]? Abandon(string reason)
    {
        Bridging = false;
        recording = null;
        recoveryState = "Standard reconnect";
        Report?.Invoke("archive-bridge-failed reason=" + reason);
        return null;
    }
}
