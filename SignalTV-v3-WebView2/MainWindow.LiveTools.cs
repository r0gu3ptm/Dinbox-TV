using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SignalTV;

public partial class MainWindow
{
    private readonly DispatcherTimer liveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly QualityPolicy quality = new();
    private ChannelPair? qualityPair;
    private PictureMode pictureMode;
    private string? rollbackKey, expectedAudio, restoredAudio;
    private long checkBy, audioGrace, nextListings;
    private bool updatingTools, toolsBusy, statsVisible;
    private AudioOption[] soundOptions = [];
    private string qualityNote = "";
    private int soundIndex = -1;

    private void SetupLiveTools()
    {
        CloseLiveTools();
        liveTimer.Tick += LiveTick;
        LocationChanged += (_,_)=> TimelinePopup.IsOpen = false;
        SizeChanged += (_,_)=> TimelinePopup.IsOpen = false;
        PreviewKeyDown += async (_,e) =>
        {
            if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None && liveTimer.IsEnabled &&
                !ChannelPanel.IsOpen && !TimelinePopup.IsOpen && watchingProgramme == null &&
                (LivePause.IsVisible || beforeFullscreen.HasValue && LivePause.Visibility == Visibility.Visible) &&
                e.OriginalSource is not (ComboBox or TextBox) && !PlayerWindowTools.IsKeyboardFocusWithin &&
                !FullWindowTools.IsKeyboardFocusWithin)
            {
                e.Handled = true;
                if (!e.IsRepeat) await ToggleLivePauseAsync();
            }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.I || Keyboard.Modifiers != ModifierKeys.Control || !liveTimer.IsEnabled) return;
            e.Handled = true;
            if (!e.IsRepeat) ToggleStats(this, new RoutedEventArgs());
        };
        Deactivated += (_, _) => Stats.IsOpen = false;
        Activated += (_, _) => DrawStats();
        SizeChanged += (_, _) => DrawStats();
        LocationChanged += (_, _) => { Stats.IsOpen = false; DrawStats(); };
        Closing += (_, _) => CloseLiveTools();
    }

    private void CloseLiveTools()
    {
        liveTimer.Stop();
        ResetTimeline();
        watchingProgramme = null;
        statsVisible = Stats.IsOpen = false;
        LiveTools.Visibility = FullTools.Visibility = Visibility.Collapsed;
        qualityPair = null;
        rollbackKey = expectedAudio = null;
    }

    private void BindLiveTools(Channel channel, TuneReason reason)
    {
        SetProgrammeControls(channel,null);
        bool same = reason is TuneReason.AutomaticQuality or TuneReason.QualityRollback or TuneReason.QualitySelection;
        nextListings = 0;
        qualityPair = ChannelPair.Find(channels, channel);
        if (!same)
        {
            pictureMode = qualityPair?.HD.Key == channel.Key && DownloadChoice.Enabled ? PictureMode.Auto :
                qualityPair?.HD.Key == channel.Key ? PictureMode.HD : PictureMode.SD;
            qualityNote = "";
        }
        quality.Reset(Environment.TickCount64, !same);
        rollbackKey = expectedAudio = restoredAudio = null;
        soundOptions = [];
        soundIndex = -1;
        LiveTools.Visibility = FullTools.Visibility = Visibility.Visible;
        RenderTools();
        DrawStats();
        liveTimer.Start();
    }

    private void RenderTools()
    {
        updatingTools = true;
        try
        {
            foreach (var picker in new[] { LiveQuality, FullQuality })
            {
                picker.Visibility = qualityPair == null ? Visibility.Collapsed : Visibility.Visible;
                if (qualityPair == null) continue;
                string current = playingKey == qualityPair.HD.Key ? "HD" : "SD";
                picker.ItemsSource = new[] { "Auto · " + current, "HD", "SD" };
                picker.SelectedIndex = (int)pictureMode;
                picker.ToolTip = "Auto follows connection speed when guide listings match. Changing feeds briefly retunes live TV.";
            }
            foreach (var picker in new[] { LiveSound, FullSound })
            {
                picker.Visibility = soundOptions.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
                picker.ItemsSource = soundOptions.Select((t,i) => $"{i+1} · {t.Label}").ToArray();
                picker.SelectedIndex = soundIndex;
            }
        }
        finally { updatingTools = false; }
    }

    private void ToggleStats(object sender, RoutedEventArgs e)
    {
        if (!liveTimer.IsEnabled) return;
        statsVisible = !statsVisible;
        DrawStats();
        PlayerMount.Focus();
    }

    private void DrawStats()
    {
        if (!statsVisible || !IsActive || view != View.Player || dinbox == null ||
            WindowState == WindowState.Minimized || PlayerMount.ActualWidth < 340)
        {
            Stats.IsOpen = false;
            return;
        }
        var info = dinbox.CurrentInfo;
        Stats.HorizontalOffset = PlayerMount.ActualWidth - 328;
        Stats.VerticalOffset = beforeFullscreen.HasValue ? 74 : 16;
        StatsHeader.Text = info.Width == 0 ? "Waiting for video…" :
            $"{info.Width} × {info.Height}   {info.Codec}   ·   {info.Player}   {info.Transport}";
        static string Rate(double? mbps) => mbps is > 0 ? $"{mbps:F2} Mbps" : "—";
        string buffer = info.Buffer is double b ? (info.Player == "VLC" ? "≈ " : "") + $"{b:F1} s" : "—";
        var speed = info.Transfer;
        StatsValues.Text = string.Join("\n", Rate(speed.MediaMbps > 0 ? speed.MediaMbps : info.Rate),
            Rate(speed.DownloadMbps), buffer, info.Lost?.ToString() ?? "—", dinbox.Reconnects.ToString());
        string note = qualityNote;
        if (qualityPair != null && pictureMode == PictureMode.Auto && note.Length == 0)
            note = !qualityPair.SameProgramme(liveProgrammes, DateTime.Now) ? "Auto waiting for matching listings" :
                speed.Serial == 0 ? "Auto waiting for segment measurements" : "Auto monitoring connection";
        if (watchingProgramme != null) note = "Dinbox archive · " + watchingProgramme.TimeRange;
        StatsNote.Text = "Authorization · " + dinbox.AuthStatus +
            (watchingProgramme == null && info.Player == "VLC" ? "\nRecovery · " + dinbox.ArchiveRecoveryStatus : "") +
            (dinbox.RewindSeconds is double seconds ? $"\nFrom programme start · {TimeSpan.FromSeconds(seconds):h\\:mm\\:ss}" : "") +
            (note.Length == 0 ? "" : "\n" + note) +
            (speed.Serial > 0 ? "\nRates from the latest segment" : "");
        Stats.IsOpen = true;
    }

    private async void ChooseQuality(object sender, SelectionChangedEventArgs e)
    {
        if (updatingTools || sender is not ComboBox { SelectedIndex: >= 0 } picker || qualityPair == null) return;
        if (switchingChannel || restoringSession || toolsBusy) { RenderTools(); return; }
        var mode = (PictureMode)picker.SelectedIndex;
        rollbackKey = expectedAudio = null;
        qualityNote = "";
        quality.Reset(Environment.TickCount64, true);
        var old = pictureMode;
        pictureMode = mode;
        if (mode == PictureMode.Auto && !DownloadChoice.Enabled)
        {
            pictureMode = old;
            RenderTools();
            MessageBox.Show(this, "Enable adaptive downloading in the guide’s Playback settings to use Auto.", "Live quality");
            return;
        }
        if (mode != PictureMode.Auto)
        {
            var target = mode == PictureMode.HD ? qualityPair.HD : qualityPair.SD;
            if (playingKey != target.Key) await SwitchChannelAsync(target, TuneReason.QualitySelection);
            if (playingKey != target.Key) pictureMode = old;
        }
        RenderTools();
    }

    private async void ChooseSound(object sender, SelectionChangedEventArgs e)
    {
        if (updatingTools || sender is not ComboBox picker || picker.SelectedIndex < 0 ||
            picker.SelectedIndex >= soundOptions.Length || dinbox is not { } portal) return;
        if (switchingChannel || toolsBusy) { RenderTools(); return; }
        var track = soundOptions[picker.SelectedIndex];
        var station = channels.FirstOrDefault(c => c.Key == playingKey);
        if (station == null) return;
        toolsBusy = true;
        try
        {
            bool ok = await portal.ChooseAudioAsync(track);
            if (station.Key != playingKey || portal != dinbox) return;
            if (ok)
            {
                soundIndex = Array.IndexOf(soundOptions, track);
                expectedAudio = null;
                restoredAudio = track.Preference;
                if (!station.ParentalControl)
                {
                    preferences.Audio[station.Key] = track.Preference;
                    SaveViewing();
                }
            }
            else qualityNote = "Audio track unavailable";
            RenderTools();
        }
        finally { toolsBusy = false; }
    }

    private async void LiveTick(object? sender, EventArgs e)
    {
        DrawStats();
        UpdateTimeline();
        if (TimelinePopup.IsOpen || dinbox?.LivePaused == true || toolsBusy || switchingChannel || restoringSession || view != View.Player || replaying ||
            dinbox is not { } portal || playingKey is not { } key || !BackButton.IsEnabled) return;
        if (LiveQuality.IsDropDownOpen || LiveSound.IsDropDownOpen || FullQuality.IsDropDownOpen || FullSound.IsDropDownOpen) return;
        toolsBusy = true;
        try
        {
            var info = portal.CurrentInfo;
            var now = Environment.TickCount64;
            var tracks = info.Audio ?? [];
            int index = Array.FindIndex(tracks, t => t.Id == info.Selected);
            if (index != soundIndex || !tracks.SequenceEqual(soundOptions))
            {
                soundOptions = tracks;
                soundIndex = index;
                RenderTools();
            }
            var wanted = expectedAudio ?? preferences.Audio.GetValueOrDefault(key);
            if (!info.Moving && info.Buffering) restoredAudio = null;
            if (info.Moving && wanted != null && restoredAudio != wanted &&
                tracks.FirstOrDefault(t => t.Preference == wanted) is { } match)
            {
                if (info.Selected == match.Id || await portal.ChooseAudioAsync(match)) restoredAudio = wanted;
                if (playingKey != key || portal != dinbox || switchingChannel) return;
            }
            if (watchingProgramme != null || qualityPair == null || pictureMode != PictureMode.Auto || portal.TimeShifted) return;
            bool high = key == qualityPair.HD.Key;
            if (rollbackKey != null)
            {
                bool audioOk = expectedAudio == null || (index >= 0 && tracks[index].Preference == expectedAudio);
                if (info.Moving && audioOk && info.Width > 0 && (high ? info.Height >= 720 : info.Height < 720))
                {
                    rollbackKey = null;
                    qualityNote = "";
                }
                else if (portal.PlaylistMissing || now >= checkBy || (info.Moving && !audioOk && now >= audioGrace))
                {
                    var previous = channels.FirstOrDefault(c => c.Key == rollbackKey && !c.ParentalControl);
                    rollbackKey = expectedAudio = null;
                    if (previous == null) return;
                    portal.Health.Write("quality-rollback cause=UnconfirmedFeedOrAudio");
                    await SwitchChannelAsync(previous, TuneReason.QualityRollback);
                    if (view != View.Player || portal != dinbox) return;
                    pictureMode = playingKey == qualityPair?.HD.Key ? PictureMode.HD : PictureMode.SD;
                    qualityNote = "Auto stopped · alternate feed or audio unavailable";
                    RenderTools();
                }
                return;
            }
            if (info.Moving && now >= nextListings)
            {
                nextListings = now + 60000;
                foreach (var feed in new[] { qualityPair.HD, qualityPair.SD })
                {
                    if (!liveProgrammes[feed.Key].Any(p => p.Start <= DateTime.Now && DateTime.Now < p.End))
                        await portal.RequestProgrammesAsync(feed, forQuality: true);
                    if (playingKey != key || portal != dinbox || switchingChannel || restoringSession || qualityPair == null) return;
                }
            }
            if (!info.Confirmed || info.Width == 0 || (!info.Moving && !info.Buffering) ||
                (high ? info.Height < 720 : info.Height >= 720) || !qualityPair.SameProgramme(liveProgrammes, DateTime.Now)) return;
            if (quality.Observe(info.Transfer, info.Buffer, high, now) is not { } change) return;
            string? language = index >= 0 ? tracks[index].Preference : null;
            if (index < 0 || tracks[index].Language == "und") { qualityNote = "Auto waiting for identified audio"; return; }
            if (portal.RefreshingWithVideo) return;
            var target = change == PictureMode.SD ? qualityPair.SD : qualityPair.HD;
            portal.Health.Write($"quality-change target={change} speedMbps={info.Transfer.DownloadMbps:F2} streamMbps={info.Transfer.MediaMbps:F2}");
            await SwitchChannelAsync(target, TuneReason.AutomaticQuality);
            if (portal != dinbox || view != View.Player) return;
            if (playingKey != target.Key)
            {
                quality.Reset(now, false);
                qualityNote = "Auto paused · alternate feed unavailable";
                return;
            }
            rollbackKey = key;
            expectedAudio = language;
            audioGrace = now + 12000;
            checkBy = now + 25000;
            qualityNote = "Checking " + change + " feed and audio…";
        }
        finally { toolsBusy = false; }
    }
}
