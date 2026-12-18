// Exercise the same JS that Signal TV injects into the archive player, with no network.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const read = name => fs.readFileSync(path.join(__dirname, '../SignalTV-v3-WebView2', name), 'utf8');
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
const retune = new Function(...args, helper + script('RetuneLive'));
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
function started({native=true,id=5,source=2,mode=1,notice='',view='player'}={}) {
    let events=0;
    const app={player:{getMode:()=>mode,MODE_LIVETV:1},device:{onStreamInfoReady(){events++}}};
    const display={getCurrentPopupScreenName:()=>notice,getCurrentScreenName:()=>view};
    const screen={getChannel:()=>({id:5})};
    const win={[Symbol.for('SignalTV.live')]:{native,id:5,sources:2}};
    nativeReady(app,display,screen,win,id,source);
    return events;
}
assert.equal(started(),1);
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

// Test the real portal hook with an arbitrary HD station. No channel names or
// service IDs are used by the fallback setting.
const configure = new Function(...args, 'allowNative', 'nativeHd','uhd','allowHttp',helper+script('ConfigureLive'));
function liveRoute({allow=true,vlc=true,progress=0,source='http://media.example.test/live.m3u8?signed=1'}={}) {
    const urls=[];
    const device={hls:{config:{}},play(url){urls.push(url)}};
    const app={device,player:{isActive:()=>false,getMode:()=>1,MODE_LIVETV:1}};
    const display={getCurrentScreenName:()=>'player',getCurrentPopupScreenName:()=>''};
    const screen={getChannel:()=>({id:789}),resetCategory:()=>true,playChannel(){device.play(source)}};
    const win={};
    const context=[app,display,screen,win,{baseURI:'https://portal.example.test'},789,setTimeout];
    configure(...context,vlc,false,false,allow);
    device.play(source);
    const session=win[Symbol.for('SignalTV.live')];
    assert.equal(session.native,false);
    assert.equal(urls[0],source.replace(/^http:/,'https:'));
    session.lastFrames=progress;
    assert.equal(retune(...context),true);
    return {native:session.native, pending:session.pending, urls};
}
assert.ok(liveRoute().native);
assert.equal(liveRoute().pending,'http://media.example.test/live.m3u8?signed=1');
for(const args of [{allow:false},{vlc:false},{progress:20},{source:'https://media.example.test/live.m3u8'},
                   {source:'http://media.example.test/live.ts'},{source:'http://media.example.test:8080/live.m3u8'}]){
    const flow=liveRoute(args);
    assert.equal(flow.native,false);
    assert.equal(flow.pending,null);
    assert.ok(flow.urls.every(url=>url.startsWith('https:')));
}
console.log('PASS browser live channels start on HTTPS, use the native retry only when allowed and keep HTTPS-only media secure');
