using SignalTV;
using System.Text.Json;
static void Check(bool ok, string test) {
    if (!ok) throw new Exception(test);
    Console.WriteLine("PASS " + test);
}
const string route = "/api/tvmiddleware/api/v2/channel/list/";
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
