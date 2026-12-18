using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SignalTV;

public partial class MainWindow
{
    private DinboxPortal.ProgrammePoint? timeline;
    private void ResetTimeline()
    {
        if (programmeMessage != null && programmeMessage == MessageText.Text)
        {
            MessageText.Text = "";
            LiveMessage.IsOpen = false;
        }
        programmeMessage = null;
        timeline = null;
        TimelinePopup.IsOpen = false;
        LivePause.Content = FullPause.Content = "Pause";
        LiveQuality.IsEnabled = FullQuality.IsEnabled = LiveSound.IsEnabled = FullSound.IsEnabled = true;
    }

    private bool TimelineReady(out DinboxPortal portal, out Channel station)
    {
        portal = dinbox!;
        station = channels.FirstOrDefault(c=>c.Key==playingKey && !c.ParentalControl)!;
        return view == View.Player && !replaying && !switchingChannel && !restoringSession &&
            watchingProgramme == null && BackButton.IsEnabled && portal != null && station != null;
    }

    private async Task<DinboxPortal.ProgrammePoint?> FindLiveProgrammeAsync(bool pause)
    {
        if (!TimelineReady(out var portal,out var station)) return null;
        switchingChannel = true;
        if (pause) LivePause.Content = FullPause.Content = "Pausing…";
        else LiveRewind.Content = FullRewind.Content = "Checking…";
        try
        {
            var point = await portal.LiveProgrammeAsync(station,pause);
            if (view != View.Player || !BackButton.IsEnabled || portal != dinbox || playingKey != station.Key) return null;
            if (point == null)
            {
                string message = pause ? "Pause needs a playing channel with a Dinbox recording." :
                    "Dinbox has no confirmed recording for this programme.";
                ShowProgrammeMessage(message);
            }
            return point;
        }
        finally
        {
            switchingChannel = false;
            if (view == View.Player && playingKey == station.Key)
            {
                LivePause.Content = FullPause.Content = portal.LivePaused ? "Resume" : "Pause";
                LiveRewind.Content = FullRewind.Content = "↶ Rewind";
            }
        }
    }

    private async void PauseLive(object sender, RoutedEventArgs e) => await ToggleLivePauseAsync();

    private async Task ToggleLivePauseAsync()
    {
        if (dinbox?.PausedPoint is { } paused)
        {
            await RewindProgrammeAsync(0,paused);
            return;
        }
        if (await FindLiveProgrammeAsync(true) is not { } point) return;
        LiveQuality.IsEnabled = FullQuality.IsEnabled = LiveSound.IsEnabled = FullSound.IsEnabled = false;
        PlaybackMode.Text = "Ⅱ  PAUSED";
        NowPlaying.Text = $"{point.Item.Title}   ·   {ClockAt(point.Timestamp)}";
    }

    private async Task OpenTimelineAsync()
    {
        if (TimelinePopup.IsOpen) { TimelinePopup.IsOpen = false; return; }
        if (await FindLiveProgrammeAsync(false) is not { } point || !IsActive) return;
        timeline = point;
        SeekTitle.Text = point.Item.Title;
        SeekStart.Text = ClockAt(point.Item.Start) + "  ·  Start";
        LiveTimeline.Maximum = Math.Floor(point.Item.Aired(DinboxPortal.UtcSeconds));
        LiveTimeline.Value = dinbox?.LivePaused == true ? Math.Floor(point.Timestamp-point.Item.Start) :
            Math.Max(0,LiveTimeline.Maximum-30);
        TimelinePanel.Width = Math.Min(820, PlayerMount.ActualWidth - 36);
        TimelinePanel.Measure(new Size(TimelinePanel.Width,double.PositiveInfinity));
        TimelinePopup.HorizontalOffset = (PlayerMount.ActualWidth-TimelinePanel.Width)/2;
        TimelinePopup.VerticalOffset = Math.Max(0,PlayerMount.ActualHeight-TimelinePanel.DesiredSize.Height-30);
        ChannelPanel.IsOpen = false;
        TimelinePopup.IsOpen = true;
        UpdateTimeline();
        LiveTimeline.Focus();
    }

    private static string ClockAt(double seconds) =>
        DateTimeOffset.FromUnixTimeSeconds((long)seconds).ToLocalTime().ToString("HH:mm:ss");

    private void UpdateTimeline()
    {
        if (!TimelinePopup.IsOpen || timeline is not { } point) return;
        var now = DinboxPortal.UtcSeconds;
        var end = Math.Floor(point.Item.Aired(now));
        if (!LiveTimeline.IsMouseCaptureWithin) LiveTimeline.Maximum = end;
        SeekEnd.Text = (now < point.Item.End ? "Live  ·  " : "End  ·  ") + ClockAt(point.Item.Start+end);
        DrawSelection();
    }

    private void DrawSelection()
    {
        if (timeline is not { } point) return;
        var timestamp = point.Item.Start + LiveTimeline.Value;
        var delay = TimeSpan.FromSeconds(Math.Max(0,Math.Floor(DinboxPortal.UtcSeconds)-timestamp));
        SeekClock.Text = "Play from  " + ClockAt(timestamp);
        SeekOffset.Text = $"{(int)delay.TotalMinutes}:{delay.Seconds:00} behind live";
        SeekPlay.IsEnabled = LiveTimeline.Value < LiveTimeline.Maximum && !restoringSession;
    }

    private void SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => DrawSelection();

    private async void PlayTimeline(object sender, RoutedEventArgs e)
    {
        if (timeline is not { } point || !SeekPlay.IsEnabled) return;
        await RewindProgrammeAsync(0,point with { Timestamp = point.Item.Start + LiveTimeline.Value });
    }

    private async void PresetSeek(object sender, RoutedEventArgs e)
    {
        if (timeline is not { } point || sender is not Button { Tag: string value } || !int.TryParse(value,out int back)) return;
        var at = back == 0 ? point.Item.Start : Math.Max(point.Item.Start,Math.Min(point.Item.End,DinboxPortal.UtcSeconds)-back);
        await RewindProgrammeAsync(0,point with { Timestamp = at });
    }

    private async void TimelineGoLive(object sender, RoutedEventArgs e)
    {
        TimelinePopup.IsOpen = false;
        if (dinbox?.LivePaused == true) await BackToLiveAsync();
    }

    private void CloseTimeline(object sender, RoutedEventArgs e) => TimelinePopup.IsOpen = false;

    private void TimelineKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; TimelinePopup.IsOpen = false; }
        else if (e.Key == Key.Enter && LiveTimeline.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            PlayTimeline(sender,e);
        }
    }
}
