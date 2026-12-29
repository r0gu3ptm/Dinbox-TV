# Dinbox TV project history

This is a maintainer’s guide to the Windows client through [1.1.12 Stable](https://github.com/r0gu3ptm/Dinbox-TV/releases/tag/v1.1.12), released 29 December 2026. For installation and controls, see the [README](README.md) and [player guide](SignalTV-v3-WebView2/README.md). The [releases page](https://github.com/r0gu3ptm/Dinbox-TV/releases) is the reference for published binaries.

## Where the project started

The early work covered two applications. A separate modification of the original Dinbox Windows client addressed saved passwords and access to window controls in full screen. The independent **Signal TV** project started with a mock guide, then became **Dinbox TV**. This repository builds the independent client. Its project folders, namespace and Windows profile retain the Signal TV name for compatibility.

The following changes predate the first public source snapshot.

- **Sign-in and guide.** Direct requests could leave a signed-in user with an empty guide. The app moved portal interaction into WebView2, kept device identity consistent across requests, and added support for XML channel and programme data. The welcome screen replaced the mock guide. Sign-in, the portal, the guide and playback now share one main window.
- **First sign-in after a device reset.** The guide could load while live playback failed and archive indicators remained unknown. After a successful manual login, the app reloads the portal once and waits for the refreshed catalogue. The menu and catalogue may arrive in either order. See [LoginRefresh.cs](SignalTV-v3-WebView2/LoginRefresh.cs).
- **Watching TV.** Selecting a station starts playback directly. Full screen gained top-edge controls and a left-edge channel list. The guide gained bundled logos, a wider responsive channel column, search, favourites and last-channel resume. Resume waits for confirmed playback and excludes protected stations.
- **Replay.** The guide added a rolling seven-day archive with HD and SD filters. TVR 2 HD exposed a case where a recording was listed but the HD server returned HTTP 400. For specific missing-DVR errors, the player can try one subscribed SD recording with a unique match on station, language, programme title and times. This fallback applies to manual replay.
- **Stream interruptions.** The player gained a last-picture hold, reconnect countdown, bounded retries and checks for actual playback progress. Healthy VLC playback can continue when the portal reports a network problem. Playback diagnostics distinguish portal navigation, retry attempts and decoder restarts.
- **HTTPS and buffering.** Testing E! HD, Eurosport 4K and Prima 4K exposed failures on some HTTPS routes. The app tries HTTPS first. The optional global HTTP fallback is off by default because unencrypted playback exposes the video and temporary link on the network. Sign-in remains on HTTPS.

## Release timeline

Linked versions are GitHub releases. Local milestones are reconstructed from development builds, notes and tests. Some early iterations were never tagged separately.

| Version | Availability | Main change |
| --- | --- | --- |
| [1.0.0](https://github.com/r0gu3ptm/Dinbox-TV/releases/tag/v1.0.0) | Stable · 18 Dec | First published standalone and online editions. Shared guide, live playback, archive, adaptive downloading and background authorization refresh. |
| 1.0.1 | Local build | Eligible HLS channels, including Digi 24 HD, use VLC independently of portal navigation. Added adaptive support for compatible single-variant master playlists. |
| 1.1.0 | Local build | Auto, HD and SD selection for eligible station pairs, remembered audio tracks, player statistics and bounded handling of missing live feeds. |
| 1.1.1 | Local preview | Tried an independent WebView2 player with a live timeline while the portal refreshed separately. VLC remained the default. |
| 1.1.2 | Local preview | Added programme-based rewind using the provider’s current recording, including start-over and fixed jumps. This works even immediately after tuning. |
| [1.1.3 Preview](https://github.com/r0gu3ptm/Dinbox-TV/releases/tag/v1.1.3-preview) and [1.1.3](https://github.com/r0gu3ptm/Dinbox-TV/releases/tag/v1.1.3) | Preview and stable · 18 Dec | Added the draggable timeline, live pause and resume from archive, recording extension and return to live. Kept position through compatible background refreshes. |
| 1.1.4 | Local preview | Investigated the two-hour Digi 24 HD interruption and tested early live-link renewal. |
| 1.1.5 | Local preview | Introduced GitHub stable-release checks, update now, remind later, skip, download verification and a separate update helper. |
| 1.1.6 | Local preview | Refined Digi 24 HD link renewal after a background authorization refresh. The player checks overlapping media before switching. A new link alone did not guarantee continuous playback. |
| [1.1.7](https://github.com/r0gu3ptm/Dinbox-TV/releases/tag/v1.1.7) | Local preview, then stable · 20 Dec | Introduced archive recovery for Digi 24 HD on HTTP 402. Stable also shipped encrypted settings migration and the updater. |
| [1.1.8](https://github.com/r0gu3ptm/Dinbox-TV/releases/tag/v1.1.8) | Local preview, then stable · 20 Dec | Extended recovery to all eligible live stations, handled clock offsets and long recordings, and exposed recovery status in **Stats**. |
| [1.1.9](https://github.com/r0gu3ptm/Dinbox-TV/releases/tag/v1.1.9) | Local preview, then stable · 20 Dec | Fixed standalone replacement failures caused by temporary Windows file locks. Added bounded retries, repeat verification, updater diagnostics and five Windows regression tests. |
| [1.1.10](https://github.com/r0gu3ptm/Dinbox-TV/releases/tag/v1.1.10) | Local preview, then stable · 23 Dec | Added the portal’s TV categories to both channel lists and local assignments for 21 known gaps. Fixed Pause in wide windows, centred video on black and added startup checks to online setup. |
| [1.1.11](https://github.com/r0gu3ptm/Dinbox-TV/releases/tag/v1.1.11) | Local preview, then stable · 29 Dec | Fitted the startup window to the monitor work area and adapted guide and player controls for smaller screens. |
| [1.1.12](https://github.com/r0gu3ptm/Dinbox-TV/releases/tag/v1.1.12) | Local preview, then stable · 29 Dec | Prepared authorised recordings during live pauses and added window pinning, app volume and mute. |

### Live pause and window controls in 1.1.12

[PreparedPause.cs](SignalTV-v3-WebView2/PreparedPause.cs) loads a muted recording at the saved broadcast time while the live picture stays frozen. A quick Resume can wait up to 3.5 seconds for the same request. The prepared player is released after 90 seconds. A new request rechecks the original programme and subscription. If the server rejects the link before the first picture, the app can request a replacement once.

In a muted Digi 24 HD preview test, the first moving frame appeared 142 ms after Resume for a 12-second pause. After a 95-second pause, a fresh request took 3.58 seconds. Both positions were within 0.1 seconds of the saved timestamp. The final series stayed within one programme. A programme change and natural session expiry during pause still need separate confirmation.

[WindowTools.xaml](SignalTV-v3-WebView2/WindowTools.xaml) and [PlayerVolume.cs](SignalTV-v3-WebView2/PlayerVolume.cs) share the window pin and app volume controls across views. Encrypted preferences retain the pin, mute and last audible level. Local checks used silent media to verify reported VLC and WebView2 levels and simulated 12 window sizes.

### Laptop displays in 1.1.11

On laptops the original 1280 × 820 window could extend beyond the screen at startup. [WindowPlacement.cs](SignalTV-v3-WebView2/WindowPlacement.cs) uses the monitor's working area, including the taskbar offset, and adjusts the minimum window dimensions for Windows display scaling. The guide uses compact spacing on smaller screens. The WPF controls can shrink independently of the video and portal.

Placement tests cover nine combinations of resolution, scaling and monitor position, including 1366 × 768 at 100%, 125% and 150%. The preview also passed hidden WPF layout checks at nine window sizes and a test with an oversized window on a secondary monitor. These checks used simulated laptop dimensions.

### Online and standalone editions in 1.1.10

Both builds use the same WPF guide, category filters, player, rewind controls, archive recovery and settings. The installed edition uses compact guide logos and downloads verified dependencies. Its updater selects the setup EXE. The standalone edition includes its dependencies and updates the single executable.

The original report of a missing interface on a PC without VLC was not reproduced locally. Online setup now checks the welcome screen, logo pack, private VLC player, required plugins and WebView2 before changing the installation. A test with a missing decoder stopped setup with check 11. Interactive setup selects **Open Dinbox TV** by default. Silent updates still let the updater handle the restart.

### Display and channel categories in 1.1.10

VLC's native window now fits the video rectangle, leaving the margins to the black WPF background. A local test clip verified the picture and black margins in wide and tall windows. The first preview exposed two category systems with overlapping numeric IDs. The revised guide and full-screen list use only Dinbox’s TV menu. The app intersects each group with the subscribed catalogue. **All channels** clears filters and restores the original catalogue in order because some subscribed channels do not belong to any TV menu group.

### Filling gaps in the TV menu

[CategoryCoverage.cs](SignalTV-v3-WebView2/CategoryCoverage.cs) checks 21 known channels by service ID and name after a complete read of the portal’s TV menu. Each refresh builds a fresh set of memberships. If a channel has any portal assignment, the app keeps it and skips the local assignment. A partial response cannot establish that a channel is missing. The guide and full-screen list share the result. Two live checks covered all 354 channels with 20 and seven local additions respectively. A simulated change moved AMC out of the local film group on refresh.

### PRO TV HD pause failure

When the VLC surface exceeded 1,280 pixels in width, WPF rejected the width-only resize of the captured frame. Pause incorrectly reported a missing recording. [NativeFrame.cs](SignalTV-v3-WebView2/NativeFrame.cs) now supplies both dimensions and preserves the aspect ratio. Pause allows up to three seconds for the first frame and reports frame capture failures separately. Six Windows tests cover the size boundary through 4K. A muted 1,920-pixel-wide PRO TV HD test reproduced the failure before the fix. After the fix, Pause saved the broadcast position, Resume requested the same offset and the HD archive played.

## Decisions worth preserving

### Buffering and quality

A December 2026 survey of 354 entries found 258 single-variant playlists, 57 direct media playlists and 39 without a usable result. These were observations from one catalogue. A master playlist can contain only one video option.

[AdaptiveHls.cs](SignalTV-v3-WebView2/AdaptiveHls.cs) and [LocalHls.cs](SignalTV-v3-WebView2/LocalHls.cs) adjust parallel downloads and prefetch while retaining the original feed. [LiveQuality.cs](SignalTV-v3-WebView2/LiveQuality.cs) can separately switch between matching subscribed HD and SD stations. Auto requires matching programmes, audio checks and sustained throughput evidence. Switching feeds can change delay or briefly interrupt the picture.

### Three different recovery paths

| Event | Expected behaviour | Evidence in the playback log |
| --- | --- | --- |
| Portal authorization expires | Refresh the signed-in portal while eligible VLC playback continues. A prompt for sign-in or verification still needs the user. | Look for `background-refresh-complete decoder=kept` and a moving media clock on the same tune. |
| Digi 24 HD gets a renewed live link | After authorization refresh, request a new link and verify overlap before switching playlists. This proactive step is specific to Digi 24 HD. | Look for `stream-renewal-result result=switched` and a change in `playlistSwitches`. |
| Live playlist returns HTTP 402 | On eligible adaptive HTTPS playback, request a matching recording, cover the interruption and verify the live overlap before returning. | Follow `archive-bridge-start`, `archive-bridge-match`, archive delivery, `archive-bridge-return matched=true` and live delivery. Check for decoder restarts and buffering too. |

[ArchiveBridge.cs](SignalTV-v3-WebView2/ArchiveBridge.cs) checks compatibility at the time of interruption. It needs a current authorized recording on the same service and continuous six-second HTTPS transport segments. The player searches the nearest timestamp and up to two neighbouring segments on either side. [TransportClock.cs](SignalTV-v3-WebView2/TransportClock.cs) aligns timestamps and packet counters so the player can verify the actual media. Retaining the matched index avoids skipping or repeating a segment when clocks differ.

The first return attempt starts after 36 seconds of coverage. The player can use up to 90 seconds of archive. Programme boundaries, separate audio, an unavailable recording or mismatched media can prevent a handoff. Ordinary reconnect may leave a gap. An SD replay alternative cannot substitute for an exact live overlap. Protected channels stay in the portal player.

### What the tests established

- **Digi 24 HD.** In an accelerated 1.1.7 preview test, a simulated 402 on real footage led to six archive segments and a verified return to live. A separate test covered 48 seconds when the first live return failed.
- **Channel coverage.** In a 1.1.8 survey, 87 of 354 entries matched two consecutive segments. The other results were 124 without a usable current recording, 54 media mismatches, 44 HTTPS failures, 25 incompatible playlists, 12 protected entries and 8 unavailable sources. Protected media was not sampled. Compatibility can change with each programme. Only selected channels underwent longer playback tests.
- **TVR 1 HD and Alfa Omega TV.** Both covered 36 seconds in simulated 402 tests. A separate two-hour TVR 1 HD run encountered a natural 402, supplied seven archive segments covering 42 seconds, then returned to live. The same decoder continued with no logged buffering during the transition. Three background refreshes completed during the run. Periodic logs cannot rule out every brief glitch.
- **Windows updater.** The 1.1.8 Preview handoff failed both inside and outside OneDrive. Windows reported sharing violation `0x80070020` just after process exit. In a local reproduction with the verified Stable package, the patched helper encountered the same lock, retried once and succeeded. The replacement matched the published binary. Login, automatic playback and encrypted settings survived. The log did not identify which process held the file.

### Profile and updates

The Windows profile lives under `%LOCALAPPDATA%\SignalTV`. [ProtectedSettings.cs](SignalTV-v3-WebView2/ProtectedSettings.cs) uses current-user Windows DPAPI and verifies each migrated setting before replacing it. The migration includes device identity, favourites, last channel, audio choices, playback and update preferences. WebView2 manages browser session data separately. Older releases before 1.1.7 cannot read migrated settings. Keep the same Windows account and leave the profile intact during cleanup.

[ReleaseUpdates.cs](SignalTV-v3-WebView2/ReleaseUpdates.cs) selects stable GitHub releases and the asset for the current edition. [UpdateHelper.cs](SignalTV-v3-WebView2/UpdateHelper.cs) runs outside the app. From 1.1.9 it retries temporary sharing and lock violations, rechecks the package hash and retains rollback behaviour. The installed edition uses Inno Setup. An older standalone copy may still need a manual download because the running version supplies the helper.

For diagnostics, check `playback-health.log` and its rotation `playback-health.log.1` in the profile. Group events by run and tune. A new source can leave the decoder running. A new `decoder-open`, `decoder-retry`, `buffering` or `tune-start` merits closer inspection. Updater events are separate in `Updates\update-health.log`. The [troubleshooting guide](SignalTV-v3-WebView2/README.md#reading-the-playback-log) explains the counters and their limits.

## Maintaining a release

1. Start with the [build and test instructions](README.md#build-from-source). Use Windows x64, PowerShell 7, the .NET 10 SDK, Node.js and Inno Setup 6. Both editions build from the same WPF source. A clean build downloads dependencies.
2. Set the version in [SignalTV.csproj](SignalTV-v3-WebView2/SignalTV.csproj) and [OnlineSetup.iss](SignalTV-v3-WebView2/OnlineSetup.iss). Update the README and this history. For local-only previews, record the result before discarding the build.
3. Run the .NET suite, both JavaScript suites and [UpdateHelper.Tests.ps1](SignalTV-v3-WebView2-Tests/UpdateHelper.Tests.ps1). The 1.1.10 baseline includes 355 .NET checks and five updater scenarios, including a changed package during retry and a persistent lock.
4. Build the standalone EXE and online installer. Test the installer in an isolated folder and run each resulting app with `--check-bundle`. For an updater change, test the old-to-new handoff separately from opening the new build directly.
5. Package only tracked source from the tested commit. Upload `DinboxTV.exe`, `DinboxTV-OnlineSetup.exe`, the versioned source ZIP and `SHA256SUMS.txt` to a draft. Verify asset sizes, digests and the target commit before publishing a stable `vMAJOR.MINOR.PATCH` tag. Confirm GitHub’s latest-release endpoint returns that tag.
6. Keep private diagnostics and account-specific reports out of Git. Playback logs can reveal viewing times and channels. Strip credentials, session data, device identifiers and signed media links from any public issue or test fixture. Keep published version tags and checksums unchanged when adding later documentation.
