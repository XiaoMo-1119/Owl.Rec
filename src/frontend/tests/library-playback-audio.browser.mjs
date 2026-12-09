// node tests/library-playback-audio.browser.mjs (Node 22+, npm ci, Chromium, FFmpeg)
import assert from 'node:assert/strict';
import { spawn, execFileSync } from 'node:child_process';
import { once } from 'node:events';
import { existsSync } from 'node:fs';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';
import { createServer } from 'vite';

const cwd = fileURLToPath(new URL('../', import.meta.url)), temp = resolve(tmpdir());
const chrome = process.env.OWLREC_CHROME ?? 'C:/Program Files/Google/Chrome/Application/chrome.exe';
const bundled = resolve(cwd, '../../tools/ffmpeg/ffmpeg.exe');
const ffmpeg = process.env.OWLREC_FFMPEG ?? (existsSync(bundled) ? bundled : 'ffmpeg');
// Generated locally: real, silent video + audio tracks, no user's recordings or settings.
const webm = execFileSync(ffmpeg, ['-nostdin','-v','error','-f','lavfi','-i','color=size=32x32:rate=4',
  '-f','lavfi','-i','anullsrc=r=8000:cl=mono','-t','3','-c:v','libvpx','-c:a','libopus','-b:a','8k','-f','webm','pipe:1'],
  {windowsHide:true});
let mediaRequests=0;
const server = await createServer({root:cwd,logLevel:'error',server:{host:'127.0.0.1',port:0},
  plugins:[{name:'fixture-media',configureServer(server) {
    server.middlewares.use((req,res,next) => {
      if ((req.url ?? '').startsWith('/thumb/Alpha?')) {
        res.writeHead(200, {'Content-Type':'image/svg+xml'});
        res.end('<svg xmlns="http://www.w3.org/2000/svg" width="40" height="30"><rect width="40" height="30" fill="black"/></svg>');
        return;
      }
      if ((req.url ?? '').startsWith('/thumb/Beta')) { res.writeHead(404); res.end(); return; }
      if (!/^\/(?:media|microphone)\/(?:Alpha|Beta)(?:\?|$)/.test(req.url ?? '')) return next();
      mediaRequests++;
      res.writeHead(200, {'Content-Type':'video/webm', 'Content-Length':webm.length}); res.end(webm);
    });
  }}]});
const profile = await mkdtemp(join(temp,'owlrec-volume-test-'));
let child, socket, cdp, js;
async function until(f, description) {
  for (let i=0; i<240; ++i) {
    const v = await f(); if (v) return v;
    await delay(60);
  }
  throw new Error('Timeout: '+description);
}
async function startBrowser() {
  child = spawn(chrome, ['--headless','--disable-gpu','--disable-background-networking','--disable-component-update',
    '--no-first-run','--disable-first-run-ui','--remote-debugging-port=0','--user-data-dir='+profile,'about:blank'],
    {stdio:'ignore',windowsHide:true});
  const endpoint = await until(async () => {
    try {
      const port = (await readFile(join(profile,'DevToolsActivePort'),'utf8')).split('\n')[0].trim();
      const pages = await (await fetch('http://127.0.0.1:'+port+'/json/list')).json();
      return pages.find(x=>x.type==='page')?.webSocketDebuggerUrl;
    } catch { return null; }
  },'Chromium startup');
  socket = new WebSocket(endpoint);
  await new Promise((ok,fail)=>{socket.onopen=ok; socket.onerror=fail;});
  const pending = new Map();
  let seq=0;
  socket.onmessage = ({data})=>{
    const {id,result,error} = JSON.parse(data);
    if (!pending.has(id)) return;
    const [ok,fail] = pending.get(id); pending.delete(id);
    if (error) fail(new Error(error.message)); else ok(result);
  };
  cdp = (method,params={})=>new Promise((ok,fail)=>{
    const id=++seq; pending.set(id,[ok,fail]); socket.send(JSON.stringify({id,method,params}));
  });
  js = async expression=>{
    const {result,exceptionDetails} = await cdp('Runtime.evaluate',{expression,awaitPromise:true,returnByValue:true,userGesture:true});
    if (exceptionDetails) throw new Error(result.description ?? exceptionDetails.text);
    return result.value;
  };
  await cdp('Page.navigate',{url:'http://127.0.0.1:'+server.httpServer.address().port+'/tests/library-playback-audio-fixture.html'});
  await until(()=>js("document.querySelectorAll('.clip-card').length === 2"),'real Library rows');
}
async function stopBrowser() {
  if (!child || child.exitCode !== null || child.signalCode !== null) return;
  const done = once(child,'exit');
  if (socket?.readyState === 1 && cdp) {
    void cdp('Browser.close').catch(()=>{});
    // Use graceful shutdown so the preference is flushed before restarting this same profile.
    if (await Promise.race([done.then(()=>true), delay(4000, false, {ref:false})])) return;
  }
  child.kill(); await done;
}
const player = "document.querySelector('[data-testid=clip-video-player]')";
const video = player+".querySelector('video')", range = player+".querySelector('input[type=range][max=\"1\"]')";
const unquotedBack = "[...document.querySelectorAll('button')].find(b=>b.textContent.trim()==='Back')";
async function back() {
  await js(unquotedBack+".click()");
  await until(()=>js("document.querySelectorAll('.clip-card').length===2"),'back to Library');
}
async function open(title) {
  await js("window.audioAtMediaEvent=[]; [...document.querySelectorAll('.clip-card')].find(e=>e.textContent.includes("+JSON.stringify('Playback fixture '+title)+")).click()");
  await until(()=>js("!!document.querySelector('[data-testid=clip-video-player] video[src*=\"/media/"+title+"?\"]') && "+video+".readyState >= 2"),'decoded '+title);
}
async function expectVolume(level, muted, firstMediaEvents = false) {
  const expected = [level, muted], presented = muted ? 0 : level;
  assert.deepEqual(await js("["+video+".volume,"+video+".muted]"), expected,'video level + mute');
  assert.equal(await js(range+'.valueAsNumber'), Math.round(presented * 20) / 20,'slider, rounded to its five-percent steps');
  assert.equal(await js("Array.from("+player+".querySelectorAll('button')).some(b=>b.textContent.trim()==='"+Math.round(presented*100)+"%')"),true,'exact displayed percentage');
  if (await js("!!"+player+".querySelector('audio')")) {
    assert.deepEqual(await js("Array.from("+player+".querySelectorAll('audio'),a=>[a.volume,a.muted])[0]"),expected,'separate mic track');
  }
  if (firstMediaEvents) {
    await js(video+'.play()');
    await until(()=>js("window.audioAtMediaEvent.some(([event,tag])=>event==='playing' && tag==='video')"),'first play');
    const observed = await js('window.audioAtMediaEvent');
    for (const [event,tag,vol,m] of observed) assert.deepEqual([vol,m],expected,tag+' already restored at '+event);
  }
}
async function viaSlider(value) {
  await js("(()=>{const input="+range+"; Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(input,"+value+"); input.dispatchEvent(new Event('input',{bubbles:true}));})()");
}
async function viaNumber(value) {
  await js("Array.from("+player+".querySelectorAll('button')).find(b=>b.textContent.trim().endsWith('%')).click()");
  await until(()=>js("!!"+player+".querySelector('input[inputmode=decimal]')"),'editable volume');
  await js("(()=>{const input="+player+".querySelector('input[inputmode=decimal]'); Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(input,'"+value+"'); input.dispatchEvent(new Event('input',{bubbles:true}));})()");
  await js(player+".querySelector('input[inputmode=decimal]').dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}))");
}
async function checkThumbnails() {
  await cdp('Emulation.setDeviceMetricsOverride', {width:1280, height:800, deviceScaleFactor:1, mobile:false});
  await cdp('Page.navigate',{url:'http://127.0.0.1:'+server.httpServer.address().port+'/tests/library-playback-audio-fixture.html?posters'});
  await until(()=>js("document.querySelectorAll('.clip-card').length === 3"),'real Library fixture for three poster states');
  const a="[...document.querySelectorAll('.clip-card')].find(e=>e.textContent.includes('Playback fixture Alpha'))";
  const b="[...document.querySelectorAll('.clip-card')].find(e=>e.textContent.includes('Playback fixture Beta'))";
  const miss="[...document.querySelectorAll('.clip-card')].find(e=>e.querySelector('.match-thumb[data-poster-state=missing]'))";
  const state=row=>js(row+".querySelector('.match-thumb').dataset.posterState");
  const pointer=async(sel)=>{
    const point=await js("(()=>{const r=("+sel+").getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+r.height/2}})()");
    await cdp('Input.dispatchMouseEvent',{type:'mouseMoved',...point});
  };
  await until(async()=>(await state(a))==='generating' && (await state(b))==='generating','active generation for absent and undecodable posters');
  assert.equal(await state(miss),'missing');
  assert.equal(await js("document.querySelectorAll('.clip-card video').length"),0);
  assert.equal(mediaRequests,0,'navigating to the library must not load any videos');
  await js("window.posterCountdown('Alpha','ready'); window.posterCountdown('Beta','failed')");
  await until(async()=>(await state(a))==='ready' && (await state(b))==='failed','real black poster is ready, genuine failures get a label');
  assert.equal(await js(b+".querySelector('.match-thumb').textContent.trim()"),'Thumbnail failed');
  assert.ok(await js(miss+".querySelector('.match-thumb').textContent.includes('Video file missing')"));
  for (const row of [a,b]) {
    assert.ok(await js("(()=>{const r="+row+";const p=r.querySelector('.match-portrait').getBoundingClientRect(), l=r.querySelector('[data-testid=library-character-label]').getBoundingClientRect();return p.bottom<=l.top+0.5 && Math.abs(p.x+p.width/2-l.x-l.width/2)<1 && !r.querySelector('.match-stats [data-testid=library-character-label]')})()"));
  }
  await pointer(a+".querySelector('.match-title')"); await delay(470);
  assert.equal(await js("document.querySelectorAll('.clip-card video').length"),0,'row hover does not preview');
  await pointer(a+".querySelector('.match-thumb')");
  await until(()=>js("document.querySelector('.match-thumb video')?.currentTime>0"),'actual decoded muted preview');
  assert.deepEqual(await js("Array.from(document.querySelectorAll('.match-thumb video'),v=>[v.muted,v.defaultMuted])"),[[true,true]]);
  await pointer(a+".querySelector('.match-stats')");
  await until(()=>js("!document.querySelector('.match-thumb video')"),'leave releases the decoder');
  await pointer(a+".querySelector('.match-game [data-tip-clipped]')"); await delay(450);
  assert.ok(await js("!document.querySelector('.library-page [title=Darktide]') && !document.querySelector('[role=tooltip]')"),'no tooltip when whole text fits');
  await pointer(a+".querySelector('.match-actions button')"); await until(()=>js("!!document.querySelector('[role=tooltip]')"),'icon-only help visible');
  assert.ok(await js("getComputedStyle(document.querySelector('[role=tooltip]')).borderTopWidth === '0px'"));
  await js("document.querySelector('.library-select button').click()");
  await until(()=>js("!!document.querySelector('.clip-card input[type=checkbox]')"),'select mode');
  await js(a+".querySelector('input[type=checkbox]').click()");
  assert.ok(await js(a+".querySelector('input[type=checkbox]').checked"),'only one toggle; no double bubble');
  await pointer(a+".querySelector('.match-thumb')"); await delay(350);
  assert.ok(await js("!document.querySelector('.match-thumb video')"),'no preview in selection mode');
  console.log('PASS: static at rest, real muted hover playback, no row-wide autoplay, no missing-file guess, real repair states, two games share portrait labels, deduplicated quiet tips and native selection.');
}

try {
  await server.listen(); await startBrowser();
  await checkThumbnails();
  await cdp('Page.navigate',{url:'http://127.0.0.1:'+server.httpServer.address().port+'/tests/library-playback-audio-fixture.html?roles'});
  await until(()=>js("document.querySelector('.clip-card [data-testid=library-character-label]')?.textContent.trim() === 'Jinx / Vi'"),'stored deck champions label');
  assert.equal(await js("document.querySelectorAll('.clip-card [data-testid=library-character-label]').length"),1,'unknown role must not display a guessed label');
  await open('Alpha');
  assert.ok(await js("document.body.innerText.includes('Deck champions') && document.body.innerText.includes('Jinx / Vi')"),'all own deck champions shown as deck champions, not one played character');
  await cdp('Page.navigate',{url:'http://127.0.0.1:'+server.httpServer.address().port+'/tests/library-playback-audio-fixture.html?chapters'});
  await until(()=>js("document.querySelectorAll('.clip-card').length === 2"),'multi-kill fixture loaded');
  const leagueCard = "[...document.querySelectorAll('.clip-card')].find(e=>e.textContent.includes('Playback fixture Alpha'))";
  assert.deepEqual(await js("Array.from("+leagueCard+".querySelectorAll('.match-event'), e=>e.textContent.trim())"),
    ['4', '3', '2x2'], 'quadra and double kills never share a badge');
  await open('Alpha');
  assert.equal(await js("Array.from(document.querySelectorAll('h4')).some(e=>e.textContent==='Highlight Chapters')"), false);
  const chip = "[...document.querySelectorAll('button')].find(e=>e.textContent.includes('Finishing play'))";
  assert.equal(await js("Array.from(document.querySelectorAll('button')).filter(e=>e.textContent.includes('Finishing play')).length"), 1);
  assert.equal(await js("Array.from(document.querySelectorAll('h4')).some(e=>e.textContent==='Clip Info')"), true);
  // The streamed WebM fixture has no seek index. Capture the seek requested
  // by the real control before Chromium clamps the unseekable media position.
  await js("(()=>{const v="+video+";const d=Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype,'currentTime');Object.defineProperty(v,'currentTime',{get(){return d.get.call(this)},set(t){window.chapterSeek=t;d.set.call(this,t)}})})()");
  await js(chip+".click()");
  assert.equal(await js('window.chapterSeek'), 1.5, 'timeline chapter shortcut requests its actual start');
  console.log('PASS: League multikill tiers render separately; one chapter list remains and its shortcut still works.');
  await cdp('Page.navigate',{url:'http://127.0.0.1:'+server.httpServer.address().port+'/tests/library-playback-audio-fixture.html'});
  await until(()=>js("document.querySelectorAll('.clip-card').length === 2"),'original playback fixtures');
  const titleButton = "[...document.querySelectorAll('button[data-owl-tip]')].find(b=>b.querySelector('.lucide-minus'))";
  const titlePoint = await js("(()=>{const el="+titleButton+"; const r=el.getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+r.height/2}})()");
  await cdp('Input.dispatchMouseEvent',{type:'mouseMoved',...titlePoint});
  const titleTip = "document.querySelector('[data-owl-hover-tip]')";
  await until(()=>js('!!'+titleTip),'title bar hover shows custom tooltip');
  assert.equal(await js(titleButton+".hasAttribute('title')"),false);
  assert.equal(await js('getComputedStyle('+titleTip+').borderTopWidth'),'0px');
  assert.equal(await js(titleTip+'.textContent.trim() === '+titleButton+'.dataset.owlTip'),true);
  await cdp('Input.dispatchMouseEvent',{type:'mouseMoved',x:5,y:150});
  await until(()=>js('!'+titleTip),'title bar tooltip clears');
  // The real app entry point must keep focus stationary in both directions.
  const navButton = "[...document.querySelectorAll('button')].find(button => button.textContent.trim() === 'Library')";
  await js(navButton + '.focus()');
  for (const modifiers of [0, 8]) {
    for (const type of ['rawKeyDown','keyUp'])
      await cdp('Input.dispatchKeyEvent',{type,key:'Tab',code:'Tab',windowsVirtualKeyCode:9,modifiers});
    assert.equal(await js('document.activeElement === ' + navButton), true);
  }
  const tabResult = modifiers => js("window.dispatchEvent(new KeyboardEvent('keydown',{key:'Tab',cancelable:true,"+modifiers+"}))");
  assert.equal(await tabResult('shiftKey:true'), false);
  assert.equal(await tabResult('altKey:true'), true);
  // Ctrl+Tab can already be consumed by the workspace keyboard handlers.
  await open('Alpha'); await expectVolume(1,false);
  await viaSlider(0.35); await expectVolume(0.35,false);
  await back(); await open('Beta'); await expectVolume(0.35,false,true);
  await viaNumber(37); await expectVolume(0.37,false);
  await js(player+".querySelector('button[aria-label=Mute]').click()");
  await expectVolume(0.37,true); assert.equal(await js('window.recordingSettingsSaved'),0);
  await stopBrowser(); await startBrowser();
  await open('Beta'); await expectVolume(0.37,true,true);
  await js(player+".querySelector('button[aria-label=Unmute]').click()");
  await expectVolume(0.37,false); await back(); await open('Alpha'); await expectVolume(0.37,false,true);
  await viaSlider(0); await back(); await open('Beta'); await expectVolume(0,true,true);
  await back();
  await js("localStorage.setItem('owlrec.libraryPlaybackAudio.v1','{bad json')");
  await open('Alpha'); await expectVolume(1,false);
  assert.equal(await js('window.recordingSettingsSaved'),0);
  const named = label => "[...document.querySelectorAll('button')].find(e=>e.textContent.trim()==="+JSON.stringify(label)+")";
  await cdp('Emulation.setDeviceMetricsOverride',{width:1000,height:850,deviceScaleFactor:1,mobile:false});
  await js(named('Video Editor')+'.click()');
  await until(()=>js('!!'+named('New Project')),'Editor project dashboard');
  await js(named('New Project')+'.click()');
  await until(()=>js('!!'+named('Import Clips')),'Editor project');
  const divider = "document.querySelector('button[aria-label=\"Click to collapse sidebar\"]')";
  const position = await js("(()=>{const r="+divider+".getBoundingClientRect();return {x:r.x+r.width/2,y:innerHeight/2}})()");
  const atDivider = "document.elementFromPoint("+position.x+","+position.y+")";
  assert.equal(await js(atDivider+'.closest("button") === '+divider),true,'divider can be used before opening dialog');
  await js(named('Import Clips')+'.click()');
  const dialog = "document.querySelector('[role=dialog][aria-label=\"Import Clips\"]')";
  await until(()=>js('!!'+dialog),'Import Clips dialog');
  assert.equal(await js(atDivider+'.closest("button") === '+divider),false,'modal blocks divider hit target');
  await cdp('Input.dispatchMouseEvent',{type:'mousePressed',...position,button:'left',clickCount:1});
  await cdp('Input.dispatchMouseEvent',{type:'mouseReleased',...position,button:'left',clickCount:1});
  assert.equal(await js('!!'+divider),true,'real click did not collapse the sidebar');
  await js(dialog+".querySelector('input').parentElement.nextElementSibling.querySelector('button').click()");
  const filterSearch = "document.querySelector('body > .dpm-glass-popover input')";
  await until(()=>js('!!'+filterSearch),'game filter still opens above modal');
  assert.equal(await js("(()=>{const el="+filterSearch+";const r=el.getBoundingClientRect();return document.elementFromPoint(r.x+r.width/2,r.y+r.height/2)===el})()"),true);
  await js(dialog+".querySelector('button[aria-label=Close]').click()");
  await until(()=>js('!'+dialog),'dialog closes');
  assert.equal(await js(atDivider+'.closest("button") === '+divider),true,'divider works again after close');
  console.log('PASS: editor import overlay blocks the sidebar divider and keeps the filter and close button usable.');
  console.log('PASS: real Library navigation, slider and percentage, mute/unmute, zero, separate mic, saved level before playback, browser process restart, corrupt preference fallback, no recorder-setting writes.');
} finally {
  await stopBrowser(); socket?.close(); await server.close();
  if (dirname(resolve(profile)) === temp && resolve(profile).startsWith(join(temp,'owlrec-volume-test-')))
    await rm(profile,{recursive:true,force:true,maxRetries:5,retryDelay:100});
}
