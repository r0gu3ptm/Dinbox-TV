using System.IO;
using System.Text.Json;

namespace SignalTV;

internal sealed class ViewingPreferences
{
    internal static string LocalFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SignalTV", "viewing.json");

    public HashSet<string> Favourites { get; init; } = [];
    public string? LastChannel { get; set; }
    public Dictionary<string, string> Audio { get; init; } = [];
    public bool WebRewind { get; set; }
    public bool ResumeLive { get; set; } = true;
    public bool AlwaysOnTop { get; set; }
    public bool IsMuted { get; set; }
    private int volume = 100;
    public int Volume
    {
        get => volume;
        set => volume = Math.Clamp(value, 1, 100);
    }
    internal int OutputVolume => IsMuted ? 0 : Volume;

    internal void AdjustVolume(int level)
    {
        IsMuted = level <= 0;
        if (!IsMuted) Volume = level;
    }

    private static bool Valid(string? key) => int.TryParse(key, out int id) && id > 0 && key == id.ToString();

    internal static ViewingPreferences Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new();
            var saved = JsonSerializer.Deserialize<ViewingPreferences>(ProtectedSettings.Read(path));
            if (saved?.Favourites == null) return new();
            saved.Favourites.RemoveWhere(k => !Valid(k));
            if (!Valid(saved.LastChannel)) saved.LastChannel = null;
            if (saved.Audio == null) return new ViewingPreferences {
                Favourites = saved.Favourites, LastChannel = saved.LastChannel, ResumeLive = saved.ResumeLive,
                WebRewind = saved.WebRewind, Volume = saved.Volume, IsMuted = saved.IsMuted, AlwaysOnTop = saved.AlwaysOnTop
            };
            foreach (var key in saved.Audio.Keys.ToArray())
                if (!Valid(key) || !AudioOption.Valid(saved.Audio[key])) saved.Audio.Remove(key);
            return saved;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { return new(); }
    }

    internal Channel? ResumeTarget(IEnumerable<Channel> subscribed) =>
        ResumeLive && Valid(LastChannel)
            ? subscribed.FirstOrDefault(c => c.ServiceId == LastChannel && !c.ParentalControl) : null;

    internal bool Save(string path)
    {
        try
        {
            var data = new ViewingPreferences {
                Favourites = Favourites.Where(Valid).ToHashSet(),
                LastChannel = Valid(LastChannel) ? LastChannel : null,
                Audio = Audio.Where(x => Valid(x.Key) && AudioOption.Valid(x.Value)).ToDictionary(),
                WebRewind = WebRewind,
                Volume = Volume, IsMuted = IsMuted, AlwaysOnTop = AlwaysOnTop,
                ResumeLive = ResumeLive
            };
            ProtectedSettings.Write(path, JsonSerializer.SerializeToUtf8Bytes(data));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
