using System.IO;

namespace SignalTV;

// Never infer global permission from the old channel-specific .choice files.
internal sealed class HttpChoices(string folder)
{
    internal static readonly HttpChoices Local = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SignalTV"));

    private readonly string file = Path.Combine(folder, "http-fallback.setting");

    internal bool AllowHttpFallback
    {
        get
        {
            try { return File.Exists(file) && ProtectedSettings.Read(file).AsSpan().SequenceEqual("enabled"u8); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
        }
    }

    internal bool Save(bool allow)
    {
        try
        {
            ProtectedSettings.Write(file, (allow ? "enabled"u8 : "disabled"u8).ToArray());
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

internal static class DownloadChoice
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SignalTV", "adaptive.setting");

    internal static bool Enabled => Read(FilePath);
    internal static bool Read(string path)
    {
        try { return !File.Exists(path) || ProtectedSettings.Read(path).AsSpan().SequenceEqual("on"u8); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }
    internal static bool Save(bool enabled)
    {
        try
        {
            ProtectedSettings.Write(FilePath, (enabled ? "on"u8 : "off"u8).ToArray());
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
