using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace SignalTV;

internal sealed partial class DinboxPortal
{
    internal ArchiveEntry? StartOverItem { get; private set; }
    private int backSeconds;
    private double resumeAt;
    internal event Action? RecordingEnded;
    internal async Task ContinueProgrammeAsync(Channel station, ArchiveEntry expected)
    {
        if (StartOverItem != expected || rewindView is not { } view) return;
        // A recording of a programme in progress can be a fixed playlist.
        // Ask Dinbox for the same programme again when more has aired.
        try
        {
            var json = await view.CoreWebView2.ExecuteScriptAsync("endPosition()").WaitAsync(TimeSpan.FromSeconds(3));
            if (view != rewindView || StartOverItem != expected ||
                !double.TryParse(json, System.Globalization.CultureInfo.InvariantCulture, out var position) ||
                !double.IsFinite(position) || position < resumeAt + 6 || position >= expected.End - expected.Start - 1 ||
                DateTimeOffset.UtcNow.ToUnixTimeSeconds() - expected.Start - position < 10) return;
            Health.Write($"start-over-extension-request atSeconds={position:F1}");
            if (await StartOverAsync(station, 0, expected, position) != null)
                Health.Write($"start-over-continued atSeconds={position:F1}");
        }
        catch (Exception e) { Health.Write($"start-over-continuation-failed type={e.GetType().Name}"); }
    }
    internal event Action? ReturnLiveRequested, StepBackRequested;

    internal async Task<ArchiveEntry?> StartOverAsync(Channel station, int secondsBack, ArchiveEntry? expected = null, double position = 0, ProgrammePoint? selection = null)
    {
        if (!inPlayer || recovery is not { } watch || station.ParentalControl || RefreshingWithVideo ||
            service.ToString() != station.ServiceId || StartOverItem != expected || currentReplay != null ||
            !channels.Contains(station) || secondsBack is < 0 or > 86400) return null;
        var page = generation;
        if (pausePreparation is { } prepared)
        {
            if (ReferenceEquals(prepared.Point, selection) && secondsBack == 0 &&
                await ResumePreparedAsync(prepared, station)) return prepared.Point.Item;
            if (recovery != watch || closed || !inPlayer || generation != page || RefreshingWithVideo) return null;
            DiscardPause("fresh-request");
        }
        var target = expected ?? selection?.Item;
        var items = await ReadArchiveAsync(station, target, watch);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var item = target == null ? ArchiveEntry.Current(items ?? [], now) :
            items?.FirstOrDefault(p => p.Matches(target) && (p.InProgress(now) || p.Available(now)));
        if (selection != null)
        {
            if (item == null || selection.Channel != station.Key || selection.Watch != watch ||
                item.PositionAt(selection.Timestamp, UtcSeconds) is not double offset) return null;
            position = offset;
        }
        if (expected != null && (rewindView is not { } view ||
            await view.CoreWebView2.ExecuteScriptAsync("v.ended").WaitAsync(TimeSpan.FromSeconds(3)) != "true")) return null;
        if (item == null || recovery != watch || generation != page || RefreshingWithVideo ||
            !inPlayer || !channels.Contains(station)) return null;

        bool resumingPause = LivePaused && ReferenceEquals(selection, PausedPoint);
        bool started = await RequestRecordingAsync(item, waitForRecording: LivePaused);
        if (!started || closed || !inPlayer || page != generation || recovery != watch) return null;
        StartMonitoring(service, true, false, station, TuneReason.StartOver, item, secondsBack);
        resumeAt = position;
        if (resumingPause) resumeStartup = recovery;
        if (selection != null)
            Health.Write($"archive-seek fromStart={position:F1} behindLive={UtcSeconds-selection.Timestamp:F1}");
        else Health.Write($"start-over ageSeconds={now-item.Start} backSeconds={secondsBack}");
        return item;
    }

    // The regular portal player issues the archive URL for this exact
    // subscribed programme. Do not construct or modify playback timestamps.
    private Task<bool> RequestRecordingAsync(ArchiveEntry item, int preparation = 0, bool waitForRecording = false) => RunPlayerAsync($$"""
            const id = {{service}};
            const batch = window[Symbol.for('SignalTV.archive')];
            if (activePopup() || batch?.id !== id || batch.request !== {{archiveRequest}} ||
                !['main','player'].includes(display.getCurrentScreenName())) return false;
            const program = app.data.getProgramList()?.find(t=>Number(t.id)==={{item.Id}} &&
                Number(t.begin_time)==={{item.Start}} && Number(t.end_time)==={{item.End}});
            if (!program?.has_record || !program.has_subscription || program.blocked ||
                !(Number(program.channel_id)===id || Number(program.channel_id)===-1) ||
                !screen.resetCategory(id) || Number(screen.getChannel()?.id)!==id ||
                screen.getChannel()?.is_parent_control || activePopup()) return false;
            if (display.getCurrentScreenName()!=='player') display.showScreen('player',true);
            if (activePopup()) return false;
            const allowNative = true;
            {{ConfigureLive}}
            session.programme = {{item.Id}};
            session.preparation = {{preparation}};
            session.waitForRecording = {{(preparation != 0 || waitForRecording ? "true" : "false")}};
            screen.setProgram(program);
            screen.playProgram(false);
            return true;
            """);

    private async Task TryPortalRecordingAsync(LiveRecovery watch)
    {
        if (watch != recovery || StartOverItem is not { } item || !inPlayer ||
            channels.FirstOrDefault(c=>c.Key==service.ToString() && !c.ParentalControl) is not { } station) return;
        var page = generation;
        bool started = await RunPlayerAsync($$"""
            const id = {{service}};
            if (activePopup() || display.getCurrentScreenName()!=='player' ||
                Number(screen.getChannel()?.id)!==id || Number(screen.getProgram()?.id)!=={{item.Id}}) return false;
            {{ReplayScript(item, ArchiveEntry.IsHD(station.Name))}}
            return true;
            """);
        if (watch != recovery || page != generation || closed || !inPlayer) return;
        StopMonitoring("start-over-portal-fallback");
        if (!started)
        {
            LiveNotice?.Invoke("This programme could not be opened. Choose Go live.");
            return;
        }
        currentReplay = item;
        _ = CheckReplayAsync(station, item, page, resumeAt);
    }
}

public partial class MainWindow
{
    private ArchiveEntry? watchingProgramme;
    private string? programmeMessage;

    private void SetProgrammeControls(Channel station, ArchiveEntry? programme)
    {
        ResetTimeline();
        watchingProgramme = programme;
        foreach (var button in new[] { LivePause, FullPause })
            button.Visibility = programme == null && !station.ParentalControl ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in new[] { LiveRewind, FullRewind })
        {
            button.Content = programme == null ? "↶ Rewind" : "● Go live";
            button.ToolTip = programme == null ? "Rewind the current programme using the Dinbox archive" : "Return to the live broadcast";
            button.Visibility = station.ParentalControl ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private async void ProgrammeMenu(object sender, RoutedEventArgs e)
    {
        if (watchingProgramme != null) { await BackToLiveAsync(); return; }
        await OpenTimelineAsync();
    }

    private async Task RewindProgrammeAsync(int seconds, DinboxPortal.ProgrammePoint? selection = null)
    {
        if (!TimelineReady(out var portal, out var station)) return;
        TimelinePopup.IsOpen = false;
        switchingChannel = true;
        try
        {
            LiveRewind.Content = FullRewind.Content = "Checking…";
            var item = await portal.StartOverAsync(station,seconds,selection: selection);
            if (view != View.Player || portal != dinbox || playingKey != station.Key) return;
            LiveRewind.Content = FullRewind.Content = "↶ Rewind";
            if (item == null)
            {
                string message = portal.LivePaused ? "Dinbox could not resume this recording. Try Resume again or choose Go live." : "Dinbox has no confirmed start-over recording for this programme.";
                ShowProgrammeMessage(message);
                return;
            }
            SetProgrammeControls(station,item);
            rollbackKey = expectedAudio = null;
            qualityPair = null;
            soundOptions = [];
            soundIndex = -1;
            RenderTools();
            PlaybackMode.Text = "↶ REPLAY";
            NowPlaying.Text = $"{station.Name}   ·   {item.Title}   ·   {item.TimeRange}";
        }
        finally { switchingChannel = false; }
    }

    private async void ShowProgrammeMessage(string message)
    {
        programmeMessage = MessageText.Text = message;
        LiveMessage.IsOpen = IsActive;
        await Task.Delay(4000);
        if (!ReferenceEquals(programmeMessage,message)) return;
        programmeMessage = null;
        if (MessageText.Text == message) { MessageText.Text = ""; LiveMessage.IsOpen = false; }
    }

    private async Task ContinueRecordingAsync()
    {
        if (view != View.Player || switchingChannel || watchingProgramme is not { } expected ||
            dinbox is not { } portal) return;
        for (int i = 0; restoringSession && i < 120; i++) await Task.Delay(250);
        if (restoringSession || view != View.Player || portal != dinbox || switchingChannel ||
            watchingProgramme != expected || channels.FirstOrDefault(c=>c.Key==playingKey) is not { } station) return;
        switchingChannel = true;
        try { await portal.ContinueProgrammeAsync(station, expected); }
        finally { switchingChannel = false; }
    }

    private async Task BackToLiveAsync()
    {
        if (view == View.Player && (watchingProgramme != null || dinbox?.LivePaused == true) &&
            channels.FirstOrDefault(c=>c.Key==playingKey) is { } station)
            await SwitchChannelAsync(station);
    }
}
