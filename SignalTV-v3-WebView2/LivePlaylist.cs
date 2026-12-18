namespace SignalTV;

// Each selection starts securely. Only a failed host can use the original HTTP
// playlist during this tune. Never reconstruct HTTP from an HTTPS-only URL.
internal sealed class LivePlaylist(bool allowHttpFallback)
{
    internal static bool CanUseNative(bool replay, bool protectedChannel) => !replay && !protectedChannel;
    internal bool SecureOnly { get; private set; }
    internal bool Blocked { get; private set; }
    private string? candidateHost, failedHost;

    internal Uri? Resolve(string source)
    {
        candidateHost = null;
        SecureOnly = false;
        Blocked = false;
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 || uri.IsLoopback ||
            !uri.AbsolutePath.EndsWith(".m3u8", StringComparison.Ordinal)) return null;
        if (uri.Scheme == "https")
        {
            SecureOnly = true;
            failedHost = null;
            return uri;
        }

        if (uri.IsDefaultPort && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.'))
        {
            if (allowHttpFallback && failedHost == uri.IdnHost) return uri;
            candidateHost = uri.IdnHost;
        }
        failedHost = null;
        return new UriBuilder(uri) { Scheme = "https", Port = uri.IsDefaultPort ? -1 : uri.Port }.Uri;
    }

    internal void OnStartupFailure()
    {
        if (candidateHost == null) return;
        if (allowHttpFallback) failedHost = candidateHost;
        else Blocked = true;
        candidateHost = null;
    }
}
