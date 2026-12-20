using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace SignalTV;

// Restrict the optimization to a plain, single-rendition live TS feed.
// Encrypted, byte-range, alternate audio, low latency and other playlists
// stay with the original HLS player.
internal sealed record LiveManifest(string[] Lines, LiveManifest.Piece[] Pieces)
{
    internal sealed record Piece(Uri Url, double Duration, int Line, TransportClock? Alignment = null);

    // Map VLC's time within the first playlist to the archive's UTC clock.
    // A programme date on a later segment anchors the earlier ones too.
    internal double? FirstUtc()
    {
        const string tag = "#EXT-X-PROGRAM-DATE-TIME:";
        int index = 0;
        double elapsed = 0;
        for (int i = 0; i < Lines.Length && index < Pieces.Length; i++)
        {
            string line = Lines[i];
            if (line.StartsWith(tag, StringComparison.Ordinal) &&
                DateTimeOffset.TryParse(line[tag.Length..], CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var stamp))
                return stamp.ToUnixTimeMilliseconds() / 1000d - elapsed;
            if (line.StartsWith("#EXT-X-DISCONTINUITY", StringComparison.Ordinal)) return null;
            if (Pieces[index].Line == i) elapsed += Pieces[index++].Duration;
        }
        return null;
    }

    // A new URL is safe to splice only when the sequence numbers AND the
    // programme clock identify the same overlapping transport stream pieces.
    internal long? Sequence()
    {
        const string tag = "#EXT-X-MEDIA-SEQUENCE:";
        var line = Lines.FirstOrDefault(l => l.StartsWith(tag, StringComparison.Ordinal));
        return line != null && long.TryParse(line[tag.Length..], NumberStyles.None,
            CultureInfo.InvariantCulture, out long n) ? n : null;
    }

    internal bool ContinuesWith(LiveManifest next)
    {
        if (Sequence() is not long a || next.Sequence() is not long b ||
            b < a || b - a > Pieces.Length - 2 || FirstUtc() is not double time ||
            next.FirstUtc() is not double start ||
            Lines.Concat(next.Lines).Any(l => l.StartsWith("#EXT-X-DISCONTINUITY", StringComparison.Ordinal)))
            return false;
        int shift = (int)(b - a);
        if (shift + next.Pieces.Length < Pieces.Length ||
            Math.Abs(time + Pieces.Take(shift).Sum(p => p.Duration) - start) > 0.05) return false;
        for (int i = shift; i < Pieces.Length; i++)
        {
            var p = next.Pieces[i-shift];
            if (Pieces[i].Duration != p.Duration || Pieces[i].Url.AbsoluteUri != p.Url.AbsoluteUri) return false;
        }
        return true;
    }

    internal static bool Eligible(Uri url) => url.Scheme is "https" or "http" &&
        url.HostNameType == UriHostNameType.Dns && url.Host.Contains('.') && !url.IsLoopback &&
        url.UserInfo.Length == 0 && url.IsDefaultPort && url.Fragment.Length == 0;

    // A single video rendition with no extra tracks can be handled just like
    // a direct media playlist. Leave all selection and encryption to the player.
    internal static Uri? SingleVariant(Uri origin, string text)
    {
        if (!Eligible(origin) || text.Length > 256 * 1024) return null;
        var lines = text.TrimStart('\uFEFF').Split('\n', StringSplitOptions.TrimEntries);
        if (lines[0] != "#EXTM3U") return null;
        bool pending = false;
        Uri? child = null;
        foreach (var line in lines.Skip(1))
        {
            if (line.Length == 0 || (line.StartsWith('#') && !line.StartsWith("#EXT", StringComparison.Ordinal))) continue;
            if (!pending && (line.StartsWith("#EXT-X-VERSION:", StringComparison.Ordinal) ||
                line == "#EXT-X-INDEPENDENT-SEGMENTS")) continue;
            if (child != null) return null;
            if (!pending)
            {
                if (!line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal) ||
                    !line.Contains("BANDWIDTH=", StringComparison.Ordinal) ||
                    new[] { "AUDIO=", "VIDEO=", "SUBTITLES=", "URI=" }.Any(line.Contains)) return null;
                pending = true;
                continue;
            }
            if (line.StartsWith('#') || !Uri.TryCreate(origin, line, out child) || !Eligible(child) ||
                child.Scheme != origin.Scheme || child.IdnHost != origin.IdnHost || child == origin ||
                !child.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)) return null;
            pending = false;
        }
        return child;
    }

    // Some music programmes have several hours of six-second archive entries.
    // Bound the recording separately. Live refreshes retain the smaller limit.
    internal const int LiveLimit = 256 * 1024, ArchiveLimit = 4 * 1024 * 1024;
    internal static LiveManifest? Parse(Uri origin, string text, bool recording = false)
    {
        if (!Eligible(origin) || text.Length > (recording ? ArchiveLimit : LiveLimit) ||
            recording && text.AsSpan().Count('\n') > 65536) return null;
        var lines = text.TrimStart('\uFEFF').Split('\n', StringSplitOptions.TrimEntries);
        if (lines[0] != "#EXTM3U") return null;
        List<Piece> pieces = [];
        double seconds = 0;
        for (int line = 1; line < lines.Length; ++line)
        {
            var s = lines[line];
            if (s.Length == 0) continue;
            if (s.StartsWith("#EXTINF:", StringComparison.Ordinal))
            {
                if (seconds != 0 || !double.TryParse(s[8..].Split(',')[0], NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out seconds) || !(seconds > 0 && seconds <= 60)) return null;
            }
            else if (s.StartsWith('#'))
            {
                if (s.Contains("URI=", StringComparison.OrdinalIgnoreCase) ||
                    s.StartsWith("#EXT-X-KEY") || s.StartsWith("#EXT-X-MAP") || s.StartsWith("#EXT-X-BYTERANGE") ||
                    s.StartsWith("#EXT-X-PART") || s.StartsWith("#EXT-X-STREAM-INF") || (s.StartsWith("#EXT-X-ENDLIST") && !recording) ||
                    s.StartsWith("#EXT-X-GAP") || s.StartsWith("#EXT-X-SKIP") || s.StartsWith("#EXT-X-DEFINE")) return null;
            }
            else
            {
                if (seconds == 0 || pieces.Count >= (recording ? 14402 : 64) || !Uri.TryCreate(origin, s, out var url) ||
                    !Eligible(url) || origin.Scheme != url.Scheme || origin.IdnHost != url.IdnHost ||
                    !url.AbsolutePath.EndsWith(".ts", StringComparison.OrdinalIgnoreCase)) return null;
                pieces.Add(new(url, seconds, line));
                seconds = 0;
            }
        }
        return seconds == 0 && pieces.Count > 0 ? new(lines, pieces.ToArray()) : null;
    }
}

internal sealed class AdaptiveHls : IDisposable
{
    internal const int PartSize = 128 * 1024;
    private const int MaxBytes = 16 * 1024 * 1024;
    internal static readonly HttpClient Network = new(new SocketsHttpHandler {
        UseCookies = false, AllowAutoRedirect = false, MaxConnectionsPerServer = 32,
        PooledConnectionLifetime = TimeSpan.FromMinutes(3), ConnectTimeout = TimeSpan.FromSeconds(5)
    });
    private readonly HttpClient client;
    private readonly bool browser;
    private readonly CancellationTokenSource lifetime = new();
    // One piece at a time with multiple range workers. Speculation must not
    // multiply the selected connection budget by three.
    private readonly SemaphoreSlim transfer = new(1);
    private readonly object sync = new();
    private LiveManifest.Piece[] list = [];
    private readonly Dictionary<string, Task<byte[]>> cache = new(StringComparer.Ordinal);
    private readonly HashSet<string> speculative = new(StringComparer.Ordinal);
    private string? lastRequest;
    private int workers = 6, peak, parallel, whole, hits, retries, failures, requested, prefetched;
    private long bytes, milliseconds;
    private double lastRate, lastSpeed;
    private string lastSegmentFault = "none";
    internal TransferSample Sample
    {
        get { lock (sync) return new(parallel + whole, lastRate, lastSpeed, failures); }
    }
    private bool noRanges, disposed;

    internal AdaptiveHls(bool browser, HttpClient? client = null)
    {
        this.browser = browser;
        this.client = client ?? Network;
    }
    internal static int Adjust(int count, double duration, double elapsed) =>
        elapsed > duration / 2 ? Math.Min(32, count + 2) :
        elapsed < duration / 6 ? Math.Max(2, count - 1) : count;

    internal string Summary()
    {
        lock (sync)
        {
            return FormattableString.Invariant($"workers={workers} peak={peak} parallel={parallel} whole={whole} requested={requested} prefetched={prefetched} hits={hits} retries={retries} failures={failures} lastSegmentFault={lastSegmentFault} Mbps={bytes * 0.008 / Math.Max(1,milliseconds):F2}");
        }
    }

    internal void Update(LiveManifest manifest)
    {
        lock (sync)
        {
            if (disposed) return;
            list = manifest.Pieces;
            Prefetch();
        }
    }

    internal Task<byte[]>? Request(Uri url, LiveManifest.Piece? previous = null)
    {
        lock (sync)
        {
            if (disposed) return null;
            string key = url.AbsoluteUri;
            var piece = list.FirstOrDefault(p => p.Url.AbsoluteUri == key) ?? previous;
            if (piece == null || piece.Url.AbsoluteUri != key) return null;
            requested++;
            lastRequest = key;
            if (speculative.Remove(key) && cache.TryGetValue(key, out var existing) &&
                !existing.IsFaulted && !existing.IsCanceled) hits++;
            var result = Fetch(piece, false);
            Prefetch();
            return result;
        }
    }

    private void Prefetch()
    {
        if (lastRequest == null) return;
        int index = Array.FindIndex(list, p => p.Url.AbsoluteUri == lastRequest);
        if (index < 0) return;
        var next = list.Skip(index+1).Take(2).ToArray();
        foreach (var old in cache.Keys.ToArray())
        {
            if (old == lastRequest || next.Any(p => p.Url.AbsoluteUri == old)) continue;
            cache.Remove(old);
            speculative.Remove(old);
        }
        foreach (var p in next)
            if (!cache.ContainsKey(p.Url.AbsoluteUri)) _ = Fetch(p, true);
    }

    private Task<byte[]> Fetch(LiveManifest.Piece piece, bool ahead)
    {
        string key = piece.Url.AbsoluteUri;
        if (cache.TryGetValue(key, out var pending) && !pending.IsFaulted && !pending.IsCanceled) return pending;
        if (ahead) { speculative.Add(key); prefetched++; }
        var task = Download(piece, lifetime.Token);
        cache[key] = task;
        _ = task.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        return task;
    }

    private async Task<byte[]> Download(LiveManifest.Piece piece, CancellationToken stop)
    {
        await transfer.WaitAsync(stop).ConfigureAwait(false);
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            int count;
            lock (sync)
            {
                if (!cache.ContainsKey(piece.Url.AbsoluteUri)) throw new OperationCanceledException();
                count = noRanges ? 1 : workers;
            }
            var clock = Stopwatch.StartNew();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            byte[] data;
            int used = 1;
            try
            {
                (data, used) = await ReadPiece(piece.Url, count, limit.Token);
            }
            catch (Exception error) when (count > 1 && !limit.IsCancellationRequested &&
                (error is IOException or InvalidDataException || error is HttpRequestException { StatusCode: null or HttpStatusCode.RequestedRangeNotSatisfiable }))
            {
                // Discard every partial byte before a conventional retry.
                lock (sync) { retries++; noRanges = true; }
                (data, used) = await ReadPiece(piece.Url, 1, limit.Token);
            }
            lock (sync)
            {
                if (used > 1) parallel++; else whole++;
                peak = Math.Max(peak, used);
                workers = noRanges ? 1 : Adjust(workers, piece.Duration, clock.Elapsed.TotalSeconds);
                lastRate = data.Length * 8e-6 / piece.Duration;
                lastSpeed = data.Length * 8e-6 / Math.Max(0.001, clock.Elapsed.TotalSeconds);
                bytes += data.Length;
                milliseconds += clock.ElapsedMilliseconds;
            }
            return data;
        }
        catch (Exception error)
        {
            if (!stop.IsCancellationRequested) lock (sync)
            {
                failures++;
                lastSegmentFault = error switch
                {
                    HttpRequestException { StatusCode: { } status } => $"http-{(int)status}",
                    OperationCanceledException => "timeout",
                    InvalidDataException => "invalid",
                    _ => "transport"
                };
            }
            throw;
        }
        finally { transfer.Release(); }
    }

    private async Task<HttpResponseMessage> Get(Uri url, int from, int to, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (to >= 0) request.Headers.Range = new RangeHeaderValue(from, to);
        var r = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        try
        {
            r.EnsureSuccessStatusCode();
            if (browser && (!r.Headers.TryGetValues("Access-Control-Allow-Origin", out var origins) ||
                !origins.Contains("*"))) throw new InvalidOperationException("Use browser loader");
            return r;
        }
        catch { r.Dispose(); throw; }
    }

    private static async Task ReadPart(HttpResponseMessage response, byte[] data, int start, int end, CancellationToken token)
    {
        var range = response.Content.Headers.ContentRange;
        if (response.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" ||
            range.From != start || range.To != end || range.Length != data.Length ||
            (response.Content.Headers.ContentLength is long n && n != end-start+1))
            throw new InvalidDataException("Invalid segment range");
        using var input = await response.Content.ReadAsStreamAsync(token);
        await input.ReadExactlyAsync(data.AsMemory(start, end - start + 1), token);
    }

    private async Task<(byte[] Data, int Used)> ReadPiece(Uri url, int count, CancellationToken token)
    {
        using var first = await Get(url, 0, count > 1 ? PartSize - 1 : -1, token);
        if (first.StatusCode == HttpStatusCode.OK)
        {
            if (count > 1) lock (sync) noRanges = true;
            if (first.Content.Headers.ContentLength > MaxBytes) throw new InvalidDataException();
            await first.Content.LoadIntoBufferAsync(MaxBytes, token);
            return (await first.Content.ReadAsByteArrayAsync(token), 1);
        }
        if (count == 1 || first.Content.Headers.ContentRange?.Length is not long length || length is <= 0 or > MaxBytes)
            throw new InvalidDataException("Missing segment size");
        var data = new byte[(int)length];
        await ReadPart(first, data, 0, Math.Min(PartSize, data.Length) - 1, token);
        int parts = (data.Length + PartSize - 1) / PartSize;
        int next = 0, pool = Math.Min(count, parts - 1);
        using var ranges = CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task Worker()
        {
            try
            {
                for (int i = Interlocked.Increment(ref next); i < parts; i = Interlocked.Increment(ref next))
                {
                    int start = i * PartSize, end = Math.Min(start + PartSize, data.Length) - 1;
                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            using var r = await Get(url, start, end, ranges.Token);
                            if (first.Headers.ETag is { IsWeak:false } tag && r.Headers.ETag?.Tag != tag.Tag)
                                throw new InvalidDataException("Segment changed");
                            await ReadPart(r, data, start, end, ranges.Token);
                            break;
                        }
                        catch (Exception ex) when (attempt < 2 && !ranges.IsCancellationRequested &&
                            (ex is IOException || ex is HttpRequestException { StatusCode: null or >= HttpStatusCode.InternalServerError }))
                        {
                            lock (sync) retries++;
                            await Task.Delay(150 * (attempt + 1), ranges.Token);
                        }
                    }
                }
            }
            catch { ranges.Cancel(); throw; }
        }
        await Task.WhenAll(Enumerable.Range(0,pool).Select(_ => Worker()));
        return (data, Math.Max(1,pool));
    }

    public void Dispose()
    {
        lock (sync)
        {
            disposed = true;
            cache.Clear();
            speculative.Clear();
            list = [];
        }
        lifetime.Cancel();
    }
}
