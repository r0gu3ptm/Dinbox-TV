using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace SignalTV;

public partial class MainWindow
{
#if DINBOX_ONLINE
    private const bool InstalledEdition = true;
#else
    private const bool InstalledEdition = false;
#endif
    private readonly CancellationTokenSource updateLifetime = new();
    private readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private static string ChoiceFile => Path.Combine(Path.GetDirectoryName(ViewingPreferences.LocalFile)!,
        InstalledEdition ? "updates-installed.json" : "updates-standalone.json");
    private ReleaseOffer? update;
    private CancellationTokenSource? download;
    private bool checkingRelease, panelRequested, showOverPlayer;

    private void SetupUpdates()
    {
#if DINBOX_STANDALONE
        WelcomeUpdates.ToolTip = GuideUpdates.ToolTip = "Dinbox TV " + ReleaseOffer.Current;
        Loaded += async (_, _) =>
        {
            updateTimer.Start();
            await CheckReleaseAsync(false);
        };
        updateTimer.Tick += async (_, _) => await CheckReleaseAsync(false);
        Closing += (_, _) => { updateTimer.Stop(); updateLifetime.Cancel(); };
#else
        // Source builds cannot replace a published application.
        WelcomeUpdates.Visibility = GuideUpdates.Visibility = Visibility.Collapsed;
#endif
    }

    private void RefreshUpdatePanel()
    {
        bool player = view == View.Player;
        if (!player) showOverPlayer = false;
        UpdatePanel.Visibility = panelRequested && (view is View.Welcome or View.Guide ||
            player && showOverPlayer) ? Visibility.Visible : Visibility.Collapsed;
        PlayerUpdate.Visibility = player && panelRequested && !showOverPlayer
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowPlayerUpdate(object sender, RoutedEventArgs e)
    {
        showOverPlayer = true;
        RefreshUpdatePanel();
    }

    private void UpdateMessage(string title, string detail, bool choices = false)
    {
        panelRequested = true;
        UpdateHeading.Text = title;
        UpdateDetail.Text = detail;
        InstallRelease.Visibility = LaterRelease.Visibility = SkipRelease.Visibility =
            choices ? Visibility.Visible : Visibility.Collapsed;
        DismissRelease.Visibility = choices ? Visibility.Collapsed : Visibility.Visible;
        DismissRelease.Content = download == null ? "Close" : "Cancel";
        UpdateProgress.Visibility = download == null ? Visibility.Collapsed : Visibility.Visible;
        RefreshUpdatePanel();
    }

    private void HideUpdate()
    {
        update = null;
        panelRequested = showOverPlayer = false;
        RefreshUpdatePanel();
    }

    private void DismissUpdate(object sender, RoutedEventArgs e)
    {
        if (download != null) download.Cancel();
        else HideUpdate();
    }

    private void RemindLater(object sender, RoutedEventArgs e) => SaveDecision(false);
    private void SkipVersion(object sender, RoutedEventArgs e) => SaveDecision(true);

    private void SaveDecision(bool skip)
    {
        if (update == null) return;
        try
        {
            var choice = skip ? new UpdateChoice(Skip: update.Version.ToString()) :
                new UpdateChoice(RemindAfter: DateTimeOffset.UtcNow.AddDays(1));
            choice.Save(ChoiceFile);
            HideUpdate();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UpdateMessage("Unable to save your choice", "You may see this update again next time.");
        }
    }

    private async void CheckForUpdate(object sender, RoutedEventArgs e) => await CheckReleaseAsync(true);

    private async Task CheckReleaseAsync(bool manual)
    {
        if (checkingRelease || download != null || updateLifetime.IsCancellationRequested ||
            (!manual && panelRequested && update != null)) return;
        checkingRelease = true;
        WelcomeUpdates.IsEnabled = GuideUpdates.IsEnabled = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        if (manual) UpdateMessage("Checking GitHub…", "Current version " + ReleaseOffer.Current);
        try
        {
            var offer = await ReleaseUpdates.GitHub.LatestAsync(ReleaseOffer.Current, InstalledEdition, timeout.Token);
            if (updateLifetime.IsCancellationRequested || (!panelRequested && manual) || download != null) return;
            if (offer == null)
            {
                HideUpdate();
                if (manual) UpdateMessage("You're up to date", $"Dinbox TV {ReleaseOffer.Current} · No newer stable release.");
                return;
            }
            if (!manual && !UpdateChoice.Read(ChoiceFile).ShouldAsk(offer.Version, DateTimeOffset.UtcNow)) return;
            update = offer;
            string size = $"{offer.Size / 1_000_000d:F1} MB";
            UpdateMessage($"Dinbox TV {offer.Version} is available",
                InstalledEdition ? $"Setup is {size}. It downloads components and restarts the app." :
                $"Download {size} and restart Dinbox TV. Your settings will be kept.", true);
        }
        catch (Exception)
        {
            if (!updateLifetime.IsCancellationRequested && manual && panelRequested) UpdateMessage("Couldn’t check for updates", "Check your connection and try again later.");
        }
        finally
        {
            checkingRelease = false;
            WelcomeUpdates.IsEnabled = GuideUpdates.IsEnabled = download == null;
        }
    }

    private async void InstallUpdate(object sender, RoutedEventArgs e)
    {
        if (update is not { } offer || download != null || checkingRelease) return;
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token);
        attempt.CancelAfter(TimeSpan.FromMinutes(45));
        download = attempt;
        WelcomeUpdates.IsEnabled = GuideUpdates.IsEnabled = false;
        UpdateProgress.Value = 0;
        UpdateProgress.IsIndeterminate = false;
        UpdateMessage("Downloading Dinbox TV " + offer.Version, "Playback can continue until the update is verified.");
        Guid id = Guid.NewGuid();
        string? folder = null;
        bool sent = false;
        string? failure = null;
        try
        {
            var root = Path.GetDirectoryName(Environment.ProcessPath)!;
            folder = Path.Combine(root, ".dinbox-update-" + id.ToString("N"));
            Directory.CreateDirectory(folder);
            var progress = new Progress<int>(n => { if (download == attempt) UpdateProgress.Value = n; });
            string digest = await ReleaseUpdates.GitHub.DownloadAsync(offer, folder, progress, attempt.Token);
            UpdateProgress.IsIndeterminate = true;
            UpdateMessage("Verifying the update", "Dinbox TV will restart automatically after the checks pass.");
            await UpdateHandoff.ApplyAsync(id, digest, InstalledEdition, attempt.Token);
            sent = true;
        }
        catch (OperationCanceledException) { failure = "The update was cancelled or timed out."; }
        catch (InvalidDataException) { failure = "The release didn’t pass verification. Nothing was installed."; }
        catch (Exception) { failure = "Check the connection, free space and write access to the app folder."; }
        finally
        {
            download = null;
            if (!sent && folder != null)
            {
                try { File.Delete(Path.Combine(folder, offer.Asset)); Directory.Delete(folder, false); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            }
        }
        if (sent) { Application.Current.Shutdown(); return; }
        if (updateLifetime.IsCancellationRequested) return;
        WelcomeUpdates.IsEnabled = GuideUpdates.IsEnabled = true;
        UpdateMessage("Update not installed", failure!, true);
    }
}
