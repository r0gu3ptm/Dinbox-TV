using System.Globalization;
using System.IO;
using System.Text;

namespace SignalTV;

internal sealed class LogoIndex
{
    private readonly Dictionary<string, string> files = new(StringComparer.Ordinal);

    internal LogoIndex(IEnumerable<string> names)
    {
        // The pack uses surrounding underscores and substitutes an underscore
        // for characters such as & and apostrophes. Keep numbers and languages.
        foreach (string file in names.OrderBy(f => f.Length).ThenBy(f => f, StringComparer.Ordinal))
        {
            if (Path.GetExtension(file).ToLowerInvariant() is not (".png" or ".jpeg" or ".jpg")) continue;
            var key = Key(Path.GetFileNameWithoutExtension(file));
            if (key.Length > 0) files.TryAdd(key, file);
        }
    }

    private static string Key(string name) => new(name.Normalize(NormalizationForm.FormD)
        .Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(c))
        .Select(char.ToUpperInvariant).ToArray());

    internal string? Find(string station)
    {
        var exact = Key(station);
        if (files.TryGetValue(exact, out var file)) return file;
        if (exact.Length == 0) return null;
        var words = station.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Any(w => w.ToUpperInvariant() is "UHD" or "4K")) return null;
        var plain = words.Where(w => w.ToUpperInvariant() is not ("HD" or "SD")).ToArray();
        var key = Key(string.Join(" ", plain));
        // Verified alternate names in the supplied pack.
        key = key switch
        {
            "B1TV" => "B1",
            "ANTENA3CNN" => "ANTENA3",
            "VIASATEPICDRAMA" => "EPICDRAMA",
            "ATOMICTV" => "ATOMIC",
            _ => key
        };
        if (key.Length == 0) return null;
        if (words.Any(w => w.Equals("HD", StringComparison.OrdinalIgnoreCase)) &&
            files.TryGetValue(key + "HD", out file)) return file;
        return files.GetValueOrDefault(key) ?? files.GetValueOrDefault(key + "HD");
    }
}
