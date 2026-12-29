// Exercise the same JS that Signal TV injects into the archive player, with no network.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const read = name => fs.readFileSync(path.join(__dirname, '../SignalTV-v3-WebView2', name), 'utf8');
{
    const js=read('PlayerVolume.cs').split('ExecuteScriptAsync($$"""')[1].split('"""')[0];
    class Media { constructor(){this.volume=1;this.muted=true} }
    const video=new Media(), audio=new Media(), handlers={};
    const document={
        querySelectorAll:()=>[video],
        addEventListener:(name,handler)=>{assert.equal(handlers[name],undefined);handlers[name]=handler}
    };
    const set=n=>new Function('document','HTMLMediaElement',js.replace('{{outputVolume}}',String(n)))(document,Media);
    set(37);
    assert.equal(video.volume,0.37);
    assert.equal(video.muted,true);
    set(0);
    handlers.play({target:audio});
    assert.equal(audio.volume,0);
    set(61);
    handlers.loadedmetadata({target:audio});
    assert.equal(audio.volume,0.61);
    assert.equal(video.volume,0.61);
    assert.equal(video.muted,true);
    console.log('PASS app volume follows media changes and never unmutes a prepared recording');
}
const archive = read('ArchivePlayer.cs');
const portal = read('DinboxPortal.cs');
const helper = portal.slice(portal.indexOf('const dismissedNotice'), portal.indexOf('{{command}}'));
const screenState = new Function('app','display','window',helper+portal.split('ScreenAsync() => PlayerResultAsync("""')[1].split('"""')[0]);
const expiredText = 'The authorization key has expired and needs to be refreshed.';
function dialogState({view='main', message=expiredText, button='Refresh', visible=true, input=false, depth=1, name='popup'}={}) {
    const app={popupScreen:{getSelfObject:()=>({
        getClientRects:()=>visible?[{}]:[], innerText:'Error\n'+message+'\n'+button,querySelector:()=>input?{}:null
    })}};
    const display={getCurrentScreenName:()=>view,getCurrentPopupScreenName:()=>name,getLengthOfPopupHistory:()=>depth};
    return screenState(app,display,{});
}
assert.equal(dialogState(),'expired');
assert.equal(dialogState({view:'player'}),'expired');
assert.equal(dialogState({view:'login'}),'login');
for (const state of [{view:'payment'},{name:'pin'},{depth:2},{depth:0},{input:true},{visible:false},
    {message:'Sign in'},{button:'Purchase'},{message:'Access denied'},{message:'Enter PIN'}]) {
    assert.equal(dialogState(state),'prompt');
}
console.log('PASS only the visible expiry notice on the main menu or player triggers session renewal');
const canRefresh = new Function('app','display',portal.split('CanRefreshSessionAsync() => RunPlayerAsync("""')[1].split('"""')[0]);
function checkSession({view='main', active=false, depth=0, name='', visible=false, message=''} = {}) {
    const app = {player:{isActive:()=>active}, popupScreen:{
        getSelfObject:()=>({getClientRects:()=>visible?[{}]:[]}),
        popupMessageElement:{textContent:message},popupHeaderElement:{textContent:''}
    }};
    const display = {getCurrentScreenName:()=>view,getLengthOfPopupHistory:()=>depth,getCurrentPopupScreenName:()=>name};
    return canRefresh(app,display);
}
assert.equal(checkSession(),true);
assert.equal(checkSession({name:'popup'}),true);
for (const state of [{view:'login'},{view:'player'},{active:true},{depth:1},{name:'pin'},
    {name:'popup',visible:true},{name:'popup',message:'Sign in'}]) {
    assert.equal(checkSession(state),false);
}
console.log('PASS session refresh only on an idle main menu with no active prompt');
const start = archive.split('private static string ReplayScript')[1].split('"""')[1]
    .replaceAll('{{item.Id}}','12').replaceAll('{{item.Start}}','100').replaceAll('{{item.End}}','200')
    .replace(/\{\{\(detectMissingDvr.*?\}\}/g,'true');
const check = archive.split('var state = await PlayerResultAsync($$"""')[1].split('"""')[0]
    .replaceAll('{{id}}','5').replaceAll('{{programId}}','12');
const args = ['app','display','screen','window','document','id','setTimeout'];
const play = new Function(...args, helper + start);
const poll = new Function(...args, helper + check);
const warning = 'The network connection was lost. Please wait while the system tries to reconnect to the video.';

function run(message, popup, detail, status, expected) {
    const hooks = {};
    const hls = { on(key, fn) { hooks[key] = fn; }, off(key) { delete hooks[key]; } };
    const program = { id:12, begin_time:100, end_time:200, has_record:true, has_subscription:true };
    const batch = { id:5, result:[{Id:12, Start:100}] };
    const screen = { getChannel:()=>({id:5}), getProgram:()=>program, setProgram(){}, playProgram(){} };
    let hidden = false;
    const app = {
        player:{ getMode:()=>1, MODE_TVARCHIVE:1, isActive:()=>true },
        data:{ getProgramList:()=>[program] }, device:{ hls },
        popupScreen:{ getSelfObject:()=>({innerText:'Error\n'+popup}), hide(){ hidden=true; },
            popupMessageElement:{textContent:''}, popupHeaderElement:{textContent:''} }
    };
    const display = {getCurrentPopupScreenName:()=>popup?'popup':'', getLengthOfPopupHistory:()=>hidden?0:1};
    const context = [app, display, screen, {[Symbol.for('SignalTV.archive')]:batch},
        {baseURI:'https://example.test', querySelector:()=>null}, 5, ()=>{}];
    play(...context);
    hooks.hlsManifestLoading(null,{url:'/current/index.m3u8'});
    const fail = (url, text, code) => hooks.hlsError(null,
        {url, details:detail, response:{code}, networkDetails:{responseText:text}});
    fail('/previous/sub.m3u8','No DVR configured',400);
    assert.equal(batch.missingDvr,false);
    fail('/current/sub.m3u8',message,status);
    assert.equal(poll(...context)==='noDvr',expected);
    assert.equal(hidden,!!popup && expected);
}
run('No DVR configured','','levelLoadError',400,true);
run('No DVR segments found',warning,'manifestLoadError',400,true);
for (const prompt of ['Enter PIN','Sign in','Purchase']) run('No DVR configured',prompt,'levelLoadError',400,false);
run('No DVR configured',warning,'levelLoadError',403,false);
run('Other',warning,'levelLoadError',400,false);
run('No DVR configured',warning,'fragLoadError',400,false);
console.log('PASS archive playlist errors, stale retries and portal prompts');

// Run the actual live monitor and retry commands with a controllable portal.
const live = read('LivePlayer.cs');
const windowScript = read('BrowserHls.cs').split('private const string LiveFragments = """')[1].split('"""')[0];
const fragmentList = new Function(...args, helper + windowScript);
{
    const p = {url:'https://video.example.test/1.ts',duration:6};
    const levels = [{details:{live:true,fragments:[p]}}];
    const app = {device:{hls:{levels}}};
    const display = {getCurrentScreenName:()=>'player',getCurrentPopupScreenName:()=>''};
    const session = {id:56,native:false};
    const readList=()=>fragmentList(app,display,{}, {[Symbol.for('SignalTV.live')]:session},{},56);
    assert.deepEqual(readList(),[p]);
    levels.push(levels[0]);
    assert.equal(readList(),null);
    levels.pop();
    p.byteRange=[0,999];
    assert.equal(readList(),null);
    p.byteRange=[];
    p.encrypted=true;
    assert.equal(readList(),null);
    p.encrypted=false;
    session.id=999;
    assert.equal(readList(),null);
    session.id=56;
    session.native=true;
    assert.equal(readList(),null);
    session.native=false;
    display.getCurrentPopupScreenName=()=>'pin';
    assert.equal(readList(),null);
}
console.log('PASS WebView adaptive fragments only for current clear single-quality live playback');
const script = key => live.split('private const string '+key+' = """')[1].split('"""')[0];
const readLive = new Function(...args, helper + script('ReadLive'));
function bookmark({id=84, depth=1, input=false, first='Continue watching', prompt='You stopped at the 00:15:20', started=0,pending=null,supplied=false}={}){
    let chosen=0;
    const box={innerText:prompt+'\n'+first+'Start from the beginning',getClientRects:()=>[{}],
        querySelector:()=>input?{}:null,querySelectorAll:()=>[first,'Start from the beginning'].map((innerText,i)=>({
            innerText,getClientRects:()=>[{}],click:()=>{chosen=i+1}
        }))};
    const app={popupScreen:{getSelfObject:()=>box},player:{getMode:()=>2,MODE_TVARCHIVE:2}};
    const display={getCurrentScreenName:()=>'player',getCurrentPopupScreenName:()=>'popup',getLengthOfPopupHistory:()=>depth};
    const screen={getChannel:()=>({id:65}),getProgram:()=>({id})};
    const session={native:true,programme:84,id:65,sources:started,pending,supplied,hold(){}};
    const win={[Symbol.for('SignalTV.live')]:session};
    readLive(app,display,screen,win,{});
    if(chosen){
        // A still-closing bookmark must not consume the pending link, answer
        // twice, or stall forever if the portal never closes the dialog.
        session.pending='recording';
        const closing=readLive(app,display,screen,win,{});
        assert.equal(closing.prompt,undefined);
        assert.equal(session.pending,'recording');
        app.popupScreen.popupMessageElement={textContent:prompt};
        app.popupScreen.popupHeaderElement={textContent:''};
        display.getLengthOfPopupHistory=()=>0;
        assert.equal(readLive(app,display,screen,win,{}).prompt,undefined);
        assert.equal(session.pending,'recording');
        display.getLengthOfPopupHistory=()=>depth;
        session.answeredAt-=2100;
        assert.equal(readLive(app,display,screen,win,{}).prompt,true);
        delete win[Symbol.for('SignalTV.dismissedReconnect')];
        // Only a dismissed, empty and unstacked bookmark may leave its name behind.
        app.popupScreen.popupMessageElement={textContent:''};
        app.popupScreen.popupHeaderElement={textContent:''};
        display.getLengthOfPopupHistory=()=>0;
        session.pending='recording';
        assert.equal(readLive(app,display,screen,win,{}).pending,'recording');
        app.popupScreen.popupMessageElement.textContent='Unrelated prompt';
        assert.equal(readLive(app,display,screen,win,{}).prompt,true);
    }
    return chosen;
}
assert.equal(bookmark(),2);
assert.equal(bookmark({started:1,pending:'pending'}),2);
assert.equal(bookmark({started:1,pending:'pending',supplied:true}),0);
for(const opt of [{id:99},{depth:2},{first:'Confirm'},{input:true},{prompt:'Enter PIN'},{started:1}])
    assert.equal(bookmark(opt),0);
console.log('PASS only resolve a matching archive bookmark for a newly requested position');

{
    let visible=true, depth=1, focused=false;
    const box={innerText:'Enter PIN code',getClientRects:()=>visible?[{}]:[],contains:()=>focused};
    const display={getCurrentPopupScreenName:()=>'code-input',getLengthOfPopupHistory:()=>depth,getCurrentScreenName:()=>'player'};
    const app={codeInputScreen:{getSelfObject:()=>box}};
    const panel=new Function('app','display','window','document',helper+'return activePopup()');
    const active=()=>panel(app,display,{},{});
    assert.equal(readLive(app,display,{}, {[Symbol.for('SignalTV.live')]:{}},{}).pin,true);
    assert.ok(active());
    visible=false; assert.ok(active());
    depth=0; focused=true; assert.ok(active());
    focused=false; assert.equal(active(),'');
    visible=true; assert.ok(active());
    console.log('PASS wait on the actual PIN dialog, ignore only its closed, unfocused and unstacked remnant');
}
const retune = new Function(...args, 'browserRetry', helper + script('RetuneLive'));
function guideCase({view='main', message=warning, selected=5, depth=1, mode=1, input=false, button='Return'}={}) {
    let visible=!!message, plays=0, hides=0, stops=0;
    const root={getClientRects:()=>visible?[{}]:[],querySelector:()=>input?{}:null,
        innerText:'Error\n'+message+'\n'+button};
    const popupScreen={getSelfObject:()=>root, hide(){visible=false;hides++;},
        popupMessageElement:{get textContent(){return visible?message:''}},
        popupHeaderElement:{get textContent(){return visible?'Error':''}}};
    const display={getCurrentScreenName:()=>view,getLengthOfPopupHistory:()=>visible?depth:0,
        getCurrentPopupScreenName:()=>visible?'popup':'',showScreen(next){view=next}};
    const screen={getChannel:()=>({id:selected}),resetCategory:id=>id===selected,playChannel(){plays++}};
    const session={id:5,hold(){},remember(){},lastTime:3,lastFrames:55,stalledAt:performance.now()-2000};
    const media={getVideoPlaybackQuality:()=>({totalVideoFrames:0,droppedVideoFrames:0}),
        currentTime:4,readyState:3,paused:false,seeking:false,
        buffered:{length:2,start:()=>4.2,end:i=>i===0?4:14}};
    const app={popupScreen,device:{hls:{media}},player:{isActive:()=>view==='player',stop(){stops++},getMode:()=>mode,MODE_LIVETV:1}};
    const win={[Symbol.for('SignalTV.live')]:session};
    const context=[app,display,screen,win,{},5];
    return {read:()=>readLive(...context),retry:()=>retune(...context),counts:()=>[plays,hides,stops],
        addWarning:()=>{visible=true},media,session,state:()=>screenState(app,display,win),win};
}
for (const view of ['main', 'player']) {
    const expiry=guideCase({view,message:expiredText,button:'Refresh'});
    expiry.session.native=true;
    assert.equal(expiry.read().expired,true);
    assert.equal(expiry.state(),'expired');
    assert.deepEqual(expiry.counts(),[0,0,0]);
    for (const extra of [{message:'Enter PIN'}, {input:true}, {button:'Return'}, {depth:2}]) {
        const other=guideCase({view,message:expiredText,button:'Refresh',...extra});
        other.session.native=true;
        assert.equal(other.read().prompt,true);
        assert.equal(other.state(),'prompt');
        assert.deepEqual(other.counts(),[0,0,0]);
    }
}
console.log('PASS native playback defers only the exact expiry dialog to the session timer');
const lost=guideCase();
assert.ok(lost.read().failed);
assert.equal(lost.retry(),true);
assert.deepEqual(lost.counts(),[1,1,1]);
const late=guideCase({message:''});
assert.ok(late.read().menu);
assert.equal(late.retry(),false);
assert.deepEqual(late.counts(),[0,0,0]);
for(const opts of [{message:'Enter PIN'}, {message:expiredText}, {message:'Purchase'}, {input:true},
    {depth:2}, {selected:12}, {view:'login'}, {view:'player',mode:2}]) {
    const other=guideCase(opts);
    other.read();
    assert.equal(other.retry(),false);
    assert.deepEqual(other.counts(),[0,0,0]);
}
const healthy=guideCase({view:'player'});
const sample=healthy.read();
assert.ok(sample.advancing && !sample.failed);
assert.deepEqual(healthy.counts(),[0,1,0]);
const serverError='Error connecting to the video server. Please wait while the system tries to reconnect to the video.';
const serverNotice=guideCase({view:'player',message:serverError});
serverNotice.session.native=true;
assert.equal(serverNotice.read().native,true);
assert.deepEqual(serverNotice.counts(),[0,1,0]);
for (const options of [{message:serverError+' Enter PIN'},{message:serverError,depth:2},{message:serverError,input:true}]) {
    const prompt=guideCase({view:'player',...options});
    assert.equal(prompt.read().prompt,true);
    assert.deepEqual(prompt.counts(),[0,0,0]);
}
console.log('PASS video server warning does not stop VLC or dismiss interactive prompts');
const nativeReady = new Function('app','display','screen','window','id','sourceNumber',helper+script('NativeReady'));
function started({native=true,id=5,source=2,mode=1,programme=0,notice='',view='player'}={}) {
    let events=0;
    const app={player:{getMode:()=>mode,MODE_LIVETV:1,MODE_TVARCHIVE:2},device:{onStreamInfoReady(){events++}}};
    const display={getCurrentPopupScreenName:()=>notice,getCurrentScreenName:()=>view};
    const screen={getChannel:()=>({id:5}),getProgram:()=>({id:84})};
    const win={[Symbol.for('SignalTV.live')]:{native,id:5,sources:2,programme}};
    nativeReady(app,display,screen,win,id,source);
    nativeReady(app,display,screen,win,id,source);
    return events;
}
assert.equal(started(),1);
assert.equal(started({mode:2,programme:84}),1);
assert.equal(started({mode:1,programme:84}),0);
assert.equal(started({mode:2,programme:85}),0);
for (const opts of [{id:6},{source:1},{native:false},{view:'main'},{mode:2},{notice:'pin'}]) assert.equal(started(opts),0);
console.log('PASS only the active live native stream can signal playback readiness');
healthy.session.stalledAt=performance.now()-2500;
healthy.media.getVideoPlaybackQuality=()=>({totalVideoFrames:10,droppedVideoFrames:0});
healthy.session.lastFrames=10;
healthy.read();
assert.ok(Math.abs(healthy.media.currentTime-4.25)<0.001);
const stale=guideCase();
stale.win[Symbol.for('SignalTV.leftLive')]=performance.now()+15000;
assert.equal(stale.state(),'main');
assert.deepEqual(stale.counts(),[0,1,0]);
console.log('PASS menu network error, unrelated prompts, voluntary exit, frame reset, gap repair and stale notice');

const configure = new Function(...args, 'allowNative',helper+script('ConfigureLive'));
function liveRoute({vlc=true,source='https://media.example.test/live.m3u8?signed=1'}={}) {
    const urls=[];
    const device={hls:{config:{}},play(url){urls.push(url)}};
    const app={device,player:{isActive:()=>false,getMode:()=>1,MODE_LIVETV:1}};
    const display={getCurrentScreenName:()=>'player',getCurrentPopupScreenName:()=>''};
    const screen={getChannel:()=>({id:65}),resetCategory:()=>true,playChannel(){device.play(source)}};
    const win={};
    const context=[app,display,screen,win,{baseURI:'https://portal.example.test'},65,setTimeout];
    configure(...context,vlc);
    device.play(source);
    return {session:win[Symbol.for('SignalTV.live')],urls,context};
}
{
    const flow=liveRoute();
    const [app,display,screen]=flow.context;
    const archiveUrl='https://media.example.test/recording.m3u8';
    app.player.MODE_TVARCHIVE=2;
    flow.session.programme=81;
    flow.session.pending=null;
    screen.getProgram=()=>({id:81});
    app.device.play(archiveUrl);
    assert.equal(flow.session.pending,null);
    app.player.getMode=()=>2;
    screen.getProgram=()=>({id:82});
    app.device.play(archiveUrl);
    assert.equal(flow.session.pending,null);
    screen.getProgram=()=>({id:81});
    screen.getChannel=()=>({id:64});
    app.device.play(archiveUrl);
    assert.equal(flow.session.pending,null);
    screen.getChannel=()=>({id:65});
    app.device.play(archiveUrl);
    assert.equal(flow.session.pending,archiveUrl);
    assert.equal(flow.urls.length,3);
    console.log('PASS independent archive player requires the selected station, mode and programme');
}
for (const replacement of [false,true]) {
    const {session,context}=liveRoute();
    const [app,,screen]=context;
    Object.assign(session,{programme:81,sources:0,pending:null,preparation:8,waitForRecording:true});
    app.player.MODE_TVARCHIVE=2;
    app.player.getMode=()=>2;
    screen.getProgram=()=>({id:81});
    const first='https://media.example.test/first.m3u8', last='https://media.example.test/last.m3u8';
    app.device.play(first);
    assert.equal(readLive(...context).pending,undefined);
    assert.equal(session.pending,first);
    if(replacement)app.device.play(last);
    else session.settleUntil=0;
    const result=readLive(...context);
    assert.equal(result.preparation,8);
    assert.equal(result.pending,replacement?last:first);
    assert.equal(readLive(...context).pending,null);
}
console.log('PASS paused programme waits for a replacement link or accepts the only link after settling');
{
    const retryLink = new Function(...args, 'sourceNumber',helper+script('RetryLink'));
    function waiting(){
        const flow=liveRoute();
        Object.assign(flow.session,{pending:null,renewOnly:true,supplied:false});
        return flow;
    }
    const flow=waiting();
    assert.equal(retryLink(...flow.context,1),true);
    assert.equal(retryLink(...flow.context,1),false);
    const response=readLive(...flow.context);
    assert.ok(response.renewal && response.pending.endsWith('?signed=1'));
    assert.equal(retryLink(...flow.context,2),false);
    assert.equal(flow.urls.length,0);
    for(const changes of [{programme:5},{rejected:true},{renewOnly:false},{native:false},{id:66},{sources:2}]){
        const test=waiting();
        Object.assign(test.session,changes);
        assert.equal(retryLink(...test.context,1),false);
    }
    const switched=waiting();
    switched.context[2].getChannel=()=>({id:76});
    assert.equal(retryLink(...switched.context,1),false);
    const blocked=waiting();
    blocked.context[1].getCurrentPopupScreenName=()=>'pin';
    assert.equal(retryLink(...blocked.context,1),false);
    console.log('PASS retry an unanswered live link only for the same authorized player without a prompt');
}
const hdLive=liveRoute();
assert.ok(hdLive.session.native);
assert.equal(hdLive.session.pending,'https://media.example.test/live.m3u8?signed=1');
assert.equal(hdLive.urls.length,0);
assert.ok(retune(...hdLive.context,true));
assert.equal(hdLive.session.native,false);
assert.equal(hdLive.session.pending,null);
assert.deepEqual(hdLive.urls,['https://media.example.test/live.m3u8?signed=1']);
assert.ok(retune(...hdLive.context,false));
assert.equal(hdLive.session.native,false);
for(const options of [{vlc:false},{vlc:false,source:'http://media.example.test/live.m3u8'},
                   {source:'http://media.example.test/live.ts'}]){
    const flow=liveRoute(options);
    assert.equal(flow.session.native,false);
    assert.equal(flow.session.pending,null);
    assert.equal(flow.urls.length,1);
    assert.ok(flow.urls.every(url=>url.startsWith('https:')));
}
console.log('PASS live HLS prefers the independent decoder, with secure browser playback on fallback');

{
    const html = read('Assets/WebPlayback/rewind.html');
    const script = html.split('<script>')[1].split('</script>')[0];
    const elements = {};
    const video = {
        currentTime:470, duration:4000, paused:false, pause(){this.paused=true},play(){this.paused=false;return Promise.resolve()},
        buffered:{length:0}
    };
    const document = {querySelector:()=>video, getElementById:id=>elements[id]??={},
        body:{classList:{add(){},remove(){}}}};
    const win = {}, messages=[];
    const chrome={webview:{postMessage:m=>messages.push(m)}};
    const api = new Function('chrome','window','document','setInterval','setTimeout','clearTimeout','Date',
        script + '\nreturn {jump,limits,paint,seekTo,endPosition,freezeLive,preparedState,playPrepared,clockAt:d=>h={playingDate:d},programme:item=>slot=item,http:code=>status=code};')(
            chrome,win,document,()=>{},()=>{},()=>{},{now:()=>5000000});
    const invoke = code => win.onkeydown({code,preventDefault(){}});
    assert.equal(api.limits(),null);
    invoke('ArrowLeft');
    assert.deepEqual(messages,['rewind']);
    invoke('Space');
    assert.equal(messages.pop(),'pause');
    elements.timeline.onclick();
    assert.equal(messages.pop(),'timeline');
    video.readyState=3;
    api.clockAt(new Date(4112500));
    assert.equal(api.freezeLive(),4112.5);
    assert.equal(video.paused,true);
    video.play();
    invoke('ArrowRight');
    assert.equal(video.currentTime,470);
    api.programme({start:1400,end:6000});
    api.paint();
    assert.equal(api.limits().end,3600);
    api.seekTo(9000);
    assert.equal(video.currentTime,3600);
    api.jump(-1500);
    assert.equal(video.currentTime,2100);
    api.jump(-2400);
    assert.equal(video.currentTime,0);
    video.duration=3200;
    api.seekTo(3300);
    assert.equal(video.currentTime,3200);
    api.programme({start:1400,end:4400});
    assert.equal(api.limits().end,3000);
    invoke('Space');
    assert.equal(video.paused,true);
    invoke('End');
    assert.equal(messages.pop(),'live');
    assert.equal(api.endPosition(),null);
    video.ended=true;
    video.onended();
    assert.equal(messages.pop(),'ended');
    assert.equal(api.endPosition(),3200);
    console.log('PASS server rewind, EPG bounds, recording limits, pause, live return and recording end');
    api.programme({start:1400,end:6000,prepare:true,resume:3000.25});
    Object.assign(video,{ended:false,paused:true,videoWidth:1920,currentTime:3000.25,readyState:3,
        buffered:{length:1,start:()=>2998,end:()=>3007}});
    const config={};
    api.clockAt(null).config=config;
    assert.equal(api.preparedState(),'ready');
    api.http(403);
    assert.equal(api.playPrepared(),false);
    assert.equal(video.paused,true);
    api.http(0);
    for(const [key,value] of Object.entries({ended:true,error:{},seeking:true,readyState:1,videoWidth:0,
        paused:false,currentTime:3001,duration:3002,buffered:{length:0}})){
        const original=video[key];
        video[key]=value;
        assert.equal(api.playPrepared(),false,key);
        video[key]=original;
    }
    assert.equal(api.playPrepared(),true);
    assert.equal(video.paused,false);
    assert.equal(config.maxBufferLength,30);
    assert.equal(api.playPrepared(),false);
    console.log('PASS silent preloaded replay requires the exact buffered position and can only resume once');
}
{
    const script=read('Assets/WebPlayback/rewind.html').split('<script>')[1].split('</script>')[0];
    for(const prepare of [true,false]){
        let plays=0;
        const video={autoplay:true,muted:false,duration:4000,play(){plays++;return Promise.resolve()}};
        const elements={};
        const document={querySelector:()=>video,getElementById:id=>elements[id]??={style:{}},
            body:{classList:{add(){},remove(){}}}};
        class Hls{
            static isSupported(){return true}
            static Events={LEVEL_LOADED:'level',MANIFEST_PARSED:'manifest'};
            once(_,fn){this.level=fn}
            on(event,fn){if(event==='manifest')this.manifest=fn}
            attachMedia(){}
            loadSource(){
                this.manifest?.();
                this.level(null,{details:{fragments:[{programDateTime:1398500}]}});
                video.onloadedmetadata();
            }
        }
        const start=new Function('window','document','Hls','setInterval','setTimeout','clearTimeout',
            script+'\nreturn start;')({Hls},document,Hls,()=>{},()=>{},()=>{});
        assert.equal(start('https://media.example.test/archive.m3u8',{start:1400,end:6000,resume:287.25,prepare}),true);
        assert.equal(video.currentTime,288.75);
        assert.equal(video.autoplay,!prepare);
        assert.equal(video.muted,prepare);
        assert.equal(plays,prepare?0:1);
    }
    console.log('PASS only prepared replay disables autoplay and mutes, both paths account for programme lead-in');
}
