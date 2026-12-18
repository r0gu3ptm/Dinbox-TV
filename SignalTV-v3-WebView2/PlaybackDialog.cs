using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SignalTV;

internal sealed class PlaybackDialog : Window
{
    private readonly CheckBox fallback;

    private PlaybackDialog(Window owner, ViewingPreferences preferences)
    {
        Owner = owner;
        Icon = owner.Icon;
        Title = "Dinbox TV · Playback";
        #pragma warning disable WPF0001
        ThemeMode = ThemeMode.Dark;
        #pragma warning restore WPF0001
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Width = 490;
        SizeToContent = SizeToContent.Height;
        Background = owner.Background;
        Foreground = owner.Foreground;
        FontSize = 14;
        var body = new StackPanel { Margin = new Thickness(24) };
        Content = body;
        body.Children.Add(new TextBlock { Text = "Live TV playback", FontSize = 22, FontWeight = FontWeights.SemiBold });
        body.Children.Add(new TextBlock
        {
            Text = "Dinbox TV tries HTTPS first on every channel.",
            Margin = new Thickness(0, 6, 0, 20), Foreground = (Brush)owner.FindResource("Muted")
        });
        var rewind = new CheckBox {
            Content = "Prefer WebView2 for live TV", FontSize = 16, FontWeight = FontWeights.SemiBold,
            IsChecked = preferences.WebRewind, Foreground = owner.Foreground, VerticalContentAlignment = VerticalAlignment.Center
        };
        body.Children.Add(rewind);
        body.Children.Add(new TextBlock {
            Text = "Use WebView2 for compatible HTTPS channels. Leave off to prefer VLC for multi-track audio. Both players offer Rewind using Dinbox recordings.",
            Margin = new Thickness(0, 8, 0, 16), TextWrapping = TextWrapping.Wrap, LineHeight = 20
        });
        var adaptive = new CheckBox {
            Content = "Adaptive downloading", FontSize = 16, FontWeight = FontWeights.SemiBold,
            IsChecked = DownloadChoice.Enabled, Foreground = owner.Foreground, VerticalContentAlignment = VerticalAlignment.Center
        };
        body.Children.Add(adaptive);
        body.Children.Add(new TextBlock {
            Text = "Adjust parallel downloads to your connection and load up to two segments ahead on compatible live channels. Picture quality stays the same.",
            Margin = new Thickness(0, 10, 0, 20), TextWrapping = TextWrapping.Wrap, LineHeight = 21
        });
        fallback = new CheckBox {
            Content = "Allow HTTP fallback", FontSize = 16, FontWeight = FontWeights.SemiBold,
            IsChecked = HttpChoices.Local.AllowHttpFallback, Foreground = owner.Foreground,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        body.Children.Add(fallback);
        body.Children.Add(new TextBlock {
#if DINBOX_STANDALONE
            Text = "If HTTPS fails, use the original HTTP stream when Dinbox provides one. This applies to all live channels and uses the built-in player.",
#else
            Text = "If HTTPS fails, automatically use the original HTTP stream when Dinbox provides one. This applies to all live channels and requires 64-bit VLC 3.x.",
#endif
            Margin = new Thickness(0, 10, 0, 16), TextWrapping = TextWrapping.Wrap, LineHeight = 21
        });
        body.Children.Add(new Border {
            Background = (Brush)owner.FindResource("Panel"), CornerRadius = new CornerRadius(8), Padding = new Thickness(14),
            Child = new TextBlock {
                Text = "HTTP lets others on the network read the temporary link and view or change the video. Sign-in, account details and the TV guide stay on HTTPS.",
                TextWrapping = TextWrapping.Wrap, LineHeight = 20, Foreground = (Brush)owner.FindResource("Muted")
            }
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 22, 0, 0) };
        var style = (Style)owner.FindResource("ControlButton");
        var cancel = new Button { Content = "Cancel", Style = style, IsCancel = true };
        var save = new Button { Content = "Save", Style = style, IsDefault = true, MinWidth = 90,
            Margin = new Thickness(10, 0, 0, 0), Foreground = (Brush)owner.FindResource("Accent") };
        save.Click += (_, _) =>
        {
            if (DownloadChoice.Save(adaptive.IsChecked == true) && HttpChoices.Local.Save(fallback.IsChecked == true))
            {
                preferences.WebRewind = rewind.IsChecked == true;
                DialogResult = true;
            }
            else MessageBox.Show(this, "Couldn’t save all playback settings. Please check your choices.",
                "Dinbox TV", MessageBoxButton.OK, MessageBoxImage.Warning);
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        body.Children.Add(buttons);
        Loaded += (_, _) => fallback.Focus();
    }

    internal static void Manage(Window owner, ViewingPreferences preferences) => new PlaybackDialog(owner, preferences).ShowDialog();
}
