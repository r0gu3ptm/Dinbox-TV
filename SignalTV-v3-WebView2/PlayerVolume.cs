using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Wpf;

namespace SignalTV;

internal sealed partial class NativeVideo
{
    private int volume = 100;
    private bool volumePending;

    internal void SetVolume(int level)
    {
        volume = Math.Clamp(level, 0, 100);
        ApplyVolume();
    }

    private void ApplyVolume()
    {
        if (player == IntPtr.Zero) return;
        // VLC can create its audio output after play starts. Retry on the
        // existing player clock until the new output accepts the level.
        volumePending = libvlc_audio_set_volume(player, volume) != 0 ||
                        libvlc_media_player_get_state(player) < 3;
    }

    [DllImport("libvlc")] private static extern int libvlc_audio_set_volume(IntPtr player, int volume);
}

internal sealed partial class DinboxPortal
{
    private int outputVolume = 100;

    internal void SetVolume(int level)
    {
        outputVolume = Math.Clamp(level, 0, 100);
        nativeVideo?.SetVolume(outputVolume);
        _ = ApplyWebVolumeAsync(browser);
        if (rewindView is { } active) _ = ApplyWebVolumeAsync(active);
        if (pausePreparation?.View is { } waiting) _ = ApplyWebVolumeAsync(waiting);
    }

    private async Task ApplyWebVolumeAsync(WebView2 view)
    {
        try
        {
            if (closed || view.CoreWebView2 is not { } core) return;
            core.IsMuted = outputVolume == 0;
            if (view == browser && !template) return;
            // Never unmute a media element here. Prepared recordings have
            // their own independent silent state until the actual handoff.
            await core.ExecuteScriptAsync($$"""
                (() => {
                    const key = Symbol.for('DinboxTV.volume');
                    if (document[key] === undefined) {
                        const apply = e => {
                            if (e.target instanceof HTMLMediaElement) e.target.volume = document[key];
                        };
                        document.addEventListener('loadedmetadata', apply, true);
                        document.addEventListener('play', apply, true);
                    }
                    document[key] = {{outputVolume}} / 100;
                    for (const element of document.querySelectorAll('audio,video')) element.volume = document[key];
                })()
                """).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception error) when (error is InvalidOperationException or COMException or TimeoutException or TaskCanceledException)
        {
            // A navigation or channel switch can dispose the old document.
            // The replacement applies the latest level before playback.
        }
    }
}
