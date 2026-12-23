using System.Net;
using System.Text.Json;

namespace SignalTV;

internal sealed record TvCategory(int Id, string Name)
{
    internal static readonly TvCategory All = new(-1, "All categories");
    public override string ToString() => Name;

    internal static TvCategory[] Parse(string? json)
    {
        if (json is not { Length: > 0 and <= 262144 }) return [];
        try
        {
            return (JsonSerializer.Deserialize<TvCategory[]>(json) ?? [])
                .Where(c => c is { Id: > 0 } && !string.IsNullOrWhiteSpace(c.Name))
                .DistinctBy(c => c.Id).Select(c => c with { Name = WebUtility.HtmlDecode(c.Name).Trim() }).ToArray();
        }
        catch (JsonException) { return []; }
    }

    internal static HashSet<string>? Members(string? json, Channel[] catalogue)
    {
        if (json is not { Length: > 0 and <= 1048576 }) return null;
        try
        {
            var ids = JsonSerializer.Deserialize<HashSet<string>>(json);
            ids?.IntersectWith(catalogue.Where(c => c.ServiceId != null).Select(c => c.Key));
            return ids;
        }
        catch (JsonException) { return null; }
    }
}

internal sealed record ChannelRow(Channel Station, string OnNow, bool Playing, bool Favourite);

internal static class ChannelPicker
{
    internal static IEnumerable<Channel> Filter(IEnumerable<Channel> channels, HashSet<string>? members,
        HashSet<string> favourites, bool onlyFavourites, string query)
    {
        query = query.Trim();
        // Dinbox's menu groups overlap and can omit subscribed channels.
        // No category filter always starts from the full catalogue.
        return channels.Where(c => (members == null || members.Contains(c.Key)) &&
            (!onlyFavourites || favourites.Contains(c.Key)) && Matches(c, query));
    }

    internal static bool Matches(Channel channel, string query) =>
        channel.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        channel.Category.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        channel.Number.Contains(query, StringComparison.Ordinal);

    internal static ChannelRow[] Rows(IEnumerable<Channel> channels, ILookup<string, Programme> schedule,
        HashSet<string> favourites, string? playingKey, string query, bool onlyFavourites, DateTime now,
        HashSet<string>? members = null)
    {
        return Filter(channels, members, favourites, onlyFavourites, query).Where(c => c.ServiceId != null)
            .Select(c =>
            {
                var current = schedule[c.Key].Where(p => p.Start <= now && now < p.End).MaxBy(p => p.Start);
                return new ChannelRow(c, current?.Show.Title ?? "No current listing",
                    c.Key == playingKey, favourites.Contains(c.Key));
            }).ToArray();
    }
}
