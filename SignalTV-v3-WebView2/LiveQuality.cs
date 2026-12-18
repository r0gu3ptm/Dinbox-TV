namespace SignalTV;

internal enum PictureMode { Auto, HD, SD }
internal sealed record ChannelPair(Channel HD, Channel SD)
{
    // Never infer an entitlement from a guide number, old survey, or logo alias.
    internal static ChannelPair? Find(Channel[] stations, Channel station)
    {
        if (station.ParentalControl || station.ServiceId == null) return null;
        static string Clean(string name) => string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
        string name = Clean(station.Name);
        string root = name.EndsWith(" HD", StringComparison.Ordinal) ? name[..^3] : name;
        if (root.Length == 0 || root.EndsWith(" 4K") || root.EndsWith(" UHD")) return null;
        var high = stations.Where(c => Clean(c.Name) == root + " HD").ToArray();
        var low = stations.Where(c => Clean(c.Name) == root).ToArray();
        if (high.Length != 1 || low.Length != 1 || high[0].ParentalControl || low[0].ParentalControl ||
            high[0].ServiceId == null || low[0].ServiceId == null || high[0].Key == low[0].Key ||
            (station.Key != high[0].Key && station.Key != low[0].Key)) return null;
        return new(high[0], low[0]);
    }

    internal bool SameProgramme(ILookup<string, Programme> guide, DateTime now)
    {
        Programme? Current(Channel channel) => guide[channel.Key].FirstOrDefault(p => p.Start <= now && now < p.End);
        var hd = Current(HD);
        var sd = Current(SD);
        return hd != null && sd != null && !string.IsNullOrWhiteSpace(hd.Show.Title) &&
            string.Equals(hd.Show.Title.Trim(), sd.Show.Title.Trim(), StringComparison.OrdinalIgnoreCase) &&
            hd.Start == sd.Start && hd.End == sd.End && (hd.End - now).TotalSeconds >= 20;
    }
}

internal readonly record struct TransferSample(long Serial, double MediaMbps, double DownloadMbps, int Failures);
internal sealed record AudioOption(int Id, string Label, string Language, int Index)
{
    internal string Preference => Language + ":" + Index;
    internal static string Tag(string? lang) => lang?.Trim().ToLowerInvariant() switch
    {
        "rum" or "ron" or "ro" or "romanian" => "ron",
        "eng" or "en" or "english" => "eng", "fre" or "fra" or "fr" or "french" => "fra",
        "de" or "ger" or "deu" or "german" => "deu", "it" or "ita" or "italian" => "ita",
        "es" or "spa" or "spanish" => "spa", "ru" or "rus" or "russian" => "rus",
        string value when value.Length is 2 or 3 && value.All(char.IsAsciiLetterOrDigit) => value,
        _ => "und"
    };
    internal static bool Valid(string? key) => key?.Split(':') is [var tag, var ordinal] &&
        tag == Tag(tag) && int.TryParse(ordinal, out int n) && n is >= 0 and < 128 && ordinal == n.ToString();
}

internal sealed class QualityPolicy
{
    private long serial, goodSince, nextChange;
    private int low, good, failures;
    private double highRate;
    internal void Reset(long now, bool newChannel)
    {
        serial = goodSince = low = good = failures = 0;
        nextChange = now + (newChannel ? 0 : 30000);
        if (newChannel) highRate = 0;
    }

    // Count new segment measurements only. A UI timer reading an old fast
    // download many times cannot qualify as sustained bandwidth.
    internal PictureMode? Observe(TransferSample sample, double? buffer, bool hd, long now)
    {
        if (sample.Serial <= serial)
        {
            if (sample.Serial < serial) Reset(now, false);
            return null;
        }
        serial = sample.Serial;
        if (hd && sample.MediaMbps > 0)
            highRate = highRate == 0 ? sample.MediaMbps : highRate * 0.7 + sample.MediaMbps * 0.3;
        bool failed = sample.Failures > failures;
        failures = sample.Failures;
        if (now < nextChange || sample.MediaMbps <= 0 || sample.DownloadMbps <= 0) return null;
        if (hd)
        {
            bool slow = sample.DownloadMbps < sample.MediaMbps * 1.05 ||
                (buffer is < 5 && sample.DownloadMbps < sample.MediaMbps * 1.3);
            low = slow || failed ? low + 1 : 0;
            if (low >= 2 && (buffer is null or < 12 || low >= 3)) return PictureMode.SD;
        }
        else
        {
            double target = Math.Max(highRate, Math.Max(3.5, sample.MediaMbps * 1.8));
            if (!failed && sample.DownloadMbps >= target * 1.5 && buffer is null or >= 5)
            {
                if (good++ == 0) goodSince = now;
                if (good >= 4 && now - goodSince >= 18000) return PictureMode.HD;
            }
            else good = 0;
        }
        return null;
    }
}
