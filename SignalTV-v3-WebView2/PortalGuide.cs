using System.Net;
using System.IO;
using System.Text.Json;
using System.Web;
using System.Xml;
using System.Xml.Linq;

namespace SignalTV;

// Only accept data returned to the visible portal for its own TV catalogue and guide.
internal static class PortalGuide
{
    // Dinbox lays out its menu, overlays and video on the same fixed CSS canvas.
    internal const double CanvasWidth = 1280, CanvasHeight = 720;
    internal static double FitZoom(double width, double height) =>
        Math.Min(5, Math.Min(width / CanvasWidth, height / CanvasHeight));

    internal static readonly Uri Home = new("https://portal.cri007.pro/");
    internal static readonly Uri Alternate = new("https://portal.dinbox.tv/");
    internal static bool IsPortal(Uri address) => address.Scheme == Home.Scheme &&
        (address.IdnHost == Home.IdnHost || address.IdnHost == Alternate.IdnHost) &&
        address.IsDefaultPort && address.UserInfo.Length == 0;

    internal enum Feed { None, Channels, Programmes, NowNext, SingleChannel }
    internal static Feed Route(Uri address) => !IsPortal(address) ? Feed.None :
        address.AbsolutePath.TrimEnd('/') switch
        {
            "/api/tvmiddleware/api/v2/channel/list" or
            "/api/tvmiddleware/api/channel/list" => Feed.Channels,
            "/api/tvmiddleware/api/channel/list/programs" => Feed.Programmes,
            "/api/tvmiddleware/api/v2/channel/info" => Feed.NowNext,
            "/api/tvmiddleware/api/channel/programs" => Feed.SingleChannel,
            _ => Feed.None
        };

    // Only read the requested fields. In particular, do not retain stream URLs.
    internal readonly struct Row
    {
        private readonly JsonElement json;
        private readonly XElement? xml;
        internal Row(JsonElement value) => json = value;
        internal Row(XElement value) => xml = value;

        internal string Get(string key)
        {
            if (xml != null) return xml.Element(key)?.Value.Trim() ?? "";
            return json.ValueKind == JsonValueKind.Object && json.TryGetProperty(key, out var v) &&
                v.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False
                ? v.ToString().Trim() : "";
        }
        internal IEnumerable<Row> Children(string key, bool required = false)
        {
            if (xml?.Element(key) is XElement container)
                return container.Elements().Select(x => new Row(x));
            if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty(key, out var array) &&
                array.ValueKind == JsonValueKind.Array)
                return array.EnumerateArray().Select(x => new Row(x));
            if (required) throw new InvalidDataException("Missing guide collection.");
            return [];
        }
    }

    internal static Row Parse(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length > 24 * 1024 * 1024) throw new InvalidDataException("Guide too large.");
        if (bytes.Span.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) bytes = bytes[3..];
        var trimmed = bytes.Span.TrimStart(" \t\r\n"u8);
        if (!trimmed.IsEmpty && trimmed[0] == '<')
        {
            using var input = new MemoryStream(bytes.ToArray(), writable: false);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = 24 * 1024 * 1024, IgnoreComments = true
            });
            return new Row(XElement.Load(reader));
        }
        return new Row(JsonElement.Parse(bytes.Span));
    }

    private static string Field(Row row, string key) => row.Get(key);

    private static bool Yes(string value) => value == "1" || bool.TryParse(value, out var b) && b;

    private static IEnumerable<Row> Rows(Row root, string collection = "channels")
    {
        if (Field(root, "error") is not ("" or "0" or "False" or "false"))
            throw new InvalidDataException("Portal returned an error.");
        return root.Children(collection, required: true);
    }

    internal static (Channel[] Channels, int Total, int Unconfirmed) Catalogue(Row root)
    {
        var result = new Dictionary<string, Channel>();
        int total = 0, unknown = 0;
        foreach (var row in Rows(root))
        {
            total++;
            if (Yes(Field(row, "is_hidden"))) continue;
            string subscribed = Field(row, "has_subscription");
            if (subscribed.Length == 0) unknown++;
            if (!Yes(subscribed)) continue;
            string id = Field(row, "id");
            string name = WebUtility.HtmlDecode(Field(row, "name"));
            if (id.Length == 0 || string.IsNullOrWhiteSpace(name)) continue;
            string number = new[] { Field(row, "lcn_number"), Field(row, "number") }
                .FirstOrDefault(n => int.TryParse(n, out int num) && num > 0) ?? (result.Count + 1).ToString();
            string category = WebUtility.HtmlDecode(Field(row, "category_name"));
            result.TryAdd(id, new Channel(number, name, category.Length == 0 ? "Live TV" : category,
                string.Concat(name.Where(char.IsLetterOrDigit).Take(2)).ToUpperInvariant(), "#71D6C1",
                [], id, Yes(Field(row, "is_parent_control"))));
        }
        return (result.Values.ToArray(), total, unknown);
    }

    internal record Listing(string ChannelId, Show Show, DateTime Start, DateTime End);
    private static Listing? ReadListing(Row show, string id, string prefix)
    {
        string title = WebUtility.HtmlDecode(show.Get(prefix + "name"));
        if (id.Length == 0 || title.Length == 0 ||
            !long.TryParse(show.Get(prefix + "begin_time"), out var start) ||
            !long.TryParse(show.Get(prefix + "end_time"), out var end) ||
            start <= 0 || end <= start || end >= 253402300799) return null;
        return new Listing(id, new Show(title, 0, WebUtility.HtmlDecode(show.Get(prefix + "description"))),
            DateTimeOffset.FromUnixTimeSeconds(start).LocalDateTime,
            DateTimeOffset.FromUnixTimeSeconds(end).LocalDateTime);
    }

    internal static IEnumerable<Listing> Programmes(Row root, Uri uri)
    {
        var route = Route(uri);
        if (route is Feed.NowNext or Feed.SingleChannel)
        {
            // In /channel/programs the row ID denotes a programme, not the channel.
            var cid = route == Feed.SingleChannel ? HttpUtility.ParseQueryString(uri.Query)["cid"] : null;
            if (route == Feed.SingleChannel && !long.TryParse(cid, out _)) yield break;
            foreach (var row in Rows(root, "programs"))
            {
                string id = cid ?? row.Get("id");
                if (ReadListing(row, id, "program_") is { } current) yield return current;
                if (route == Feed.NowNext && ReadListing(row, id, "next_program_") is { } next)
                    yield return next;
            }
            yield break;
        }
        if (route != Feed.Programmes) yield break;
        foreach (var row in Rows(root))
        {
            string id = row.Get("id");
            foreach (var show in row.Children("programs"))
                if ((ReadListing(show, id, "") ?? ReadListing(show, id, "program_")) is { } listing)
                    yield return listing;
        }
    }
}
