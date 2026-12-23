using System.Runtime.InteropServices;
using System.Text;

namespace SignalTV;

internal sealed partial class NativeVideo
{
    internal string Transport { get; private set; } = "";
    internal string VideoCodec { get; private set; } = "";
    internal AudioOption[] AudioTracks { get; private set; } = [];
    internal int SelectedAudio => player == IntPtr.Zero ? -1 : libvlc_audio_get_track(player);
    internal bool SelectAudio(int id) => player != IntPtr.Zero && AudioTracks.Any(a => a.Id == id) &&
        libvlc_audio_set_track(player, id) == 0;
    internal TransferSample Transfer => relay?.Sample ?? default;
    internal double? Buffer(long position) => relay?.Buffer(position);
    private long nextTrackPoll;

    // libvlc 3.x ABI, from libvlc_media.h and libvlc_media_player.h.
    [StructLayout(LayoutKind.Sequential)]
    private struct MediaStats
    {
        public int ReadBytes;
        public float InputBitrate;
        public int DemuxBytes;
        public float DemuxBitrate;
        public int Corrupt, Discontinuities, Video, Audio, Displayed, Lost, Played, LostAudio, Packets, Sent;
        public float SendBitrate;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MediaTrack
    {
        public uint Codec, Original;
        public int Id, Type, Profile, Level;
        public IntPtr Extra;
        public uint Bitrate;
        public IntPtr Language, Description;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct VideoGeometry
    {
        public uint Height, Width, SarNumerator, SarDenominator;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Description
    {
        public int Id;
        public IntPtr Name, Next;
    }

    internal (int? Lost, double? Mbps) Inspect()
    {
        if (player == IntPtr.Zero || activeMedia == IntPtr.Zero) return default;
        if (Environment.TickCount64 >= nextTrackPoll)
        {
            ReadTracks(activeMedia);
            nextTrackPoll = Environment.TickCount64 + (AudioTracks.Length == 0 ? 1000 : 5000);
        }
        if (libvlc_media_get_stats(activeMedia, out var stats) != 0)
            return (stats.Lost, stats.DemuxBitrate > 0 ? stats.DemuxBitrate * 8d : null);
        return default;
    }

    private void ReadTracks(IntPtr media)
    {
        var languages = new Dictionary<int,string>();
        uint count = libvlc_media_tracks_get(media, out var tracks);
        try
        {
            for (int i = 0; i < count && i < 128 && tracks != IntPtr.Zero; i++)
            {
                var ptr = Marshal.ReadIntPtr(tracks, i * IntPtr.Size);
                if (ptr == IntPtr.Zero) continue;
                var track = Marshal.PtrToStructure<MediaTrack>(ptr);
                if (track.Type == 0) languages[track.Id] = AudioOption.Tag(Marshal.PtrToStringUTF8(track.Language));
                if (track.Type == 1)
                {
                    // SD television often uses non-square pixels.
                    if (track.Extra != IntPtr.Zero &&
                        Marshal.PtrToStructure<VideoGeometry>(track.Extra) is { SarNumerator: > 0, SarDenominator: > 0 } video &&
                        dimensions == (video.Width, video.Height) && video.Height > 0)
                        SetAspect((double)video.Width / video.Height * video.SarNumerator / video.SarDenominator);
                    var fourcc = Encoding.ASCII.GetString(BitConverter.GetBytes(track.Codec)).TrimEnd('\0', ' ');
                    VideoCodec = fourcc switch { "h264" => "H.264", "hevc" => "HEVC", _ => fourcc };
                }
            }
        }
        finally { if (count > 0 && tracks != IntPtr.Zero) libvlc_media_tracks_release(tracks, count); }

        List<AudioOption> options = [];
        var first = libvlc_audio_get_track_description(player);
        try
        {
            for (var p = first; p != IntPtr.Zero && options.Count < 128;)
            {
                var desc = Marshal.PtrToStructure<Description>(p);
                p = desc.Next;
                if (desc.Id < 0) continue; // VLC also lists "Disable".
                var label = Marshal.PtrToStringUTF8(desc.Name)?.Trim() ?? "";
                if (label.Length is 0 or > 80 || label.Any(char.IsControl) || label.Contains("://"))
                    label = $"Track {options.Count + 1}";
                string tag = languages.GetValueOrDefault(desc.Id, "und");
                if (tag == "und")
                    foreach (string word in label.Split([' ', '[', ']', '(', ')', '-'], StringSplitOptions.RemoveEmptyEntries))
                        if (AudioOption.Tag(word) is "eng" or "ron" or "fra" or "deu" or "spa" or "ita" or "rus")
                        { tag = AudioOption.Tag(word); break; }
                options.Add(new(desc.Id, label, tag, options.Count(a => a.Language == tag)));
            }
        }
        finally { if (first != IntPtr.Zero) libvlc_track_description_list_release(first); }
        AudioTracks = options.ToArray();
    }

    [DllImport("libvlc")] private static extern int libvlc_media_get_stats(IntPtr media, out MediaStats stats);
    [DllImport("libvlc")] private static extern uint libvlc_media_tracks_get(IntPtr media, out IntPtr tracks);
    [DllImport("libvlc")] private static extern void libvlc_media_tracks_release(IntPtr tracks, uint count);
    [DllImport("libvlc")] private static extern IntPtr libvlc_audio_get_track_description(IntPtr player);
    [DllImport("libvlc")] private static extern void libvlc_track_description_list_release(IntPtr first);
    [DllImport("libvlc")] private static extern int libvlc_audio_get_track(IntPtr player);
    [DllImport("libvlc")] private static extern int libvlc_audio_set_track(IntPtr player, int id);
}
