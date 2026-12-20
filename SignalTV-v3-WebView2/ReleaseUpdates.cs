using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SignalTV;

internal sealed record UpdateChoice(string? Skip = null, DateTimeOffset? RemindAfter = null)
{
    internal bool ShouldAsk(Version release, DateTimeOffset now) =>
        (!Version.TryParse(Skip, out var skipped) || release > skipped) &&
        (RemindAfter == null || now >= RemindAfter);

    internal static UpdateChoice Read(string file)
    {
        try
        {
            if (File.Exists(file) && new FileInfo(file).Length < 2048)
                return JsonSerializer.Deserialize<UpdateChoice>(ProtectedSettings.Read(file)) ?? new();
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidDataException or UnauthorizedAccessException) { }
        return new();
    }

    internal void Save(string file) =>
        ProtectedSettings.Write(file, JsonSerializer.SerializeToUtf8Bytes(this));
}

internal sealed record ReleaseOffer(Version Version, string Asset, long Size, string? Digest)
{
    internal const string Setup = "DinboxTV-OnlineSetup.exe", Standalone = "DinboxTV.exe";
    internal const string Checksums = "SHA256SUMS.txt";
    internal static string Current => typeof(ReleaseOffer).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    internal static ReleaseOffer? Parse(string json, string current, bool installed)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString();
        if (tag == null || !Regex.IsMatch(tag, @"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z") ||
            !Version.TryParse(tag[1..], out var candidate) || tag != "v" + candidate) return null;
        var version = Version.Parse(current.Split('-')[0]);
        if (candidate < version || candidate == version && !current.Contains('-')) return null;
        var name = installed ? Setup : Standalone;
        var assets = root.GetProperty("assets").EnumerateArray().Where(x =>
            x.GetProperty("state").GetString() == "uploaded").ToArray();
        if (assets.Count(x => x.GetProperty("name").GetString() == Checksums) != 1 ||
            assets.Count(x => x.GetProperty("name").GetString() == name) != 1)
            throw new InvalidDataException("Incomplete release");
        var file = assets.Single(x => x.GetProperty("name").GetString() == name);
        long size = file.GetProperty("size").GetInt64();
        if (size <= 0 || size > (installed ? 100L : 1500L) * 1024 * 1024) throw new InvalidDataException();
        string? digest = file.TryGetProperty("digest", out var value) ? value.GetString() : null;
        return new(candidate, name, size, digest);
    }
}

internal sealed class ReleaseUpdates(HttpClient client)
{
    private const string Repository = "r0gu3ptm/Dinbox-TV";
    internal static readonly ReleaseUpdates GitHub = new(new HttpClient(new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = Timeout.InfiniteTimeSpan });

    // Build URLs from the pinned repository and validated version. Never follow
    // a release description, arbitrary asset URL or non-GitHub redirect.
    private async Task<HttpResponseMessage> Get(Uri uri, CancellationToken token)
    {
        for (int hop = 0; hop <= 4; hop++)
        {
            if (!uri.IsAbsoluteUri || uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                uri.IdnHost is not ("api.github.com" or "github.com" or
                    "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException();
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("DinboxTV/" + ReleaseOffer.Current);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                    response.Headers.Location is not { } location)
                    throw new HttpRequestException("Unexpected release response", null, response.StatusCode);
                uri = new Uri(uri, location);
            }
        }
        throw new InvalidDataException();
    }

    private async Task<string> ReadText(Uri uri, int max, CancellationToken token)
    {
        using var response = await Get(uri, token).ConfigureAwait(false);
        await response.Content.LoadIntoBufferAsync(max, token).ConfigureAwait(false);
        return Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
    }

    internal async Task<ReleaseOffer?> LatestAsync(string current, bool installed, CancellationToken token)
    {
        string json = await ReadText(new Uri($"https://api.github.com/repos/{Repository}/releases/latest"),
            512 * 1024, token).ConfigureAwait(false);
        return ReleaseOffer.Parse(json, current, installed);
    }

    internal async Task<string> DownloadAsync(ReleaseOffer offer, string folder, IProgress<int> progress,
        CancellationToken token)
    {
        Uri Asset(string name) => new($"https://github.com/{Repository}/releases/download/v{offer.Version}/{name}");
        var text = await ReadText(Asset(ReleaseOffer.Checksums), 32 * 1024, token).ConfigureAwait(false);
        var pattern = @"\A([a-fA-F0-9]{64})[ \t]+\*?" + Regex.Escape(offer.Asset) + @"\z";
        var hashes = text.TrimStart('\uFEFF').Split('\n', StringSplitOptions.TrimEntries)
            .Select(l => Regex.Match(l, pattern)).Where(m => m.Success).ToArray();
        if (hashes.Length != 1) throw new InvalidDataException();
        var expected = hashes[0].Groups[1].Value;
        if (offer.Digest != null && !offer.Digest.Equals("sha256:" + expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();

        using var response = await Get(Asset(offer.Asset), token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long length && length != offer.Size) throw new InvalidDataException();
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        string file = Path.Combine(folder, offer.Asset);
        var buffer = new byte[128 * 1024];
        long total = 0;
        int last = -1;
        await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, true);
        for (;;)
        {
            int n = await input.ReadAsync(buffer, token).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
            if (total > offer.Size) throw new InvalidDataException();
            hash.AppendData(buffer, 0, n);
            await output.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
            int percent = (int)(total * 100 / offer.Size);
            if (percent != last) progress.Report(last = percent);
        }
        string actual = Convert.ToHexString(hash.GetHashAndReset());
        if (total != offer.Size || !actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        return actual;
    }
}
