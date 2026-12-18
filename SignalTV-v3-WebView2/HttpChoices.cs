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
            try { return File.Exists(file) && File.ReadAllText(file) == "enabled"; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    internal bool Save(bool allow)
    {
        try
        {
            Directory.CreateDirectory(folder);
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, allow ? "enabled" : "disabled");
                File.Move(temp, file, overwrite: true);
            }
            finally { File.Delete(temp); }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

internal static class DownloadChoice
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SignalTV", "adaptive-off.setting");
    internal static bool Enabled => !File.Exists(FilePath);
    internal static bool Save(bool enabled)
    {
        if (Enabled == enabled) return true;
        try
        {
            if (enabled) File.Delete(FilePath);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath,"off");
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
