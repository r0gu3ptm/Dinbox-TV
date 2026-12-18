using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SignalTV;

// All lookups run on the WPF dispatcher. A decoded logo is shared by the
// guide, archive selector and player, even when the guide redraws.
internal static class ChannelLogos
{
    private static readonly ZipArchive? Pack = OpenPack();
    private static readonly LogoIndex Index = new(Pack?.Entries.Select(e => e.FullName) ?? []);
    private static readonly Dictionary<string, BitmapSource?> Images = new(StringComparer.Ordinal);

    private static ZipArchive? OpenPack()
    {
        var stream = typeof(ChannelLogos).Assembly.GetManifestResourceStream("SignalTV.ChannelLogos.zip");
        if (stream == null) return null;
        try { return new ZipArchive(stream, ZipArchiveMode.Read); }
        catch (InvalidDataException) { stream.Dispose(); return null; }
    }

    internal static BitmapSource? For(string station)
    {
        var file = Index.Find(station);
        if (file == null || Pack == null) return null;
        if (Images.TryGetValue(file, out var cached)) return cached;
        BitmapSource? result = null;
        try
        {
            if (Pack.GetEntry(file) is { Length: > 0 and <= 4194304 } entry)
            {
                using var source = entry.Open();
                // WPF treats a non-seekable deflate stream as an asynchronous
                // download. Make decoding synchronous before the stream closes.
                using var bytes = new MemoryStream((int)entry.Length);
                source.CopyTo(bytes);
                bytes.Position = 0;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                // FilmBox supplies padded banners. Fit the wordmark in the
                // guide tile while keeping the original PNG in the pack.
                if (file.StartsWith("FILMBOX+", StringComparison.Ordinal))
                {
                    var frame = BitmapFrame.Create(bytes, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    image.SourceRect = (frame.PixelWidth, frame.PixelHeight) switch
                    {
                        (1080, 1080) => new Int32Rect(30, 360, 1020, 360),
                        (1408, 792) => new Int32Rect(380, 280, 648, 232),
                        _ => Int32Rect.Empty
                    };
                    bytes.Position = 0;
                }
                image.DecodePixelWidth = 136;
                image.StreamSource = bytes;
                image.EndInit();
                image.Freeze();
                result = image;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or NotSupportedException
            or ArgumentException or FormatException or System.Runtime.InteropServices.COMException)
        {
            // A bad image should never prevent a channel from appearing.
        }
        return Images[file] = result;
    }
}

internal sealed class ChannelLogo : Grid
{
    public ChannelLogo()
    {
        Width = 54;
        Height = 32;
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        DataContextChanged += (_, e) =>
        {
            Children.Clear();
            if (e.NewValue is not Channel station) return;
            var tile = new Border { CornerRadius = new CornerRadius(5) };
            if (ChannelLogos.For(station.Name) is { } image)
            {
                double ratio = (double)image.PixelWidth / image.PixelHeight;
                tile.Width = Math.Min(Width, Height * ratio);
                tile.Height = Math.Min(Height, Width / ratio);
                tile.Background = new ImageBrush(image) { Stretch = Stretch.Uniform };
            }
            else
            {
                tile.Width = tile.Height = Math.Min(Height, Width);
                tile.Background = new SolidColorBrush(Color.FromRgb(113, 214, 193));
                tile.Child = new TextBlock
                {
                    Text = station.Mark, FontSize = 11, FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(Color.FromRgb(19, 32, 43))
                };
            }
            Children.Add(tile);
        };
    }
}
