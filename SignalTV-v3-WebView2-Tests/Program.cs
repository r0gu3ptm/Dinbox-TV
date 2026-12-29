using SignalTV;
using System.Text.Json;
static void Check(bool ok, string test) {
    if (!ok) throw new Exception(test);
    Console.WriteLine("PASS " + test);
}
{
    foreach (var (w, h, dpi, left, top) in new[] {
        (1280, 720, 1.0, 0, 0), (1366, 768, 1.0, 0, 0), (1366, 768, 1.25, -1366, 0),
        (1366, 768, 1.5, 0, 0), (1536, 864, 1.25, 0, 60), (1920, 1080, 1.5, 0, 0),
        (1920, 1080, 2.0, 0, -1080), (2560, 1600, 2.0, 1920, 0), (3840, 2160, 1.5, 0, 0) })
    {
        var work = new System.Drawing.Rectangle(left, top, w, h - (int)(48 * dpi));
        var preferred = new System.Drawing.Rectangle(0, 0, (int)(1280 * dpi), (int)(820 * dpi));
        var (fit, minWidth, minHeight) = WindowPlacement.Fit(work, preferred, dpi, startup: true);
        Check(work.Contains(fit) && minWidth * dpi <= fit.Width && minHeight * dpi <= fit.Height &&
              Math.Abs((fit.Left - work.Left) - (work.Right - fit.Right)) <= 1 &&
              Math.Abs((fit.Top - work.Top) - (work.Bottom - fit.Bottom)) <= 1 &&
              fit.Width == Math.Min(preferred.Width, work.Width - 2 * (int)Math.Round(12 * dpi)) &&
              fit.Height == Math.Min(preferred.Height, work.Height - 2 * (int)Math.Round(12 * dpi)),
              $"Window fits the working area at {w}x{h}, {dpi:P0}");
        var moved = fit;
        moved.Offset(-w, -h);
        Check(WindowPlacement.Fit(work, fit, dpi, false).Bounds == fit &&
              work.Contains(WindowPlacement.Fit(work, moved, dpi, false).Bounds),
              "Display change recovers an off-screen window and preserves a visible one");
    }
}
{
    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr handle);
    foreach (var (width, height, targetWidth, targetHeight) in new[] {
        (1024, 576, 1024, 576), (1280, 720, 1280, 720), (1281, 721, 1280, 720),
        (1920, 960, 1280, 640), (1920, 1080, 1280, 720), (3840, 2160, 1280, 720) })
    {
        using var image = new System.Drawing.Bitmap(width, height);
        var handle = image.GetHbitmap();
        System.Windows.Media.Imaging.BitmapSource frame;
        try { frame = NativeFrame.Capture(handle, width, height); }
        finally { DeleteObject(handle); }
        frame.CopyPixels(new System.Windows.Int32Rect(0, 0, 1, 1), new byte[4], 4, 0);
        Check(frame.IsFrozen && frame.PixelWidth == targetWidth && frame.PixelHeight == targetHeight,
            $"Retain the paused frame at {width}x{height} after releasing its native bitmap");
    }
}
{
    var legacyFolder = Directory.CreateTempSubdirectory("Dinbox.Profile.");
    try
    {
        string FileInProfile(string name) => Path.Combine(legacyFolder.FullName,name);
        string id = FileInProfile("device.id");
        const string savedId = "fedcba9876543210";
        var old = new Dictionary<string,string> {
            ["device.id"] = savedId,
            ["viewing.json"] = """{"Favourites":["8","27"],"Audio":{"8":"eng:0"},"LastChannel":"8","WebRewind":true,"ResumeLive":true}""",
            ["http-fallback.setting"] = "enabled",
            ["updates-installed.json"] = """{"Skip":"1.2.3"}""",
            ["updates-standalone.json"] = """{"Skip":"1.3.0"}""",
            ["device-id.txt"] = new string('a',32),
            ["prima-4k.choice"] = "allow " + new string('b',64),
            ["eurosport-4k.choice"] = "allow " + new string('c',64)
        };
        foreach (var (name, value) in old) File.WriteAllText(FileInProfile(name),value);
        File.WriteAllText(FileInProfile("adaptive-off.setting"),"off");
        File.WriteAllText(FileInProfile("playback-health.log"),"diagnostics");
        ProtectedSettings.Migrate(legacyFolder.FullName);
        foreach (var (name,value) in old)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(value);
            Check(File.ReadAllBytes(FileInProfile(name)).AsSpan().IndexOf(bytes)<0 &&
                ProtectedSettings.Read(FileInProfile(name)).SequenceEqual(bytes), "encrypted migration of " + name);
        }
        var viewer = ViewingPreferences.Load(FileInProfile("viewing.json"));
        Check(viewer.LastChannel=="8" && viewer.Favourites.SetEquals(["8","27"]) &&
            viewer.Audio["8"]=="eng:0" && viewer.WebRewind && viewer.ResumeLive, "migrate playback and favourites");
        Check(!File.Exists(FileInProfile("adaptive-off.setting")) && !DownloadChoice.Read(FileInProfile("adaptive.setting"))
            && new HttpChoices(legacyFolder.FullName).AllowHttpFallback, "retain explicit playback choices");
        Check(UpdateChoice.Read(FileInProfile("updates-installed.json")).Skip=="1.2.3" &&
            UpdateChoice.Read(FileInProfile("updates-standalone.json")).Skip=="1.3.0", "retain both update choices");
        Check(File.ReadAllText(FileInProfile("playback-health.log"))=="diagnostics" &&
            !legacyFolder.GetFiles("*.tmp").Any(), "leave diagnostics unchanged and no temporary settings");
        var ciphertext = File.ReadAllBytes(id);
        File.Delete(FileInProfile("settings.v1")); // simulate interruption before final marker
        ProtectedSettings.Migrate(legacyFolder.FullName);
        ProtectedSettings.Migrate(legacyFolder.FullName);
        Check(SignalIdentity.GetOrCreateId(legacyFolder.FullName)==savedId && File.ReadAllBytes(id).SequenceEqual(ciphertext),
            "resume incomplete migration without rotating the device ID or double encryption");
        var http = new HttpChoices(legacyFolder.FullName);
        var setting = FileInProfile("http-fallback.setting");
        var corrupted = File.ReadAllBytes(setting);
        corrupted[^1] ^= 1;
        File.WriteAllBytes(setting,corrupted);
        Check(!http.AllowHttpFallback, "tampered encrypted setting fails closed");
        File.WriteAllText(setting,"enabled");
        ProtectedSettings.Migrate(legacyFolder.FullName);
        Check(!http.AllowHttpFallback, "do not import an unprotected HTTP choice after migration");
        ProtectedSettings.Write(FileInProfile("adaptive.setting"),"enabled"u8.ToArray());
        File.Copy(FileInProfile("adaptive.setting"),setting,true);
        Check(!http.AllowHttpFallback, "encrypted settings are bound to their individual purposes");
        ciphertext[^1] ^= 1;
        File.WriteAllBytes(id,ciphertext);
        bool rejected=false;
        try { SignalIdentity.GetOrCreateId(legacyFolder.FullName); } catch(InvalidDataException) { rejected=true; }
        Check(rejected && File.ReadAllBytes(id).SequenceEqual(ciphertext), "never replace an unreadable identity");
    }
    finally { legacyFolder.Delete(recursive:true); }
}

const string route = "/api/tvmiddleware/api/v2/channel/list/";
{
    var links = new LinkRenewal();
    Check(!links.Take(100 * 60000), "never request a link based only on channel age");
    foreach (int minute in new[] { 33, 69, 106 })
    {
        long now = minute * 60_000L;
        links.Arm(now);
        Check(!links.Take(now + 2999) && links.Take(now + 3000) && links.Attempts == 1,
            $"renew on a fresh authorization at {minute} minutes");
        Check(!links.Take(now + 3000 + LinkRenewal.ResponseMs - 1), "do not overlap requests");
        if (minute == 33)
        {
            links.Cancel();
            Check(!links.Take(now + 30_000), "cancel retry on a received link or interrupted tune");
        }
        else
        {
            Check(links.Take(now + 3000 + LinkRenewal.ResponseMs) && links.Attempts == 2 &&
                !links.Take(now + 60_000), "missing response allows exactly one retry in this session");
        }
    }
    links.Arm(0);
    Check(!links.Take(90000), "a paused tune cannot use a stale renewal window");
}
{
    var origin = new Uri("https://media.example.test/guide/live.m3u8");
    const string singleMaster = "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-STREAM-INF:BANDWIDTH=3000000,RESOLUTION=1920x1080\n";
    const string child = "video/index.m3u8?ticket=a%2Fb";
    Check(LiveManifest.SingleVariant(origin, singleMaster + child)?.AbsoluteUri ==
        "https://media.example.test/guide/" + child, "Digi 24 HD master preserves the signed child URL");
    foreach (var invalid in new[] { singleMaster, singleMaster + child + "\n#EXT-X-STREAM-INF:BANDWIDTH=1\nlow.m3u8",
        singleMaster + "http://media.example.test/video.m3u8", singleMaster + "//other.example.test/video.m3u8",
        singleMaster + "live.m3u8", singleMaster + "clip.ts", singleMaster + child + "\n#EXT-X-SESSION-KEY:METHOD=AES-128",
        singleMaster.Replace("#EXT-X-VERSION:3","#EXT-X-MEDIA:TYPE=AUDIO") + child,
        singleMaster.Replace("RESOLUTION=", "AUDIO=") + child })
        Check(LiveManifest.SingleVariant(origin, invalid) == null, "leave unsupported or unsafe master to the player");
    const string head = "#EXTM3U\n#EXT-X-TARGETDURATION:6\n";
    const string entry = "#EXTINF:6.0,\n1.ts?ticket=example\n";
    var manifest = LiveManifest.Parse(origin, head + entry + entry.Replace("1.ts","2.ts") +
        entry.Replace("1.ts","3.ts") + entry.Replace("1.ts","4.ts"))!;
    const string stamp = "#EXT-X-PROGRAM-DATE-TIME:2026-12-18T22:13:06.250+02:00\n";
    var withDate = LiveManifest.Parse(origin,head + entry + stamp + entry.Replace("1.ts","2.ts"))!;
    Check(withDate.FirstUtc()==DateTimeOffset.Parse("2026-12-18T20:13:00.250Z").ToUnixTimeMilliseconds()/1000d,
        "Pause maps programme time from a later timestamp with the correct timezone");
    Check(manifest.FirstUtc()==null && LiveManifest.Parse(origin,head+entry+"#EXT-X-DISCONTINUITY\n"+stamp+entry)!.FirstUtc()==null,
        "No guessed timestamp across missing or discontinuous segments");
    Check(manifest.Pieces.Length == 4 && manifest.Pieces[0].Duration == 6 &&
        manifest.Pieces[0].Url.Query == "?ticket=example","keep signed HLS requests in memory");
    foreach(var tag in new[]{"#EXT-X-BYTERANGE:1024", "#EXT-X-MAP:URI=\"init.mp4\"", "#EXT-X-KEY:METHOD=AES-128",
        "#EXT-X-STREAM-INF:BANDWIDTH=2000000","#EXT-X-ENDLIST"})
        Check(LiveManifest.Parse(origin, head + tag + "\n" + entry) == null, "skip special HLS format "+tag);
    foreach (var path in new[]{"http://media.example.test/a.ts","https://other.test/1.ts","file:///x.ts","https://127.0.0.1/test.ts"})
        Check(LiveManifest.Parse(origin, head+entry.Replace("1.ts",path))==null,"unsupported route stays out of downloader "+path);
    Check(AdaptiveHls.Adjust(6,6,3.1)==8 && AdaptiveHls.Adjust(8,6,1.5)==8 && AdaptiveHls.Adjust(8,6,0.9)==7,
        "adjust range workers against segment duration");
    Check(AdaptiveHls.Adjust(31,6,5)==32 && AdaptiveHls.Adjust(2,6,0.2)==2,"enforce worker bounds");
    foreach(string mode in new[]{"normal","ignored","invalid","retry","cors","cancel"})
    {
        var fake = new HlsServer(mode);
        using var network = new HttpClient(fake);
        using var download = new AdaptiveHls(true,network);
        download.Update(manifest);
        Check(download.Request(new Uri(origin,"1.ts?ticket=other"))==null, "reject unlisted segment "+mode);
        var first=download.Request(manifest.Pieces[0].Url)!;
        if(mode=="cancel"){
            await fake.Called.Task.WaitAsync(TimeSpan.FromSeconds(2));
            download.Dispose();
            bool cancelled=false;
            try { await first; } catch(OperationCanceledException) {cancelled=true;}
            Check(cancelled,"switch cancels pending transfer");
            continue;
        }
        if(mode=="cors"){
            bool direct=false;
            try {await first;}catch(InvalidOperationException){direct=true;}
            Check(direct,"respect browser CORS");
            continue;
        }
        Check((await first).SequenceEqual(fake.Payload),"exact segment contents "+mode);
        if(mode=="normal"){
            Check(download.Sample is {Serial: >0, DownloadMbps: >0} &&
                Math.Abs(download.Sample.MediaMbps - fake.Payload.Length * 8e-6/6) < 0.00001,
                "media bitrate uses segment duration, speed uses transfer time");
            Check(fake.Peak>1 && fake.Peak<=6,"workers actually overlap");
            Check(download.Summary().Contains("prefetched=2"),"prefetch at most two segments ahead");
            Check((await download.Request(manifest.Pieces[1].Url)!).SequenceEqual(fake.Payload)
                && download.Summary().Contains("hits=1"),"reuse pending fetch in order");
            Check(!download.Summary().Contains("ticket"),"no signed links in metrics");
        }
        if(mode=="ignored" || mode=="invalid") Check(download.Summary().Contains("workers=1"),"disable bad range responses "+mode);
        if(mode=="retry") Check(download.Summary().Contains("retries=1"),"retry transient part failure");
    }
}
{
    string folder = Directory.CreateTempSubdirectory("PlaybackLog-").FullName;
    string file = Path.Combine(folder, "health.log");
    try
    {
        var log = new PlaybackLog(file);
        var channel = new Channel("56", "NeverLogThis", "", "", "", [], "private-id");
        log.Begin(channel, TuneReason.StartupResume, true);
        log.Write("auth-expired");
        log.Begin(channel, TuneReason.AuthorizationResume, true);
        log.Begin(channel with { ParentalControl = true }, TuneReason.ChannelSwitch, false);
        log.Begin(channel with { Number = "56\r\nprivate-id" }, TuneReason.Guide, true);
        var lines = File.ReadAllLines(file);
        Check(lines.Length == 5 && lines.All(s => DateTimeOffset.TryParse(s.Split(' ')[0], out _)) &&
            lines.Select(s => s.Split(' ')[1]).Distinct().Count() == 1, "timestamps and consistent playback run");
        Check(lines[1].Contains("tune=1 channel=56") && lines[2].Contains("tune=2 channel=56") &&
            lines[2].Contains("reason=AuthorizationResume"), "expiry and new tune have distinct IDs and a resume cause");
        Check(lines.Skip(3).All(l => l.Contains("channel=-")) &&
            !lines.Any(l => l.Contains("NeverLogThis") || l.Contains("private-id")), "omit protected, malformed and private metadata");
        File.WriteAllText(file, new string('x', 512 * 1024));
        log.Write("progress");
        Check(File.Exists(file + ".1") && File.ReadAllLines(file).Single().Contains("progress"), "rotate and continue");
        new PlaybackLog(Path.Combine(file, "unwritable")).Write("progress");
        Check(File.Exists(file), "logging failure does not interrupt playback");
    }
    finally { Directory.Delete(folder, true); }
}
{
    var automatic = new LoginRefresh();
    automatic.NavigationStarted();
    Check(automatic.SignedIn(false) == LoginRefresh.Action.Show &&
        automatic.SignedIn(true) == LoginRefresh.Action.Show, "automatic sign-in does not reload");
    foreach (bool listFirst in new[] { false, true })
    {
        var login = new LoginRefresh();
        login.ManualLoginShown();
        login.ManualLoginShown();
        login.NavigationStarted();
        Check(!login.Reconnecting && login.SignedIn(listFirst) == LoginRefresh.Action.Reload,
            $"manual sign-in refreshes once on success (catalogue first: {listFirst})");
        Check(login.SignedIn(!listFirst) == LoginRefresh.Action.Wait &&
            login.SignedIn(true) == LoginRefresh.Action.Wait, "ignore old page events before navigation");
        login.NavigationStarted();
        login.NavigationStarted();
        login.ManualLoginShown();
        Check(login.SignedIn(false) == LoginRefresh.Action.Wait &&
            login.SignedIn(true) == LoginRefresh.Action.Show && !login.Reconnecting &&
            login.SignedIn(true) == LoginRefresh.Action.Show, "show only refreshed guide and avoid reload loops");
        login.ManualLoginShown();
        Check(login.SignedIn(true) == LoginRefresh.Action.Reload, "new manual login can refresh again");
    }
}
{
    using var stream = typeof(LogoIndex).Assembly.GetManifestResourceStream("TestLogos.zip")!;
    using var pack = new System.IO.Compression.ZipArchive(stream);
    var logos = new LogoIndex(pack.Entries.Select(e=>e.FullName));
    Check(pack.Entries.Count >= 380 && logos.Find("TVR 1 HD") == "_TVR 1 HD_.png" &&
        logos.Find("TVR 1") == "_TVR 1_.png", "original logo pack and exact HD/SD variants");
    Check(logos.Find("tvr iasi") == "_TVR Iași_.png" && logos.Find("A7TV") == "_A7 TV_.png" &&
        logos.Find("Alfa & Omega HD") == "_Alfa _ Omega HD_.png" &&
        logos.Find("FTV L'ORIGINAL") == "_FTV L_ORIGINAL_.png", "name accents, spacing and punctuation");
    Check(logos.Find("TVR 3 HD") == "_TVR 3_.png" && logos.Find("DIZI") == "_Dizi HD_.png" &&
        logos.Find("Antena 3 CNN HD") == "_Antena 3 HD_.png" && logos.Find("B1 TV") == "_B1_.png" &&
        logos.Find("Viasat Epic Drama") == "_Epic Drama_.png" &&
        logos.Find("Atomic TV HD") == "_Atomic_.png", "same-station quality and known naming variants");
    Check(logos.Find("France 24 HD ENG") != logos.Find("France 24 HD FRA") &&
        logos.Find("France 24 HD GER") == null && logos.Find("TVR 1 4K") == null &&
        logos.Find("National TV9 HD") == null && logos.Find("TVR 77 HD") == null &&
        logos.Find("Unknown") == null, "preserve languages and channel numbers, no guessed branding");
    string[] additions = [
        "National TV2 HD", "Info TV România HD", "CineWOW", "FILMBOX+one", "FILMBOX+emotion",
        "FILMBOX+comedy", "FILMBOX+love&crime", "FILMBOX+ hits", "Viasat Kino", "TVN",
        "ANTENA CHEFI.RO", "DocuBox HD", "Prima HISTORY HD", "Premiera TV"
    ];
    Check(additions.All(name => logos.Find(name) == name + ".png" &&
        pack.GetEntry(name + ".png") is { Length: > 0 and <= 4194304 }),
        "distinct station logos including all five FilmBox variants");
    Check(logos.Find("Viasat Kino HD") == "Viasat Kino.png" &&
        logos.Find("ANTENA CHEFI.RO HD") == "ANTENA CHEFI.RO.png", "shared HD and SD station logos");
}
{
    const long now = 1800000000;
    var airing = new ArchiveEntry(3, now - 3700, now + 20, "On air", "");
    var future = airing with { Id = 4, Start = airing.End, End = airing.End + 3600 };
    Check(airing.Aired(now)==3700 && airing.Aired(now-4000)==0 && airing.Aired(now+80)==3720,
        "Live slider spans only the aired portion of this programme");
    Check(airing.PositionAt(now-180.5,now+60)==3519.5 && airing.PositionAt(now-180.5,now+240)==3519.5,
        "Fixed archive offset survives a pause past the EPG end");
    Check(airing.PositionAt(now+1,now)==null && airing.PositionAt(airing.Start-1,now)==null &&
        airing.PositionAt(airing.End,now+40)==null && airing.PositionAt(double.NaN,now)==null,
        "Reject unrecorded positions and jumps across programme boundaries");
    Check(airing.Matches(airing) && !airing.Matches(airing with { Start=now-800 }) &&
        !airing.Matches(airing with { Title="Changed" }), "Validate paused programme on resume");
    Check(airing.InProgress(airing.Start) && !airing.Available(now) && !airing.InProgress(airing.End)
        && airing.Available(airing.End), "Start-over and completed programmes have separate boundaries");
    Check(ArchiveEntry.Current([airing,future],now)==airing && ArchiveEntry.Current([airing,future],airing.End)==future
        && ArchiveEntry.Current([future],now)==null, "Start-over selects only the current EPG programme");
    Check(ArchiveEntry.Current([airing,airing with { Id=5 }],now)==null
        && ArchiveEntry.Current([airing with { Id=0 }],now)==null, "Reject ambiguous and invalid start-over listings");
    var item = new ArchiveEntry(1, now - 7 * 86400, now - 7 * 86400 + 3600, "Show", "");
    Check(item.Available(now) && !item.Available(now + 1), "rolling seven-day replay boundary");
    Check(!(item with { End = now + 1 }).Available(now) && !(item with { Id = 0 }).Available(now)
        && !(item with { End = item.Start }).Available(now), "in-progress and invalid programmes excluded");
    var hd = new Channel("4", "TVR 2 HD", "TV", "TV", "#fff", [], "184");
    var sd = hd with { Name = "TVR 2", ServiceId = "90" };
    Check(ArchiveEntry.Alternative(hd, [hd, sd]) == sd &&
        ArchiveEntry.Alternative(hd, [hd]) == null && ArchiveEntry.Alternative(sd, [hd, sd]) == null,
        "HD to SD only on the subscribed station");
    Channel? Pair(string source, string target) =>
        ArchiveEntry.Alternative(hd with { Name = source }, [sd with { Name = target }]);
    Check(Pair("TVR 3 HD", "TVR 3") != null && Pair("DIGI Sport 4 HD", "Digi Sport 4") != null &&
        Pair("Dizi HD","DIZI") != null && Pair("Film  HD","Film SD") != null &&
        Pair("Euronews HD ENG","Euronews ENG") != null, "HD labels, language and case variants");
    Check(Pair("France 24 HD ENG","France 24 FRA") == null && Pair("Prima Sport 5 HD","Prima Sport 4") == null &&
        Pair("National TV2 HD","National TV") == null && Pair("Mezzo Live HD","Mezzo") == null &&
        Pair("Eurosport 4K","Eurosport") == null && Pair("Example UHD","Example") == null &&
        Pair("City HD","City HD") == null, "no guessed language, region, number or quality substitutions");
    Check(Pair("Alfa & Omega HD", "Alfa Omega TV") != null && Pair("Trinitas HD","Trinitas TV") != null,
        "named Dinbox SD variants");
    Check(ArchiveEntry.Alternative(hd, [sd with { ParentalControl = true }]) == null &&
        ArchiveEntry.Alternative(hd, [sd, sd with { ServiceId = "91" }]) == null &&
        ArchiveEntry.Alternative(hd with { ParentalControl = true }, [sd]) == null,
        "protected and ambiguous feeds excluded");
    var other = item with { Id = 2, Title = "SHOW " };
    Check(item.Match([other], now) == other && item.Match([other], now + 1) == null &&
        item.Match([other, other with { Id = 3 }], now) == null, "unique, unexpired alternative recording");
    Check(item.Match([other with { Title = "Different" }, other with { Start = item.Start+1 },
        other with { End = item.End-1 }], now) == null, "no replay substitution for different title or times");
    Check((item with { Title = "Ora  de  știri" }).Match([other with { Title = "Ora de știri" }], now) != null,
        "equivalent title spacing");
    var epg = new Programme(hd, new Show("Old EPG", 60, ""), item.LocalStart, item.LocalEnd);
    var next = epg with { Start = item.LocalEnd, End = item.LocalEnd.AddHours(1) };
    var merged = ReplayGuide.Merge(hd, [epg,next], [item], item.LocalStart.AddMinutes(5), next.End, now).ToList();
    Check(merged.Count == 2 && merged[0].Recording == item && merged[0].Show.Title == "Show" && merged[1] == next,
        "replay replaces overlapping EPG, keeps adjacent listing and clipped start");
    Check(!ReplayGuide.Merge(hd, [], [item], item.LocalEnd, next.End, now).Any() &&
        !ReplayGuide.Merge(hd, [], [item], item.LocalStart, item.LocalEnd, now + 1).Any() &&
        !ReplayGuide.Merge(hd with { ParentalControl=true }, [], [item], item.LocalStart, item.LocalEnd, now).Any(),
        "exclude out-of-window, expired and protected replays");
    Check(ReplayGuide.Merge(hd, [epg], [], item.LocalStart, item.LocalEnd, now).Single().Recording == null,
        "past EPG alone cannot start replay");
    Check(ReplayGuide.UsesStandardFeed(hd) && ReplayGuide.Feed(sd) == "SD" &&
        ReplayGuide.Feed(hd with {Name="TVR 1 HD"}) == "HD" && ReplayGuide.Feed(hd with {Name="Prima 4K"}) == "4K" &&
        ReplayGuide.Unconfirmed(hd with {Name="CNN HD"}), "archive feed and uncertain playlist labels");
    Check(new[]{"HD","SD","4K"}.All(feed => ReplayGuide.Matches("Any",feed) && ReplayGuide.Matches(feed,feed)) &&
        new[]{"?","—","…","PIN"}.All(label => !ReplayGuide.Matches("Any",label) && ReplayGuide.Matches(null,label)),
        "available filter excludes absent, protected, pending and unconfirmed feeds");
    Check(!ReplayGuide.Matches("HD","4K") && !ReplayGuide.Matches("SD","HD") && !ReplayGuide.Matches("HD","SD"),
        "separate archive qualities");
    Check(ReplayGuide.Candidate(hd,"SD",null) && !ReplayGuide.Candidate(hd,"HD",null) &&
        ReplayGuide.Candidate(hd,"HD","HD") && !ReplayGuide.Candidate(hd,"SD","HD") &&
        ReplayGuide.Candidate(hd with {Name="TVR 1 HD"},"SD","SD"),
        "SD fallback included by replay feed and last successful playback takes precedence");
    Check(!ReplayGuide.Candidate(hd with {ParentalControl=true},"Any","HD") &&
        !ReplayGuide.Candidate(hd with {ServiceId=null},"Any",null) &&
        !ReplayGuide.Candidate(hd with {Name="CNN HD"},"Any",null) &&
        ReplayGuide.Candidate(hd with {Name="CNN HD"},"HD","HD"), "archive scan eligibility");
}
{
    var temp = Directory.CreateTempSubdirectory("signal-viewing-");
    string file = Path.Combine(temp.FullName, "viewing.json");
    try
    {
        var prefs = ViewingPreferences.Load(file);
        Check(!prefs.AlwaysOnTop && !prefs.IsMuted && prefs.OutputVolume == 100, "first launch retains normal window and full app volume");
        prefs.AlwaysOnTop = true;
        prefs.AdjustVolume(38);
        prefs.AdjustVolume(0);
        Check(prefs.OutputVolume == 0 && prefs.Volume == 38, "mute preserves the last audible level");
        Channel station = new("7", "Station", "TV", "S", "#fff", [], "45");
        prefs.Favourites.UnionWith(["45", "mock:01", "48"]);
        prefs.LastChannel = "45";
        prefs.WebRewind = true;
        prefs.Audio["45"] = "eng:1";
        prefs.Audio["999"] = "untrusted string";
        prefs.Audio["mock:01"] = "ron:0";
        Check(prefs.Save(file), "save viewing preferences");
        Check(ViewingPreferences.Load(file).Audio is {Count:1} entries && entries["45"] == "eng:1",
            "only valid per-station language and ordinal preferences survive restart");
        prefs = ViewingPreferences.Load(file);
        Check(prefs.AlwaysOnTop && prefs.IsMuted && prefs.OutputVolume == 0 && prefs.Volume == 38,
            "pin, mute and volume survive encrypted profile reload");
        prefs.AdjustVolume(38);
        Check(!prefs.IsMuted && prefs.OutputVolume == 38, "slider restores audio from mute");
        prefs.AdjustVolume(175);
        Check(prefs.OutputVolume == 100, "app volume never boosts over 100 percent");
        Check(prefs.WebRewind,"WebView2 rewind choice survives restart");
        Check(prefs.Favourites.SetEquals(["45","48"]) && prefs.ResumeTarget([station]) == station,
            "restore real favourites and last channel by service ID");
        Check(prefs.ResumeTarget([]) == null && prefs.ResumeTarget([station with { ParentalControl = true }]) == null,
            "no automatic playback of missing or PIN-protected stations");
        prefs.ResumeLive = false;
        prefs.Favourites.Remove("45");
        Check(prefs.Save(file) && ViewingPreferences.Load(file).ResumeTarget([station]) == null &&
            ViewingPreferences.Load(file).Favourites.SetEquals(["48"]), "removed favourites and resume opt-out persist");
        File.WriteAllText(file, "{broken");
        Check(ViewingPreferences.Load(file).LastChannel == null, "corrupt file starts safely");
    }
    finally { temp.Delete(true); }
}
{
    var temp = Directory.CreateTempSubdirectory("dinbox-choices-");
    try
    {
        var prefs = new HttpChoices(temp.FullName);
        Check(!prefs.AllowHttpFallback, "new profile defaults to HTTPS only");
        File.WriteAllText(Path.Combine(temp.FullName,"prima-4k.choice"),"allow "+new string('A',64));
        Check(!prefs.AllowHttpFallback,"a legacy choice never grants global permission");
        Check(prefs.Save(true) && new HttpChoices(temp.FullName).AllowHttpFallback, "global opt-in survives restart");
        Check(prefs.Save(false) && !new HttpChoices(temp.FullName).AllowHttpFallback, "global opt-out survives restart");
        var setting = Path.Combine(temp.FullName, "http-fallback.setting");
        File.WriteAllText(setting,"enabled but corrupted");
        Check(!prefs.AllowHttpFallback, "invalid global setting fails closed");
        var broken = new HttpChoices(setting);
        Check(!broken.Save(true) && !broken.AllowHttpFallback, "read-only or invalid location cannot silently enable HTTP");
        Check(temp.GetFiles().Length == 2, "legacy file preserved and no temporary files left");
    }
    finally { temp.Delete(true); }
}
{
    const string source = "http://video.example.test/live/index.m3u8?sig=a%2Fb%2Bz&n=1";
    var secure = source.Replace("http:", "https:");
    Check(LivePlaylist.CanUseNative(false, false) && !LivePlaylist.CanUseNative(false, true) &&
        !LivePlaylist.CanUseNative(true, false) && !LivePlaylist.CanUseNative(true, true),
        "ordinary live channels can keep the decoder across refresh, excluding replays and protected channels");
    var httpsOnly = new LivePlaylist(true);
    Check(httpsOnly.Resolve(secure)?.Scheme == "https" && httpsOnly.SecureOnly &&
        httpsOnly.Resolve(source)?.Scheme == "https" && !httpsOnly.SecureOnly,
        "distinguish HTTPS-only sources from an upgrade of an HTTP original");
    var off = new LivePlaylist(false);
    Check(off.Resolve(source)?.AbsoluteUri == secure, "HTTP disabled still tries HTTPS");
    off.OnStartupFailure();
    Check(off.Blocked && off.Resolve(source)?.AbsoluteUri == secure,"no HTTP when disabled even after failure");
    var tune = new LivePlaylist(true);
    Check(tune.Resolve(source)?.AbsoluteUri == secure && tune.Resolve(source)?.AbsoluteUri == secure,
        "all tunes start secure until an actual failure");
    tune.OnStartupFailure();
    Check(!tune.Blocked && tune.Resolve(source)?.AbsoluteUri == source && tune.Resolve(source+"2")?.AbsoluteUri == source+"2",
        "allow original HTTP and fresh signed links only after the secure attempt fails");
    Check(new LivePlaylist(true).Resolve(source)?.AbsoluteUri == secure, "new selection always retries HTTPS");
    Check(tune.Resolve(secure)?.AbsoluteUri == secure && tune.Resolve(source)?.AbsoluteUri == secure,
        "HTTPS-only links stay secure and clear prior fallback");
    tune.OnStartupFailure();
    Check(tune.Resolve(source.Replace("video.", "other."))?.Scheme == "https", "replacement host gets its own HTTPS attempt");
    tune.OnStartupFailure();
    Check(tune.Resolve(source.Replace("video.", "other."))?.Scheme == "http", "fallback is scoped to the failed host");
    var restricted = new LivePlaylist(true);
    Check(restricted.Resolve("http://localhost/a.m3u8") == null &&
        restricted.Resolve("http://user@video.example.test/a.m3u8") == null &&
        restricted.Resolve("file:///a.m3u8") == null && restricted.Resolve("http://video.example.test/a.ts") == null,
        "invalid native sources rejected");
    foreach(var url in new[]{secure,source.Replace(".test/",".test:8080/"), source.Replace("video.example.test","192.0.2.1")})
    {
        restricted.Resolve(url);
        restricted.OnStartupFailure();
        Check(restricted.Resolve(url)?.Scheme == "https", "no HTTP-only fallback for secure URLs, nonstandard ports or IP literals");
    }
}
{
    var renewal = new LiveRecovery(0);
    renewal.Sample(500, true, false, false);
    renewal.Sample(1500, true, false, false);
    Check(!renewal.Sample(2000, false, false, true, refreshing:true) && renewal.HoldPicture &&
        !renewal.Sample(10000, false, false, false, refreshing:true) && renewal.Attempts == 0,
        "hold the picture during refresh without asking an expired portal to retune");
    Check(renewal.Sample(10500, false, false, false) && renewal.Attempts == 1,
        "a stream that stayed stalled requests recovery after renewal");
    var uninterrupted = new LiveRecovery(0);
    for (int i=1; i<=16; ++i) uninterrupted.Sample(i*900, true, false, false, refreshing:true);
    Check(!uninterrupted.Sample(15000,true,false,false) && !uninterrupted.HoldPicture &&
        uninterrupted.Attempts == 0, "moving video does not need to restart after renewal");
    var recovery = new LiveRecovery(0);
    Check(!recovery.Sample(9000,false,false,false) && !recovery.Sample(10000,true,false,false), "slow startup");
    Check(!recovery.Sample(20000,false,true,false) && !recovery.Sample(30000,false,true,false), "pause is respected");
    Check(!recovery.Sample(32000,false,false,false) && recovery.Message == "Buffering…" &&
        recovery.Sample(36000,false,false,false), "six-second stall triggers a retune");
    Check(!recovery.Sample(37000,false,false,true) && recovery.Sample(44000,false,false,true), "retry backoff");
    Check(!recovery.Sample(96000,false,false,true) && !recovery.Sample(125000,false,false,true), "deadline stops retries");
    recovery.Sample(126000,true,false,false);
    recovery.Sample(127000,true,false,false);
    Check(recovery.Attempts == 0 && !recovery.Sample(128000,false,false,true), "short burst does not reopen expired retry budget");
    for (int i=129000; i<=142000; i+=1000) recovery.Sample(i,true,false,false);
    Check(recovery.Sample(143000,false,false,true), "recovery resets on sustained playback");
}
{
    var watch = new LiveRecovery(0);
    watch.Sample(1000,true,false,false);
    Check(!watch.Sample(3000,false,false,false) && watch.HoldPicture, "hold last live frame during buffering");
    Check(watch.Sample(7000,false,false,false) && watch.Message.Contains("8 s") &&
        watch.Message.Contains("Attempt 1"), "first tune shows a countdown");
    Check(!watch.Sample(9200,false,false,false) && watch.Message.Contains("6 s") && watch.HoldPicture,
        "countdown follows elapsed time even with a delayed sample");
    Check(watch.Sample(15000,false,false,false) && watch.Attempts == 2 && watch.HoldPicture, "retry keeps the same frame");
    Check(!watch.Sample(15500,true,false,false) && !watch.HoldPicture && watch.Attempts == 2,
        "reveal moving video before declaring recovery");
    watch.Sample(16000,true,false,false);
    Check(watch.Message == "Live TV is back" && watch.Attempts == 0, "confirm recovery on two moving samples");
    Check(!watch.Sample(18500,true,false,false) && watch.Message == "", "restoration message disappears");
    Check(!watch.Sample(19000,false,false,true) && watch.HoldPicture && watch.Message.Contains("4 s"),
        "brief progress does not immediately discard a newly loaded stream");
    Check(watch.Sample(23000,false,false,true), "persistent decoder failure starts recovery after cooldown");
    Check(!watch.Sample(24000,false,true,false) && !watch.HoldPicture && watch.Attempts == 0,
        "pause cancels retry and releases the frame");
    var cold = new LiveRecovery(0);
    Check(cold.Sample(500,false,false,true) && !cold.HoldPicture, "never reuse another channel's frame on startup");
    cold.Sample(1000,true,false,false);
    cold.Sample(1500,true,false,false);
    Check(cold.Message == "", "first successful startup is not a restored broadcast");
    cold.Sample(2000,false,false,true);
    for (long time = 2500; time < 62000; time += 500) cold.Sample(time,false,false,true);
    Check(!cold.Sample(62000,false,false,true) && cold.Exhausted && cold.HoldPicture &&
        !cold.Message.Contains("Next try"), "one minute limit with no misleading countdown");
    var intermittent = new LiveRecovery(0);
    intermittent.Sample(500, true, false, false);
    Check(intermittent.Sample(1000, false, false, true), "first hard failure triggers a fresh tune");
    for (int t=1000; t<60000; t+=8000)
    {
        intermittent.Sample(t+500,true,false,false);
        intermittent.Sample(t+1000,true,false,false);
        intermittent.Sample(t+8000,false,false,true);
    }
    Check(intermittent.Exhausted, "short repeated outages share one retry budget");
    var native = new LiveRecovery(0);
    native.Sample(1500,true,false,false);
    Check(native.KeepNativeDecoder(2400,3,true) && native.KeepNativeDecoder(2800,3,false),
        "skip duplicate URLs with a moving or briefly unchanged VLC clock");
    Check(native.KeepNativeDecoder(9500,4,false) && !native.KeepNativeDecoder(9500,3,false) &&
        !native.KeepNativeDecoder(2400,7,false) && !native.KeepNativeDecoder(2400,6,false),
        "respect pause but accept fresh URLs after a stall or decoder failure");
    var coarse = new LiveRecovery(0);
    coarse.Sample(1000,false,false,true);
    coarse.Sample(2100,true,false,false);
    Check(!coarse.Sample(2550,false,false,false) && !coarse.HoldPicture,
        "a repeated VLC timestamp during startup does not refreeze video");
    coarse.Sample(3150,true,false,false);
    Check(coarse.Attempts == 0 && !coarse.HoldPicture, "progress across coarse timestamps confirms playback");
}
{
    var stations = Enumerable.Range(1,354).Select(i =>
        new Channel(i.ToString(), $"TV {i}", "Local", "TV", "#fff", [], $"id{i}")).ToArray();
    var time = new DateTime(2026,12,16,20,0,0);
    var drawerShows = new[] {
        new Programme(stations[3], new Show("Just ended",30,""), time.AddMinutes(-30), time),
        new Programme(stations[3], new Show("Live now",30,""), time, time.AddMinutes(30))
    }.ToLookup(p => p.Channel.Key);
    ChannelRow[] Rows(string query, bool fav = false) =>
        ChannelPicker.Rows(stations.Append(stations[0] with {ServiceId=null}),drawerShows,["id4"],"id4",query,fav,time);
    var visible = Rows("");
    Check(visible.Length == 354 && visible.Single(r => r.Playing).Station.Number == "4",
        "fullscreen list uses subscribed stations and identifies the playing service");
    Check(Rows(" tv 4 ",true).Single() is { Favourite:true, OnNow:"Live now" }, "current programme and favourites");
    Check(Rows("354").Single().Station.Key=="id354" && Rows("354",true).Length == 0, "channel number filtering");
    var categories = TvCategory.Parse("""[{"Id":-1,"Name":"All"},{"Id":7,"Name":" Sports &amp; news "},{"Id":7,"Name":"duplicate"},{"Id":13,"Name":"HD"}]""");
    Check(categories.Length == 2 && categories[0].Name == "Sports & news", "Preserve Dinbox group order and decode labels");
    Check(categories.Select(g => g.ToString()).SequenceEqual(["Sports & news","HD"]),
        "Use only the original TV menu names with no extra headings or prefixes");
    var partialMenu = stations.Take(333).Select(s => s.Key).ToHashSet();
    Check(ChannelPicker.Filter(stations, partialMenu, [], false, "").Count()==333 &&
        ChannelPicker.Filter(stations, null, [], false, "").SequenceEqual(stations),
        "The guide restores the full catalogue even when 21 stations have no TV menu group");
    Check(ChannelPicker.Rows(stations,drawerShows,[],null,"",false,time,partialMenu).Length==333 &&
        Rows("").Select(row=>row.Station).SequenceEqual(stations) && Rows("354").Single().Station == stations.Last(),
        "The drawer restores and finds ungrouped stations in catalogue order");
    var ids = TvCategory.Members("""["id4","id4","id5","unsubscribed"]""", stations);
    Check(ids != null && ids.SetEquals(["id4","id5"]), "TV menu groups only include existing subscribed stations");
    Check(ChannelPicker.Filter(stations,ids,["id4","id8"],true,"tv").Single().Key=="id4" &&
        ChannelPicker.Rows(stations,drawerShows,[],"id5"," TV 5 ",false,time,ids).Single().Playing,
        "Combine category, favourites and search in the guide and drawer");
    Check(TvCategory.Members("false",stations)==null && TvCategory.Members("[]",stations)?.Count==0 &&
        TvCategory.Parse("null").Length==0,"Distinguish category lookup errors from an empty list");
    var stationXml = PortalGuide.Catalogue(Parse("<root><channels><item><id>2</id><name>A</name><category_id>17</category_id><has_subscription>1</has_subscription></item></channels></root>"));
    var stationJson = PortalGuide.Catalogue(Parse("""{"channels":[{"id":2,"name":"A","category_id":"17","has_subscription":true}]}"""));
    Check(stationXml.Channels.Single().Category == "Live TV" && stationJson.Channels.Single().Category == "Live TV",
        "The channel catalogue never supplies a second set of group labels");
}
{
    TvCategory[] groups = [new(1,"Filme și seriale"),new(9,"Știri"),new(6,"Lifestyle"),new(14,"Religie"),new(7,"Sport")];
    var films = new (string Id,string Name)[] {
        ("86","AMC"),("185","AMC HD"),("87","AXN"),("95","Cinemaraton"),("96","Cinemax"),("97","Cinemax 2"),
        ("99","Diva"),("102","Film Now"),("247","FILMBOX+comedy"),("580","FILMBOX+love&crime"),("104","Film Cafe"),
        ("579","Film Cafe HD"),("110","DIZI"),("112","Warner TV"),("113","Viasat Kino"),("876","Viasat Kino HD"),
        ("284","Pro Cinema"),("315","Prima Comedy")
    };
    var missing = films.Concat([("117","DW HD ENG"),("872","Food Network HD"),("285","Maria TV")])
        .Select((p,i)=>new Channel((900+i).ToString(),p.Item2,"Live TV","TV","#fff",[],p.Item1)).ToArray();
    var assigned = Enumerable.Range(1,333).Select(i=>new Channel(i.ToString(),"Station "+i,"Live TV","TV","#fff",[],"s"+i)).ToArray();
    Channel[] all = [..assigned,..missing];
    var raw = groups.ToDictionary(g=>g.Id, _=>new HashSet<string>());
    raw[7].UnionWith(assigned.Select(c=>c.Key));
    raw[9].Add("s2");
    var full = CategoryCoverage.Build(all,groups,raw);
    Check(full.Complete && full.Added==21 && full.Members.Values.SelectMany(m=>m).Distinct().Count()==354 &&
        full.Members[1].SetEquals(films.Select(p=>p.Id)) && full.Members[9].SetEquals(["s2","117"]) &&
        full.Members[6].SetEquals(["872"]) && full.Members[14].SetEquals(["285"]),
        "Supplement all 21 original gaps after a channel renumbering and preserve overlapping memberships");
    Check(raw[1].Count==0 && raw[6].Count==0 && raw[9].Count==1, "Local additions never mutate portal results");
    raw[7].Add("86");
    raw[6].Add("872");
    var updated = CategoryCoverage.Build(all,groups,raw);
    Check(updated.Added==19 && !updated.Members[1].Contains("86") && updated.Members[7].Contains("86") &&
        updated.Members[6].SetEquals(["872"]), "A correction in any group takes priority on refresh");
    raw[7].UnionWith(missing.Select(c=>c.Key));
    Check(CategoryCoverage.Build(all,groups,raw).Added==0, "Stop all local assignments when Dinbox covers the lineup");
    raw.Remove(7);
    var partial = CategoryCoverage.Build(all,groups,raw);
    Check(!partial.Complete && partial.Added==0 && partial.Members[1].Count==0,
        "A failed group lookup cannot cause false local assignments");
    raw[7]=[];
    Check(CategoryCoverage.Build([missing[0] with {Name="Unrelated"}, missing[1] with {ParentalControl=true},
        missing[2] with {ServiceId="9999"}],groups,raw).Added==0,
        "Do not assign reused service IDs, protected channels, or similar names with other IDs");
    Check(CategoryCoverage.Build(all,groups.Skip(1).ToArray(),raw).Members.ContainsKey(1)==false,
        "Never create a category removed from the portal");
}
foreach (var (w,h,aspect) in new[] { (1714,715,16d/9),(984,805,16d/9),(1536,720,4d/3),(3840,2160,16d/9) })
{
    var size = NativeFrame.Fit(new System.Windows.Size(w,h),aspect);
    Check(size.Width <= w && size.Height <= h && Math.Abs(size.Width/size.Height-aspect)<0.001 &&
        (size.Width==w || size.Height==h), $"Keep native video inside black margins at {w}x{h}");
}
foreach (var (w,h) in new[] { (1224,666), (1920,960), (640,310), (880,900), (2560,1440) })
{
    double zoom = PortalGuide.FitZoom(w,h);
    double width = PortalGuide.CanvasWidth * zoom, height = PortalGuide.CanvasHeight * zoom;
    Check(width <= w + .001 && height <= h + .001 && (Math.Abs(width-w)<.001 || Math.Abs(height-h)<.001)
          && Math.Abs(width/height-16d/9)<.001, $"fit portal in {w} x {h}");
}
Check(PortalGuide.Route(new Uri(PortalGuide.Home,route))==PortalGuide.Feed.Channels,"channel feed");
Check(PortalGuide.Route(new Uri(PortalGuide.Alternate,"/api/tvmiddleware/api/channel/list/programs/"))==PortalGuide.Feed.Programmes,"guide feed");
Check(PortalGuide.Route(new Uri(PortalGuide.Home,"/api/tvmiddleware/api/login/"))==PortalGuide.Feed.None,"no login parsing");
Check(PortalGuide.Route(new Uri("https://portal.dinbox.tv.example.invalid"+route))==PortalGuide.Feed.None,"other host");
Check(PortalGuide.Route(new Uri("http://portal.dinbox.tv"+route))==PortalGuide.Feed.None,"no insecure origin");
using var sample = JsonDocument.Parse("""
{"channels":[{"id":1,"name":"Test &amp; TV","has_subscription":1},
{"id":"2","name":"Hidden","has_subscription":"1","is_hidden":true},
{"id":"3","name":"Unsubscribed","has_subscription":0},{"id":"4","name":"No flag"},
{"id":1,"name":"Duplicate","has_subscription":true}]}
""");
static PortalGuide.Row Parse(string text) => PortalGuide.Parse(System.Text.Encoding.UTF8.GetBytes(text));
var data = PortalGuide.Catalogue(Parse(sample.RootElement.GetRawText()));
Check(data.Total==5 && data.Unconfirmed==1 && data.Channels.Single().Name=="Test & TV","filtering, missing status and deduplication");
using var empty=JsonDocument.Parse("""{"channels":[]}""");
Check(PortalGuide.Catalogue(Parse(empty.RootElement.GetRawText())).Channels.Length==0,"empty catalogue");
using var shows=JsonDocument.Parse("""{"channels":[{"id":"1","programs":[{"name":"Sample","begin_time":1700000000,"end_time":1700001000},{"name":"Bad","begin_time":200,"end_time":100}]}]}""");
var guideUri=new Uri(PortalGuide.Home,"/api/tvmiddleware/api/channel/list/programs/");
var show=PortalGuide.Programmes(Parse(shows.RootElement.GetRawText()),guideUri).Single();
Check(show.Show.Title=="Sample" && show.ChannelId==data.Channels[0].Key,"channel mapping and programme times");
var xml = Parse("""
<rss><error>0</error><channels>
<item><id>21</id><name>A &amp; B</name><has_subscription>1</has_subscription><is_parent_control>1</is_parent_control>
<programs><item><name>News</name><begin_time>1700000000</begin_time><end_time>1700001200</end_time></item></programs></item>
<item><id>22</id><name>Hidden</name><is_hidden>1</is_hidden><has_subscription>1</has_subscription></item>
<item><id>23</id><name>Other</name><has_subscription>0</has_subscription></item>
<item><id>24</id><name>Unknown</name></item>
</channels></rss>
""");
var cat=PortalGuide.Catalogue(xml);
Check(cat.Total==4 && cat.Unconfirmed==1 && cat.Channels.Single() is { Name: "A & B", ParentalControl: true }, "XML catalogue and subscription filters");
Check(PortalGuide.Programmes(xml,guideUri).Single().ChannelId=="21","nested XML guide");
var flat=Parse("""
<rss><error>0</error><programs><item><id>21</id>
<program_name>Today</program_name><program_begin_time>1700000000</program_begin_time><program_end_time>1700001200</program_end_time>
<next_program_name>Next</next_program_name><next_program_begin_time>1700001200</next_program_begin_time><next_program_end_time>1700002400</next_program_end_time>
</item></programs></rss>
""");
Check(PortalGuide.Programmes(flat,new Uri(PortalGuide.Home,"/api/tvmiddleware/api/v2/channel/info/")).Select(p=>p.Show.Title).SequenceEqual(["Today","Next"]),"XML now and next");
var single = new Uri(PortalGuide.Home,"/api/tvmiddleware/api/channel/programs/?cid=44");
Check(PortalGuide.Programmes(flat,single).Single().ChannelId=="44","single-channel guide uses cid");
Check(!PortalGuide.Programmes(flat,new Uri(single,"?lang=en")).Any(),"missing channel association");
foreach(var bad in new[]{"<rss><error>5</error><channels/></rss>","<!DOCTYPE rss [<!ENTITY bad 'x'>]><rss><channels/></rss>","<html/>","<rss>"}) {
    bool failed=false;
    try {PortalGuide.Catalogue(Parse(bad));} catch(Exception ex) when(ex is InvalidDataException or System.Xml.XmlException) { failed=true; }
    Check(failed,"reject errors and unsafe or malformed XML");
}
var endpoint = new Uri(PortalGuide.Home, SignalIdentity.SettingsPath + "/");
const string labels = "?brand=Dinbox&model=Windows%20PC";
Check(!SignalIdentity.IsConfirmed(new Uri(endpoint, "?brand=Signal%20TV&model=Signal%20TV%20for%20Windows&device=android_stb")), "Detects old brand and model");
Check(SignalIdentity.IsConfirmed(new Uri(endpoint, labels + "&device=android_stb_Windows%20PC")), "Windows-specific settings request");
Check(SignalIdentity.IsConfirmed(new Uri(endpoint, labels + "&device=android_stb")), "Windows labels and settings class confirmed");
Check(!SignalIdentity.IsConfirmed(new Uri(endpoint, labels + "&device=browser")), "Distinguishes previous device class");
Check(!SignalIdentity.IsConfirmed(new Uri(endpoint, "?brand=&model=Other")), "Default labels detected");
Check(!SignalIdentity.IsSettings(new Uri(PortalGuide.Home, "/api/tvmiddleware/api/login/")), "Separate settings from sign-in");
var profile = Directory.CreateTempSubdirectory("SignalTV-ID-");
try
{
    var id = SignalIdentity.GetOrCreateId(profile.FullName);
    Check(id.Length == 16 && id.All(char.IsAsciiHexDigitLower), "16 lowercase hex digits");
    Check(SignalIdentity.GetOrCreateId(profile.FullName) == id, "Reuse the saved ID");
    Check(SignalIdentity.GetOrCreateId(Path.Combine(profile.FullName, "other")) != id, "Independent profile ID");
    var script = SignalIdentity.DocumentInterface(profile.FullName);
    Check(script.Contains("device_uid=" + id), "Use the saved ID in the public settings script");
    if (args is ["--script", var testFile])
        File.WriteAllText(testFile, script.Replace(id, "0123456789abcdef"));
    File.WriteAllText(Path.Combine(profile.FullName, "device.id"), "invalid");
    bool rejected = false;
    try { SignalIdentity.DocumentInterface(profile.FullName); }
    catch (InvalidDataException) { rejected = true; }
    Check(rejected, "Reject an invalid stored ID");
}
finally { profile.Delete(recursive: true); }

{
    Channel sd = new("4", "Example", "", "", "", [], "40");
    Channel hd = sd with { Name="Example HD", Number="5", ServiceId="50" };
    var pair = ChannelPair.Find([sd,hd],hd)!;
    Check(pair.HD == hd && pair.SD == sd && ChannelPair.Find([sd,hd],sd)==pair, "two-way subscribed HD and SD match");
    Check(ChannelPair.Find([sd,hd,sd with {ServiceId="80"}],hd)==null &&
        ChannelPair.Find([sd with {ParentalControl=true},hd],hd)==null &&
        ChannelPair.Find([sd,hd with {Name="Example 4K"}],sd)==null, "reject ambiguous, locked and UHD feeds");
    var now = new DateTime(2026,12,18,19,20,0);
    Programme one = new(hd,new Show("News",60,""),now.AddMinutes(-20),now.AddMinutes(40));
    var two = one with {Channel=sd};
    bool Match(params Programme[] data) => pair.SameProgramme(data.ToLookup(x=>x.Channel.Key), now);
    Check(Match(one,two) && !Match(one) && !Match(one,two with {Start=two.Start.AddSeconds(60)}) &&
        !Match(one,two with {Show=new Show("Other",60,"")}), "auto requires matching current programme and exact slot");
    var policy=new QualityPolicy();
    TransferSample slow = new(1,3,2,0);
    Check(policy.Observe(slow,4,true,1000)==null && policy.Observe(slow,4,true,9000)==null &&
        policy.Observe(slow with {Serial=2},4,true,12000)==PictureMode.SD,
        "slow connection downgrades only after two distinct slow segments");
    policy.Reset(12000,false);
    TransferSample fast = new(1,1.5,8,0);
    Check(policy.Observe(fast,12,false,30000)==null, "cooldown blocks early promotion");
    for (int i=0;i<3;i++)
        Check(policy.Observe(fast with {Serial=i+2},10,false,42000+i*6000)==null,"wait for stable SD headroom");
    Check(policy.Observe(fast with {Serial=5},10,false,60000)==PictureMode.HD, "stable bandwidth restores HD");
    Check(AudioOption.Tag("rum")=="ron" && AudioOption.Tag("English")=="eng" &&
        AudioOption.Tag("https://invalid")=="und" && !AudioOption.Valid("eng:-1"), "normalize and validate audio tags");
    var watch = new LiveRecovery(0);
    watch.DelayForPrompt(40000);
    Check(!watch.Sample(41000,false,false,false), "time spent waiting for the PIN is not a stream stall");
}

{
    const string master = "https://media.example.test/live.m3u8";
    var fake = new RotatingPlaylist();
    using var client = new HttpClient(fake);
    using var viewer = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
    using var relay = await LocalHls.OpenAsync(new Uri(master + "?old"), default, client:client)
        ?? throw new Exception("Relay did not open");
    var address = relay.Address;
    var anchor = relay.FirstUtc;
    async Task<string[]> Segments() => (await viewer.GetStringAsync(address))
        .Split('\n').Where(line => line.EndsWith(".ts")).ToArray();
    var before = await Segments();
    Check(before.Length == 4 && anchor != null, "open a dated live window");
    Check(await relay.RenewAsync(master + "?old") == "unchanged", "identical media URL keeps the decoder");
    Check(await relay.RenewAsync("https://other.example.test/live.m3u8") == "ineligible", "reject host change");
    Check(await relay.RenewAsync(master + "?expired") == "unavailable http=403", "reject denied playlist");
    foreach (var key in new[]{"clock","sequence","gap","duration","changed","backward","undated","discontinuity"})
        Check(await relay.RenewAsync(master + "?" + key) == "unmatched", "reject conflicting " + key);
    Check((await Segments()).SequenceEqual(before), "failed renewal leaves the existing live URL in use");
    var delayed = relay.RenewAsync(master + "?delayed");
    await fake.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(2));
    Check((await Segments()).SequenceEqual(before) && !delayed.IsCompleted, "candidate cannot block VLC polls");
    fake.Release.SetResult();
    Check(await delayed == "switched", "allow an overlapping fresh link");
    fake.ExpireOld = true;
    var after = await Segments();
    Check(relay.Address == address && relay.FirstUtc == anchor && after.Length == 4 &&
        after.Take(3).SequenceEqual(before.Skip(1)) && after[3] != before[3],
        "keep VLC address, programme clock and overlapping routes after expiry");
    Check(await viewer.GetStringAsync(new Uri(address,after[^1])) == "segment-104", "read next segment after expiry");
    fake.OneTransientFailure = true;
    Check((await Segments()).SequenceEqual(after) && relay.Summary.Contains("lastPlaylistFault=http-503") &&
        relay.Summary.Contains("playlistHttp=200") && !relay.Summary.Contains("?delayed"),
        "retry a temporary playlist error without leaking URL data");
    fake.Deny = true;
    try { await Segments(); } catch (HttpRequestException) { }
    Check(relay.Summary.Contains("lastPlaylistFault=http-403"), "distinguish denied from transient playlists");
    fake.Deny = false;
    fake.End = true;
    try { await Segments(); } catch (HttpRequestException) { }
    Check(relay.Summary.Contains("lastPlaylistFault=ended"), "record an upstream end marker");
    relay.Dispose();
    Check(await relay.RenewAsync(master + "?old") == "cancelled", "closed tune cannot be renewed");
}

{
    var now = DateTimeOffset.UtcNow;
    var folder = Directory.CreateTempSubdirectory("DinboxUpdateTest-");
    try
    {
        var file = Path.Combine(folder.FullName, "choice.json");
        var version = new Version(1, 2, 0);
        new UpdateChoice(RemindAfter: now.AddHours(24)).Save(file);
        var choice = UpdateChoice.Read(file);
        Check(!choice.ShouldAsk(version, now.AddHours(23.99)) && choice.ShouldAsk(version, now.AddDays(1)),
            "postpone exactly 24 hours across restarts");
        new UpdateChoice(Skip: "1.2.0").Save(file);
        choice = UpdateChoice.Read(file);
        Check(!choice.ShouldAsk(version,now.AddYears(1)) && choice.ShouldAsk(new Version(1,2,1),now),
            "skip persistent only through the selected release");
        File.WriteAllText(file, "invalid");
        Check(UpdateChoice.Read(file).ShouldAsk(version,now), "recover malformed update preference");
        var feed = new ReleaseFeed();
        using var client = new HttpClient(feed);
        var updates = new ReleaseUpdates(client);
        Check(await updates.LatestAsync("1.2.0", false, default) == null &&
            await updates.LatestAsync("1.3.0-preview", true, default) == null, "never downgrade or reinstall stable");
        Check(await updates.LatestAsync("1.2.0-preview", false, default) != null, "preview can graduate to matching stable");
        foreach (var bad in new[]{ "draft", "prerelease", "badtag" })
        {
            feed.Mode = bad;
            Check(await updates.LatestAsync("1.1.3", false, default) == null, "ignore " + bad);
        }
        foreach (bool installed in new[]{true,false})
        {
            feed.Mode = "valid";
            var offer = (await updates.LatestAsync("1.1.5-preview", installed, default))!;
            Check(offer.Asset == (installed ? "DinboxTV-OnlineSetup.exe" : "DinboxTV.exe"), "match edition " + offer.Asset);
            foreach (string mode in new[]{"valid","wrong","missing","duplicate","truncated","digest","foreign","downgrade","denied"})
            {
                feed.Mode = mode;
                string? hash = null;
                try
                {
                    hash = await updates.DownloadAsync(mode == "digest" ? offer with { Digest = "sha256:bad" } : offer,
                        folder.FullName, new Progress<int>(), default);
                }
                catch (Exception e) when (e is InvalidDataException or HttpRequestException) { }
                var payload = Path.Combine(folder.FullName, offer.Asset);
                Check(mode == "valid" ? hash == ReleaseFeed.Hash && File.ReadAllText(payload) == "sample" : hash == null,
                    "verify " + offer.Asset + " " + mode);
                File.Delete(payload);
            }
        }
    }
    finally { folder.Delete(true); }
}

{
    var basis = new Uri("https://live.example.test/live.m3u8");
    string Playlist(int first, bool recording) => "#EXTM3U\n#EXT-X-TARGETDURATION:6\n" +
        $"#EXT-X-MEDIA-SEQUENCE:{(recording ? 0 : first)}\n" +
        $"#EXT-X-PROGRAM-DATE-TIME:{DateTimeOffset.UnixEpoch.AddSeconds(6*first+(recording ? 2.836 : 0)):O}\n" +
        string.Concat(Enumerable.Range(first,recording ? 14 : 4).Select(i=>$"#EXTINF:6,\n{i}.ts\n")) +
        (recording ? "#EXT-X-ENDLIST\n" : "");
    var live = LiveManifest.Parse(basis, Playlist(4,false))!;
    var dvr = Playlist(0,true);
    var recorded = LiveManifest.Parse(basis,dvr,true)!;
    string longProgramme = "#EXTM3U\n" + string.Concat(Enumerable.Repeat("#EXTINF:6,\n"+new string('x',48)+".ts\n",5200));
    Check(LiveManifest.Parse(basis,longProgramme,true)?.Pieces.Length==5200 &&
        LiveManifest.Parse(basis,longProgramme)==null,"handle long music recordings without expanding live playlist limits");
    Check(LiveManifest.Parse(basis,longProgramme+new string('x',LiveManifest.ArchiveLimit),true)==null,
        "bound the maximum archive manifest size");
    Check(LiveManifest.Parse(basis,dvr) == null && recorded.Pieces.Length == 14, "DVR end markers remain excluded from live feeds");
    Check(LiveManifest.Parse(basis,dvr.Replace("1.ts","https://elsewhere.test/1.ts"),true) == null &&
        LiveManifest.Parse(basis,dvr.Replace("#EXTM3U","#EXTM3U\n#EXT-X-KEY:METHOD=AES-128"),true) == null, "DVR playlist restrictions");
    Channel ordinary = new("99","Another station","TV","A","#fff",[],"234");
    Check(ArchiveBridge.Eligible(ordinary,true,false), "allow a station without a special name");
    Check(!ArchiveBridge.Eligible(ordinary with {ParentalControl=true},true,false)
        && !ArchiveBridge.Eligible(ordinary,true,true) && !ArchiveBridge.Eligible(ordinary,false,false)
        && !ArchiveBridge.Eligible(ordinary with {ServiceId=null}, true,false),
        "exclude protected, replay, browser and untunable stations");
    Check(ArchiveBridge.Candidate(live) && !ArchiveBridge.Candidate(LiveManifest.Parse(
        new Uri("http://live.example.test/live.m3u8"),Playlist(4,false))!),
        "never prefer an insecure live playlist for archive recovery");
    Check(!ArchiveBridge.Candidate(LiveManifest.Parse(basis,Playlist(4,false).Replace("EXTINF:6","EXTINF:5"))!) &&
        !ArchiveBridge.Candidate(LiveManifest.Parse(basis,Playlist(4,false).Replace("#EXTINF:6","#EXT-X-DISCONTINUITY\n#EXTINF:6"))!) &&
        !ArchiveBridge.Candidate(LiveManifest.Parse(basis,Playlist(4,false).Replace("PROGRAM-DATE-TIME","MISSING-DATE"))!) &&
        !ArchiveBridge.Candidate(LiveManifest.Parse(basis,Playlist(4,false).Replace("MEDIA-SEQUENCE","MISSING-SEQUENCE"))!),
        "exclude discontinuous feeds, incompatible cadence and missing timing information");
    Check(ArchiveBridge.Candidates(live,recorded).First()==7 && !ArchiveBridge.Candidates(live,LiveManifest.Parse(basis,Playlist(13,true),true)!).Any(),
        "locate DVR overlap by UTC across distinct sequence spaces");
    var splice = ArchiveBridge.Append(live,recorded.Pieces.Skip(8).Take(3));
    var more = ArchiveBridge.Append(splice,recorded.Pieces.Skip(11).Take(3));
    var joined = ArchiveBridge.Append(more,LiveManifest.Parse(basis,Playlist(11,false))!.Pieces.Skip(3));
    Check(joined.Sequence()==8 && joined.FirstUtc()==48 && joined.Pieces.Select(p=>p.Url.AbsolutePath)
        .SequenceEqual(Enumerable.Range(8,7).Select(n=>"/"+n+".ts")), "no skipped or repeated sequence across both splices");
    byte[] Frame(byte pts, byte counter)
    {
        var ts = new byte[188];
        byte[] head = [0x47,0x40,211,counter,0,0,1,0xe0,0,0,0x80,0x80,5,0x21,0,1,0,pts];
        head.CopyTo(ts,0);
        return ts;
    }
    var map = TransportClock.Learn(Frame(7,0x10),Frame(11,0x11));
    Check(map?.Convert(Frame(15,0x12)) is { } synced && synced.SequenceEqual(Frame(11,0x11)), "continue the same decoder clock and counter across a DVR splice");
    var mismatch = Frame(7,0x10);
    mismatch[123] = 1;
    Check(TransportClock.Learn(mismatch,Frame(11,0x11))==null && TransportClock.Learn(mismatch,[])==null,
        "reject even one changed media byte or a truncated segment");
}

foreach (double drift in new[] { 2.836, 4.757, -5.2, 9.1 })
{
    var upstream = new ArchiveOrigin(drift);
    using var client = new HttpClient(upstream);
    using var viewer = new HttpClient(new HttpClientHandler { UseProxy=false }) { Timeout=TimeSpan.FromSeconds(5) };
    using var relay = await LocalHls.OpenAsync(new Uri("https://live.example.test/old.m3u8"),default,client:client)
        ?? throw new Exception("Could not start test relay");
    var time = new ArchiveClock();
    relay.BridgeClock = time;
    relay.AllowBridge = true;
    var trace = new System.Collections.Concurrent.ConcurrentQueue<string>();
    relay.Report = trace.Enqueue;
    async Task<(int Number, string Path)> Poll(bool? needLink=null)
    {
        var work = viewer.GetStringAsync(relay.Address);
        if (needLink != null)
        {
            using var deadline = new CancellationTokenSource(3000);
            LocalHls.LinkRequest? request;
            while ((request=relay.TakeRequest())==null) await Task.Delay(5,deadline.Token);
            if (request.Live!=needLink) throw new Exception("Unexpected portal tune");
            request.Response.SetResult(request.Live?"https://live.example.test/new.m3u8":"https://dvr.example.test/archive.m3u8");
        }
        var body = (await work).Trim().Split('\n');
        if (body.Any(l=>l.Contains("example.test"))) throw new Exception("Remote URI in local playlist");
        var parts = body.Where(l=>!l.StartsWith('#')).ToArray();
        var first = int.Parse(body.Single(l=>l.StartsWith("#EXT-X-MEDIA-SEQUENCE:")).Split(':')[1]);
        return (first+parts.Length-1,parts[^1]);
    }
    var start = await Poll();
    var initial = await viewer.GetByteArrayAsync(new Uri(relay.Address,start.Path));
    Check(start.Number==3 && initial.SequenceEqual(ArchiveOrigin.Frame(3,false)), "live before archive bridge");
    upstream.Interrupted=true;
    for(int i=4;i<=12;i++)
    {
        time.Seconds=(i-4)*6;
        upstream.Last=i;
        var next = await Poll(i==4?false:i is 10 or 12?true:null);
        var payload=await viewer.GetByteArrayAsync(new Uri(relay.Address,next.Path));
        Check(next.Number==i && payload.SequenceEqual(ArchiveOrigin.Frame(i,false)) && relay.Bridging==(i<12),
            "continuous timed transport segment " + i);
    }
    Check(trace.Any(s=>s.Contains("return matched=true segments=8 seconds=48")) && upstream.Returns==2,
        "stay on DVR after an unsuccessful first live handoff");
    upstream.Last++;
    Check((await Poll()).Number==13 && relay.Summary.Contains("playlistHttp=200"),"resume normal live playlist polling");
}

sealed class ArchiveClock : TimeProvider
{
    internal int Seconds;
    public override long TimestampFrequency => 1;
    public override long GetTimestamp() => Seconds;
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddSeconds(34+Seconds);
}

sealed class ArchiveOrigin(double drift) : HttpMessageHandler
{
    internal int Last=3, Returns;
    internal bool Interrupted;
    internal static byte[] Frame(int index,bool archive)
    {
        var bytes = new byte[188];
        byte[] head=[0x47,0x40,211,(byte)(16+index%16),0,0,1,0xe0,0,0,0x80,0x80,5,0x21,0,1,0,(byte)(archive?11:7)];
        head.CopyTo(bytes,0);
        bytes[100]=(byte)index;
        return bytes;
    }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        var uri=request.RequestUri!;
        var dvr=uri.Host=="dvr.example.test";
        if (uri.AbsolutePath.EndsWith(".ts"))
            return Task.FromResult(new HttpResponseMessage { Content=new ByteArrayContent(Frame(int.Parse(uri.AbsolutePath[1..^3]),dvr)) });
        if (uri.AbsolutePath=="/old.m3u8" && Interrupted || uri.AbsolutePath=="/new.m3u8" && ++Returns==1)
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.PaymentRequired));
        int first=dvr?0:Last-3;
        var date=DateTimeOffset.UnixEpoch.AddSeconds(6*first+(dvr?drift:0));
        var list=$"#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXT-X-MEDIA-SEQUENCE:{first}\n#EXT-X-PROGRAM-DATE-TIME:{date:O}\n"+
            string.Concat(Enumerable.Range(first,Last-first+1).Select(i=>$"#EXTINF:6,\n{i}.ts\n"))+
            (dvr?"#EXT-X-ENDLIST\n":"");
        return Task.FromResult(new HttpResponseMessage {Content=new StringContent(list)});
    }
}

sealed class ReleaseFeed : HttpMessageHandler
{
    internal string Mode = "valid";
    internal static readonly string Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("sample"u8));
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var uri = request.RequestUri!;
        HttpResponseMessage Text(string content) => new() { Content = new StringContent(content) };
        if (uri.AbsoluteUri == "https://api.github.com/repos/r0gu3ptm/Dinbox-TV/releases/latest")
        {
            var assets = new[]{"DinboxTV.exe","DinboxTV-OnlineSetup.exe","SHA256SUMS.txt"}.Select(name =>
                new {name, size=6, state="uploaded", digest="sha256:"+Hash.ToLowerInvariant()});
            return Task.FromResult(Text(JsonSerializer.Serialize(new {
                draft=Mode=="draft", prerelease=Mode=="prerelease", tag_name=Mode=="badtag" ? "v1.2.0/extra" : "v1.2.0", assets })));
        }
        if (uri.AbsoluteUri == "https://release-assets.githubusercontent.com/binary")
            return Task.FromResult(Text(Mode=="truncated" ? "sam" : Mode=="wrong" ? "damage" : "sample"));
        if (!uri.AbsoluteUri.StartsWith("https://github.com/r0gu3ptm/Dinbox-TV/releases/download/v1.2.0/"))
            throw new Exception("Unexpected update destination");
        if (uri.AbsolutePath.EndsWith("SHA256SUMS.txt"))
        {
            var sums = $"{Hash}  DinboxTV.exe\n{Hash}  DinboxTV-OnlineSetup.exe\n";
            return Task.FromResult(Text(Mode=="missing" ? "" : Mode=="duplicate" ? sums+sums : sums));
        }
        if (Mode=="denied") return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden));
        var redirect = new HttpResponseMessage(System.Net.HttpStatusCode.Found);
        redirect.Headers.Location = new Uri(Mode switch {
            "foreign" => "https://github.com.example.test/binary", "downgrade" => "http://github.com/binary",
            _ => "https://release-assets.githubusercontent.com/binary" });
        return Task.FromResult(redirect);
    }
}

sealed class RotatingPlaylist : HttpMessageHandler
{
    internal TaskCompletionSource Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal bool ExpireOld, OneTransientFailure, Deny, End;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var uri = request.RequestUri!;
        var key = uri.Query;
        HttpResponseMessage Reply(string body) => new() { Content = new StringContent(body) };
        if (uri.AbsolutePath.EndsWith(".ts")) return Reply("segment-" + uri.AbsolutePath[1..^3]);
        if (uri.AbsolutePath == "/live.m3u8")
        {
            if (key == "?delayed") { Waiting.TrySetResult(); await Release.Task.WaitAsync(token); }
            return Reply("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=2000000\nmedia.m3u8" + key);
        }
        if (OneTransientFailure) { OneTransientFailure=false; return new(System.Net.HttpStatusCode.ServiceUnavailable); }
        if (Deny || key == "?expired" || key == "?old" && ExpireOld) return new(System.Net.HttpStatusCode.Forbidden);
        int n = key switch { "?old" => 100, "?backward" => 99, "?gap" => 105, _ => 101 };
        int seq = key == "?sequence" ? 102 : n;
        var stamp = DateTimeOffset.UnixEpoch.AddSeconds(n * 6 + (key == "?clock" ? 9 : 0));
        var body = $"#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXT-X-MEDIA-SEQUENCE:{seq}\n";
        if (key != "?undated") body += $"#EXT-X-PROGRAM-DATE-TIME:{stamp:O}\n";
        if (key == "?discontinuity") body += "#EXT-X-DISCONTINUITY\n";
        for (int i=n; i<n+4; i++) body += $"#EXTINF:{(key=="?duration"?5:6)},\n{(key=="?changed"?i+1:i)}.ts\n";
        return Reply(body + (End ? "#EXT-X-ENDLIST\n" : ""));
    }
}

sealed class HlsServer(string mode) : HttpMessageHandler
{
    internal readonly byte[] Payload = Enumerable.Range(0,AdaptiveHls.PartSize*7+17).Select(i=>(byte)(i%251)).ToArray();
    internal TaskCompletionSource Called = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int busy, failed;
    internal int Peak;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        Called.TrySetResult();
        lock(this) Peak=Math.Max(Peak,++busy);
        try
        {
            var range=request.Headers.Range?.Ranges.Single();
            int first=(int)(range?.From??0);
            await Task.Delay(mode=="cancel"?30000:first==AdaptiveHls.PartSize?22:5,token);
            if(mode=="retry" && first>0 && Interlocked.Exchange(ref failed,1)==0)
                return new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable);
            bool partial=mode!="ignored"&&range!=null;
            int last=partial?Math.Min((int)range!.To!,Payload.Length-1):Payload.Length-1;
            var r=new HttpResponseMessage(partial?System.Net.HttpStatusCode.PartialContent:System.Net.HttpStatusCode.OK);
            if(mode!="cors")r.Headers.Add("Access-Control-Allow-Origin","*");
            r.Content=new ByteArrayContent(Payload,first,last-first+1);
            if(partial)r.Content.Headers.ContentRange=new System.Net.Http.Headers.ContentRangeHeaderValue(
                mode=="invalid"&&first==0?1:first,last,Payload.Length);
            return r;
        }
        finally {lock(this)busy--;}
    }
}
