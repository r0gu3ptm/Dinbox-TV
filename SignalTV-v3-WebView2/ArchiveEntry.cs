namespace SignalTV;

internal sealed record ArchiveEntry(int Id, long Start, long End, string Title, string Description)
{
    public DateTime LocalStart => DateTimeOffset.FromUnixTimeSeconds(Start).LocalDateTime;
    public DateTime LocalEnd => DateTimeOffset.FromUnixTimeSeconds(End).LocalDateTime;
    public string TimeRange => $"{LocalStart:HH:mm} – {LocalEnd:HH:mm}";
    public string Day => LocalStart.ToString("ddd, d MMM");
    internal bool Available(long now) => Id > 0 && Start >= now - 7 * 86400 && Start < End && End <= now &&
        !string.IsNullOrWhiteSpace(Title);

    // Keep language, region, numbers and punctuation. Only a separate HD word
    // denotes a quality variant, e.g. "France 24 HD ENG" -> "France 24 ENG".
    private static string[] Words(string value) =>
        value.Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static string? StandardName(string name)
    {
        var words = Words(name);
        var core = words.Where(w => !w.Equals("HD", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (core.Length == 0 || core.Length != words.Length - 1 ||
            core.Any(w => w.ToUpperInvariant() is "SD" or "UHD" or "4K")) return null;
        return string.Join(" ", core);
    }

    internal static bool IsHD(string name) => StandardName(name) != null;

    internal static Channel? Alternative(Channel selected, IEnumerable<Channel> subscribed)
    {
        if (selected.ParentalControl || selected.ServiceId == null ||
            StandardName(selected.Name) is not { } name) return null;
        // Two Dinbox pairs have different branding on their standard feeds.
        var alias = name.ToUpperInvariant() switch
        {
            "TRINITAS" => "Trinitas TV",
            "ALFA & OMEGA" => "Alfa Omega TV",
            _ => null
        };
        bool SameStation(Channel station)
        {
            var label = string.Join(" ", Words(station.Name));
            return label.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                label.Equals(name + " SD", StringComparison.OrdinalIgnoreCase) ||
                label.Equals(alias, StringComparison.OrdinalIgnoreCase);
        }
        var options = subscribed.Where(c => !c.ParentalControl && c.ServiceId != null &&
            c.ServiceId != selected.ServiceId && SameStation(c)).Take(2).ToArray();
        return options.Length == 1 ? options[0] : null;
    }

    internal ArchiveEntry? Match(IEnumerable<ArchiveEntry> recordings, long now)
    {
        var title = string.Join(" ", Words(Title));
        var matches = recordings.Where(t => t.Start == Start && t.End == End && t.Available(now) &&
            string.Equals(string.Join(" ", Words(t.Title)), title, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
}
