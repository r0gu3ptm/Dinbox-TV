namespace SignalTV;

internal static class ReplayGuide
{
    // Dinbox can advertise has_record even when its media server has no DVR.
    // These are advisory results of the 16 Dec 2026 checks. Never use them to
    // grant access, prevent a new attempt or bypass the HD-first player.
    internal static bool UsesStandardFeed(Channel channel) => channel.Name is
        "TVR 2 HD" or "TVR 3 HD" or "Prima Sport 4 HD" or "Magic TV HD" or "Alfa & Omega HD";

    internal static bool Unconfirmed(Channel channel) => channel.Name is
        "CNN HD" or "Euronews HD ENG" or "DW HD ENG" or "Mooz Dance HD" or "Arte HD" or
        "Bloomberg" or "CNN" or "Realitatea Plus" or "Euronews ENG" or "Prima News" or
        "Digi Sport 4" or "Extreme Sports" or "FILMBOX+comedy" or "Kiss TV" or "Mooz Dance" or
        "Mooz Hits" or "Mooz RO!" or "Da Vinci" or "Baby TV" or "Pro TV International" or "Job TV";

    internal static string Feed(Channel channel) => ArchiveEntry.IsHD(channel.Name) ? "HD" :
        channel.Name.Split(' ').Any(w => w.ToUpperInvariant() is "4K" or "UHD") ? "4K" : "SD";

    internal static bool Matches(string? filter, string badge) =>
        filter == null || (badge is "HD" or "SD" or "4K" && (filter == "Any" || filter == badge));

    // Skip lookups that cannot match. Admission to the grid still needs a
    // current archive badge, including the paired recording check for SD.
    internal static bool Candidate(Channel channel, string filter, string? confirmedFeed)
    {
        if (channel.ServiceId == null || channel.ParentalControl) return false;
        var expected = confirmedFeed ?? (Unconfirmed(channel) ? "?" :
            UsesStandardFeed(channel) ? "SD" : Feed(channel));
        return Matches(filter, expected);
    }

    internal static IEnumerable<Programme> Merge(Channel channel, IEnumerable<Programme> listings,
        IEnumerable<ArchiveEntry> recordings, DateTime start, DateTime end, long now)
    {
        var replays = recordings.Where(r => !channel.ParentalControl && channel.ServiceId != null &&
                r.Available(now) && r.LocalStart < end && r.LocalEnd > start && r.LocalEnd > r.LocalStart)
            .Select(r => new Programme(channel, new Show(r.Title, (int)((r.End-r.Start)/60), r.Description),
                r.LocalStart, r.LocalEnd, r)).ToArray();
        // A completed EPG listing is not evidence that Dinbox recorded it.
        return listings.Where(p => p.Start < end && p.End > start &&
                !replays.Any(r => r.Start < p.End && r.End > p.Start))
            .Concat(replays).OrderBy(p => p.Start);
    }
}
