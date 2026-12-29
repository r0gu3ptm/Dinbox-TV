using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SignalTV;

public partial class WindowTools : UserControl
{
    private bool rendering;
    internal event Action<int>? SetLevel;
    internal event Action? TogglePin, ToggleMute;

    public WindowTools()
    {
        InitializeComponent();
        AudioPanel.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            SetLevel?.Invoke(Math.Clamp((int)Level.Value + 5 * Math.Sign(e.Delta), 0, 100));
        };
    }

    public bool PinOnly
    {
        get => AudioPanel.Visibility == Visibility.Collapsed;
        set => AudioPanel.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void Render(ViewingPreferences prefs)
    {
        rendering = true;
        Level.Value = prefs.OutputVolume;
        rendering = false;
        Percent.Text = $"{prefs.OutputVolume}%";
        Speaker.Content = prefs.IsMuted ? "\uE74F" : "\uE767";
        Speaker.Foreground = (Brush)FindResource(prefs.IsMuted ? "Muted" : "Ink");
        Label(Speaker, prefs.IsMuted ? $"Unmute · restore {prefs.Volume}%" : "Mute Dinbox TV");
        Pin.Foreground = (Brush)FindResource(prefs.AlwaysOnTop ? "Accent" : "Ink");
        Pin.BorderBrush = (Brush)FindResource(prefs.AlwaysOnTop ? "Accent" : "Border");
        Pin.Content = prefs.AlwaysOnTop ? "\uE77A" : "\uE718";
        Label(Pin, prefs.AlwaysOnTop ? "Always on top · On · Click to unpin" : "Always on top · Off · Click to pin");
    }

    private static void Label(Button button, string text)
    {
        button.ToolTip = text;
        AutomationProperties.SetName(button, text);
    }

    private void PinClick(object sender, RoutedEventArgs e) => TogglePin?.Invoke();
    private void MuteClick(object sender, RoutedEventArgs e) => ToggleMute?.Invoke();
    private void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!rendering) SetLevel?.Invoke((int)Math.Round(e.NewValue));
    }
}

public partial class MainWindow
{
    private readonly DispatcherTimer volumeSave = new() { Interval = TimeSpan.FromMilliseconds(350) };

    private void SetupWindowTools()
    {
        foreach (var bar in new[] { WelcomeWindowTools, GuideWindowTools, PlayerWindowTools, FullWindowTools })
            ConnectTools(bar);
        Topmost = preferences.AlwaysOnTop;
        volumeSave.Tick += (_, _) => FlushVolume();
        Closing += (_, _) => FlushVolume();
    }

    private void ConnectTools(WindowTools tools)
    {
        tools.Render(preferences);
        tools.TogglePin += () =>
        {
            Topmost = preferences.AlwaysOnTop = !preferences.AlwaysOnTop;
            RenderWindowTools();
            SaveViewing();
        };
        tools.ToggleMute += () => ChangeVolume(preferences.IsMuted ? preferences.Volume : 0);
        tools.SetLevel += ChangeVolume;
    }

    private void ChangeVolume(int value)
    {
        if (value == preferences.OutputVolume) return;
        preferences.AdjustVolume(value);
        RenderWindowTools();
        dinbox?.SetVolume(preferences.OutputVolume);
        volumeSave.Stop();
        volumeSave.Start();
    }

    private void RenderWindowTools()
    {
        WelcomeWindowTools.Render(preferences);
        GuideWindowTools.Render(preferences);
        PlayerWindowTools.Render(preferences);
        FullWindowTools.Render(preferences);
        dinbox?.PortalTools.Render(preferences);
    }

    private void FlushVolume()
    {
        if (!volumeSave.IsEnabled) return;
        volumeSave.Stop();
        SaveViewing();
    }
}
