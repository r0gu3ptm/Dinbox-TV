# Dinbox TV for Windows

This is the independent Windows app previously called Signal TV. It continues to use the same local profile, device ID and favourites. The original project name and internal storage paths are retained for compatibility.

## Window and sound controls in 1.1.12

Click the pin to keep Dinbox TV above other windows. The pin turns mint green when enabled. Click it again to return to normal.

Drag the volume slider or scroll over it to adjust Dinbox TV. Click the speaker to mute or restore the last audible level. In full screen, move the pointer to the top edge to reach these controls. Live TV, replay and the portal share one volume level. Windows master volume remains unchanged. The app saves the pin, volume and mute settings with your encrypted viewing preferences.

## Faster live Resume in 1.1.12

When you pause a live channel with a confirmed Dinbox recording, the app freezes the picture and loads a short section of that recording in a muted player. This uses some data during the pause. **Resume** checks that the channel, programme and buffered position still match before switching to the prepared player.

If the recording is still loading, its link has expired, the programme has changed or the portal has refreshed, the app requests the original programme again at the saved position. The prepared player is released after 90 seconds. The pause point remains available while Dinbox still offers the recording. Channels without broadcast timestamps use an estimated position.

## Laptop displays in 1.1.11

The window opens centred on its monitor and accounts for Windows scaling and the taskbar. The guide uses compact spacing on short or narrow screens. Resizing or maximising the window adjusts the controls automatically. These changes apply to both Windows editions.

## Categories and playback in 1.1.10

Open **All categories** beside **TV guide** or in the full-screen channel list. Both menus show the categories from the Dinbox portal’s TV menu in the same order. The app checks the groups together on first use and refreshes them about every five minutes while a category is visible, or when you next open the menu after that interval.

If a known channel is absent from every group, Dinbox TV can include it locally in **Filme și seriale** (18 film and entertainment channels), **Știri** (DW HD ENG), **Lifestyle** (Food Network HD) or **Religie** (Maria TV). Any portal assignment takes priority on the next refresh. If a group request fails, the app skips local additions for that check. These adjustments do not change the portal or your subscription.

The guide and full-screen list share the selection. Search and favourites narrow the results, and the guide also supports archive filters within a category. Choose **All categories** to remove only the category filter. Choose **All channels** to clear all filters in the current view and see every subscribed channel, including stations outside the portal groups. The category selection resets when you disconnect.

The native player centres the video on black and preserves its display aspect ratio when you resize the window. Pause now handles video areas wider than 1,280 pixels.

## Local settings in 1.1.7

Close older copies before upgrading. Both Windows editions share the profile under `%LOCALAPPDATA%\SignalTV`. The first normal launch automatically encrypts existing settings, including the device ID, viewing preferences, playback options, legacy choices and update preferences. The app verifies the encrypted data before replacing each file. An interrupted conversion can resume at the next launch. Older builds cannot read the new format. Upgrade all copies that use the same profile.

The app uses [Windows DPAPI for the current user](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.dataprotectionscope). Keep using the same Windows account. Processes running as that account may also be able to read the settings. This covers app settings only. WebView2 manages its own browser data. Playback diagnostics remain readable and can contain viewing times and channel numbers.

## Automatic archive recovery in 1.1.8

The app evaluates each live channel when its playlist returns HTTP 402. There is no saved list of compatible stations. Leave adaptive downloading enabled and use HTTPS with the VLC player. The playback statistics (Ctrl+I) show the current recovery state. “Checks on interruption” means the live format qualifies for a check. The app requests the recording only when needed.

The portal must offer a current, subscribed recording on the same channel. The player searches the nearest timestamp and up to two segments on either side. It requires an exact match of the video and audio transport data after correcting the clocks and counters. A different SD feed, a playlist with separate audio, an unavailable recording or an insecure connection cannot be used for this transition. Protected stations remain on the portal player. Ordinary reconnect is still available.

## How the handoff works

When a confirmed live playlist returns HTTP 402 over adaptive HTTPS, the player asks the signed-in portal for the current subscribed recording. It finds an overlapping six-second segment by broadcast time and verifies the whole segment after aligning the MPEG-TS clocks and continuity counters. It then feeds the following recorded segments to the existing VLC player. After 36 seconds it requests fresh live playback and checks the overlap again before switching back. It can use the recording for up to 90 seconds.

This requires a growing, accessible recording that overlaps both ends of the interruption. If the programme changes, the archive is unavailable or the segments do not match, ordinary recovery may still leave a gap. Playback diagnostics include the source changes and segment counts. Manual archive playback is unchanged.

## Digi 24 HD stream renewal

For live Digi 24 HD in VLC with adaptive downloading over HTTPS, the app now requests an updated stream link shortly after each successful background authorization refresh. If no link arrives, it allows one retry after 15 seconds on the same channel. A subsequent authorization refresh gives the player another opportunity. Paused live TV, archive playback, protected channels and other channels retain their previous behavior.

The player only switches when the new playlist matches the current service host, media path, sequence numbers, programme timestamps and overlapping segments. Check the local playback diagnostics for `stream-renewal-result result=switched` and increasing `playlistSwitches`. A portal authorization refresh or a new source notification alone does not confirm that the playlist changed. Look for `decoder-open`, `buffering` or `decoder-retry` to distinguish a playback restart from a background switch.

## Updates

Starting with 1.1.9, the standalone updater retries temporary Windows file locks after the app closes. It verifies the download again before each replacement attempt. If setup fails, check `%LOCALAPPDATA%\SignalTV\Updates\update-health.log` for the time, retry count and Windows error code. If an older standalone build cannot replace itself, close it, download the new EXE and use that file going forward. Keep the same Windows account to retain your profile.

The packaged app checks [Dinbox TV releases](https://github.com/r0gu3ptm/Dinbox-TV/releases) at startup and every six hours while open. **Check for updates** on the welcome screen or TV guide checks immediately, even after skipping or postponing a release. During playback a small **Update** button appears in the windowed player controls. The app will keep playing until you choose to update and the download is verified.

- **Update now** downloads the matching edition and restarts Dinbox TV. The standalone edition needs a writable folder and enough space for a second copy. The installer downloads its runtime components during setup.
- **Remind me later** postpones automatic notifications for 24 hours. The next scheduled check after that can show the offer again.
- **Skip this version** silences automatic notifications through that version. A newer stable release is eligible immediately on the next check.

Choices are stored separately for each edition under the current user's local SignalTV profile. The update check sends no Dinbox credentials or viewing details. A public request to GitHub identifies the app version. Failed automatic checks leave playback alone. Use the manual check to see an error.

### Release packaging

Use a stable GitHub release tagged `vMAJOR.MINOR.PATCH` with `DinboxTV.exe`, `DinboxTV-OnlineSetup.exe` and `SHA256SUMS.txt` containing a SHA-256 hex digest and filename per line. Set the project and installer versions together. Preview builds accept a matching stable version or a newer stable release. Drafts and prereleases are ignored. Versions before 1.1.5 Preview need a manual upgrade to gain this feature.

The updater checks the downloaded bytes against the release checksums and the GitHub asset digest when available. These checks depend on the integrity of the repository and release account. The executables are unsigned. The standalone helper runs a bundle check before asking the old process to exit and retains the previous executable until the replacement starts. Installed copies use Inno Setup's normal file installation and rollback. Both preserve the user profile.

## Live timeline and pause in 1.1.3

Select **Rewind** from the player header or at the top of full screen. Click the timeline or drag its handle. The labels show the broadcast time and distance behind live. Select **Play from here** or press Enter with the slider focused. Arrow keys adjust by a second and Page Up or Page Down by 30 seconds. The **Start** and quick jump buttons play immediately. The right edge stops at the aired portion of the programme.

Use **Pause** while watching live, then **Resume** to play the same programme from the saved point in Dinbox’s archive. The player uses the broadcast timestamp when available and estimates it otherwise. If you want to skip the delay, choose **Rewind → Go live** while paused. Changing channels or leaving playback discards the pause point. When Dinbox offers an older bookmark for this same programme, the app opens the recording from the beginning to seek to the point you selected.

Rewind needs a current, unambiguous recording included in your subscription. Live pause works on compatible VLC and independent WebView2 streams. PIN-protected channels are excluded. A recording can lag behind live by several seconds. If Dinbox changes a listing or the recording is unavailable, the app cannot guarantee the saved position.

On compatible HTTPS recordings, move the pointer over the picture to see the timeline. It covers the recorded part of this programme. Use **Left** to go back 30 seconds, **Space** to pause or resume and **End** or **Go live** to return to the broadcast. Dinbox can supply a fixed snapshot. At its end the player can request a longer copy of the same programme. This may briefly interrupt playback. If the programme is finished or there is no extension, use **Go live**. The portal's own archive player may open on incompatible recordings and has different controls.

VLC remains the default live player. **Playback → Prefer WebView2 for live TV** selects WebView2 for compatible HTTPS SD and HD broadcasts. Both live players use a separate private WebView2 for compatible start-over recordings. The Dinbox portal can refresh authorization without unloading this player. A sign-in prompt, loss of access or a failed media link can still interrupt playback.

The media document loads the bundled hls.js 1.7.5 library (Apache 2.0). Source and notices are available at https://github.com/video-dev/hls.js and under Assets/WebPlayback. This player does not automate sign-in, copy authorization cookies or handle browser challenges.

## Live player controls in 1.1

* **Auto / HD / SD** appears when two unprotected, subscribed stations have one unambiguous name match after removing the HD suffix. Selecting an HD pair starts in Auto when adaptive downloading is enabled. Selecting SD directly keeps SD. Manual choices apply for the current tune. A feed change briefly interrupts the picture and can change the live delay.
* Auto compares completed segment downloads with the encoded rate. It requires matching current guide titles and times, identified audio and sustained evidence of a slow connection. On SD, it waits at least 30 seconds before checking for sustained headroom over several more segments. It tries to retain the selected audio language. A failed picture or audio check triggers a return to the earlier feed. Guide matches cannot guarantee identical broadcast timing.
* The **audio selector** appears for multiple player tracks. Selection is remembered by service ID, language and track order for regular live stations. PIN-protected preferences are never saved.
* Select **Stats** or press **Ctrl+I** in live TV. Transfer speed and combined media rate use the most recent segment. The VLC buffer estimates delivered, unplayed seconds. A dash means that the player has no measurement. The panel also shows dropped frames, reconnect attempts and authorization status. Move to the top of full screen to reach the controls.
* After two confirmed playlist 404s during native adaptive startup the player reports the missing feed and stops retrying. A new selection requests a fresh link. The app waits during parental input. It never enters or remembers a PIN.

The supplied Dinbox wordmark appears on the welcome screen and in the guide. The Windows executable and windows use [Dinbox.ico](https://raw.githubusercontent.com/tassadaru/Dinbox-Windows/refs/heads/main/Dinbox.ico) from tassadaru/Dinbox-Windows. Both assets are embedded in the build.

## Online installer for Windows x64

Close other copies of Dinbox TV and open `DinboxTV-OnlineSetup.exe`. Setup installs for the current user under `%LOCALAPPDATA%\Programs\Dinbox TV`, adds a Start menu shortcut and offers a desktop shortcut. Use Windows Settings → Apps to uninstall. Your standalone EXE and the separate SignalTV profile stay in place.

The installer includes the application and compact guide logos. It always downloads the VideoLAN 3.0.24 player package (145 MB) and installs its x64 libraries privately. If needed it also downloads .NET 10.0.16 (76 MB) and WebView2 159.0.4402.55 (437 MB). Each file must match the SHA-256 digest in the installer. Allow up to 4 GB of free space during setup. If a pinned file becomes unavailable, the standalone version still works without a setup download.

For a rebuild use PowerShell 7, the .NET 10 SDK and Inno Setup 6 on Windows. Run `./Publish-Online.ps1` from the project directory. The build prepares a cache using the guide's 136-pixel decode width and leaves the full logo pack unchanged. The output is written to the parent directory. Keep the pinned URLs, hashes, runtime checks and browser version in sync for updates.

Starting with 1.1.10, setup runs the packaged app in a temporary folder before installing files. It checks the welcome screen and login button, logos, private player libraries, required VLC plugins and a local WebView2 page. It skips your viewing history, the updater and portal sign-in. Interactive setup selects **Open Dinbox TV** by default. Silent and portable installs skip the final launch.

For isolated release checks use `/PORTABLE=auto` with an empty `/DIR="..."` to skip registration and shortcuts, or `/PORTABLE=1` to also force both private Microsoft runtimes. Run the installed app with `--check-bundle` to repeat the check. Exit codes are 0 for success, 9 for the welcome screen, 10 for logos, 11 for the bundled player, 12–15 for WebView2 and 16 for timeout. To test missing dependencies, use a disposable copy without its `Player` folder and expect 11 even on a PC with VLC installed.

## Single EXE for Windows x64

Copy just the standalone `DinboxTV.exe` to your PC. It includes .NET 10 Desktop, LibVLC, the WebView2 runtime and the channel logos. The first launch expands about 1.24 GB into the per-user .NET bundle cache. Allow at least 2 GB free for the executable and cache, plus space for browser data. Later launches reuse the cache. The installed WebView2 runtime takes priority when it is at least as current as the bundled copy.

This edition shares the same settings and browser profile as the online edition on the same Windows account. Close the previous build before starting the new one. The EXE contains no personal profile.

To rebuild with the .NET 10.0.116 SDK on Windows x64, run `./Publish-Standalone.ps1` in PowerShell from the project folder. It fetches the fixed Microsoft browser package and VideoLAN licenses, verifies their hashes and publishes to `bin\Standalone`. Refresh the pinned versions and hashes when updating the bundled dependencies. Run the resulting executable with `--check-bundle` to check logos, VLC and the bundled browser without contacting the portal. Exit code 0 means success.

## Getting started

1. Open Dinbox TV from the Start menu or run the standalone EXE.
2. Choose **Log in with Dinbox** on the welcome screen. Dinbox TV connects in the background. If Dinbox needs a browser check or credentials, complete the request in the same window. **Cancel** returns to the welcome screen.
3. Once signed in, the TV guide opens automatically. Your subscribed channels and programme times fill in as Dinbox sends them. **Dinbox portal** opens the full service in this window. Select **← TV guide** to return without starting another session.
4. Click a channel name on the left to watch it live. Click a past programme marked **↺** to start that recording. Current and future listings show details and offer **Watch live**.
5. Double-click the video in Dinbox TV to enter full screen. Double-click again to restore the previous window size.
6. Move the pointer to the left edge in full screen to open Channels. Scroll with the wheel, type a name or number, or select Favourites. Click a channel to switch without leaving full screen. The panel highlights the playing channel and shows current programmes when available.
7. Use Retry to ask the player to tune the current channel again. Move away from the panel or click × to dismiss it. Reopening clears the search and scrolls to the current channel.
8. At the top edge, choose Exit full screen to keep watching or ← TV guide to return to the selected station. If the previous guide filter hides that station, Dinbox TV clears the conflicting filter.
9. If a connection fails, use **Reload** or the alternative portal button on the embedded sign-in screen.

## After signing in

After you sign in manually, Dinbox TV waits for confirmation from the Dinbox main menu or subscribed channel list. It then reloads the same portal once in the background. The guide opens when the refreshed channel list arrives. Leave the app on the refreshing screen until it finishes.

Automatic sign-in skips this extra step. If the first three archive checks all fail after automatic sign-in, Dinbox TV can reload an idle portal once from the unfiltered guide. An empty archive is a valid result and does not trigger recovery.

If playback and archives are still unavailable, open **Dinbox portal** and check for any pending message. If the main menu is clear, choose **Reload**. The guide will repopulate as the session reconnects.

## Channel logos

Dinbox TV includes 394 images (380 supplied and 14 added) inside DinboxTV.dll. No Desktop folder or internet connection is needed for logos. The guide, favourites, player controls, full-screen channel list and archive selector share the images. The Dinbox portal keeps its own appearance.

The app matches station names regardless of case, spacing, punctuation and accents. It prefers the exact feed, then tries the same station's standard or HD logo. Stations without a reliable match keep their initials. All 354 channels in the tested lineup have logos. See **Logo-sources.md** for the sources of the 16 newly covered guide entries.

The source includes **ChannelLogos.zip** with the original images. To add a logo, put a PNG named after the station in that ZIP and rebuild the Windows project. For example, a file named **TVR 3 HD.png** takes priority over the general TVR 3 logo.

## Favourites and automatic playback

Choose **Add favourite** for a subscribed channel in the guide. The saved list appears under **Favourites** in the guide and the full-screen channel panel.

**Resume live TV** is enabled by default. After Dinbox TV confirms that video is playing, it remembers the station. On the next launch it connects to Dinbox, waits for the subscribed list and opens that station live. A recording also saves its channel and opens the live broadcast next time. Turn off **Resume live TV** in the guide to start without tuning. Complete any required login or verification in the portal. Missing and PIN-protected stations are excluded from automatic playback.

The encrypted file `%LOCALAPPDATA%\SignalTV\viewing.json` stores favourites, the last channel, resume and rewind preferences and audio selections. It contains no credentials or video links.

## 7-day archive

Use the menu beside **7-day archive** to narrow the guide to **With archive**, **HD archives**, **SD archives** or **4K archives**. Choose **No archive filter** to see all channels in your current search or favourites. The filter starts off each time you open Dinbox TV.

Results use the expected replay feed over the last seven days. For example, TVR 2 HD appears in **SD archives** when it has a matching SD recording. Protected channels, unconfirmed feeds and channels with no completed recording are excluded. A channel can still be listed when no recording falls in the three hours currently shown.

Filtered results appear as Dinbox responds. The guide checks matching stations beyond the visible rows and shows progress at the bottom. Searching by name or number and choosing **Favourites** narrows the checks. Clearing the archive filter stops the background search. Playback pauses it until you return to the guide.

**Now** shows about an hour of recent history alongside live and upcoming programmes. Click an archive badge beside a channel to jump to its latest recording. Use the arrows next to the date to change days, or the arrows beside **7-day archive** to move by 90 minutes. Select a turquoise **↺** listing to replay it. Choose **← TV guide** to return to the same time and station.

With the filter off, the archive column loads for the channels on screen. **HD**, **SD** and **4K** describe the expected feed. Actual resolution can vary. **—** means there are no eligible recordings. **…** means checking, **PIN** marks a protected channel, and **?** means the archive could not be confirmed. Hover for details. A listed replay can still be tried after an earlier playback check failed.

Dinbox TV checks the current seven-day programme list, with an in-memory cache refreshed every five minutes while browsing. It uses the station label and the playback exceptions found on 16 December 2026 to estimate the feed. For known HD failures, the SD label requires a matching subscribed recording. Some programmes may lack an SD match. A successful replay updates the feed for this session. Dinbox TV rechecks the exact channel, programme ID, title and times on each guide click.

Open **7-day archive** from the connected guide. Select a channel, choose a date or search for a programme title, then select a recording and press **Watch replay**. The list uses local times. A rolling 168-hour window can include parts of eight calendar dates. **TV guide** stops playback. Choosing a station from the full-screen channel panel returns to live TV.

The archive uses Dinbox’s programme guide and player. Only completed programmes flagged as recorded, subscribed and unblocked are offered. PIN-protected channels are excluded from this browser. Some recordings may be listed but unavailable on the streaming server.

### HD recordings with an SD alternative

Choose any HD channel and a recording as usual. Dinbox TV tries HD first. When an archive playlist returns HTTP 400 with “No DVR configured” or “No DVR segments found”, the player checks for one matching subscribed SD feed. It keeps language and channel numbers distinct. It switches only if exactly one eligible recording has the same title, start and end times. The header shows **REPLAY · SD** and the actual source channel. Live resume and favourites keep the original HD channel.

The player tries the alternative once. It stops if both feeds have no archive, a PIN or subscription check intervenes, or a match is missing or ambiguous. A different HTTP error does not trigger a switch. The app makes these decisions at playback time, so new recordings and future changes to the provider’s HD service work without updating a channel list.

## Live playback and recovery

Dinbox TV monitors the live channel selected in the guide or full-screen list. After two seconds without progress, it displays a buffering message. After six seconds, it asks Dinbox to tune the same channel again. Initial playback has a 15-second startup allowance. A confirmed decoder failure can trigger an immediate retry.

The player keeps one recent picture in memory for the current channel. WebView2 draws from the video element and VLC supplies its own video surface. No picture files are written. A player without a decoded frame or a surface that blocks capture may show just the message. The picture returns to live video on progress. Two moving samples confirm recovery and show “Live TV is back”.

The countdown shows the current attempt and time until the next tune. A new stream has up to eight seconds to start. Repeated explicit failures can shorten the wait to about three seconds. Automatic attempts stop after one minute. Changing channels, returning to the guide or closing the app cancels recovery and clears the held image. The app leaves deliberate pauses alone. This monitor applies to live TV. Archive and on-demand controls are unchanged.

### Adaptive downloading

Open **TV guide → Playback → Adaptive downloading** to turn this feature on or off. It is on by default. Changes apply the next time you select a live channel. The existing HTTPS preference and optional HTTP fallback still apply.

For supported single-quality HLS streams, Dinbox TV splits each MPEG-TS segment into 128 KiB parts and downloads them in parallel. It starts with six workers. If downloading a segment takes more than half its playback duration, it adds two workers, up to 32. If it takes less than a sixth, it removes one, down to two. The player can prefetch up to two more published segments in memory. This changes how quickly the player fills its buffer. Within a single feed the downloader keeps the original picture quality. The Auto control described below can also change feeds.

VLC uses a temporary local relay bound to loopback. WebView2 can use the same downloader for eligible browser streams. Unsupported playlists continue through the normal player. If the server ignores byte ranges, the downloader can use whole segments.

The playback log includes `adaptive-stats` during playback and `adaptive-stop` when leaving a channel. `workers` is the current target, `parallel` counts segments downloaded in parts and `hits` counts requests that reused a completed or in-progress prefetch. `Mbps` measures download throughput during transfers. It does not measure the video bitrate.

### Intermittent playback from the TV guide

Dinbox TV checks the media clock as well as the decoded frame count. A counter reset alone no longer causes a channel restart. If the browser stalls beside a gap of at most half a second between downloaded segments, it first tries to continue from the next buffered segment. This may skip a fraction of a second.

The guide player recognises the portal's specific network-loss notice, including a delayed notice on the main menu. It lets a healthy stream continue. If the portal has dropped back to the menu with that notice, it tries to restore the selected channel. Going back to the guide cancels the tune. A late warning from a stopped stream cannot restart it.

After a successful retry, playback must remain steady for 12 seconds to reset the one-minute retry limit. If repeated short interruptions exhaust the limit, use Retry or choose another channel.

### Reading the playback log

Open `%LOCALAPPDATA%\SignalTV\playback-health.log` to check a restart. The app keeps the previous 512 KiB in `playback-health.log.1`. Existing entries beginning with a plus sign are from the older format.

Each new line has local date and time with UTC offset, a random run label for this instance of the portal, the most recent live tune number, its channel number and elapsed milliseconds since that tune. A new tune starts at 1 in each run. The file stays on this PC and reveals viewing times and channel numbers. Protected channel numbers, channel names, signed links, account details and images are omitted.

* Follow `auth-expired`, `auth-refresh-start`, `portal-refresh reason=AuthorizationExpired` and `auth-refresh-complete` to see an expiry and a reloaded channel list. During a background refresh look for `background-refresh-complete decoder=kept` on the same tune. Compare the VLC clock change (`advancedMs`) with elapsed wall time (`elapsedMs`) and check for buffering and retry entries. A new `tune-start reason=AuthorizationResume` indicates a full restart instead.
* `tune-start` also distinguishes opening a channel in the guide, switching channels, manual retries and startup resume. Manual reloads, post-login and archive refreshes have their own portal refresh reasons.
* Within a tune, look for `decoder-retry`, `stalled-retry` or `startup-timeout` before a retune. An HTTPS decoder attempt followed by HTTP before the first picture is a startup fallback. A portal source marked `duplicate-source-skipped` kept the existing decoder.
* `progress` samples the moving picture about once per minute. VLC reports the video size, clock in milliseconds and state (3 playing, 4 paused, 5 stopped, 6 ended, 7 error). WebView reports frames, buffered seconds, error counts and last observed HTTP error (0 means unknown). These observations can identify what triggered the app's response. They cannot establish the underlying network fault or rule out short glitches between samples.

### Expired portal session

Dinbox TV recognises the visible English authorization-expired dialog with a Refresh action on the portal menu or player. It reloads the same portal once. For an unrestricted live channel already playing in VLC, the video stays in place while the portal refreshes in the background. Channel switching waits for the new channel list and main menu. You can still return to the guide. After renewal, the app leaves VLC on its current stream until you change channels or playback needs recovery.

If the provider stops the stream during renewal, the app can hold the last picture and request a fresh stream once the portal is ready. If the channel is no longer eligible, playback stops. A required sign-in, verification or renewal timeout brings the portal forward. Browser playback still uses the connection screen and tries to resume an eligible live station after refresh, independently of the startup resume preference.

If another prompt appears, complete it in the portal. A repeated expiry within two minutes or without an intervening clean session stays open for manual action. Login, PIN and subscription requests require your input. The app does not store credentials or extend the provider's authorization lifetime.

The browser player targets five live segments behind the broadcast and up to 60 seconds of forward buffer. The available reserve varies with the provider's live playlist and connection. This can add a little delay to live TV. The automatic retry uses the normal player and does not change network or proxy settings.

Both release editions include a private 64-bit LibVLC 3.x player with six seconds of network caching for compatible 4K and UHD streams. The browser handles sign-in and channel permission checks. When running a development build without either packaging option, install VLC 3.x under Program Files for native playback.

### Allow HTTP fallback

Open **Playback** in the TV guide, check **Allow HTTP fallback** and choose **Save**. Clear the checkbox and save to turn it off. **Cancel** leaves your setting unchanged. The choice applies to all live channels opened from the guide or full-screen list, including automatic resume. There are no per-channel prompts.

The setting defaults to off and is stored per Windows user in `%LOCALAPPDATA%\SignalTV\http-fallback.setting`. The app ignores older per-channel choices when deciding whether to allow HTTP. A missing or unreadable setting keeps fallback off.

Every channel selection starts on HTTPS. If playback cannot start in the browser, an eligible live stream can retry through the included 64-bit VLC 3.x player. VLC also tries HTTPS first. Only after a secure startup fails or times out may VLC use a fresh, original HTTP playlist from the same server. This requires an HTTP HLS playlist supplied by Dinbox on a standard port and a DNS hostname. A new host or channel selection starts on HTTPS again. HTTPS-only links are never rewritten to HTTP.

HTTP exposes the temporary link and video to anyone monitoring the network and allows tampering with the video. Sign-in, account data and the TV guide stay on HTTPS. Certificate validation remains enabled. The setting leaves recordings, video on demand and the portal's own controls unchanged.

### Player behaviour

Starting with 1.0.1, eligible live HLS channels including Digi 24 HD use the independent VLC player even when the browser can decode the video. This keeps playback separate from portal navigation during a session refresh. Adaptive downloading also recognises single-variant playlists with a compatible media playlist on the same host. Playback still starts on HTTPS.

The portal handles archives, PIN-protected channels and formats that need browser playback. An HTTPS-only stream that fails to start in VLC can also retry in the browser. A portal refresh can interrupt a browser-only feed.

When VLC reports a video surface and an advancing clock, Dinbox TV sends the same stream-ready notification that the portal receives from its browser player. It ignores redundant replacement links while the decoder is playing normally. The app still accepts new links on a genuine stall or decoder failure.

## Guide and controls

- The guide uses the channel's service ID with the signed-in Dinbox player. The same private WebView moves into Dinbox TV during playback. Dinbox handles subscriptions, PINs and stream delivery. Dinbox TV does not save stream links.
- The portal and the player fit the available window area as you resize, maximize or restore. The 16:9 picture stays centered. Black margins appear when the window has a different shape.

- VOD uses the portal's structured XML parser when its Windows device classification is empty. This avoids the home-screen freeze and retains the real VOD lists.
- The native guide reads XML and JSON. It displays visible channels explicitly marked as subscribed and requests missing current listings for unprotected channels as they come into view. Some channels have no programme data from Dinbox.
- The portal template requests HTTPS upgrades for insecure resources, including playlists and their media segments. Streams without a working HTTPS endpoint may fail. Certificate checks stay enabled.

The welcome screen, TV guide, portal and player share one Windows window.
Dinbox handles sign-in in an embedded InPrivate WebView2 session. Dinbox TV
does not export cookies, read the login response or save your Dinbox password.
It does not share a device ID with other applications. Closing the app ends
the browser session.
