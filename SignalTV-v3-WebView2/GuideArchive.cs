using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SignalTV;

public partial class MainWindow
{
    private sealed record ArchivePage(ArchiveEntry[]? Entries, DateTime RefreshAt);
    private readonly Dictionary<string, ArchivePage> guideArchives = [];
    private readonly Dictionary<string, DateTime> listingChecks = [];
    private readonly Dictionary<string, string> replayFeeds = [];
    private readonly DispatcherTimer archiveTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };
    private Channel[] guideChannels = [];
    private bool readingArchive;
    private Channel[] archiveCandidates = [];
    private DateTime archiveScanStart = DateTime.UtcNow;
    private string? FilterFeed => (ArchiveFilter.SelectedItem as ComboBoxItem)?.Tag as string;

    private void ChangeArchiveFilter(object sender, SelectionChangedEventArgs args)
    {
        if (IsLoaded) ResetGuideResults();
    }

    private Channel[] MatchingArchives()
    {
        var filter = FilterFeed;
        return archiveCandidates.Where(c => ReplayGuide.Matches(filter, BadgeFor(c).Badge)).ToArray();
    }

    private Channel? PendingArchive(Channel channel, DateTime cutoff)
    {
        if (channel.ServiceId == null || channel.ParentalControl) return null;
        if (!guideArchives.TryGetValue(channel.Key, out var page) || page.RefreshAt <= cutoff) return channel;
        if (page.Entries is { Length: > 0 } && ReplayGuide.UsesStandardFeed(channel) &&
            !replayFeeds.ContainsKey(channel.Key) && ArchiveEntry.Alternative(channel, channels) is { } other &&
            (!guideArchives.TryGetValue(other.Key, out var sd) || sd.RefreshAt <= cutoff)) return other;
        return null;
    }

    private void UpdateGuideCount()
    {
        int total = guideChannels.Length;
        string count = total == 1 ? "1 channel" : $"{total} channels";
        int left = archiveCandidates.Count(c => PendingArchive(c, archiveScanStart) != null);
        var status = left > 0
            ? $"Checking archives · {archiveCandidates.Length - left} of {archiveCandidates.Length} checked"
            : FilterFeed != null && total == 0 ? "No matching archives"
            : FilterFeed != null ? "Click a badge for the latest recording  ·  Click ↺ to replay" : guideStatus;
        ChannelCount.Text = status == null ? count : $"{count}  ·  {status}";
        if (total != 0 || GuideRows.Children.Count == 0 || GuideRows.Children[0] is not TextBlock message) return;
        message.Text = categoryMessage ?? (favouritesOnly && favourites.Count == 0
            ? "No favourites yet. Select a programme, then add its channel to favourites."
            : left > 0 ? "Checking the past seven days for matching recordings…"
            : FilterFeed != null ? "No matching archives found. Try another archive filter or clear your search."
            : "No channels match these filters.");
    }

    private DateTime GuideStart(DateTime now) =>
        RoundToHalfHour(now).AddMinutes(-60);

    private static bool PastListing(Programme p) =>
        p.Channel.ServiceId != null && p.End <= DateTime.Now;

    private (string Badge, string Hint) BadgeFor(Channel channel)
    {
        if (channel.ParentalControl) return ("PIN", "Protected channel. Archive checks are disabled.");
        if (!guideArchives.TryGetValue(channel.Key, out var page)) return ("…", "Checking the seven-day archive…");
        if (page.Entries is not { } entries) return ("?", "Couldn't load the archive. Dinbox TV will retry.");
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!entries.Any(r => r.Available(now))) return ("—", "No completed recordings in the past seven days.");
        if (replayFeeds.TryGetValue(channel.Key, out var feed))
            return (feed, $"Last replay used the {feed} feed. Availability varies by programme.");
        if (ReplayGuide.UsesStandardFeed(channel))
        {
            var other = ArchiveEntry.Alternative(channel, channels);
            if (other == null) return ("?", "HD archive unavailable in testing. No matching SD channel.");
            if (!guideArchives.TryGetValue(other.Key, out var sd)) return ("…", "Checking the matching SD archive…");
            if (sd.Entries is { Length: > 0 } alternatives)
            {
                var atTime = alternatives.ToLookup(r => r.Start);
                if (entries.Any(r => r.Available(now) && r.Match(atTime[r.Start], now) != null))
                    return ("SD", $"HD is tried first. Matching recordings can use {other.Name} in SD.");
            }
            return ("?", "No matching SD recording confirmed. You can still try a listed replay.");
        }
        if (ReplayGuide.Unconfirmed(channel))
            return ("?", "Dinbox lists recordings but a previous playback check failed. Click ↺ to try.");
        return (ReplayGuide.Feed(channel), "Archive feed listed by Dinbox. Individual recordings may vary.");
    }

    private void AddArchiveBadge(Grid row, Channel channel)
    {
        var (text, hint) = BadgeFor(channel);
        bool standard = text == "SD";
        bool available = standard || text is "HD" or "4K";
        var latest = guideArchives.GetValueOrDefault(channel.Key)?.Entries?
            .FirstOrDefault(r => r.Available(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        var badge = new Button
        {
            Style = GuideStyle, Width = 48, Padding = new Thickness(0, 3, 0, 3), BorderBrush = Transparent,
            Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right, IsEnabled = latest != null,
            ToolTip = latest == null ? hint : $"Show latest recording · {latest.Title}\n{hint}",
            Background = standard ? Colour("#423523") : available ? Colour("#1D403C") : Transparent,
            Content = new TextBlock
            {
                Text = available ? $"↺ {text}" : text, FontSize = 12, FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                Foreground = standard ? Colour("#FFD08B") : available ? Accent : Muted
            }
        };
        ToolTipService.SetShowOnDisabled(badge, true);
        AutomationProperties.SetName(badge, $"{channel.Name} archive {text}. " +
            (latest == null ? hint : $"Show latest recording, {latest.Title}"));
        if (latest != null) badge.Click += (_, _) =>
        {
            ChangeTime(RoundToHalfHour(latest.LocalStart));
            var target = programmeButtons.FirstOrDefault(pair => pair.Value.Channel == channel &&
                pair.Value.Recording == latest);
            if (target.Key != null)
            {
                Select(target.Value);
                target.Key.Focus();
            }
            else ChannelCount.Text = "Recording expired. Choose another ↺ programme.";
        };
        row.Children.Add(badge);
    }

    private bool CanReadGuide => IsLoaded && !archiveOpen && !PlayerView.IsVisible &&
        view == View.Guide && !resuming && dinbox != null && channels.Length != 0 && WindowState != WindowState.Minimized;

    private void QueueArchives()
    {
        archiveTimer.Stop();
        if (CanReadGuide) archiveTimer.Start();
    }

    private IEnumerable<Channel> OnScreen()
    {
        int first = Math.Max(0, (int)(GuideScroll.VerticalOffset / RowHeight));
        int end = Math.Min(guideChannels.Length,
            (int)Math.Ceiling((GuideScroll.VerticalOffset + GuideScroll.ViewportHeight) / RowHeight));
        for (int i = first; i < end; i++) yield return guideChannels[i];
    }

    private Channel? MissingListing()
    {
        var now = DateTime.Now;
        if (WindowEnd <= now) return null;
        return OnScreen().FirstOrDefault(c => !c.ParentalControl && c.ServiceId != null &&
            listingChecks.GetValueOrDefault(c.Key) <= DateTime.UtcNow &&
            !liveProgrammes[c.Key].Any(p => p.Start <= now && p.End > now));
    }

    private Channel? NextArchive()
    {
        // One pass per filter selection. Keep the search scope independent
        // of the rows already visible, even when the grid is initially empty.
        foreach (var candidate in archiveCandidates)
            if (PendingArchive(candidate, archiveScanStart) is { } pending) return pending;

        foreach (var channel in OnScreen())
            if (PendingArchive(channel, DateTime.UtcNow) is { } due) return due;
        return null;
    }

    private async void LoadVisibleArchives(object? sender, EventArgs args)
    {
        archiveTimer.Stop();
        if (!CanReadGuide || readingArchive || dinbox is not { } portal) return;
        var missing = MissingListing();
        var channel = missing ?? NextArchive();
        if (channel == null) return;
        var catalogue = channels;
        readingArchive = true;
        try
        {
            if (missing != null)
            {
                // The initial Dinbox now/next feed covers only part of the lineup.
                // Enrich visible rows through the same signed-in portal.
                listingChecks[missing.Key] = DateTime.UtcNow.AddMinutes(5);
                if (!await portal.RequestProgrammesAsync(missing) && portal == dinbox && channels == catalogue)
                    listingChecks[missing.Key] = DateTime.UtcNow.AddMinutes(1);
                return;
            }
            var items = await portal.ArchiveAsync(channel);
            if (portal != dinbox || channels != catalogue || !CanReadGuide) return;
            UpdateArchive(channel, items);
            // Null means the lookup failed. A successful response with no
            // recordings is valid and must never trigger session recovery.
            if (items == null && guideArchives.Count == 3 &&
                guideArchives.Values.All(page => page.Entries == null))
                await RecoverGuideAsync(portal, catalogue);
        }
        finally
        {
            readingArchive = false;
            QueueArchives();
        }
    }

    private async Task RecoverGuideAsync(DinboxPortal portal, Channel[] catalogue)
    {
        int version = connectionVersion;
        bool IdleGuide() => portal == dinbox && version == connectionVersion && channels == catalogue &&
            CanReadGuide && FilterFeed == null && !favouritesOnly && ChannelSearch.Text.Length == 0;
        if (!IdleGuide()) return;
        bool refresh = !sessionRefreshTried && await portal.CanRefreshSessionAsync();
        if (!IdleGuide()) return;
        if (refresh)
        {
            // This flag survives the resulting navigation and resets on disconnect.
            sessionRefreshTried = true;
            try
            {
                portal.RefreshSession(DinboxPortal.RefreshReason.ArchiveRecovery);
                ChannelCount.Text = "Reconnecting to Dinbox for live TV and archive…";
                return;
            }
            catch (InvalidOperationException) { /* The WebView is no longer available. */ }
        }
        guideStatus = "Archive checks failed. Open Dinbox portal to check for a prompt or choose Reload.";
        UpdateGuideCount();
    }

    private void UpdateArchive(Channel channel, ArchiveEntry[]? items)
    {
        bool refresh = guideArchives.ContainsKey(channel.Key);
        guideArchives[channel.Key] = new(items, DateTime.UtcNow.AddSeconds(items == null ? 60 : 300));
        if (FilterFeed != null)
        {
            var matches = MatchingArchives();
            // The first result replaces the empty state. Rebuild on removals
            // so the details pane can move to a remaining channel.
            if ((matches.Length > 0 && guideChannels.Length == 0) || guideChannels.Except(matches).Any())
            {
                RenderGuide();
                return;
            }
            if (matches.Length > guideChannels.Length)
            {
                // Insert only new matches, in catalogue order. Preserve existing
                // buttons and keyboard focus while the rest of the scan runs.
                var existing = guideChannels.ToHashSet();
                for (int i = 0; i < matches.Length; i++)
                    if (!existing.Contains(matches[i])) GuideRows.Children.Insert(i, BuildChannelRow(matches[i]));
                guideChannels = matches;
                PaintSelection();
            }
            UpdateGuideCount();
            if (!refresh) return;
        }
        RefreshGuideRow(channel);
    }

    private void RefreshGuideRow(Channel channel)
    {
        // Replace only the affected row and any paired HD row, retaining scroll position.
        for (int i = 0; i < guideChannels.Length && i < GuideRows.Children.Count; i++)
        {
            var c = guideChannels[i];
            if (c != channel && !(ReplayGuide.UsesStandardFeed(c) && ArchiveEntry.Alternative(c, channels) == channel))
                continue;
            var row = (Grid)GuideRows.Children[i];
            var station = (Button)row.Children[0];
            var timeline = (Canvas)row.Children[1];
            bool hadFocus = row.IsKeyboardFocusWithin;
            channelButtons.Remove(station);
            foreach (var b in timeline.Children.OfType<Button>()) programmeButtons.Remove(b);
            nowMarkers.RemoveAll(marker => marker.Parent == timeline);
            if (selected.Channel == c)
            {
                var current = Schedule(c, windowStart, WindowEnd).FirstOrDefault(p =>
                    p.Start == selected.Start && p.End == selected.End && p.Show.Title == selected.Show.Title);
                selected = current ?? ProgrammeAtGuideTime(c);
            }
            GuideRows.Children.RemoveAt(i);
            var updated = BuildChannelRow(c);
            GuideRows.Children.Insert(i, updated);
            if (hadFocus) updated.Children[0].Focus();
        }
        PaintSelection();
    }

    private async Task PlayRecordingAsync(Programme programme)
    {
        if (archiveOpen || PlayerView.IsVisible || dinbox is not { } portal ||
            programme.Recording is not { } requested || programme.Channel.ParentalControl) return;
        var catalogue = channels;
        archiveOpen = true;
        GuideBody.IsEnabled = GuideBar.IsEnabled = false;
        ChannelCount.Text = $"Checking {programme.Channel.Name} · {requested.Title}…";
        try
        {
            // The portal holds only the last station's programme objects. Reload the
            // selected station and validate its exact recording before starting it.
            var fresh = await portal.ArchiveAsync(programme.Channel);
            if (portal != dinbox || catalogue != channels || PlayerView.IsVisible) return;
            var match = requested.Match(fresh ?? [], DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if (match == null || match.Id != requested.Id)
            {
                UpdateArchive(programme.Channel, fresh);
                ChannelCount.Text = fresh == null ? "Couldn’t check this replay. Try again or check the Dinbox portal." :
                    "This recording has changed or expired. Choose another ↺ programme.";
                return;
            }
            await PlayAsync(programme.Channel, match);
        }
        finally
        {
            GuideBody.IsEnabled = GuideBar.IsEnabled = true;
            archiveOpen = false;
            QueueArchives();
        }
    }
}
