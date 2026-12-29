using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SignalTV;

internal sealed partial class DinboxPortal : DockPanel, IDisposable
{
    private readonly Window owner;
    internal WindowTools PortalTools { get; } = new() { Margin = new Thickness(10,6,0,0) };
    private readonly WebView2 browser = new();
    private readonly Border portalMount = new();
    private readonly Grid viewport = new() { Background = Brushes.Black, ClipToBounds = true };
    private bool template;
    private readonly TextBlock status = new() { Text = "Opening the Dinbox portal…", TextWrapping = TextWrapping.Wrap,
        Foreground = Brushes.WhiteSmoke, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button guide = new() { Content = "← Cancel" };
    private readonly Button reload = new() { Content = "Reload", IsEnabled = false };
    private readonly Button other = new() { Content = "Other portal", IsEnabled = false };
    private readonly TextBlock origin = new() { FontWeight = FontWeights.SemiBold };
    private readonly TextBlock progress = new() { Foreground = Brushes.LightSteelBlue, FontSize = 12 };
    private Uri current = PortalGuide.Home;
    private int configStatus, settingsStatus, windowsStatus, generalStatus, assetErrors;
    private bool? windowsIdentitySent;
    private bool closed;
    private int generation, catalogueRequest;
    private readonly Dictionary<(string, DateTime), PortalGuide.Listing> programmes = new();
    private readonly System.Windows.Threading.DispatcherTimer guideRefresh = new()
        { Interval = TimeSpan.FromMilliseconds(350) };
    private Channel[] channels = [];
    internal event Action<Channel[], IEnumerable<PortalGuide.Listing>, string?>? GuideChanged;
    internal event Action<string>? CatalogueUnavailable;
    internal event Action<bool>? PlayerFullscreenChanged;
    internal event Action? BackRequested;
    internal event Action? SessionReset;
    internal event Action? InteractiveLoginResponse;
    internal event Action? InteractionNeeded;
    internal event Action<string>? BrowserFailed;
    internal void SetConnected(bool connected)
    {
        guide.Content = connected ? "← TV guide" : "← Cancel";
        progress.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        if (connected && channels.Length == 0) status.Text = "Signed in. Waiting for channels…";
    }
    internal void FocusBrowser()
    {
        FitBrowser();
        if (!closed && IsVisible) browser.Focus();
    }
    internal Task<string?> ScreenAsync() => PlayerResultAsync("""
        const view = display.getCurrentScreenName();
        if (['login','auth','authorization','authentication','signin'].includes(view)) return 'login';
        // A final failure callback can arrive after Back stopped a guide tune.
        // It must never start playback again on the idle portal menu.
        if (view === 'main' && window[leftLive] > performance.now() &&
            app.player?.isActive?.() === false && isNetworkNotice()) dismissNetworkNotice();
        if (view !== 'main' || app.player?.isActive?.()) delete window[leftLive];
        if (activePopup()) {
            if (isAuthorizationExpired(view)) return 'expired';
            return 'prompt';
        }
        return view === 'main' || view === 'player' ? view : 'loading';
        """);
    internal event Action<string>? VideoStarted;
    internal Task<bool> RequestProgrammesAsync(Channel station, bool forQuality = false)
    {
        if (closed || (inPlayer && !forQuality) || station.ParentalControl || !channels.Contains(station) ||
            !int.TryParse(station.ServiceId, out int id) || id <= 0) return Task.FromResult(false);
        return RunPlayerAsync($$"""
            if (activePopup() || !app.data?.requestChannelPrograms) return false;
            app.data.requestChannelPrograms({cid:{{id}}, limit:6}, () => {});
            return true;
            """);
    }

    internal Task<bool> ReadyForResumeAsync() => RunPlayerAsync("""
        return display.getCurrentScreenName() === 'main' && !display.getCurrentPopupScreenName();
        """);

    // A catalogue can arrive while the portal's player and archive are still
    // unusable. Refresh only an idle main menu, never an interactive prompt.
    internal Task<bool> CanRefreshSessionAsync() => RunPlayerAsync("""
        if (display.getCurrentScreenName() !== 'main' || app.player?.isActive?.() !== false ||
            display.getLengthOfPopupHistory?.() !== 0) return false;
        const name = display.getCurrentPopupScreenName();
        if (!name) return true;
        // Dinbox sometimes retains the name of a closed popup. Require the
        // actual dialog to be hidden and empty before treating it as closed.
        const popup = app.popupScreen;
        const element = popup?.getSelfObject?.();
        return name === 'popup' && element?.getClientRects?.().length === 0 &&
            popup?.popupMessageElement?.textContent?.trim() === '' &&
            popup?.popupHeaderElement?.textContent?.trim() === '';
        """);

    internal PlaybackLog Health { get; } = new(PlaybackLog.LocalPath);
    internal enum RefreshReason { ManualReload, AuthorizationExpired, AfterLogin, ArchiveRecovery }
    internal void RefreshSession(RefreshReason reason)
    {
        Health.Write($"portal-refresh reason={reason}");
        browser.CoreWebView2.Navigate(current.AbsoluteUri);
    }
    private bool inPlayer;
    internal bool WebRewind { get; set; }

    internal DinboxPortal(Window owner)
    {
        this.owner = owner;
        Background = (Brush)owner.FindResource("Panel");
        var bar = new DockPanel { Margin = new Thickness(16,10,16,10) };
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(actions, Dock.Right);
        actions.VerticalAlignment = VerticalAlignment.Center;
        bar.SizeChanged += (_, e) => DockPanel.SetDock(actions, e.NewSize.Width < 1080 ? Dock.Bottom : Dock.Right);
        bar.Children.Add(actions);
        foreach (var button in new[] { guide, reload, other })
        {
            button.Style = (Style)owner.FindResource("ControlButton");
            button.Margin = new Thickness(10, 6, 0, 0);
            actions.Children.Add(button);
        }
        actions.Children.Add(PortalTools);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        origin.Foreground = (Brush)owner.FindResource("Accent");
        text.Children.Add(origin);
        text.Children.Add(status);
        text.Children.Add(progress);
        bar.Children.Add(text);
        DockPanel.SetDock(bar, Dock.Top);
        Children.Add(bar);
        browser.HorizontalAlignment = HorizontalAlignment.Center;
        browser.VerticalAlignment = VerticalAlignment.Center;
        viewport.SizeChanged += (_, _) => FitBrowser();
        viewport.MouseLeftButtonDown += (_, e) => {
            if (e.ClickCount == 2 && e.OriginalSource == viewport && nativeVideo != null)
                ToggleNativeFullscreen?.Invoke();
        };
        viewport.Children.Add(browser);
        portalMount.Child = viewport;
        Children.Add(portalMount);
        browser.CreationProperties = new CoreWebView2CreationProperties
        {
#if DINBOX_STANDALONE
            BrowserExecutableFolder = Standalone.BrowserFolder(),
#endif
            UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SignalTV", "PortalBrowser"),
            IsInPrivateModeEnabled = true
        };
        guideRefresh.Tick += (_, _) => {
            guideRefresh.Stop();
            if (closed || channels.Length == 0) return;
            GuideChanged?.Invoke(channels, programmes.Values, null);
        };
        guide.Click += (_, _) => BackRequested?.Invoke();
        reload.Click += (_, _) => RefreshSession(RefreshReason.ManualReload);
        other.Click += (_, _) => {
            Health.Write("portal-switch reason=User");
            browser.CoreWebView2.Navigate(Other.AbsoluteUri);
        };

        Loaded += Start;
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        Loaded -= Start;
        StopMonitoring("portal-disposed");
        Health.Write("portal-closed");
        guideRefresh.Stop();
        browser.Dispose();
    }

    private Uri Other => current == PortalGuide.Home ? PortalGuide.Alternate : PortalGuide.Home;

    private void FitBrowser()
    {
        if (closed || viewport.ActualWidth <= 0 || viewport.ActualHeight <= 0) return;
        if (nativeVideo != null || rewindView != null)
        {
            // Keep the signed-in document active while VLC owns the visible surface.
            browser.Width = browser.Height = 1;
            browser.HorizontalAlignment = HorizontalAlignment.Left;
            browser.VerticalAlignment = VerticalAlignment.Top;
            return;
        }
        browser.HorizontalAlignment = HorizontalAlignment.Center;
        browser.VerticalAlignment = VerticalAlignment.Center;
        double zoom = template ? PortalGuide.FitZoom(viewport.ActualWidth, viewport.ActualHeight) : 1;
        browser.Width = template ? PortalGuide.CanvasWidth * zoom : viewport.ActualWidth;
        browser.Height = template ? PortalGuide.CanvasHeight * zoom : viewport.ActualHeight;
        if (browser.CoreWebView2 != null && Math.Abs(browser.ZoomFactor - zoom) > 0.00001)
            browser.ZoomFactor = zoom;
    }

    // Move the existing signed-in WebView, keeping the portal's own player and PIN checks.
    internal async Task<bool> PlayAsync(Channel channel, Border mount, ArchiveEntry? replay = null,
        TuneReason reason = TuneReason.Guide)
    {
        if (closed || !template || !channels.Contains(channel) ||
            !int.TryParse(channel.ServiceId, out var id) || id <= 0) return false;
        int page = generation;
        bool switching = inPlayer;
        if (replay != null && (switching || channel.ParentalControl ||
            !replay.Available(DateTimeOffset.UtcNow.ToUnixTimeSeconds()))) return false;
        bool allowHttp = replay == null && HttpChoices.Local.AllowHttpFallback;
        // Reloading the portal destroys its video element. Give authorised live
        // HLS its own decoder even for HD channels that WebView2 can decode.
        bool vlc = LivePlaylist.CanUseNative(replay != null, channel.ParentalControl) && NativeVideo.Available;
        string startPlayer = replay != null ? ReplayScript(replay, ArchiveEntry.IsHD(channel.Name)) : $$"""
            if (display.getCurrentScreenName() !== 'player') display.showScreen('player', true);
            const allowNative = {{(vlc ? "true" : "false")}};
            {{ConfigureLive}}
            screen.playChannel(false);
            """;
        try
        {
            if (switching && mount.Child != viewport) return false;
            var result = await RunPlayerAsync($$"""
                const id = {{id}};
                if (activePopup() || !screen.resetCategory(id) ||
                    Number(screen.getChannel()?.id) !== id) return false;
                {{startPlayer}}
                const key = Symbol.for('SignalTV.playerEvents');
                if (window[key] && !window[key].signal.aborted) return true;
                const events = window[key] = new AbortController();
                const style = document.createElement('style');
                style.textContent = 'html,body{overflow:hidden!important}';
                document.head.appendChild(style);
                events.signal.addEventListener('abort', () => style.remove(), {once:true});
                window.addEventListener('dblclick', e => {
                    if (!e.isTrusted || e.button !== 0 || display.getCurrentScreenName() !== 'player' ||
                        activePopup() ||
                        e.target.closest('button, a, input, select, textarea, [role="button"]')) return;
                    e.preventDefault();
                    e.stopImmediatePropagation();
                    const change = document.fullscreenElement ? document.exitFullscreen() :
                        document.documentElement.requestFullscreen();
                    change.catch(() => {});
                }, { capture: true, signal: events.signal });
                return true;
                """);
            if (!result || closed || page != generation || switching != inPlayer) return false;
            currentReplay = replay;
            if (replay == null) StartMonitoring(id, vlc, allowHttp, channel, reason);
            else _ = CheckReplayAsync(channel, replay, page);
            if (switching)
            {
                browser.Focus();
                return true;
            }
            // Keep the portal menu off the viewing surface while the player initializes.
            portalMount.Child = null;
            mount.Child = viewport;
            inPlayer = true;
            mount.UpdateLayout();
            FitBrowser();
            browser.Focus();
            return true;
        }
        catch (InvalidOperationException) { return false; }
    }

    internal void DetachPlayer(Border mount)
    {
        currentReplay = null;
        StopMonitoring("player-detached");
        if (mount.Child != viewport) return;
        inPlayer = false;
        mount.Child = null;
        if (!closed) portalMount.Child = viewport;
    }

    internal Task<bool> ExitFullscreenAsync() => RunPlayerAsync("""
        if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
        return true;
        """);

    internal Task<bool> StopLiveAsync()
    {
        currentReplay = null;
        StopMonitoring("return-to-guide");
        return RunPlayerAsync("""
        if (window[Symbol.for('SignalTV.live')]) {
            window[leftLive] = performance.now() + 20000;
            if (isNetworkNotice()) dismissNetworkNotice();
        }
        window[Symbol.for('SignalTV.live')]?.dispose();
        window[Symbol.for('SignalTV.playerEvents')]?.abort();
        if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
        // Stop first so that leaving the player cannot suspend and later restore the old channel.
        if (app.player.isActive()) app.player.stop();
        if (display.getCurrentScreenName() === 'player' && !activePopup())
            display.showScreen('main', true);
        return true;
        """);
    }

    private async Task<bool> RunPlayerAsync(string command) => await PlayerResultAsync(command) == "true";

    private async Task<string?> PlayerResultAsync(string command)
    {
        if (closed || !template || browser.CoreWebView2 is not { } core) return null;
        try
        {
            var script = $$"""
                (() => {
                    if (location.origin !== {{JsonSerializer.Serialize(current.GetLeftPart(UriPartial.Authority))}} ||
                        !location.pathname.startsWith('/templates/')) return false;
                    const app = window.App, display = app?.display, screen = app?.playerScreen;
                    if (!display || !screen) return false;
                    const dismissedNotice = Symbol.for('SignalTV.dismissedReconnect');
                    const failedArchive = Symbol.for('SignalTV.failedArchive');
                    const leftLive = Symbol.for('SignalTV.leftLive');
                    // The live monitor and session timer must agree even when
                    // the portal has already sent the player back to its menu.
                    function isAuthorizationExpired(view) {
                        if (!['main','player'].includes(view) ||
                            display.getCurrentPopupScreenName() !== 'popup' ||
                            display.getLengthOfPopupHistory?.() !== 1) return false;
                        const dialog = app.popupScreen?.getSelfObject?.();
                        if (!dialog?.getClientRects?.().length ||
                            dialog.querySelector?.('input,textarea,[contenteditable=true]')) return false;
                        const lines = dialog.innerText?.split('\n').map(s => s.trim()).filter(Boolean) || [];
                        return lines.includes('Error') && lines.includes('Refresh') &&
                            lines.includes('The authorization key has expired and needs to be refreshed.');
                    }
                    function isNetworkNotice() {
                        if (display.getCurrentPopupScreenName() !== 'popup' ||
                            display.getLengthOfPopupHistory?.() !== 1) return false;
                        const popup = app.popupScreen;
                        const box = popup?.getSelfObject?.();
                        if (!box?.getClientRects?.().length || box.querySelector?.('input,textarea,[contenteditable=true]'))
                            return false;
                        const messages = [
                            'The network connection was lost. Please wait while the system tries to reconnect to the video.',
                            'Error connecting to the video server. Please wait while the system tries to reconnect to the video.'
                        ];
                        const lines = box.innerText?.split('\n').map(s => s.trim()) || [];
                        const title = popup.popupHeaderElement?.textContent?.trim();
                        const message = popup.popupMessageElement?.textContent?.trim().replace(/\s+/g, ' ');
                        return (title ? title === 'Error' : lines.includes('Error')) &&
                            messages.some(text => message ? message === text : lines.includes(text)) &&
                            typeof popup.hide === 'function';
                    }
                    function dismissNetworkNotice() {
                        app.popupScreen.hide(true);
                        window[dismissedNotice] = app.popupScreen;
                    }
                    function pinPanel(name) {
                        if (typeof name !== 'string' || name.replace(/[^a-z_]/ig,'') !== 'codeinput') return null;
                        return (app[name+'Screen'] || app.codeInputScreen)?.getSelfObject?.();
                    }
                    function activePopup() {
                        const name = display.getCurrentPopupScreenName();
                        // Dinbox may retry a failed archive request after the player
                        // has stopped. Acknowledge only its exact reconnect message.
                        const failed = window[failedArchive];
                        if (name === 'popup' && failed && performance.now() < failed.until &&
                            display.getLengthOfPopupHistory?.() === 1 &&
                            (!app.player.isActive() || Number(screen.getProgram()?.id) === failed.id)) {
                            const reconnect = 'The network connection was lost. Please wait while the system tries to reconnect to the video.';
                            const lines = app.popupScreen?.getSelfObject?.()?.innerText?.split('\n').map(s => s.trim());
                            if (lines?.includes('Error') && lines.includes(reconnect)) {
                                app.popupScreen.hide(true);
                                window[dismissedNotice] = app.popupScreen;
                            }
                        }
                        // The portal can retain the name after closing a reconnect notice.
                        // Require both an empty stack and cleared text on the same dialog.
                        if (name === 'popup' && app.popupScreen && window[dismissedNotice] === app.popupScreen &&
                            display.getLengthOfPopupHistory?.() === 0 &&
                            app.popupScreen.popupMessageElement?.textContent?.trim() === '' &&
                            app.popupScreen.popupHeaderElement?.textContent?.trim() === '') return '';
                        delete window[dismissedNotice];
                        // The portal may retain the code input screen name and its text
                        // after acceptance. A stacked, visible or focused dialog is active.
                        const panel = pinPanel(name);
                        if (panel && display.getLengthOfPopupHistory?.() === 0 &&
                            panel.getClientRects?.().length === 0 && !panel.contains(document.activeElement)) return '';
                        return name;
                    }
                    {{command}}
                })()
                """;
            return await core.ExecuteScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception) { return null; } // The user may have closed or reloaded the portal.
    }

    private void UpdateProgress()
    {
        string Describe(int code) => code == 0 ? "waiting" : $"HTTP {code}";
        var identity = windowsIdentitySent switch
        {
            true => "   ·   Dinbox TV for Windows",
            false => "   ·   Portal defaults",
            null => ""
        };
        var stages = windowsStatus == 0 ? $"Settings {Describe(settingsStatus)}"
            : $"Windows settings {Describe(windowsStatus)}" +
              (generalStatus == 0 ? "" : $"   ·   General settings {Describe(generalStatus)}");
        progress.Text = $"Configuration {Describe(configStatus)}   ·   {stages}" + identity +
            (assetErrors > 0 ? $"   ·   {assetErrors} failed script requests" : "");
    }

    private async Task ShowSettingsErrorAsync(CoreWebView2WebResourceResponseView response, int page)
    {
        var code = response.StatusCode;
        var phase = windowsStatus != 0 && generalStatus == 0 ? "the first settings request" :
            generalStatus != 0 ? "the general settings request" : "setup";
        status.Text = $"Dinbox returned HTTP {code} during {phase}. Sign-in is unavailable.";
        try
        {
            // Only an error on the public settings request. Never display URLs, headers or raw content.
            using var stream = await response.GetContentAsync();
            if (stream == null || closed || generation != page) return;
            var buffer = new byte[16385];
            int n = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false);
            if (n == 0 || n == buffer.Length || closed || generation != page || settingsStatus != code) return;
            using var data = JsonDocument.Parse(buffer.AsMemory(0, n));
            var root = data.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (root.TryGetProperty("error", out var error) && int.TryParse(error.ToString(), out var number))
                progress.Text += $"   ·   Portal error {number}";
            foreach (string key in new[] { "error_message", "message", "error_description", "detail" })
            {
                if (!root.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String) continue;
                string reason = value.ToString().Trim();
                if (reason.Length is < 2 or > 120 || reason.Any(c =>
                    !char.IsLetter(c) && !" -.,!?'()".Contains(c))) continue;
                status.Text = $"Setup failed (HTTP {code}). Dinbox says “{reason}”";
                break;
            }
        }
        catch (Exception) { /* Keep the HTTP status for a non-JSON or unavailable response. */ }
    }

    private async void Start(object sender, RoutedEventArgs args)
    {
        Loaded -= Start;
        try
        {
            await browser.EnsureCoreWebView2Async();
            if (closed) return;
            var core = browser.CoreWebView2;
            core.IsMuted = outputVolume == 0;
            core.DOMContentLoaded += (_, _) =>
            {
                if (!closed && template) _ = ApplyWebVolumeAsync(browser);
            };
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;
            core.ContainsFullScreenElementChanged += (_, _) =>
            {
                if (!closed && inPlayer && template && nativeVideo == null && rewindView == null)
                    PlayerFullscreenChanged?.Invoke(core.ContainsFullScreenElement);
            };
            await core.AddScriptToExecuteOnDocumentCreatedAsync(SignalIdentity.DocumentInterface());
            if (closed) return;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) || !PortalGuide.IsPortal(target))
                {
                    e.Cancel = true;
                    status.Text = "The page tried to leave the Dinbox portal. Navigation stopped.";
                    return;
                }
                generation++;
                Health.Write($"portal-navigation nav={e.NavigationId} redirected={e.IsRedirected}");
                if (!RefreshingWithVideo) StopMonitoring("portal-navigation");
                template = target.AbsolutePath.StartsWith("/templates/", StringComparison.Ordinal);
                FitBrowser();
                current = target.Host == PortalGuide.Home.Host ? PortalGuide.Home : PortalGuide.Alternate;
                origin.Text = current.Host + "   ·   Private browser";
                other.Content = "Try " + Other.Host;
                configStatus = settingsStatus = windowsStatus = generalStatus = assetErrors = 0;
                windowsIdentitySent = null;
                UpdateProgress();
                channels = [];
                guideRefresh.Stop();
                programmes.Clear();
                status.Text = "Complete any browser check or login below.";
                SessionReset?.Invoke();
            };
            core.NavigationCompleted += (_, e) =>
            {
                FitBrowser();
                if (closed) return;
                Health.Write($"navigation-complete nav={e.NavigationId} success={e.IsSuccess} http={e.HttpStatusCode}" +
                    (e.IsSuccess ? "" : $" error={e.WebErrorStatus}"));
                // A browser check can first return 403 and then complete by itself.
                // The connection timer exposes it inline if interaction is necessary.
                if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled &&
                    e.HttpStatusCode != 403)
                {
                    status.Text = "The portal could not load. Check your connection and choose Reload.";
                    InteractionNeeded?.Invoke();
                }
                if (IsVisible && !RefreshingWithVideo) browser.Focus();
            };
            core.WebResourceResponseReceived += OnResponse;
            core.AddWebResourceRequestedFilter("https://*/*.ts*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += SupplySegment;
            core.ProcessFailed += (_, e) =>
            {
                if (!closed) Health.Write($"browser-failure kind={e.ProcessFailedKind}");
                if (!closed && e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                {
                    StopMonitoring("browser-exit");
                    other.IsEnabled = reload.IsEnabled = false;
                    BrowserFailed?.Invoke("The Dinbox browser stopped. Log in again to reconnect.");
                }
            };
            other.IsEnabled = reload.IsEnabled = true;
            Health.Write("portal-open");
            core.Navigate(PortalGuide.Home.AbsoluteUri);
        }
        catch (Exception)
        {
            if (!closed) BrowserFailed?.Invoke("Couldn’t start the browser. Check the Microsoft Edge WebView2 Runtime and try again.");
        }
    }

    private async void OnResponse(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        if (closed) return;
        int page = generation;
        try
        {
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri) ||
                !PortalGuide.IsPortal(uri) || uri.Host != current.Host) return;
            // The embedded form can be submitted between screen polls. Only
            // observe the path while visible. The response alone proves nothing.
            if (uri.AbsolutePath.TrimEnd('/') == SignalIdentity.LoginPath)
            {
                if (IsVisible && !inPlayer) InteractiveLoginResponse?.Invoke();
                return;
            }
            if (uri.AbsolutePath == "/client.js")
            {
                configStatus = e.Response.StatusCode;
                UpdateProgress();
            }
            else if (SignalIdentity.IsSettings(uri))
            {
                windowsIdentitySent = SignalIdentity.IsConfirmed(uri);
                settingsStatus = e.Response.StatusCode;
                if (windowsIdentitySent == true)
                {
                    if (System.Web.HttpUtility.ParseQueryString(uri.Query)["device"] == SignalIdentity.WindowsProfile)
                    {
                        windowsStatus = settingsStatus;
                        generalStatus = 0;
                    }
                    else generalStatus = settingsStatus;
                }
                else windowsStatus = generalStatus = 0;
                UpdateProgress();
                if (settingsStatus >= 400)
                {
                    InteractionNeeded?.Invoke();
                    await ShowSettingsErrorAsync(e.Response, page);
                }
                else if (settingsStatus == 200)
                    status.Text = "Complete any sign-in request below.";
                return;
            }
            else if (uri.AbsolutePath.EndsWith(".js", StringComparison.OrdinalIgnoreCase) &&
                     e.Response.StatusCode >= 400)
            {
                assetErrors++;
                UpdateProgress();
            }
            var feed = PortalGuide.Route(uri);
            if (feed == PortalGuide.Feed.None) return;
            bool list = feed == PortalGuide.Feed.Channels;
            int request = list ? ++catalogueRequest : catalogueRequest;
            if (e.Response.StatusCode != 200)
            {
                if (list)
                {
                    status.Text = $"The portal returned HTTP {e.Response.StatusCode} for the channel list.";
                    CatalogueUnavailable?.Invoke("Couldn’t load channels. Open Dinbox portal and choose Reload.");
                }
                return;
            }
            using var stream = await e.Response.GetContentAsync();
            if (closed || page != generation || stream == null) return;
            using var data = new MemoryStream();
            byte[] buffer = new byte[65536];
            int n;
            while ((n = await stream.ReadAsync(buffer)) != 0)
            {
                if (closed || page != generation) return;
                if (data.Length + n > 24 * 1024 * 1024) throw new InvalidDataException();
                data.Write(buffer, 0, n);
            }
            if (closed || page != generation || (list && request != catalogueRequest)) return;
            var bytes = data.GetBuffer().AsMemory(0, (int)data.Length);
            if (list)
            {
                var catalogue = await Task.Run(() => PortalGuide.Catalogue(PortalGuide.Parse(bytes)));
                if (closed || page != generation || request != catalogueRequest) return;
                channels = catalogue.Channels;
                status.Text = $"{channels.Length} visible subscribed channels out of {catalogue.Total} returned." +
                    (catalogue.Unconfirmed > 0 ? $" Subscription status missing for {catalogue.Unconfirmed}." : "");
                if (channels.Length == 0)
                {
                    guideRefresh.Stop();
                    programmes.Clear();
                    CatalogueUnavailable?.Invoke("Dinbox returned no subscribed channels. Check your account in Dinbox portal.");
                    InteractionNeeded?.Invoke();
                    return;
                }
            }
            else
            {
                var listings = await Task.Run(() => PortalGuide.Programmes(PortalGuide.Parse(bytes), uri).ToArray());
                if (closed || page != generation || listings.Length == 0) return;
                foreach (var item in listings)
                    programmes[(item.ChannelId,item.Start)] = item;
                if (feed == PortalGuide.Feed.SingleChannel && channels.Length > 0 && !guideRefresh.IsEnabled)
                {
                    GuideChanged?.Invoke(channels, programmes.Values, listings[0].ChannelId);
                    return;
                }
            }
            if (list || channels.Length > 0) guideRefresh.Start();
        }
        catch (Exception)
        {
            if (!closed && page == generation)
                status.Text = "Dinbox TV could not read the portal’s TV data. You can still use the portal here.";
        }
    }
}
