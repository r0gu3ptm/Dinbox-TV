namespace SignalTV;

internal sealed record ChannelRow(Channel Station, string OnNow, bool Playing, bool Favourite);

internal static class ChannelPicker
{
    internal static bool Matches(Channel channel, string query) =>
        channel.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        channel.Category.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        channel.Number.Contains(query, StringComparison.Ordinal);

    internal static ChannelRow[] Rows(IEnumerable<Channel> channels, ILookup<string, Programme> schedule,
        HashSet<string> favourites, string? playingKey, string query, bool onlyFavourites, DateTime now)
    {
        query = query.Trim();
        return channels.Where(c => c.ServiceId != null && (!onlyFavourites || favourites.Contains(c.Key)) &&
                Matches(c, query))
            .Select(c =>
            {
                var current = schedule[c.Key].Where(p => p.Start <= now && now < p.End).MaxBy(p => p.Start);
                return new ChannelRow(c, current?.Show.Title ?? "No current listing",
                    c.Key == playingKey, favourites.Contains(c.Key));
            }).ToArray();
    }
}
