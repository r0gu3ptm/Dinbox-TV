#if DINBOX_STANDALONE
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace SignalTV;

internal static class Standalone
{
    internal static string? BrowserFolder(bool bundledOnly = false)
    {
        // Use the serviced Evergreen browser when at least as new as the offline copy.
        if (!bundledOnly)
        {
            try
            {
                var version = CoreWebView2Environment.GetAvailableBrowserVersionString();
                if (CoreWebView2Environment.CompareBrowserVersions(version, "159.0.4402.55") >= 0)
                    return null;
            }
            catch (WebView2RuntimeNotFoundException) { }
            catch (System.Runtime.InteropServices.COMException) { }
        }
        var folder = new DirectoryInfo(Path.Combine(AppContext.BaseDirectory, "Browser"));
        if (OperatingSystem.IsWindowsVersionAtLeast(10) && !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            // Fixed WebView2 on Windows 10 needs AppContainer read/execute access.
            // Scope this to the public browser binaries, never the profile or app data.
            var acl = folder.GetAccessControl(AccessControlSections.Access);
            foreach (string sid in new[] { "S-1-15-2-1", "S-1-15-2-2" })
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),
                    FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
            folder.SetAccessControl(acl);
        }
        return folder.FullName;
    }

    // Offline packaging check. Never open the portal or touch the normal browser profile.
    internal static async Task<int> CheckAsync(Window host)
    {
        int step = 10;
        try
        {
            if (ChannelLogos.For("Eurosport 4K") == null || ChannelLogos.For("E! HD") == null) return step;
            step = 11;
            // VLC can initialize even when individual decoder plugins are missing.
            var player = Path.Combine(AppContext.BaseDirectory, "Player");
            foreach (var file in new[] { "libvlc.dll", "libvlccore.dll", @"plugins\codec\libavcodec_plugin.dll",
                                         @"plugins\demux\libadaptive_plugin.dll", @"plugins\demux\libts_plugin.dll" })
                if (!File.Exists(Path.Combine(player, file))) return step;
            if (!NativeVideo.Available) return step;
            step = 12;
            var profile = Path.Combine(Path.GetTempPath(), "DinboxTV-BundleCheck", Guid.NewGuid().ToString("N"));
            var forceLocal = true;
#if DINBOX_ONLINE
            forceLocal = File.Exists(Path.Combine(AppContext.BaseDirectory, "Browser", "msedgewebview2.exe"));
#endif
            var env = await CoreWebView2Environment.CreateAsync(BrowserFolder(forceLocal), profile).WaitAsync(TimeSpan.FromSeconds(45));
            step = 13;
            var controller = await env.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(host).Handle)
                .WaitAsync(TimeSpan.FromSeconds(45));
            try
            {
                step = 14;
                var page = controller.CoreWebView2;
                var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                page.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
                page.NavigateToString("<!doctype html><title>Dinbox</title>");
                if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15))) return step;
                return await page.ExecuteScriptAsync("document.title") == "\"Dinbox\"" ? 0 : 15;
            }
            finally { controller.Close(); }
        }
        catch (Exception) { return step; }
    }
}
#endif
