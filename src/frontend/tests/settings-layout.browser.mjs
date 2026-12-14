// Run from frontend with Node 22+ and Chromium.
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdtemp, rm } from 'node:fs/promises';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const cwd = fileURLToPath(new URL('../', import.meta.url));
const delay = ms => new Promise(done => setTimeout(done, ms));
const chrome = process.env.OWLREC_CHROME ?? 'C:/Program Files/Google/Chrome/Application/chrome.exe';

const temporary = resolve(tmpdir());
const profile = await mkdtemp(join(temporary, 'recowl-settings-browser-'));
const port = () => new Promise(resolve => {
  const server = createServer().listen(0, '127.0.0.1', () => {
    const value = server.address().port;
    server.close(() => resolve(value));
  });
});
const [vitePort, chromePort] = await Promise.all([port(), port()]);
const children = [];
function launch(exe, args) {
  const child = spawn(exe, args, { cwd, windowsHide: true, stdio: 'ignore' });
  child.on('error', error => console.error(error));
  children.push(child);
}
async function until(test, label) {
  for (let i = 0; i < 160; i++) {
    const value = await test();
    if (value) return value;
    await delay(60);
  }
  throw new Error(`Timed out: ${label}`);
}

let socket;
try {
  launch(process.execPath, ['node_modules/vite/bin/vite.js', '--host','127.0.0.1', '--port', `${vitePort}`, '--strictPort']);
  // Restricted CI processes may need an isolated throwaway Chromium profile
  // without its second sandbox. Only enable explicitly for this localhost test.
  const sandbox = process.env.OWLREC_CHROME_TEST_NO_SANDBOX === '1' ? ['--no-sandbox'] : [];
  launch(chrome, ['--headless', '--disable-gpu','--disable-background-networking', '--no-first-run',
    '--disable-first-run-ui', ...sandbox, `--remote-debugging-port=${chromePort}`, `--user-data-dir=${profile}`, 'about:blank']);
  const fixture = `http://127.0.0.1:${vitePort}/tests/settings-layout-fixture.html`;
  await until(async () => { try { return (await fetch(fixture)).ok; } catch {} }, 'Vite fixture');
  const debugUrl = await until(async () => {
    try { return (await (await fetch(`http://127.0.0.1:${chromePort}/json/list`)).json()).find(t => t.type === 'page')?.webSocketDebuggerUrl; } catch {}
  }, 'Chrome DevTools');
  socket = new WebSocket(debugUrl);
  await new Promise((resolve,reject) => { socket.onopen = resolve; socket.onerror = reject; });
  let next = 0;
  const pending = new Map();
  socket.onmessage = ({data}) => {
    const envelope = JSON.parse(data), match = pending.get(envelope.id);
    if (!match) return;
    pending.delete(envelope.id);
    envelope.error ? match.reject(new Error(JSON.stringify(envelope.error))) : match.resolve(envelope.result);
  };
  const cdp = (method, params = {}) => new Promise((resolve, reject) => {
    const id = ++next;
    pending.set(id, { resolve, reject });
    socket.send(JSON.stringify({ id, method, params }));
  });
  const js = async (expression) => {
    const { result, exceptionDetails } = await cdp('Runtime.evaluate', { expression, returnByValue:true, awaitPromise:true });
    if (exceptionDetails) throw new Error(result.description ?? exceptionDetails.text);
    return result.value;
  };



  const view = async (section, language, width) => {
    await cdp('Emulation.setDeviceMetricsOverride', { width, height:900, deviceScaleFactor:1.25, mobile:false });
    await cdp('Page.navigate', { url:fixture+'?section='+section+'&lang='+language });
    await until(() => js('location.search === '+JSON.stringify('?section='+section+'&lang='+language)+' && !!document.querySelector(".settings-content section")'), section);
    await js('new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)))');
  };
  const rects = async selector => js('Array.from(document.querySelectorAll('+JSON.stringify(selector)+'), el=>{const r=el.getBoundingClientRect();return {x:r.x, y:r.y, w:r.width, right:r.right, bottom:r.bottom};})');
  const close = (a,b) => Math.abs(a-b)<=1;
  const row = rs => {
    assert.ok(rs.length>1, JSON.stringify(rs));
    rs.slice(1).forEach((r,i) => assert.ok(close(r.y,rs[0].y) && r.x>=rs[i].right && close(r.w,rs[0].w), JSON.stringify(rs)));
  };
  // Exercise the real controlled General settings, with application-style CSS
  // zoom as well as the device scale factor set by view().
  await view('general','en',1200);
  await js("document.documentElement.style.zoom='1.25'");
  const startup = "document.querySelector('[data-testid=settings-startup-grid] input')";
  const tray = "document.querySelectorAll('[data-testid=settings-startup-grid] input')[1]";
  const style = (el, pseudo, prop) => js(`getComputedStyle(${el},${JSON.stringify(pseudo)}).getPropertyValue(${JSON.stringify(prop)})`);
  const mode = features => cdp('Emulation.setEmulatedMedia', { features });
  await mode([{name:'prefers-reduced-motion',value:'reduce'}]);
  for (const pseudo of [null,'::before','::after']) assert.equal(await style(startup,pseudo,'transition-duration'),'0s');
  const widthRatio = await js(`${startup}.getBoundingClientRect().width / parseFloat(getComputedStyle(${startup}).width)`);
  assert.ok(Math.abs(widthRatio-1.25)<.02,'real 125% CSS zoom');
  assert.equal(await js(startup+'.checked'),true);
  assert.notEqual(await style(startup,null,'background-color'),await style(startup,'::before','background-color'));
  const onShift=await style(startup,'::before','translate');
  assert.ok(parseFloat(onShift)>0);
  assert.equal(await style(startup,'::after','opacity'),'1');
  await js(startup+'.focus()');
  const space = async () => {
    for (const type of ['rawKeyDown','keyUp']) await cdp('Input.dispatchKeyEvent',{type,key:' ',code:'Space',windowsVirtualKeyCode:32});
  };
  await space();
  await until(()=>js('!'+startup+'.checked && '+tray+'.disabled'),'keyboard toggle');
  assert.ok(await js(startup+".matches(':focus-visible')"));
  assert.equal(await style(startup,null,'outline-style'),'solid');
  assert.equal(parseFloat(await style(startup,'::before','translate')),0);
  assert.equal(await style(startup,'::after','opacity'),'0');
  assert.equal(await style(tray,null,'cursor'),'not-allowed');
  assert.ok(parseFloat(await style(tray,null,'opacity'))<1);
  const before=await js(tray+'.checked');
  await js(tray+'.click()'); assert.equal(await js(tray+'.checked'),before);
  await mode([{name:'forced-colors',value:'active'},{name:'prefers-reduced-motion',value:'reduce'}]);
  assert.equal(await style(tray,null,'opacity'),'1','system disabled colors stay readable');
  assert.equal(await style(tray,null,'border-color'),await style(tray,'::before','background-color'));
  await js(startup+'.labels[0].click()'); await until(()=>js(startup+'.checked && !'+tray+'.disabled'),'label re-enables tray');
  assert.equal(await style(startup,'::after','opacity'),'1');
  assert.notEqual(await style(startup,null,'background-color'),await style(startup,'::before','background-color'));
  await mode([]);
  console.log('PASS: pill on/off/disabled, Space, focus, label activation, thumb travel at 125% zoom, reduced motion and forced colors.');
  for (const language of ['zh-TW','zh-CN','en']) {
    for (const width of [584,850,1200]) {
      await view('general',language,width);
      row((await rects('.settings-thirds:first-of-type > *')).slice(0,3));
      const startup=await rects('[data-testid=settings-startup-grid] > *');
      assert.equal(startup.length,2);
      row(startup.slice(0,2));
      const duringRecording=await rects('[data-testid=settings-during-recording-grid] > *');
      assert.equal(duringRecording.length,5);
      row(duringRecording.slice(0,2)); row(duringRecording.slice(2,4));
      assert.ok(duringRecording[4].y>=duringRecording[2].bottom);
      const notifications=await rects('section:last-of-type .settings-thirds > *');
      row(notifications.slice(0,3)); assert.ok(notifications[3].w>notifications[0].w*2);
      await view('recording',language,width);
      const capture=await rects('section .settings-halves:first-of-type > *');
      for(const i of [0,2,4]) row(capture.slice(i,i+2));
      assert.ok(capture[6].w>capture[0].w*1.9);
      row((await rects('section .settings-halves > *')).slice(-2));
      const tab=n=>js("document.querySelectorAll('.absolute button')["+n+"].click()");
      await tab(1); await until(()=>js('!!document.querySelector(".settings-audio-grid")'),'audio');
      const [system,mic,track]=[...(await rects('.settings-audio-grid > :first-child')),...(await rects('.settings-audio-grid > :nth-child(2) > *'))];
      row([system,mic]); assert.ok(close(mic.x,track.x) && close(mic.w,track.w) && track.y>mic.bottom);
      assert.ok(close(system.bottom,track.bottom), 'audio track card aligns with the system audio card');
      const [trackLabel] = await rects('[data-testid=settings-audio-track] > span');
      const [trackDropdown] = await rects('[data-testid=settings-audio-track] button');
      assert.ok(trackDropdown.y - trackLabel.bottom >= 5, 'audio track label has space above the dropdown');
      await tab(2); await until(()=>js('!!document.querySelector(".settings-binding-row")'),'hotkeys');
      const labels=await rects('.settings-binding-row > div'), buttons=await rects('.settings-binding-row > button');
      assert.equal(buttons.length,2);
      buttons.forEach((b,i)=>assert.ok(b.x>=labels[i].right && b.bottom>labels[i].y && b.y<labels[i].bottom));
      await view('storage',language,width);
      const [used, quota] = await rects('.settings-storage-quota-grid > *');
      assert.ok(close(used.y,quota.y) && close(used.bottom,quota.bottom) && quota.x>used.right && quota.w<used.w,
        'storage usage and narrower quota stay side by side: '+JSON.stringify([used,quota]));
      const [quotaField] = await rects('#storage-quota-gb');
      assert.ok(quotaField.w>0 && quotaField.right<=quota.right, 'quota input fits its card');
      assert.equal(await js("document.querySelectorAll('input[type=range],input[type=number]').length"),0);
      await view('system',language,width);
      assert.equal(await js("document.querySelectorAll('.settings-content section')[2]?.querySelector('button.dpm-cyan-cta')?.matches(':enabled')"),true);
      assert.equal(await js("getComputedStyle(document.querySelector('.dpm-cyan-cta')).backgroundColor"),'rgb(130, 219, 247)');
    }
  }
  await view('storage','en',850);
  const keyboard = async k => {
    const vk = { Backspace:8, Enter:13, Escape:27 }[k];
    await cdp('Input.dispatchKeyEvent',{type:'rawKeyDown',key:k,code:k,windowsVirtualKeyCode:vk});
    await cdp('Input.dispatchKeyEvent',{type:'keyUp',key:k,code:k,windowsVirtualKeyCode:vk});
  };
  const type = async (id,value) => {
    await js('(() => { const el=document.getElementById('+JSON.stringify(id)+'); el.focus(); el.select(); })()');
    assert.equal(await js('document.activeElement?.id'),id,'Number field must be focusable');
    if(value) await cdp('Input.insertText',{text:value}); else await keyboard('Backspace');
    await js('new Promise(r=>requestAnimationFrame(r))');
  };
  const key = async (id,k) => { assert.equal(await js('document.activeElement?.id'),id); await keyboard(k); await js('new Promise(r=>requestAnimationFrame(r))'); };
  const count=()=>js("Number(document.documentElement.dataset.saves || 0)");
  const val=id=>js("document.getElementById("+JSON.stringify(id)+").value");
  for(const [id,initial,min,max] of [['storage-quota-gb','50',5,500],['storage-retention-days','7',0,30]]) {
    const base=await count();for(const draft of ['','abc','1e2']) {
      await type(id,draft); await key(id,'Enter'); assert.equal(await val(id),initial);assert.equal(await count(),base);
    }
    await type(id,'9'); await key(id,'Escape'); assert.equal(await val(id),initial); assert.equal(await count(),base);
    await type(id,'1'); await type(id,'12'); assert.equal(await count(),base);
    await key(id,'Enter'); assert.equal(await val(id),'12'); assert.equal(await count(),base+1);
    await type(id,'999'); await js("document.activeElement.blur()"); assert.equal(await val(id),String(max));
    await type(id,'0'); await key(id,'Enter'); assert.equal(await val(id),String(min));
  }
  await view('general','en',390);
  assert.ok(await js("document.querySelector('.settings-thirds').scrollWidth<=document.querySelector('.settings-thirds').clientWidth+1"));
  await cdp('Page.navigate',{url:fixture.replace('settings-layout-fixture','window-titlebar-fixture')});
  await until(()=>js("!!document.querySelector('.dpm-cyan-cta')"),'titlebar');
  assert.equal(await js("getComputedStyle(document.querySelector('.dpm-cyan-cta')).backgroundColor"),'rgb(130, 219, 247)');
  await js("document.querySelector('.dpm-cyan-cta').click()");
  assert.ok((await js("document.documentElement.dataset.requests")).includes('standby'));
  console.log('PASS: settings geometry for 3 languages × 3 desktop widths, narrow containment, cyan CTAs and storage commit/cancel/ranges.');
} finally {
  socket?.close();
  for (const child of children) child.kill();
  if (dirname(resolve(profile)) === temporary && resolve(profile).startsWith(join(temporary, 'recowl-settings-browser-'))) {
    await rm(profile, {recursive:true,force:true,maxRetries:3,retryDelay:100}).catch(()=>{});
  }
}
