# Dinbox TV for Windows

An independent Windows x64 client for Dinbox subscribers. Sign in through the Dinbox portal to browse your channel guide, watch live TV and replay available programmes. Channel access, picture quality and archive availability depend on your subscription and the provider.

See the [project history](PROJECT_HISTORY.md) for release milestones, playback fixes, test results and the release checklist.

## Dinbox TV 1.1.12 for Windows x64

[Download the standalone app](https://github.com/r0gu3ptm/Dinbox-TV/releases/download/v1.1.12/DinboxTV.exe) or [download the online installer](https://github.com/r0gu3ptm/Dinbox-TV/releases/download/v1.1.12/DinboxTV-OnlineSetup.exe).

[Version 1.1.12](https://github.com/r0gu3ptm/Dinbox-TV/releases/tag/v1.1.12) adds an **Always on top** pin and an app volume slider. Click the speaker to mute or restore the last level. In full screen, move the pointer to the top edge. Both editions remember these settings.

When you pause live TV on a channel with a Dinbox recording, the app prepares the recording in the background for faster **Resume**. This uses some data while paused. If the recording is no longer ready, the app requests a fresh link at the saved position.

[Version 1.1.11](https://github.com/r0gu3ptm/Dinbox-TV/releases/tag/v1.1.11) centres the window on the display where it opens and fits it inside the space left by the Windows taskbar. On smaller laptop screens or at higher display scaling, the guide uses tighter spacing and the playback controls adjust to the available width. Maximise the window to give the guide more space.

[Version 1.1.10](https://github.com/r0gu3ptm/Dinbox-TV/releases/tag/v1.1.10) brings the Dinbox portal’s TV categories to the guide and full-screen channel list. Both editions also fix Pause in wide windows and keep the video centred on black when you resize the window.

Choose **All categories** to filter the guide and full-screen list together. **All channels** clears filters in the current view and restores the full subscribed lineup. When a known channel is missing from every portal group, the app can include it locally in an existing category. Dinbox’s own assignments take priority on refresh.

The online installer checks the sign-in screen, logos, included VLC player, decoders and WebView2 before installing files. Setup offers to open the app when it finishes. Neither edition requires a separate VLC installation.

**Updating from an older standalone version** — If the old app reopens after an update attempt, close it and download the [1.1.12 standalone EXE](https://github.com/r0gu3ptm/Dinbox-TV/releases/download/v1.1.12/DinboxTV.exe). Use the new file going forward. Your local settings and favourites stay with your Windows account.

## Live TV and archive recovery

[Version 1.1.8](https://github.com/r0gu3ptm/Dinbox-TV/releases/tag/v1.1.8) extends automatic archive recovery to all compatible live channels. If the live playlist returns HTTP 402, Dinbox TV checks the current recording for matching video and audio. When they match, VLC can keep playing from the archive until the live feed returns.

Leave adaptive downloading enabled and use HTTPS. Press **Ctrl+I** during playback to see the recovery status. If a matching recording is unavailable, the player reconnects normally and a gap is possible.

**Upgrading** — Close older copies first. The first launch converts existing settings automatically. Use 1.1.7 or later for both editions after migration. Older versions cannot read the encrypted device ID or preferences.

On a channel with a current recording, choose **Rewind**, drag the slider and select **Play from here**. **Pause** saves your viewing position so **Resume** can continue from the Dinbox archive. Recording availability varies by programme. Playback may pause briefly when Dinbox extends a recording.

## Stable download

Choose one edition. Both use the same app, channel artwork and local profile.

| Edition | Size | How to use it |
| --- | ---: | --- |
| [Online installer](https://github.com/r0gu3ptm/Dinbox-TV/releases/latest/download/DinboxTV-OnlineSetup.exe) | ~5 MB | Installs for your Windows account. Downloads the player and any missing Microsoft runtimes, about 145–659 MB. |
| [Standalone EXE](https://github.com/r0gu3ptm/Dinbox-TV/releases/latest/download/DinboxTV.exe) | ~571 MB | Includes the runtimes. The first launch unpacks about 1.24 GB into your local cache. |

The Windows binaries are unsigned. [Release notes and SHA-256 checksums](https://github.com/r0gu3ptm/Dinbox-TV/releases/latest) are available with each download. Both editions need internet access to use Dinbox.

## Getting started

1. Close any other running copy of Dinbox TV. Run the installer or open the standalone executable.
2. Choose **Log in with Dinbox** and complete sign-in in the app. The TV guide fills in automatically.
3. Select a channel to watch live, or choose a past programme with an archive indicator. Double-click video for full screen. Move the pointer to the left edge for channels or to the top for controls.

The guide includes favourites, automatic resume and archive filters. Adaptive downloading adjusts how many parts of a stream are fetched in parallel. Picture quality depends on the available feed.

Playback uses HTTPS first. **Allow HTTP fallback** is off by default. Enabling it can expose temporary playback links and video to others on the network. Account and guide requests continue over HTTPS.

Read the [user guide](SignalTV-v3-WebView2/README.md) for playback settings, diagnostics and troubleshooting. If reporting an issue, remove account details, device identifiers and signed playback links.

## Build from source

The two editions share a WPF project. Its folder names retain the earlier Signal TV name. Use Windows x64, PowerShell 7 and the .NET 10 SDK. The standalone build targets SDK 10.0.116. The online installer also requires Inno Setup 6. The scripts download dependencies during the build.

```powershell
cd SignalTV-v3-WebView2
.\Publish-Online.ps1
.\Publish-Standalone.ps1
```

The installer is written to the repository root. The standalone executable is written to `SignalTV-v3-WebView2\bin\Standalone`. Run either the installed app or the standalone EXE with `--check-bundle` to check the logos, player and browser offline.

### Tests

Run from the repository root with the .NET SDK and Node.js installed.

```powershell
dotnet run --project .\SignalTV-v3-WebView2-Tests\Checks.csproj -c Release -- --script identity-test.js
node .\SignalTV-v3-WebView2-Tests\identity.cjs identity-test.js
node .\SignalTV-v3-WebView2-Tests\archive.cjs
.\SignalTV-v3-WebView2-Tests\UpdateHelper.Tests.ps1
```

## Credits

This is an independent project. Dinbox and the channel brands belong to their respective owners. See [channel artwork sources](SignalTV-v3-WebView2/Logo-sources.md) and [Dinbox for Windows](https://github.com/tassadaru/Dinbox-Windows) for the app icon and streaming reference. Playback uses VideoLAN LibVLC, Microsoft Edge WebView2 and [hls.js](https://github.com/video-dev/hls.js). Both distributions include third-party notices.
