using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;

namespace SignalTV;

// VLC owns HLS playback and timing. It sees only random, tune-local paths.
// No upstream URL, credentials, query, or request headers come from a caller.
internal sealed partial class LocalHls : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim manifestLock = new(1);
    private readonly AdaptiveHls fetch;
    private readonly HttpClient network;
    private int playlistErrors, playlistStatus = 200;
    private string lastFault = "none";
    private long advancedAt = Environment.TickCount64;
    private LiveManifest latest;
    private Uri origin;
    internal bool Secure => origin.Scheme == "https";
    private int switches;
    private readonly string root = "/" + Guid.NewGuid().ToString("N") + "/";
    private readonly Dictionary<string, LiveManifest.Piece> routes = new();
    private long nextId;
    private readonly HashSet<string> served = [];
    private double secondsServed, firstDuration;
    private double? clockOrigin;
    internal TransferSample Sample => fetch.Sample;
    internal double? Buffer(long position)
    {
        lock (routes)
        {
            if (position <= 0 || firstDuration <= 0) return null;
            // VLC may start one or more segments into the first live window.
            double seconds = position / 1000d;
            clockOrigin ??= Math.Floor(seconds / firstDuration) * firstDuration;
            return Math.Clamp(secondsServed - (seconds - clockOrigin.Value), 0, Math.Min(secondsServed, 90));
        }
    }
    private byte[]? initial;
    internal double? FirstUtc { get; }
    internal Uri Address { get; }
    internal string Summary => fetch.Summary() +
        $" playlistHttp={playlistStatus} playlistErrors={playlistErrors} lastPlaylistFault={lastFault}" +
        $" playlistSwitches={switches} unchangedMs={Environment.TickCount64 - Interlocked.Read(ref advancedAt)}";

    private LocalHls(Uri upstream, LiveManifest first, HttpClient client)
    {
        network = client;
        fetch = new(false, client);
        latest = first;
        origin = upstream;
        FirstUtc = first.FirstUtc();
        initial = Rewrite(first);
        listener.Start(8);
        Address = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}{root}index.m3u8");
        _ = Task.Run(Listen);
    }

    internal static async Task<LocalHls?> OpenAsync(Uri url, CancellationToken token, Action<int>? report = null,
        HttpClient? client = null)
    {
        client ??= AdaptiveHls.Network;
        if (!LiveManifest.Eligible(url)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var text = await Load(url, timeout.Token, report, client).ConfigureAwait(false);
            if (text == null) return null;
            // Resolve at most one same-origin hop under the original time budget.
            // Normal VLC polls refresh only the child media playlist.
            if (LiveManifest.SingleVariant(url, text) is { } child)
            {
                url = child;
                text = await Load(url, timeout.Token, report, client).ConfigureAwait(false);
                if (text == null) return null;
            }
            var first = LiveManifest.Parse(url, text);
            token.ThrowIfCancellationRequested();
            return first == null ? null : new LocalHls(url, first, client);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException
            or SocketException or InvalidDataException) { return null; }
    }

    private static async Task<string?> Load(Uri url, CancellationToken token, Action<int>? report, HttpClient client)
    {
        using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        report?.Invoke((int)resp.StatusCode);
        if (resp.StatusCode != HttpStatusCode.OK || resp.Content.Headers.ContentLength > 262144) return null;
        await resp.Content.LoadIntoBufferAsync(262144, token);
        return Encoding.UTF8.GetString(await resp.Content.ReadAsByteArrayAsync(token));
    }

    // Validate outside the VLC polling lock. The portal is the only source of
    // replacement links. Never copy a query string onto an existing URL.
    internal async Task<string> RenewAsync(string source)
    {
        var previous = origin;
        if (!Secure || new LivePlaylist(false).Resolve(source) is not { } url ||
            !LiveManifest.Eligible(url) || url.IdnHost != previous.IdnHost) return "ineligible";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        var token = timeout.Token;
        int status = 0;
        try
        {
            var text = await Load(url, token, code => status = code, network).ConfigureAwait(false);
            if (text != null && LiveManifest.SingleVariant(url, text) is { } child)
            {
                url = child;
                text = await Load(url, token, code => status = code, network).ConfigureAwait(false);
            }
            if (text == null) return $"unavailable http={status}";
            if (url.AbsolutePath != previous.AbsolutePath) return "different-path";
            if (url.AbsoluteUri == previous.AbsoluteUri) return "unchanged";
            if (LiveManifest.Parse(url, text) is not { } candidate) return "invalid";
            await manifestLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                if (origin != previous || initial != null) return "superseded";
                if (!latest.ContinuesWith(candidate)) return "unmatched";
                // All overlapping URLs are identical. Leave the cached pieces,
                // VLC's local address and the original archive time anchor intact.
                origin = url;
                switches++;
                return "switched";
            }
            finally { manifestLock.Release(); }
        }
        catch (OperationCanceledException) { return stop.IsCancellationRequested ? "cancelled" : "timeout"; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidDataException)
        { return "transport-error"; }
    }

    private byte[] Rewrite(LiveManifest manifest)
    {
        var lines = (string[])manifest.Lines.Clone();
        lock (routes)
        {
            foreach (var piece in manifest.Pieces)
            {
                var path = routes.FirstOrDefault(r => r.Value.Url.AbsoluteUri == piece.Url.AbsoluteUri).Key;
                if (path == null)
                {
                    path = root + (++nextId) + ".ts";
                    routes[path] = piece;
                }
                lines[piece.Line] = path;
            }
            if (routes.Count > 128)
                foreach (var path in routes.Keys.Where(k => !lines.Contains(k)).ToArray())
                {
                    routes.Remove(path);
                    served.Remove(path);
                }
        }
        if (latest.Pieces[^1].Url != manifest.Pieces[^1].Url)
            Interlocked.Exchange(ref advancedAt, Environment.TickCount64);
        latest = manifest;
        fetch.Update(manifest);
        return Encoding.UTF8.GetBytes(string.Join('\n',lines) + "\n");
    }

    private async Task<byte[]?> Manifest(CancellationToken token)
    {
        await manifestLock.WaitAsync(token);
        try
        {
            if (initial != null) { var first = initial; initial = null; return first; }
            if (Bridging) return await Bridge(token);
            // Retry one transient failure within the existing request deadline.
            // Do not repeat denied requests or treat an end marker as a live playlist.
            for (int attempt = 0; ; attempt++)
            {
                playlistStatus = 0;
                try
                {
                    var text = await Load(origin, token, code => playlistStatus = code, network);
                    if (text != null && LiveManifest.Parse(origin, text) is { } next)
                        return Rewrite(next);
                    lastFault = playlistStatus != 200 ? $"http-{playlistStatus}" :
                        text?.Contains("#EXT-X-ENDLIST", StringComparison.Ordinal) == true ? "ended" : "invalid";
                    playlistErrors++;
                    if (playlistStatus == 402 && AllowBridge && (!triedBridge || Elapsed >= 120) && Secure &&
                        latest.Sequence() != null && latest.FirstUtc() != null && ArchiveBridge.Plain(latest))
                        return await Bridge(token);
                    if (playlistStatus is not (408 or 500 or 502 or 503 or 504)) return null;
                }
                catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException)
                {
                    lastFault = error is OperationCanceledException ? "cancelled-or-timeout" : "transport";
                    playlistErrors++;
                    if (token.IsCancellationRequested) throw;
                }
                if (attempt != 0) return null;
                await Task.Delay(250, token);
            }
        }
        finally { manifestLock.Release(); }
    }

    private async Task Listen()
    {
        using var capacity = new SemaphoreSlim(12);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var connection = await listener.AcceptTcpClientAsync(stop.Token);
                if (!capacity.Wait(0)) { connection.Dispose(); continue; }
                _ = Serve(connection).ContinueWith(_ => {
                    try { capacity.Release(); } catch (ObjectDisposedException) { }
                },TaskScheduler.Default);
            }
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    private async Task Serve(TcpClient connection)
    {
        using var client = connection;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var token = timeout.Token;
        try
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            using var socket = client.GetStream();
            // Exactly one bounded request on each loopback connection.
            byte[] header = new byte[8192];
            int used = 0;
            while (used < header.Length)
            {
                int n = await socket.ReadAsync(header.AsMemory(used),token);
                if (n == 0) return;
                used += n;
                if (!header.AsSpan(0,used).EndsWith("\r\n\r\n"u8)) continue;
                break;
            }
            var lines = Encoding.ASCII.GetString(header,0,used).Split("\r\n");
            var request = lines[0].Split(' ');
            if (used == header.Length || request.Length != 3 || request[0] is not ("GET" or "HEAD") ||
                !request[1].StartsWith(root,StringComparison.Ordinal) ||
                !lines.Any(l => l.Equals("Host: " + Address.Authority,StringComparison.OrdinalIgnoreCase)) ||
                lines.Any(l => l.StartsWith("Origin:",StringComparison.OrdinalIgnoreCase))) return;
            timeout.CancelAfter(TimeSpan.FromSeconds(19));
            bool playlist = request[1] == Address.AbsolutePath;
            byte[]? content;
            if (playlist) content = await Manifest(token);
            else
            {
                LiveManifest.Piece? piece;
                lock (routes) routes.TryGetValue(request[1],out piece);
                if (piece == null || fetch.Request(piece.Url,piece) is not { } pending) return;
                content = await pending.WaitAsync(token);
                if (piece.Alignment != null) content = piece.Alignment.Convert(content);
            }
            if (content == null) return;
            string type = playlist ? "application/vnd.apple.mpegurl" : "video/mp2t";
            string reply = $"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\nContent-Length: {content.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
            await socket.WriteAsync(Encoding.ASCII.GetBytes(reply),token);
            if (request[0] == "GET")
            {
                await socket.WriteAsync(content,token);
                if (!playlist) lock (routes)
                    if (routes.TryGetValue(request[1], out var segment) && served.Add(request[1]))
                    {
                        if (firstDuration == 0) firstDuration = segment.Duration;
                        secondsServed += segment.Duration;
                        if (servingArchive != (segment.Alignment != null))
                        {
                            servingArchive = segment.Alignment != null;
                            Report?.Invoke($"archive-bridge-delivery archive={servingArchive} servedSeconds={secondsServed:F1}");
                        }
                    }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException
            or HttpRequestException or InvalidDataException or ObjectDisposedException) { }
    }

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
        fetch.Dispose();
    }
}
