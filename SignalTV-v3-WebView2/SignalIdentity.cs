using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Web;

namespace SignalTV;

internal static class SignalIdentity
{
    internal const string Brand = "Dinbox";
    internal const string Model = "Windows PC";
    // Dinbox's compatibility value for the Windows client. The local platform remains Windows.
    internal const string SettingsDevice = "android_stb";
    internal const string WindowsProfile = SettingsDevice + "_Windows PC";
    internal const string SettingsPath = "/api/tvmiddleware/api/portal/settings/list";
    internal const string LoginPath = "/api/tvmiddleware/api/login";

    internal static string GetOrCreateId(string dataFolder)
    {
        Directory.CreateDirectory(dataFolder);
        var path = Path.Combine(dataFolder, "device.id");
        if (!File.Exists(path))
        {
            // Publish a complete ID even if two instances start together.
            var temp = Path.Combine(dataFolder, Path.GetRandomFileName());
            try
            {
                File.WriteAllText(temp, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)));
                try { File.Move(temp, path); }
                catch (IOException) when (File.Exists(path)) { /* Another instance saved its ID first. */ }
            }
            finally { File.Delete(temp); }
        }
        var id = File.ReadAllText(path);
        if (id.Length != 16 || !id.All(char.IsAsciiHexDigitLower))
            throw new InvalidDataException("Invalid Dinbox TV device ID.");
        return id;
    }

    internal static string DocumentInterface(string? dataFolder = null)
    {
        var deviceId = GetOrCreateId(dataFolder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SignalTV"));
        string info = JsonSerializer.Serialize(new { platform = "Windows", brand = Brand, model = Model });
        string origins = JsonSerializer.Serialize(new[] {
            PortalGuide.Home.GetLeftPart(UriPartial.Authority),
            PortalGuide.Alternate.GetLeftPart(UriPartial.Authority)
        });
        return $$"""
            (() => {
                if (window !== window.top || !{{origins}}.includes(location.origin) ||
                    !location.pathname.startsWith('/templates/') || 'SignalTV' in window) return;
                // Some playlist URLs are HTTP even on the HTTPS portal. Let WebView2
                // upgrade them and their segments, keeping its certificate checks.
                document.addEventListener('DOMContentLoaded', () => {
                    const policy = document.createElement('meta');
                    policy.httpEquiv = 'Content-Security-Policy';
                    policy.content = 'upgrade-insecure-requests';
                    document.head.appendChild(policy);
                }, { once: true });
                const info = Object.freeze({{info}});
                Object.defineProperty(window, 'SignalTV', {
                    value: Object.freeze({ getDeviceInfo: () => info })
                });

                // Share the saved ID without re-encoding any other query fields.
                const login = '{{LoginPath}}';
                const feeds = new Set([
                    '/api/tvmiddleware/api/account/status',
                    '/api/tvmiddleware/api/application/list',
                    '/api/tvmiddleware/api/channel/list',
                    '/api/tvmiddleware/api/v2/channel/list',
                    '/api/tvmiddleware/api/channel/list/programs'
                ]);
                function withDeviceId(raw) {
                    if (typeof raw !== 'string' || raw.includes('#')) return raw;
                    const target = new URL(raw, document.baseURI);
                    if (target.origin !== location.origin || target.username || target.password) return raw;
                    const path = target.pathname.replace(/\/$/, '');
                    const feed = feeds.has(path);
                    if (!feed && (path !== login || !raw.includes(login))) return raw;
                    const fields = target.searchParams;
                    if (feed && (fields.has('password') || fields.has('abonement'))) return raw;
                    const count = fields.getAll('device_uid').length;
                    if (feed && count === 0) {
                        const query = raw.indexOf('?');
                        const separator = query < 0 ? '?' : (query === raw.length - 1 || raw.endsWith('&')) ? '' : '&';
                        return raw + separator + 'device_uid={{deviceId}}';
                    }
                    if (count !== 1) return raw;
                    const i = raw.indexOf('?') + 1;
                    if (!i) return raw;
                    return raw.slice(0, i) + raw.slice(i).replace(/(^|&)device_uid=[^&]*/, '$1device_uid={{deviceId}}');
                }

                // The compatibility class applies only to the portal's public settings GET.
                const settings = '{{SettingsPath}}';
                const windowsProfile = '{{WindowsProfile}}';
                const generalProfile = '{{SettingsDevice}}';
                let nextProfile = windowsProfile;
                function labelSettings(raw, profile) {
                    if (typeof raw !== 'string' || !raw.includes(settings) || raw.includes('#')) return null;
                    const target = new URL(raw, document.baseURI);
                    if (target.origin !== location.origin || target.username || target.password ||
                        (target.pathname !== settings && target.pathname !== settings + '/')) return null;
                    const fields = target.searchParams;
                    if (fields.has('password') || fields.has('abonement') || fields.getAll('authkey').some(Boolean) ||
                        fields.getAll('brand').length !== 1 || fields.getAll('model').length !== 1 ||
                        fields.getAll('device').length !== 1) return null;
                    const { brand, model } = window.SignalTV.getDeviceInfo();
                    const singleId = fields.getAll('device_uid').length === 1;
                    const i = raw.indexOf('?') + 1;
                    if (!i) return null;
                    return raw.slice(0, i) + raw.slice(i).split('&').map(pair => {
                        if (singleId && pair.startsWith('device_uid=')) return 'device_uid={{deviceId}}';
                        if (pair.startsWith('brand=')) return 'brand=' + encodeURIComponent(brand);
                        if (pair.startsWith('model=')) return 'model=' + encodeURIComponent(model);
                        if (pair.startsWith('device=')) return 'device=' + encodeURIComponent(profile);
                        return pair;
                    }).join('&');
                }
                // Let the portal initiate the second call, on the same page and session.
                // Its HTTP 200 with application error 2 requests the general profile next.
                const watching = new WeakSet();
                function stopWatching(request) {
                    if (watching.delete(request))
                        request.removeEventListener('readystatechange', onSettingsReady, true);
                }
                function onSettingsReady() {
                    if (this.readyState !== 4) return;
                    stopWatching(this);
                    nextProfile = windowsProfile;
                    if (this.status !== 200) return;
                    try {
                        const data = this.responseType === 'json' ? this.response : JSON.parse(this.responseText);
                        if (data?.error === 2 || data?.error === '2') nextProfile = generalProfile;
                    } catch { /* The portal handles other responses. */ }
                }
                // The portal's legacy VOD string scanner can loop on nested XML.
                // Select its built-in DOM parser for this Windows client only while
                // choosing the format. Restore the device method before dispatch.
                const wrapped = new WeakSet();
                function useStructuredVod() {
                    const data = window.App?.data;
                    const list = data?.requestVideoList;
                    if (typeof list !== 'function' || wrapped.has(list) ||
                        typeof data.request !== 'function') return;
                    function requestVideoList(...args) {
                        const device = window.App?.device;
                        const kind = device?.getDeviceKind;
                        if (typeof kind !== 'function' || kind.call(device) !== '')
                            return Reflect.apply(list, this, args);
                        const request = this.request;
                        const restore = () => {
                            device.getDeviceKind = kind;
                            this.request = request;
                        };
                        try {
                            device.getDeviceKind = () => 'windows';
                            this.request = function(...params) {
                                restore();
                                return Reflect.apply(request, this, params);
                            };
                            return Reflect.apply(list, this, args);
                        } finally { restore(); }
                    }
                    wrapped.add(requestVideoList);
                    data.requestVideoList = requestVideoList;
                }
                const open = XMLHttpRequest.prototype.open;
                XMLHttpRequest.prototype.open = function(method, url, ...rest) {
                    try { useStructuredVod(); } catch { /* Portal still loading. */ }
                    let settingsUrl = null;
                    if (method === 'GET' && arguments.length >= 2) {
                        try {
                            settingsUrl = labelSettings(url, nextProfile);
                            if (settingsUrl === null) arguments[1] = withDeviceId(url);
                        } catch { /* use the original URI */ }
                    }
                    stopWatching(this);
                    if (settingsUrl !== null) arguments[1] = settingsUrl;
                    const result = Reflect.apply(open, this, arguments);
                    if (settingsUrl !== null) {
                        if (nextProfile === windowsProfile) {
                            watching.add(this);
                            this.addEventListener('readystatechange', onSettingsReady, true);
                        }
                        nextProfile = windowsProfile;
                    }
                    return result;
                };
            })();
            """;
    }

    internal static bool IsSettings(Uri uri) => PortalGuide.IsPortal(uri) &&
        (uri.AbsolutePath == SettingsPath || uri.AbsolutePath == SettingsPath + "/");

    internal static bool IsConfirmed(Uri uri)
    {
        if (!IsSettings(uri)) return false;
        var fields = HttpUtility.ParseQueryString(uri.Query);
        return fields["brand"] == Brand && fields["model"] == Model &&
            fields["device"] is WindowsProfile or SettingsDevice;
    }
}
