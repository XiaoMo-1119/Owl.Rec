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
const server = await createServer({root:cwd,logLevel:'error',server:{host:'127.0.0.1',port:0},
  plugins:[{name:'fixture-media',configureServer(server) {
    server.middlewares.use((req,res,next) => {
      if (!/^\/(?:media|microphone)\/(?:Alpha|Beta)(?:\?|$)/.test(req.url ?? '')) return next();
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
try {
  await server.listen(); await startBrowser();
  await open('Alpha'); await expectVolume(1,false);
  await viaSlider(0.35); await expectVolume(0.35,false);
  await back(); await open('Beta'); await expectVolume(0.35,false,true);
  await viaNumber(37); await expectVolume(0.37,false);
  await js(player+".querySelector('button[title=Mute]').click()");
  await expectVolume(0.37,true); assert.equal(await js('window.recordingSettingsSaved'),0);
  await stopBrowser(); await startBrowser();
  await open('Beta'); await expectVolume(0.37,true,true);
  await js(player+".querySelector('button[title=Unmute]').click()");
  await expectVolume(0.37,false); await back(); await open('Alpha'); await expectVolume(0.37,false,true);
  await viaSlider(0); await back(); await open('Beta'); await expectVolume(0,true,true);
  await back();
  await js("localStorage.setItem('owlrec.libraryPlaybackAudio.v1','{bad json')");
  await open('Alpha'); await expectVolume(1,false);
  assert.equal(await js('window.recordingSettingsSaved'),0);
  console.log('PASS: real Library navigation, slider and percentage, mute/unmute, zero, separate mic, saved level before playback, browser process restart, corrupt preference fallback, no recorder-setting writes.');
} finally {
  await stopBrowser(); socket?.close(); await server.close();
  if (dirname(resolve(profile)) === temp && resolve(profile).startsWith(join(temp,'owlrec-volume-test-')))
    await rm(profile,{recursive:true,force:true,maxRetries:5,retryDelay:100});
}
