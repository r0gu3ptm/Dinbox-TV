namespace SignalTV;

internal sealed record CategoryCoverage(TvCategory[] Groups, Dictionary<int, HashSet<string>> Members,
    bool Complete, int Added)
{
    // Match service ID and name, never the display number. Only these known
    // stations may fill a gap, and only in an existing Dinbox TV menu group.
    private static readonly Dictionary<string, (string Name, string Group)> Assignments = new()
    {
        ["117"] = ("DW HD ENG", "Știri"),
        ["86"] = ("AMC", Films),
        ["185"] = ("AMC HD", Films),
        ["87"] = ("AXN", Films),
        ["95"] = ("Cinemaraton", Films),
        ["96"] = ("Cinemax", Films),
        ["97"] = ("Cinemax 2", Films),
        ["99"] = ("Diva", Films),
        ["102"] = ("Film Now", Films),
        ["247"] = ("FILMBOX+comedy", Films),
        ["580"] = ("FILMBOX+love&crime", Films),
        ["104"] = ("Film Cafe", Films),
        ["579"] = ("Film Cafe HD", Films),
        ["110"] = ("DIZI", Films),
        ["112"] = ("Warner TV", Films),
        ["113"] = ("Viasat Kino", Films),
        ["876"] = ("Viasat Kino HD", Films),
        ["284"] = ("Pro Cinema", Films),
        ["315"] = ("Prima Comedy", Films),
        ["872"] = ("Food Network HD", "Lifestyle"),
        ["285"] = ("Maria TV", "Religie")
    };
    private const string Films = "Filme și seriale";

    internal static CategoryCoverage Build(Channel[] subscribed, TvCategory[] groups,
        IReadOnlyDictionary<int, HashSet<string>> portal)
    {
        var allowed = subscribed.Where(c => c.ServiceId != null).Select(c => c.Key).ToHashSet();
        var members = new Dictionary<int, HashSet<string>>();
        var assigned = new HashSet<string>();
        foreach (var group in groups)
        {
            if (!portal.TryGetValue(group.Id, out var ids)) continue;
            var stations = members[group.Id] = ids.Where(allowed.Contains).ToHashSet();
            assigned.UnionWith(stations);
        }

        // Missing responses are not evidence of an unassigned station.
        // Always start from fresh portal data so a correction in ANY group wins.
        if (groups.Length == 0 || members.Count != groups.Length)
            return new(groups, members, false, 0);
        var targets = groups.ToLookup(g => g.Name, StringComparer.OrdinalIgnoreCase);
        int added = 0;
        foreach (var c in subscribed)
        {
            if (c.ServiceId == null || c.ParentalControl || assigned.Contains(c.Key) ||
                !Assignments.TryGetValue(c.Key, out var rule) ||
                !string.Equals(c.Name.Trim(), rule.Name, StringComparison.OrdinalIgnoreCase)) continue;
            var matches = targets[rule.Group];
            if (matches.Count() == 1 && members[matches.First().Id].Add(c.Key)) added++;
        }
        return new(groups, members, true, added);
    }
}
