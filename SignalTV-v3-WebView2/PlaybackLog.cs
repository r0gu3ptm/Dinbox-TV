using System.Globalization;
using System.IO;

namespace SignalTV;

internal enum TuneReason { Guide, ChannelSwitch, ManualRetry, QualitySelection, AutomaticQuality, QualityRollback, StartOver, StartupResume, AuthorizationResume }

// Owned by the portal on the UI thread. The random run label is local to one
// instance, unrelated to the account, device or portal session.
internal sealed class PlaybackLog(string path)
{
    internal static string LocalPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SignalTV", "playback-health.log");
    private const int Limit = 512 * 1024;
    private readonly string run = Guid.NewGuid().ToString("N")[..10];
    private int tune;
    private long started;
    private string channel = "-";

    internal void Begin(Channel station, TuneReason reason, bool allowHttp)
    {
        tune++;
        started = Environment.TickCount64;
        channel = ChannelNumber(station);
        Write($"tune-start reason={reason} fallback={allowHttp}");
    }

    internal static string ChannelNumber(Channel station) =>
        !station.ParentalControl && int.TryParse(station.Number, NumberStyles.None,
            CultureInfo.InvariantCulture, out int n) && n > 0 ? n.ToString(CultureInfo.InvariantCulture) : "-";

    // Only fixed event labels, enums and counters. Never pass raw portal data,
    // exception messages, media URLs, names or user-entered strings here.
    internal void Write(string entry)
    {
        try
        {
            long elapsed = tune == 0 ? 0 : Environment.TickCount64 - started;
            string line = FormattableString.Invariant(
                $"{DateTimeOffset.Now:yyyy-MM-ddTHH:mm:ss.fffzzz} run={run} tune={tune} channel={channel} +{elapsed}ms {entry}");
            var file = new FileInfo(path);
            file.Directory!.Create();
            if (file.Exists && file.Length >= Limit) file.MoveTo(path + ".1", overwrite: true);
            File.AppendAllText(path, line + Environment.NewLine);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException) { }
    }
}
