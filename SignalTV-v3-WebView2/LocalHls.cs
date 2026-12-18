using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;

namespace SignalTV;

// VLC owns HLS playback and timing. It sees only random, tune-local paths.
// No upstream URL, credentials, query, or request headers come from a caller.
internal sealed class LocalHls : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim manifestLock = new(1);
    private readonly AdaptiveHls fetch = new(false);
    private readonly Uri origin;
    private readonly string root = "/" + Guid.NewGuid().ToString("N") + "/";
    private readonly Dictionary<string, LiveManifest.Piece> routes = new();
    private long nextId;
    private byte[]? initial;
    internal Uri Address { get; }
    internal string Summary => fetch.Summary();

    private LocalHls(Uri upstream, LiveManifest first)
    {
        origin = upstream;
        initial = Rewrite(first);
        listener.Start(8);
        Address = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}{root}index.m3u8");
        _ = Task.Run(Listen);
    }

    internal static async Task<LocalHls?> OpenAsync(Uri url, CancellationToken token)
    {
        if (!LiveManifest.Eligible(url)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var first = await Load(url, timeout.Token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return first == null ? null : new LocalHls(url, first);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException
            or SocketException or InvalidDataException) { return null; }
    }

    private static async Task<LiveManifest?> Load(Uri url, CancellationToken token)
    {
        using var resp = await AdaptiveHls.Network.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        if (resp.StatusCode != HttpStatusCode.OK || resp.Content.Headers.ContentLength > 262144) return null;
        await resp.Content.LoadIntoBufferAsync(262144, token);
        return LiveManifest.Parse(url, Encoding.UTF8.GetString(await resp.Content.ReadAsByteArrayAsync(token)));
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
                foreach (var path in routes.Keys.Where(k => !lines.Contains(k)).ToArray()) routes.Remove(path);
        }
        fetch.Update(manifest);
        return Encoding.UTF8.GetBytes(string.Join('\n',lines) + "\n");
    }

    private async Task<byte[]?> Manifest(CancellationToken token)
    {
        await manifestLock.WaitAsync(token);
        try
        {
            if (initial != null) { var first = initial; initial = null; return first; }
            var next = await Load(origin,token);
            return next == null ? null : Rewrite(next);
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
            }
            if (content == null) return;
            string type = playlist ? "application/vnd.apple.mpegurl" : "video/mp2t";
            string reply = $"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\nContent-Length: {content.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
            await socket.WriteAsync(Encoding.ASCII.GetBytes(reply),token);
            if (request[0] == "GET") await socket.WriteAsync(content,token);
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
