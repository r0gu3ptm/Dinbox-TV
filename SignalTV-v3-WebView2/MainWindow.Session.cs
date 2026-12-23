using System.Windows;
using System.Windows.Threading;

namespace SignalTV;

public partial class MainWindow
{
    private enum View { Welcome, Connecting, SignIn, Guide, Portal, Player }
    private View view;
    private readonly DispatcherTimer connectionTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private long connectStarted;
    private bool checkingScreen, returningFromPortal;
    private int connectionVersion;
    private bool sessionRefreshTried;
    private LoginRefresh loginRefresh = new();
    private long? lastExpiryRefresh;
    private string? expiredLiveChannel;
    private bool restoringSession, restorePortal, expiryBlocked, expiryReported;

    private void ShowView(View next)
    {
        if (next != View.Player) CloseLiveTools();
        view = next;
        RefreshUpdatePanel();
        bool guide = next == View.Guide;
        bool interactive = next is View.Portal or View.SignIn;
        Welcome.Visibility = next is View.Welcome or View.Connecting ? Visibility.Visible : Visibility.Collapsed;
        LoginButton.Visibility = next == View.Welcome ? Visibility.Visible : Visibility.Collapsed;
        LoginProgress.Visibility = next == View.Connecting ? Visibility.Visible : Visibility.Collapsed;
        GuideBar.Visibility = guide ? Visibility.Visible : Visibility.Collapsed;
        GuideBody.Visibility = guide && channels.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        GuideLoading.Visibility = guide && channels.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        PortalButton.IsEnabled = guide && dinbox != null;
        // Hidden keeps the private WebView attached to this window and measured
        // while the welcome screen or the native guide is in front.
        PortalHost.Visibility = interactive ? Visibility.Visible : Visibility.Hidden;
        PlayerView.Visibility = next == View.Player ? Visibility.Visible : Visibility.Collapsed;
        if (interactive) dinbox?.FocusBrowser();
        connectionTimer.Interval = TimeSpan.FromMilliseconds(next is View.Guide or View.Player ? 2000 : 500);
        if (next == View.Welcome) connectionTimer.Stop();
        else connectionTimer.Start();
        QueueArchives();
    }

    private void OpenPortal(object sender, RoutedEventArgs e)
    {
        if (view != View.Guide || dinbox == null || archiveOpen) return;
        resumePending = resuming = false;
        ShowView(View.Portal);
    }

    private async void PortalBack()
    {
        if (view == View.SignIn) { Disconnect(); return; }
        if (view != View.Portal || returningFromPortal || dinbox is not { } portal) return;
        returningFromPortal = true;
        try
        {
            await portal.StopLiveAsync();
            if (view == View.Portal && portal == dinbox)
            {
                ShowView(View.Guide);
                RenderGuide();
                PortalButton.Focus();
            }
        }
        finally { returningFromPortal = false; }
    }

    private void CancelConnection(object sender, RoutedEventArgs e) => Disconnect();

    private void ClearCatalogue()
    {
        channels = [];
        ClearCategories();
        liveProgrammes = Array.Empty<Programme>().ToLookup(p => p.Channel.Key);
        guideArchives.Clear();
        listingChecks.Clear();
        replayFeeds.Clear();
        guideChannels = archiveCandidates = [];
        GuideRows.Children.Clear();
        channelButtons.Clear();
        programmeButtons.Clear();
        nowMarkers.Clear();
        ChannelSearch.Clear();
        ArchiveFilter.SelectedIndex = 0;
        DrawerList.ItemsSource = null;
        selected = null!;
        playingKey = null;
        replaying = false;
        archiveTimer.Stop();
    }

    private void Disconnect(string? problem = null)
    {
        dinbox?.Health.Write($"disconnect view={view} error={problem != null} duringAuthRefresh={restoringSession}");
        expiryReported = false;
        connectionVersion++;
        sessionRefreshTried = false;
        loginRefresh = new();
        lastExpiryRefresh = null;
        expiryBlocked = false;
        ClearSessionRestore();
        resumePending = resuming = false;
        SetFullscreen(false);
        HideOverlays();
        dinbox?.DetachPlayer(PlayerMount);
        var old = dinbox;
        dinbox = null;
        PortalHost.Child = null;
        old?.Dispose();
        ClearCatalogue();
        WelcomeText.Text = problem ?? "Watch your live channels, browse the TV guide and catch up on seven days of replays.";
        ShowView(View.Welcome);
        LoginButton.Focus();
    }

    private void BeginConnection()
    {
        expiryReported = false;
        connectionVersion++;
        loginRefresh.NavigationStarted();
        if (restoringSession && view == View.Player && dinbox?.RefreshingWithVideo == true)
        {
            // Keep the window, full-screen state, player and guide selection intact
            // through every redirect. Only a new catalogue can finish renewal.
            return;
        }
        if (view != View.Connecting) connectStarted = Environment.TickCount64;
        bool inline = !restoringSession && view is (View.SignIn or View.Portal);
        if (view == View.Player)
        {
            SetFullscreen(false);
            HideOverlays();
            dinbox?.DetachPlayer(PlayerMount);
        }
        if (channels.Length > 0) ClearCatalogue();
        resuming = false;
        dinbox?.SetConnected(false);
        GuideLoading.Text = "Signed in. Waiting for channels from Dinbox…";
        WelcomeText.Text = restoringSession ? "Your Dinbox session expired. Refreshing your connection…"
            : loginRefresh.Reconnecting
            ? "Signed in. Refreshing Dinbox for live TV and archive…"
            : "Connecting to Dinbox and loading your TV guide…";
        ShowView(inline ? View.SignIn : View.Connecting);
    }

    private void RequestInteraction()
    {
        if (restoringSession && view == View.Player && dinbox is { } portal)
        {
            portal.Health.Write("background-refresh-stopped reason=InteractionRequired");
            SetFullscreen(false);
            HideOverlays();
            portal.DetachPlayer(PlayerMount);
            ClearCatalogue();
            portal.SetConnected(false);
            ShowView(View.Connecting);
        }
        if (view != View.Connecting) return;
        if (restoringSession) dinbox?.Health.Write("auth-refresh-interaction-required");
        ClearSessionRestore();
        ShowView(View.SignIn);
    }

    private void ClearSessionRestore()
    {
        restoringSession = restorePortal = false;
        expiredLiveChannel = null;
    }

    private void RefreshExpiredSession(DinboxPortal portal)
    {
        bool firstObservation = !expiryReported;
        if (firstObservation)
        {
            portal.Health.Write($"auth-expired evidence=PortalExpiryDialog view={view} replay={replaying}");
            expiryReported = true;
        }
        if (archiveOpen || switchingChannel || returningFromPortal || restoringSession ||
            (view == View.Player && !BackButton.IsEnabled) ||
            view is not (View.Player or View.Portal or View.Guide)) return;
        long now = Environment.TickCount64;
        if (expiryBlocked || (lastExpiryRefresh is long previous && now - previous < 120000))
        {
            if (firstObservation || view != View.Portal) portal.Health.Write("auth-refresh-suppressed reason=RepeatedExpiry");
            expiryBlocked = true;
            // Leave a recurring prompt to the user instead of navigating in a loop.
            if (view == View.Player)
            {
                SetFullscreen(false);
                portal.DetachPlayer(PlayerMount);
                playingKey = null;
                replaying = false;
            }
            if (view != View.Portal) ShowView(View.Portal);
            return;
        }
        lastExpiryRefresh = now;
        expiryBlocked = true;
        restoringSession = sessionRefreshTried = true;
        restorePortal = view == View.Portal;
        expiredLiveChannel = view == View.Player && !replaying &&
            channels.Any(c => c.Key == playingKey && !c.ParentalControl) ? playingKey : null;
        resumePending = resuming = false;
        portal.Health.Write($"auth-refresh-start resumeLive={expiredLiveChannel != null}");
        if (expiredLiveChannel != null && portal.BeginNativeRefresh(expiredLiveChannel))
        {
            connectStarted = now;
            connectionTimer.Interval = TimeSpan.FromMilliseconds(500);
        }
        try { portal.RefreshSession(DinboxPortal.RefreshReason.AuthorizationExpired); }
        catch (InvalidOperationException) { Disconnect("Your session expired. Please reconnect to Dinbox."); }
    }

    private void CheckBackgroundRefresh(DinboxPortal portal, string? screen)
    {
        long elapsed = Environment.TickCount64 - connectStarted;
        if (!portal.RefreshingWithVideo || elapsed >= 30000 ||
            (screen is "\"login\"" or "\"prompt\"" && elapsed >= 3500))
        {
            RequestInteraction();
            return;
        }
        if (!portal.HasNewCatalogue(channels)) return;
        if (!channels.Any(c => c.Key == expiredLiveChannel && !c.ParentalControl))
        {
            portal.Health.Write("background-refresh-stopped reason=ChannelUnavailable");
            ClearSessionRestore();
            ShowGuide();
            return;
        }
        if (screen != "\"main\"") return;
        portal.Health.Write($"auth-refresh-complete evidence=CatalogueAndMenu channels={channels.Length}");
        portal.FinishNativeRefresh();
        ClearSessionRestore();
        DrawerStatus.Visibility = Visibility.Collapsed;
        connectionTimer.Interval = TimeSpan.FromSeconds(2);
    }

    private bool CanShowGuide(bool hasCatalogue)
    {
        switch (loginRefresh.SignedIn(hasCatalogue))
        {
            case LoginRefresh.Action.Show: return true;
            case LoginRefresh.Action.Wait: return false;
        }

        // Use the same portal and private WebView as the Reload button.
        // Count this as the session's recovery so archive checks cannot loop.
        sessionRefreshTried = true;
        connectStarted = Environment.TickCount64;
        WelcomeText.Text = "Signed in. Refreshing Dinbox for live TV and archive…";
        ShowView(View.Connecting);
        try { dinbox!.RefreshSession(DinboxPortal.RefreshReason.AfterLogin); }
        catch (InvalidOperationException)
        {
            Disconnect("Couldn’t refresh Dinbox. Please reconnect.");
        }
        return false;
    }

    private void Connected()
    {
        dinbox?.SetConnected(true);
        if (restoringSession && view == View.Connecting && channels.Length > 0)
        {
            bool portalView = restorePortal;
            string? key = expiredLiveChannel;
            dinbox?.Health.Write($"auth-refresh-complete evidence=CatalogueLoaded channels={channels.Length}");
            ClearSessionRestore();
            ShowView(portalView ? View.Portal : View.Guide);
            if (key != null && dinbox is { } portal &&
                channels.FirstOrDefault(c => c.Key == key && !c.ParentalControl) is { } channel)
                _ = ResumeAsync(portal, channel, afterExpiry: true);
            else if (key != null) dinbox?.Health.Write("auth-resume-skipped reason=ChannelUnavailable");
            return;
        }
        if (view is View.SignIn or View.Connecting || (view == View.Guide && GuideLoading.IsVisible && channels.Length > 0))
            ShowView(View.Guide);
    }

    // Observe only the portal's screen state. Dinbox keeps control of all
    // credentials, browser challenges and session data.
    private async void CheckConnection(object? sender, EventArgs args)
    {
        if (checkingScreen || dinbox is not { } portal) return;
        checkingScreen = true;
        int version = connectionVersion;
        var observedView = view;
        try
        {
            var screen = await portal.ScreenAsync();
            if (portal != dinbox || version != connectionVersion || view != observedView) return;
            if (screen is "\"main\"" or "\"player\"") expiryBlocked = expiryReported = false;
            if (restoringSession && view == View.Player)
            {
                CheckBackgroundRefresh(portal, screen);
                return;
            }
            if (portal.IndependentVideo && !switchingChannel && screen is ("\"login\"" or "\"prompt\""))
            {
                portal.Health.Write("independent-playback-stopped reason=PortalInteraction");
                SetFullscreen(false);
                portal.DetachPlayer(PlayerMount);
                playingKey = null;
                ShowView(View.Portal);
                return;
            }
            if (screen == "\"expired\"" && view is (View.Guide or View.Portal or View.Player))
            {
                RefreshExpiredSession(portal);
                return;
            }
            if (view == View.Portal && screen == "\"login\"")
            {
                Disconnect();
                return;
            }
            if (view is not (View.Connecting or View.SignIn)) return;
            if (screen == "\"main\"")
            {
                if (restoringSession && channels.Length == 0)
                {
                    if (Environment.TickCount64 - connectStarted >= 14000) RequestInteraction();
                    return;
                }
                // A signed-in account can have an empty or delayed catalogue.
                if (CanShowGuide(hasCatalogue: false)) Connected();
                else if (loginRefresh.Reconnecting && Environment.TickCount64 - connectStarted >= 14000)
                    RequestInteraction();
                return;
            }
            long elapsed = Environment.TickCount64 - connectStarted;
            if ((screen is "\"login\"" or "\"prompt\"" && elapsed >= 3500) || elapsed >= 14000)
                RequestInteraction();
            if (view == View.SignIn && screen == "\"login\"") loginRefresh.ManualLoginShown();
        }
        finally { checkingScreen = false; }
    }
}
