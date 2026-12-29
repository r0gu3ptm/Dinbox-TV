using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace SignalTV;

public partial class MainWindow : Window
{
    private const int VisibleMinutes = 180;
    private const int RowHeight = 52;
    private static readonly Brush Transparent = Brushes.Transparent;
    private static readonly Brush Tile = Colour("#1B2938");
    private static readonly Brush SelectedTile = Colour("#234840");
    private static readonly Brush DefaultLine = Colour("#243242");

    private readonly ViewingPreferences preferences;
    private HashSet<string> favourites => preferences.Favourites;
    private bool resumePending, resuming, saveWarning, archiveOpen;
    private readonly Dictionary<Button, Channel> channelButtons = [];
    private readonly Dictionary<Button, Programme> programmeButtons = [];
    private readonly List<Rectangle> nowMarkers = [];
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly DispatcherTimer edgeTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private WindowState? beforeFullscreen;
    private long hideBarAt, hideChannelsAt;
    private bool drawerFavourites, switchingChannel, replaying;
    private string? playingKey;
    private Channel[] channels = [];
    private ILookup<string, Programme> liveProgrammes = Array.Empty<Programme>().ToLookup(p => p.Channel.Key);
    private DinboxPortal? dinbox;
    private string? guideStatus;
    private DateTime windowStart = RoundToHalfHour(DateTime.Now);
    private Programme selected = null!; // Only valid while there is a subscribed catalogue.
    private bool favouritesOnly;
    private double viewportWidth;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source = (HwndSource)PresentationSource.FromVisual(this);
        WindowPlacement.FitWindow(this, source.Handle, startup: true);
        source.AddHook(CheckDisplayChange);
    }

    private IntPtr CheckDisplayChange(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int displayChanged = 0x007E, dpiChanged = 0x02E0, settingsChanged = 0x001A, setWorkArea = 0x002F;
        if (message is displayChanged or dpiChanged || message == settingsChanged && wParam == setWorkArea)
        {
            // Let Windows finish applying the new monitor bounds before clamping the restored window.
            Dispatcher.InvokeAsync(() =>
            {
                if (IsLoaded && beforeFullscreen == null)
                    WindowPlacement.FitWindow(this, hwnd, startup: false);
            });
        }
        return IntPtr.Zero;
    }

    private void FitControls(object sender, SizeChangedEventArgs e)
    {
        // Scale only the WPF controls that need the space. Keep the native video
        // and WebView surfaces at the full client resolution.
        var (width, height) = (e.NewSize.Width, e.NewSize.Height);
        if (width <= 0 || height <= 0) return;
        static Transform Fit(double ratio) => ratio >= 1 ? Transform.Identity : new ScaleTransform(ratio, ratio);
        bool compact = height < 600 || width < 900;
        GuideBody.Margin = compact ? new Thickness(14, 8, 14, 8) : new Thickness(28, 19, 28, 22);
        GuideNavigation.Margin = new Thickness(0, 0, 0, compact ? 7 : 15);
        ProgrammeDetails.Margin = new Thickness(0, 0, 0, compact ? 8 : 16);
        ProgrammeDetails.Padding = compact ? new Thickness(12, 6, 12, 6) : new Thickness(19, 14, 19, 14);
        ProgrammeTitle.FontSize = compact ? 22 : 29;
        ProgrammeDescription.TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap;
        // The guide's header takes 60 units. Reserve enough space below it for
        // navigation, the programme card, archive controls and scrollable rows.
        GuideBar.LayoutTransform = Fit(width / 850);
        UpdatePanel.LayoutTransform = Fit(width / 800);
        GuideBody.LayoutTransform = Fit(Math.Min(width / 870, Math.Max(0.5, (height - 60) / 410)));
        bool twoRows = width < 1170;
        foreach (var tools in new[] { LiveTools, FullTools })
        {
            DockPanel.SetDock(tools, twoRows ? Dock.Bottom : Dock.Right);
            tools.Margin = twoRows ? new Thickness(0, 7, 0, 0) : new Thickness(8, 0, 0, 0);
            tools.HorizontalAlignment = twoRows ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        }
        LiveSound.MaxWidth = FullSound.MaxWidth = width < 1310 ? 130 : 184;
        PlayerBar.LayoutTransform = Fit(width / 745);
        FullscreenControls.LayoutTransform = Fit((width - 36) / 740);
    }

    public MainWindow()
    {
#if DINBOX_STANDALONE
        if (Environment.GetCommandLineArgs() is [_, "--check-bundle"])
        {
            // Exercise first-run layout without reading this user's viewing history,
            // starting the updater or resuming a channel during installation.
            preferences = new();
            InitializeComponent();
            ShowInTaskbar = false;
            Opacity = 0;
            ShowActivated = false;
            Loaded += (_, _) => ShowView(View.Welcome);
            ContentRendered += CheckFirstRun;
            return;
        }
#endif
        preferences = ViewingPreferences.Load(ViewingPreferences.LocalFile);
        InitializeComponent();
        SetupWindowTools();
        SetupUpdates();
        ResumeToggle.IsChecked = preferences.ResumeLive;
        Loaded += (_, _) =>
        {
            ShowView(View.Welcome);
            clock.Start();
            if (preferences.ResumeLive && preferences.LastChannel != null)
            {
                resumePending = true;
                ConnectDinbox(this, new RoutedEventArgs());
            }
        };
        SetupLiveTools();
        connectionTimer.Tick += CheckConnection;
        archiveTimer.Tick += LoadVisibleArchives;
        clock.Tick += (_, _) => {
            if (view == View.Guide && channels.Length > 0) RefreshClock();
            QueueArchives();
            RefreshVisibleCategory();
        };
        edgeTimer.Tick += (_, _) => CheckPlayerEdge();
        Deactivated += (_, _) => { HideOverlays(); LiveMessage.IsOpen = false; };
        Activated += (_, _) => LiveMessage.IsOpen = PlayerView.IsVisible && MessageText.Text.Length > 0;
        Closing += (_, _) =>
        {
            edgeTimer.Stop();
            archiveTimer.Stop();
            HideOverlays();
            connectionTimer.Stop();
            dinbox?.Health.Write("app-closing");
            dinbox?.Dispose();
        };
        Closed += (_, _) => clock.Stop();
    }

#if DINBOX_STANDALONE
    private async void CheckFirstRun(object? sender, EventArgs e)
    {
        ContentRendered -= CheckFirstRun;
        bool ready = Welcome.IsVisible && LoginButton.IsVisible && LoginButton.IsEnabled &&
                     LoginButton.ActualWidth > 0 && LoginButton.ActualHeight > 0;
        Application.Current.Shutdown(ready ? await Standalone.CheckAsync(this) : 9);
    }
#endif

    private DateTime WindowEnd => windowStart.AddMinutes(VisibleMinutes);
    private double TimelineWidth => Math.Max(0, viewportWidth - StationColumn.Width.Value);
    private Brush Accent => (Brush)FindResource("Accent");
    private Brush Muted => (Brush)FindResource("Muted");
    private Style GuideStyle => (Style)FindResource("GuideButton");

    private static DateTime RoundToHalfHour(DateTime time) =>
        time.Date.AddMinutes((int)time.TimeOfDay.TotalMinutes / 30 * 30);

    private static SolidColorBrush Colour(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static string Time(DateTime value) => value.ToString("HH:mm", CultureInfo.CurrentCulture);

    private void ChangeTime(DateTime time)
    {
        windowStart = time;
        if (selected.End <= windowStart || selected.Start >= WindowEnd)
            selected = ProgrammeAtGuideTime(selected.Channel);
        RenderGuide();
    }

    private void PreviousDay(object sender, RoutedEventArgs e) => ChangeTime(windowStart.AddDays(-1));
    private void NextDay(object sender, RoutedEventArgs e) => ChangeTime(windowStart.AddDays(1));
    private void PreviousTime(object sender, RoutedEventArgs e) => ChangeTime(windowStart.AddMinutes(-90));
    private void NextTime(object sender, RoutedEventArgs e) => ChangeTime(windowStart.AddMinutes(90));

    private void JumpToNow(object sender, RoutedEventArgs e)
    {
        var now = DateTime.Now;
        ChangeTime(GuideStart(now));
        Select(ProgrammeAtGuideTime(selected.Channel));
    }

    private bool resettingFilters;

    private void ShowAllChannels(object sender, RoutedEventArgs e)
    {
        resettingFilters = true;
        try
        {
            favouritesOnly = false;
            ChannelSearch.Clear();
            ArchiveFilter.SelectedIndex = 0;
            GuideCategory.SelectedIndex = 0;
        }
        finally { resettingFilters = false; }
        ResetGuideResults();
    }

    private void ShowFavourites(object sender, RoutedEventArgs e)
    {
        favouritesOnly = true;
        ResetGuideResults();
    }

    private void ResetGuideResults()
    {
        if (resettingFilters) return;
        archiveScanStart = DateTime.UtcNow;
        GuideScroll.ScrollToTop();
        RenderGuide();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded)
            return;
        SearchHint.Visibility = ChannelSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ResetGuideResults();
    }

    private void ToggleFavourite(object sender, RoutedEventArgs e)
    {
        bool save = selected.Channel.ServiceId != null;
        if (!favourites.Add(selected.Channel.Key))
            favourites.Remove(selected.Channel.Key);
        RenderGuide();
        if (save) SaveViewing();
    }

    private void ChangeResume(object sender, RoutedEventArgs e)
    {
        preferences.ResumeLive = ResumeToggle.IsChecked == true;
        if (!preferences.ResumeLive) resumePending = resuming = false;
        SaveViewing();
    }

    private void SaveViewing()
    {
        if (preferences.Save(ViewingPreferences.LocalFile) || saveWarning) return;
        saveWarning = true;
        MessageBox.Show(this, "Dinbox TV couldn’t save your viewing preferences on this PC.",
            "Dinbox TV", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ManagePlayback(object sender, RoutedEventArgs e)
    {
        PlaybackDialog.Manage(this, preferences);
        SaveViewing();
        if (dinbox != null) dinbox.WebRewind = preferences.WebRewind;
    }

    private void ConnectDinbox(object sender, RoutedEventArgs e)
    {
        if (dinbox is null)
        {
            dinbox = new DinboxPortal(this) { WebRewind = preferences.WebRewind };
            ConnectTools(dinbox.PortalTools);
            dinbox.SetVolume(preferences.OutputVolume);
            dinbox.ReturnLiveRequested += async () => await BackToLiveAsync();
            dinbox.PauseRequested += async () => await ToggleLivePauseAsync();
            dinbox.TimelineRequested += async () => await OpenTimelineAsync();
            dinbox.RecordingEnded += async () => await ContinueRecordingAsync();
            dinbox.StepBackRequested += async () => await RewindProgrammeAsync(30);
            dinbox.StatsRequested += () => ToggleStats(this, new RoutedEventArgs());
            dinbox.GuideChanged += DisplayPortalData;
            dinbox.CatalogueUnavailable += message =>
            {
                GuideLoading.Text = message;
                if (restoringSession && view == View.Player) { RequestInteraction(); return; }
                if (view == View.Guide && channels.Length > 0)
                {
                    ClearCatalogue();
                    ShowView(View.Guide);
                }
            };
            dinbox.SessionReset += BeginConnection;
            dinbox.InteractiveLoginResponse += () =>
            {
                if (view == View.SignIn) loginRefresh.ManualLoginShown();
            };
            dinbox.InteractionNeeded += RequestInteraction;
            dinbox.BackRequested += PortalBack;
            dinbox.BrowserFailed += Disconnect;
            dinbox.ReplayConfirmed += (station, switched) =>
                replayFeeds[station.Key] = switched ? "SD" : ReplayGuide.Feed(station);
            dinbox.ReplaySourceChanged += (source, item) =>
            {
                if ((!replaying && watchingProgramme == null) || !PlayerView.IsVisible) return;
                PlaybackMode.Text = "↺  REPLAY · SD";
                PlayerLogo.DataContext = source;
                NowPlaying.Text = $"{source.Name}   ·   {item.Title}   ·   {item.Day} {item.TimeRange}";
            };
            dinbox.VideoStarted += key =>
            {
                if (pictureMode == PictureMode.Auto && qualityPair?.SD.Key == key) key = qualityPair.HD.Key;
                if (key == preferences.LastChannel || !channels.Any(c => c.ServiceId == key && !c.ParentalControl)) return;
                preferences.LastChannel = key;
                SaveViewing();
            };
            dinbox.PlayerFullscreenChanged += enabled =>
            {
                // VLC can put the window in fullscreen before the browser is fullscreen.
                if (enabled && beforeFullscreen.HasValue) LeavePlayerFullscreen();
                else SetFullscreen(enabled);
            };
            dinbox.ToggleNativeFullscreen += () =>
            {
                if (beforeFullscreen.HasValue) LeavePlayerFullscreen();
                else SetFullscreen(true);
            };
            dinbox.LiveNotice += message =>
            {
                if (message.Length == 0 && programmeMessage != null && MessageText.Text == programmeMessage) return;
                MessageText.Text = message;
                LiveMessage.IsOpen = message.Length > 0 && IsActive && PlayerView.IsVisible;
            };
            BeginConnection();
            PortalHost.Child = dinbox;
        }
    }

    private void DisplayPortalData(Channel[] live, IEnumerable<PortalGuide.Listing> listings, string? singleChannel)
    {
        if (live.Length == 0 || dinbox == null) return;
        if (!CanShowGuide(hasCatalogue: true)) return;
        string previous = channels.Length == 0 ? live[0].Key : selected.Channel.Key;
        bool first = channels.Length == 0;
        bool newList = !ReferenceEquals(channels, live);
        channels = live;
        if (newList && view == View.Player && !replaying && watchingProgramme == null && liveTimer.IsEnabled)
        {
            qualityPair = live.FirstOrDefault(c => c.Key == playingKey) is { } playing
                ? ChannelPair.Find(live, playing) : null;
            if (qualityPair == null) rollbackKey = expectedAudio = null;
            nextListings = 0;
            RenderTools();
        }
        if (newList)
        {
            _ = LoadCategoriesAsync();
            guideArchives.Clear();
            listingChecks.Clear();
            replayFeeds.Clear();
            if (first) windowStart = GuideStart(DateTime.Now);
        }
        var byId = channels.ToDictionary(c => c.Key);
        liveProgrammes = listings.Where(p => byId.ContainsKey(p.ChannelId))
            .Select(p => new Programme(byId[p.ChannelId], p.Show, p.Start, p.End))
            .ToLookup(p => p.Channel.Key);
        if (!newList && singleChannel != null)
        {
            if (view == View.Guide && byId.TryGetValue(singleChannel, out var station)) RefreshGuideRow(station);
            if (ChannelPanel.IsOpen) PopulateDrawer(false);
            return;
        }
        if (newList || selected.Recording == null)
            selected = ProgrammeAtGuideTime(byId.GetValueOrDefault(previous) ?? channels[0]);
        Connected();
        ArchiveHeading.Visibility = Visibility.Visible;
        ArchiveButton.Visibility = live.Any(c => !c.ParentalControl) ? Visibility.Visible : Visibility.Collapsed;
        ArchiveFilter.Visibility = ArchiveButton.Visibility;
        guideStatus = "Click ↺ to replay  ·  HD / SD = archive feed  ·  — none  ·  ? unconfirmed";
        if (newList)
        {
            favouritesOnly = false;
            ChannelSearch.Clear();
            GuideScroll.ScrollToTop();
        }
        if (ChannelPanel.IsOpen) PopulateDrawer(false);
        RenderGuide();
        if (resumePending && dinbox is { } portal)
        {
            if (preferences.ResumeTarget(live) is { } channel) _ = ResumeAsync(portal, channel);
            else resumePending = false;
        }
    }

    private async Task ResumeAsync(DinboxPortal portal, Channel channel, bool afterExpiry = false)
    {
        var reason = afterExpiry ? TuneReason.AuthorizationResume : TuneReason.StartupResume;
        portal.Health.Write($"resume-request reason={reason} target={PlaybackLog.ChannelNumber(channel)}");
        bool attempted = false;
        resumePending = false;
        resuming = true;
        try
        {
            // The catalogue can arrive before the portal has opened its main menu.
            for (int i = 0; i < 40; i++)
            {
                if (!resuming || portal != dinbox || view != View.Guide ||
                    !channels.Contains(channel) || (!afterExpiry && !preferences.ResumeLive)) return;
                if (await portal.ReadyForResumeAsync())
                {
                    if (resuming && portal == dinbox && view == View.Guide && channels.Contains(channel))
                    {
                        attempted = true;
                        await PlayAsync(channel, reason: reason);
                    }
                    return;
                }
                await Task.Delay(250);
            }
        }
        finally
        {
            if (!attempted) portal.Health.Write($"resume-skipped reason={reason} waitingForMenu={resuming && view == View.Guide}");
            resuming = false;
            QueueArchives();
        }
    }

    private async void WatchLive(object sender, RoutedEventArgs e)
    {
        if (selected.Recording != null) await PlayRecordingAsync(selected);
        else if (!PastListing(selected)) await PlayAsync(selected.Channel);
    }

    private async void OpenArchive(object sender, RoutedEventArgs e)
    {
        if (dinbox is not { } portal || PlayerView.IsVisible || archiveOpen) return;
        archiveOpen = true;
        try
        {
            var archive = new ArchiveWindow(this, portal, channels, selected.Channel);
            if (archive.ShowDialog() == true && portal == dinbox &&
                archive.Station is { } station && archive.Replay is { } item)
                await PlayAsync(station, item);
        }
        finally { archiveOpen = false; QueueArchives(); }
    }

    private void SetFullscreen(bool enabled)
    {
        if (enabled == beforeFullscreen.HasValue) return;
        if (enabled)
        {
            if (!PlayerView.IsVisible || !IsActive) return;
            beforeFullscreen = WindowState;
            PlayerBar.Visibility = Visibility.Collapsed;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            edgeTimer.Start();
        }
        else
        {
            edgeTimer.Stop();
            HideOverlays();
            var restore = beforeFullscreen.GetValueOrDefault();
            beforeFullscreen = null;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = restore;
            PlayerBar.Visibility = Visibility.Visible;
        }
    }

    // MouseMove does not bubble from the native WebView. Sample only during fullscreen
    // playback and convert screen pixels to this monitor's WPF coordinates.
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out System.Drawing.Point point);

    private void HideOverlays()
    {
        DrawerCategory.IsDropDownOpen = false;
        TimelinePopup.IsOpen = false;
        FullscreenBar.IsOpen = ChannelPanel.IsOpen = false;
    }

    private void CheckPlayerEdge()
    {
        if (IsActive && ChannelPanel.IsOpen && DrawerCategory.IsDropDownOpen)
        {
            hideChannelsAt = Environment.TickCount64 + 900;
            return;
        }
        if (IsActive && (TimelinePopup.IsOpen || FullSound.IsDropDownOpen || FullQuality.IsDropDownOpen ||
            FullWindowTools.IsMouseCaptureWithin))
        {
            hideBarAt = Environment.TickCount64 + 1000;
            return;
        }
        if (!IsActive || WindowState != WindowState.Maximized || !GetCursorPos(out var cursor))
        {
            HideOverlays();
            return;
        }
        var pos = PointFromScreen(new Point(cursor.X, cursor.Y));
        bool inside = pos.X >= 0 && pos.X < ActualWidth && pos.Y >= 0 && pos.Y < ActualHeight;
        long now = Environment.TickCount64;
        double band = FullscreenBar.IsOpen ? FullscreenBar.Child.RenderSize.Height + 8 : 10;
        if (inside && pos.Y <= band)
        {
            ChannelPanel.IsOpen = false;
            hideBarAt = now + 900;
            FullscreenBar.IsOpen = true;
            return;
        }
        double left = ChannelPanel.IsOpen ? ChannelPanel.Child.RenderSize.Width + 8 : 10;
        if (inside && pos.X <= left && !switchingChannel)
        {
            FullscreenBar.IsOpen = false;
            hideChannelsAt = now + 900;
            if (!ChannelPanel.IsOpen)
            {
                DrawerSearch.Clear();
                drawerFavourites = false;
                DrawerStatus.Visibility = Visibility.Collapsed;
                // Transfer keyboard focus out of WebView2's native child window before
                // focusing a WPF popup, which doesn't activate its own top-level window.
                PlayerMount.Focus();
                ChannelPanel.IsOpen = true;
                RefreshVisibleCategory();
                PopulateDrawer(true);
                DrawerSearch.Focus();
            }
        }
        if (now >= hideBarAt) FullscreenBar.IsOpen = false;
        if (now >= hideChannelsAt && !switchingChannel) ChannelPanel.IsOpen = false;
    }

    private void CloseChannels(object sender, RoutedEventArgs e) => ChannelPanel.IsOpen = false;

    private void FilterDrawer(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || !ChannelPanel.IsOpen || resettingFilters) return;
        if (sender == DrawerFavourites || sender == DrawerAll) drawerFavourites = sender == DrawerFavourites;
        if (sender == DrawerAll && DrawerSearch.Text.Length > 0)
        {
            resettingFilters = true;
            try { DrawerSearch.Clear(); }
            finally { resettingFilters = false; }
        }
        if (sender == DrawerAll && DrawerCategory.SelectedIndex > 0) { DrawerCategory.SelectedIndex = 0; return; }
        PopulateDrawer(true);
    }

    private void PopulateDrawer(bool scroll)
    {
        var rows = ChannelPicker.Rows(channels, liveProgrammes, favourites, replaying ? null : playingKey,
            DrawerSearch.Text, drawerFavourites, DateTime.Now, categoryMembers);
        DrawerCount.Text = rows.Length.ToString(CultureInfo.CurrentCulture);
        DrawerHint.Visibility = DrawerSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        PaintFilter(DrawerAll, !drawerFavourites && categoryMembers == null);
        PaintFilter(DrawerFavourites, drawerFavourites);
        DrawerEmpty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        DrawerEmpty.Text = categoryMessage ?? (drawerFavourites && favourites.Count == 0 ?
            "Add favourites from the TV guide to see them here." : "No matching channels.");
        DrawerList.ItemsSource = rows;
        if (scroll && rows.Length != 0)
            DrawerList.ScrollIntoView(rows.FirstOrDefault(r => r.Playing) ?? rows[0]);
    }

    private async void PickChannel(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ChannelRow row })
        {
            if (row.Playing) ChannelPanel.IsOpen = false;
            else await SwitchChannelAsync(row.Station);
        }
    }

    private async void RetryChannel(object sender, RoutedEventArgs e)
    {
        if (channels.FirstOrDefault(c => c.Key == playingKey) is { } channel)
            await SwitchChannelAsync(channel, TuneReason.ManualRetry);
    }

    private async Task SwitchChannelAsync(Channel channel, TuneReason reason = TuneReason.ChannelSwitch)
    {
        if (switchingChannel || dinbox is not { } portal || !BackButton.IsEnabled || !PlayerView.IsVisible) return;
        if (restoringSession)
        {
            DrawerStatus.Text = "Refreshing Dinbox. Try switching again in a moment.";
            DrawerStatus.Visibility = Visibility.Visible;
            return;
        }
        switchingChannel = true;
        DrawerStatus.Text = $"Tuning to {channel.Name}…";
        DrawerStatus.Visibility = Visibility.Visible;
        try
        {
            bool started = await portal.PlayAsync(channel, PlayerMount, reason: reason);
            if (!started) portal.Health.Write($"tune-failed reason={reason} target={PlaybackLog.ChannelNumber(channel)}");
            if (!PlayerView.IsVisible || dinbox != portal || !BackButton.IsEnabled) return;
            if (!started)
            {
                DrawerStatus.Text = $"Cannot tune to {channel.Name}. Check the player for a prompt.";
                hideChannelsAt = Environment.TickCount64 + 3000;
                return;
            }
            ChannelPanel.IsOpen = false;
            replaying = false;
            PlaybackMode.Text = "●  LIVE";
            playingKey = channel.Key;
            BindLiveTools(channel, reason);
            PlayerLogo.DataContext = channel;
            NowPlaying.Text = $"{channel.Number}   {channel.Name}";
            selected = ProgrammeAtGuideTime(channel);
        }
        finally { switchingChannel = false; }
    }

    private void ExitFullscreen(object sender, RoutedEventArgs e) => LeavePlayerFullscreen();

    private async void LeavePlayerFullscreen()
    {
        SetFullscreen(false);
        if (dinbox != null) await dinbox.ExitFullscreenAsync();
    }

    private async Task PlayAsync(Channel channel, ArchiveEntry? replay = null, TuneReason reason = TuneReason.Guide)
    {
        if (channel.ServiceId is null || dinbox is not { } portal || PlayerView.IsVisible) return;
        resuming = false;
        ShowView(View.Player);
        BackButton.IsEnabled = false;
        playingKey = channel.Key;
        PlayerLogo.DataContext = channel;
        replaying = replay != null;
        PlaybackMode.Text = replaying ? "↺  REPLAY" : "●  LIVE";
        NowPlaying.Text = $"{channel.Number}   {channel.Name}" +
            (replay == null ? "" : $"   ·   {replay.Title}   ·   {replay.Day} {replay.TimeRange}");
        bool started = await portal.PlayAsync(channel, PlayerMount, replay, reason);
        if (!started && replay == null) portal.Health.Write($"tune-failed reason={reason} target={PlaybackLog.ChannelNumber(channel)}");
        if (!PlayerView.IsVisible || dinbox != portal) return;
        BackButton.IsEnabled = true;
        if (started)
        {
            if (replay == null) BindLiveTools(channel, reason);
            return;
        }
        ShowGuide();
        ChannelCount.Text = $"Could not start {channel.Name}. Open Dinbox portal to check for a prompt or choose Reload.";
    }

    private async void ReturnToGuide(object sender, RoutedEventArgs e)
    {
        BackButton.IsEnabled = false;
        SetFullscreen(false);
        if (restoringSession && dinbox is { RefreshingWithVideo: true } portal)
        {
            portal.Health.Write("background-refresh-left reason=ReturnToGuide");
            expiredLiveChannel = null;
            if (portal.HasNewCatalogue(channels))
            {
                ClearSessionRestore();
                ShowGuide();
            }
            else
            {
                portal.DetachPlayer(PlayerMount);
                BeginConnection();
            }
            return;
        }
        if (dinbox != null) await dinbox.StopLiveAsync();
        ShowGuide();
    }

    private void ShowGuide()
    {
        SetFullscreen(false);
        dinbox?.DetachPlayer(PlayerMount);
        PlayerMount.Child = null;
        ShowView(View.Guide);
        if (channels.FirstOrDefault(c => c.Key == playingKey) is { } playing)
        {
            if (!favourites.Contains(playing.Key)) favouritesOnly = false;
            if (FilterFeed != null && !ReplayGuide.Matches(FilterFeed, BadgeFor(playing).Badge))
                ArchiveFilter.SelectedIndex = 0;
            if (!ChannelPicker.Matches(playing, ChannelSearch.Text.Trim())) ChannelSearch.Clear();
            if (!replaying || selected.Recording == null || selected.Channel != playing)
                selected = ProgrammeAtGuideTime(playing);
        }
        playingKey = null;
        replaying = false;
        RenderGuide();
        channelButtons.FirstOrDefault(pair => pair.Value == selected.Channel).Key?.Focus();
    }

    private void GuideScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (IsLoaded && SetViewportWidth())
            RenderGuide();
        else if (e.VerticalChange != 0 || e.ViewportHeightChange != 0)
            QueueArchives();
    }

    private bool SetViewportWidth()
    {
        double width = GuideScroll.ViewportWidth;
        if (!double.IsFinite(width) || width <= 0 || Math.Abs(width - viewportWidth) < 0.5)
            return false;
        viewportWidth = width;
        // Reserve space for logos and archive badges, then give the name
        // part of the extra width. Keep the rest for the three-hour timeline.
        StationColumn.Width = new GridLength(Math.Clamp(Math.Round(180 + width * 0.15), 304, 424));
        return true;
    }

    private void RenderGuide()
    {
        if (view != View.Guide || channels.Length == 0) return;
        DateHeading.Text = windowStart.ToString("ddd, d MMM", CultureInfo.CurrentCulture);
        GuideHeader.Width = viewportWidth;
        PaintFilter(AllButton, !favouritesOnly && categoryMembers == null);
        PaintFilter(FavouritesButton, favouritesOnly);
        GuideRows.Children.Clear();
        TimeHeader.Children.Clear();
        channelButtons.Clear();
        programmeButtons.Clear();
        nowMarkers.Clear();

        var visibleChannels = ChannelPicker.Filter(channels, categoryMembers, favourites, favouritesOnly, ChannelSearch.Text);
        var filter = FilterFeed;
        archiveCandidates = filter == null ? [] : visibleChannels.Where(c =>
            ReplayGuide.Candidate(c, filter, replayFeeds.GetValueOrDefault(c.Key))).ToArray();
        var rows = filter == null ? visibleChannels.ToArray() : MatchingArchives();
        guideChannels = rows;
        ProgrammeDetails.Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (rows.Length > 0 && !rows.Contains(selected.Channel))
            selected = ProgrammeAtGuideTime(rows[0]);
        else if (rows.Length > 0 && filter != null &&
                 !Schedule(selected.Channel, windowStart, WindowEnd).Contains(selected))
            selected = ProgrammeAtGuideTime(selected.Channel);
        if (TimelineWidth > 0)
        {
            DrawTimeHeader();
            foreach (var channel in rows)
                GuideRows.Children.Add(BuildChannelRow(channel));
        }

        if (rows.Length == 0)
        {
            GuideRows.Children.Add(new TextBlock
            {
                Foreground = Muted, Margin = new Thickness(18, 21, 18, 21),
                TextWrapping = TextWrapping.Wrap
            });
        }

        UpdateGuideCount();
        PaintSelection();
        QueueArchives();
    }

    private void PaintFilter(Button button, bool active)
    {
        button.Background = active ? SelectedTile : (Brush)FindResource("Panel");
        button.BorderBrush = active ? Accent : (Brush)FindResource("Border");
        button.Foreground = active ? Accent : (Brush)FindResource("Ink");
    }

    private double TimelinePosition(DateTime time) =>
        Math.Clamp((time - windowStart).TotalMinutes / VisibleMinutes, 0, 1) * TimelineWidth;

    private void DrawTimeHeader()
    {
        for (int offset = 0; offset < VisibleMinutes; offset += 30)
        {
            DateTime when = windowStart.AddMinutes(offset);
            var label = new TextBlock { Text = Time(when), FontSize = 12, Foreground = Muted };
            Canvas.SetTop(label, 8);
            Canvas.SetLeft(label, TimelinePosition(when) + 9);
            TimeHeader.Children.Add(label);
        }
        AddNowMarker(TimeHeader, 35);
    }

    private Grid BuildChannelRow(Channel channel)
    {
        var row = new Grid { Height = RowHeight };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = StationColumn.Width });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var station = new Button
        {
            Style = GuideStyle, Background = Transparent, BorderBrush = Transparent,
            Padding = new Thickness(9, 0, 9, 0),
            Margin = new Thickness(4, 2, channel.ServiceId == null ? 4 : 60, 2), Content = BuildChannelLabel(channel)
        };
        AutomationProperties.SetName(station, $"{channel.Number} {channel.Name}");
        if (channel.ServiceId != null) station.ToolTip = $"Watch {channel.Name} live";
        station.Click += async (_, _) =>
        {
            Select(ProgrammeAtGuideTime(channel));
            await PlayAsync(channel);
        };
        channelButtons.Add(station, channel);
        row.Children.Add(station);

        var timeline = new Canvas { ClipToBounds = true };
        Grid.SetColumn(timeline, 1);
        row.Children.Add(timeline);
        if (channel.ServiceId != null) AddArchiveBadge(row, channel);
        for (int offset = 0; offset < VisibleMinutes; offset += 30)
        {
            var divider = new Rectangle { Width = 1, Height = RowHeight, Fill = DefaultLine, IsHitTestVisible = false };
            Canvas.SetLeft(divider, TimelinePosition(windowStart.AddMinutes(offset)));
            timeline.Children.Add(divider);
        }

        foreach (var programme in Schedule(channel, windowStart, WindowEnd))
            timeline.Children.Add(BuildProgrammeButton(programme));
        AddNowMarker(timeline, RowHeight);
        return row;
    }

    private Programme ProgrammeAtGuideTime(Channel channel)
    {
        DateTime now = DateTime.Now;
        DateTime anchor = now >= windowStart && now < WindowEnd ? now : windowStart;
        return Schedule(channel, anchor, WindowEnd).FirstOrDefault()
            ?? Schedule(channel, windowStart, WindowEnd).FirstOrDefault()
            ?? new Programme(channel, new Show("No programme information", 0, ""), windowStart, WindowEnd);
    }

    private IEnumerable<Programme> Schedule(Channel channel, DateTime start, DateTime end) =>
        ReplayGuide.Merge(channel, liveProgrammes[channel.Key], guideArchives.GetValueOrDefault(channel.Key)?.Entries ?? [],
            start, end, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    private DockPanel BuildChannelLabel(Channel channel)
    {
        var label = new DockPanel { LastChildFill = true };
        label.Children.Add(new ChannelLogo { DataContext = channel, Margin = new Thickness(0, 0, 8, 0) });
        var description = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        description.Children.Add(new TextBlock
        {
            Text = channel.Name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight, LineHeight = 16, MaxHeight = 32,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        string favourite = favourites.Contains(channel.Key) ? "  ★" : "";
        description.Children.Add(new TextBlock
        {
            Text = $"{channel.Number}{favourite}  ·  {CategoryLabel(channel)}", FontSize = 11, Foreground = Muted,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight, LineHeight = 14,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        label.Children.Add(description);
        return label;
    }

    private Button BuildProgrammeButton(Programme programme)
    {
        double left = TimelinePosition(programme.Start);
        double width = TimelinePosition(programme.End) - left;
        string range = $"{Time(programme.Start)}–{Time(programme.End)}";
        bool replay = programme.Recording != null;
        string action = replay ? "↺ Replay" : PastListing(programme) ? "No recording listed" : "Programme details";
        var content = new StackPanel { MinWidth = 0 };
        content.Children.Add(new TextBlock
        {
            Text = (replay ? "↺  " : "") + programme.Show.Title, FontWeight = FontWeights.SemiBold,
            Foreground = replay ? Accent : (Brush)FindResource("Ink"),
            FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (width >= 102)
            content.Children.Add(new TextBlock { Text = range, Foreground = Muted, FontSize = 11 });
        var button = new Button
        {
            Style = GuideStyle, Width = Math.Max(1, width - 3), Height = RowHeight - 5,
            Content = content, ToolTip = $"{action} · {programme.Start:ddd d MMM} · {range}\n{programme.Show.Title}",
            Padding = new Thickness(width < 40 ? 2 : 9, 4, 2, 4)
        };
        AutomationProperties.SetName(button, $"{action}, {programme.Channel.Name}: {programme.Show.Title}, {range}");
        Canvas.SetTop(button, 2);
        Canvas.SetLeft(button, left + 1);
        button.Click += async (_, _) =>
        {
            Select(programme);
            if (replay) await PlayRecordingAsync(programme);
        };
        programmeButtons.Add(button, programme);
        return button;
    }

    private void AddNowMarker(Canvas target, double height)
    {
        var marker = new Rectangle
        {
            Width = 2, Height = height, Fill = Accent, IsHitTestVisible = false, Visibility = Visibility.Collapsed
        };
        nowMarkers.Add(marker);
        target.Children.Add(marker);
    }

    private void Select(Programme programme)
    {
        selected = programme;
        PaintSelection();
    }

    private void PaintSelection()
    {
        foreach (var (button, channel) in channelButtons)
        {
            bool active = channel == selected.Channel;
            button.Background = active ? SelectedTile : Transparent;
            button.BorderBrush = active ? Colour("#3D685F") : Transparent;
        }
        foreach (var (button, programme) in programmeButtons)
        {
            bool active = programme == selected;
            button.Background = active ? SelectedTile : Tile;
            button.BorderBrush = active ? Accent : DefaultLine;
        }
        RefreshClock();
    }

    private void RefreshClock()
    {
        DateTime now = DateTime.Now;
        double x = TimelinePosition(now);
        foreach (var marker in nowMarkers)
        {
            marker.Visibility = now >= windowStart && now < WindowEnd ? Visibility.Visible : Visibility.Collapsed;
            Canvas.SetLeft(marker, x);
        }

        ProgrammeTitle.Text = selected.Show.Title;
        ProgrammeDescription.Text = selected.Show.Description;
        ProgrammeState.Text = selected.Recording != null ? "↺  REPLAY" :
            selected.Show.Minutes == 0 && selected.Show.Title == "No programme information" ? "LIVE TV" :
            selected.Start <= now && now < selected.End ? "ON NOW" :
            selected.Start > now ? "UPCOMING" : "EARLIER";
        ProgrammeMeta.Text = $"{selected.Channel.Name}  ·  {CategoryLabel(selected.Channel)}  ·  " +
            $"{Time(selected.Start)}–{Time(selected.End)}";
        var next = Schedule(selected.Channel, selected.End, selected.End.AddHours(1)).FirstOrDefault();
        NextStart.Text = next is null ? "UP NEXT" : $"UP NEXT  ·  {Time(next.Start)}";
        NextTitle.Text = next?.Show.Title ?? "No upcoming listing";
        WatchButton.Visibility = selected.Channel.ServiceId is null ? Visibility.Collapsed : Visibility.Visible;
        WatchButton.Content = selected.Recording != null ? "Replay" : PastListing(selected) ? "No replay" : "Watch live";
        WatchButton.IsEnabled = selected.Recording?.Available(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) ?? !PastListing(selected);
        FavouriteButton.Content = favourites.Contains(selected.Channel.Key)
            ? "★  Remove favourite" : "☆  Add favourite";
    }
}
