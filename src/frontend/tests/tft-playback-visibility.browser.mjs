// Browser regression for the real ClipDetailPage + Review panel. Requires Node 22+,
// installed frontend deps, Chromium (OWLREC_CHROME) and a local synthetic fixture.
// Generate the fixture with: ffmpeg -f lavfi -i testsrc2=size=640x360:rate=24
//   -t 18 -c:v libvpx -pix_fmt yuv420p tests/media/tft-review-fixture.webm
// Run: node tests/tft-playback-visibility.browser.mjs
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { access, mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const cwd = fileURLToPath(new URL('../', import.meta.url));
const delay = ms => new Promise(done => setTimeout(done, ms));
const chrome = process.env.OWLREC_CHROME ?? 'C:/Program Files/Google/Chrome/Application/chrome.exe';
await access(join(cwd, 'tests', 'media', 'tft-review-fixture.webm'));
const temporary = resolve(tmpdir());
const profile = await mkdtemp(join(temporary, 'owl-playback-browser-'));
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
  const fixture = `http://127.0.0.1:${vitePort}/tests/tft-review-fixture.html`;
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
  const query = id => `document.querySelector('[data-testid="${id}"]')`;
  const side = query('tft-review-sidebar');
  const tools = query('tft-review-player-tools');
  const ready = `document.querySelector('video')?.readyState >= 2`;
  const resize = (width, height, deviceScaleFactor = 1) => cdp('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor, mobile:false });
  const load = async mode => {
    const url = `${fixture}?plugin=${mode}&progress=busy&language=en&board=wide&timeline=dense&luck=shopProofNew`;
    await cdp('Page.navigate', { url });
    await until(() => js(`location.href===${JSON.stringify(url)} && ${ready}`), 'decoded synthetic video');
  };
  const button = async (name, within = 'document') => {
    const pressed = await js(`(() => { const b=[...(${within}).querySelectorAll('button')].find(x=>x.textContent.trim()===${JSON.stringify(name)});
      if(!b || b.disabled)return false; b.focus(); b.click(); return true; })()`);
    assert.equal(pressed, true, name);
  };
  const read = () => js(`(() => {
    const p=${query('clip-video-player')}, d=${query('tft-review-dock')}, b=${query('clip-playback-layout')}, l=${query('tft-review-playback-pane')};
    const r=p.getBoundingClientRect(), rr=p.querySelector('video').getBoundingClientRect();
    const s=p.querySelector('[data-testid=tft-video-seek]')?.getBoundingClientRect();
    const hit=(x,y)=>p.contains(document.elementFromPoint(x,y));
    return { top:r.top, height:r.height, viewport:innerHeight, width:r.width, videoHeight:rr.height, ready:p.querySelector('video').readyState,
      visible:hit(r.left+r.width/2,r.top+Math.max(1,r.height*.25)), seek:!!s&&hit(s.left+s.width/2,s.top+s.height/2),
      frameScroll:l?.scrollTop??0, dockScroll:d?.scrollTop??0, bodyScroll:b.scrollTop,
      reviewScroll:(${side})?.scrollTop??0, toolsScroll:(${tools})?.scrollTop??0, sideHeight:(${side})?.clientHeight??0 };
  })()`);
  const frame = async (minimum, controls = true) => {
    const f = await until(async () => { const frame = await read(); return frame.ready >= 2 && frame; }, 'video frame decoded after layout settles');
    assert.ok(f.height >= minimum && f.videoHeight >= minimum - 2 && f.visible && f.ready >= 2, JSON.stringify(f));
    assert.ok(f.top + f.height <= f.viewport + 1, JSON.stringify(f));
    assert.deepEqual([f.frameScroll, f.dockScroll, f.bodyScroll], [0,0,0]);
    if(controls) assert.ok(f.seek, JSON.stringify(f));
    return f;
  };

  await resize(835, 355, 1.5);
  await load('ready');
  await until(() => js(`document.body.innerText.includes('93%') && !!(${side})`), 'real busy Review panel');
  const initial = await frame(130);
  await button('Trim Clip');
  await js(`${tools}.scrollTop=10000; ${side}.scrollTop=10000; true`);
  let measured = await frame(130);
  assert.ok(measured.toolsScroll > 90 && measured.reviewScroll > 90, JSON.stringify(measured));
  assert.equal(measured.top, initial.top);
  await js(`window.dispatchEvent(new CustomEvent('fixture:analysisProgress',{detail:96})); true`);
  await until(() => js(`document.body.innerText.includes('96%')`), 'rerendered progress');
  const progress = await frame(130);
  assert.equal(progress.top, initial.top);
  assert.ok(progress.reviewScroll > 90);
  await js(`window.dispatchEvent(new CustomEvent('fixture:analysisReady')); true`);
  await delay(350);
  await frame(130);

  await resize(1418, 710, 1.25);
  await delay(160);
  await frame(320);
  await resize(835, 355, 1.5);
  await delay(160);
  await frame(130);
  await button('Back');
  await button('Open fixture clip');
  await until(() => js(ready), 'reopened video');
  assert.equal((await frame(130)).reviewScroll, 0);
  await js(`${tools}.scrollTop=0; document.querySelector('[data-event-cluster]')?.click(); true`);
  const cluster = query('tft-replay-event-details');
  await until(() => js(`!!(${cluster})`), 'cluster outside the tools scrollport');
  assert.equal(await js(`(() => { const b=(${cluster}).querySelector('button'); const r=b.getBoundingClientRect();
    return b.contains(document.elementFromPoint(r.left+r.width/2,r.top+r.height/2)); })()`), true);
  await js(`(${cluster}).querySelector('button:last-child').click(); true`);
  await until(() => js(`document.querySelector('video').currentTime > .05`), 'recorded event seeks playable media');
  await js(`(async()=>{const v=document.querySelector('video'); v.muted=true; await v.play(); return true;})()`);
  await frame(130);

  await js(`window.dispatchEvent(new CustomEvent('fixture:helperAvailability',{detail:false})); true`);
  await until(() => js(`!(${side}) && ${ready}`), 'ordinary playback after Helper becomes unavailable');
  await js(`(${query('clip-playback-layout')}).querySelector('.tft-plain-playback-pane').scrollTop=10000;
    window.dispatchEvent(new CustomEvent('fixture:helperAvailability',{detail:true})); true`);
  await until(() => js(`!!(${side}) && ${ready}`), 'review remounted on same clip');
  assert.equal((await frame(130)).reviewScroll, 0);

  // The exact v2.10.8 baseline can leave a 3px video and no review pane when
  // a native resize squeezes the clip body to 32 CSS pixels.
  await resize(840,115,1.5);
  await js(`Object.assign(document.querySelector('.dpm-ambient-bg').style,{height:'calc(100vh - 40px)',marginTop:'40px'}); true`);
  await delay(140);
  const extreme = await frame(18, false);
  assert.ok(extreme.sideHeight >= 24, JSON.stringify(extreme));
  await resize(835,355,1.5);
  await js(`document.querySelector('.dpm-ambient-bg').removeAttribute('style'); true`);
  await frame(130);
  console.log('PASS: decoded playback and seek stay visible across review/trim scroll, progress, close/reopen, Helper transitions and native-sized restores.');

  const exportWorkspace = query('clip-inspector');
  const reviewWorkspace = query('tft-review-workspace');
  const clipInfo = query('tft-playback-clip-info');
  const replayTimeline = query('tft-replay-timeline');
  const tabs = "document.querySelector('.review-side-nav')";
  const key = async (key, code = key, windowsVirtualKeyCode = 0) => {
    const text = key === 'Enter' ? '\r' : key === ' ' ? ' ' : undefined;
    for (const type of ['keyDown','keyUp']) await cdp('Input.dispatchKeyEvent', {
      type,key,code,windowsVirtualKeyCode, ...(type==='keyDown' && text ? {text,unmodifiedText:text} : {}),
    });
  };
  const capture = async name => {
    const dir = process.env.OWLREC_REVIEW_SCREENSHOTS;
    if (!dir) return;
    await mkdir(dir, { recursive: true });
    const box = await js(`(() => { const r=(${side}).getBoundingClientRect();return {x:r.x,y:r.y,width:r.width,height:r.height,scale:1};})()`);
    const shot = await cdp('Page.captureScreenshot', {format:'png', clip:box});
    await writeFile(join(dir, name + '.png'), Buffer.from(shot.data, 'base64'));
  };
  for (const [width,height,lang] of [[1420,780,'zh-TW'],[968,610,'en'],[510,660,'zh-CN']]) {
    await resize(width,height);
    const url = `${fixture}?plugin=ready&language=${lang}&exportProof&board=empty&comp=noMatch`;
    await cdp('Page.navigate',{url});
    await until(() => js(`location.href===${JSON.stringify(url)} && ${ready} && !!document.querySelector('.review-rounds-card')`), 'mounted review dock');
    assert.equal(await js(`(${exportWorkspace}).hidden && !(${reviewWorkspace}).hidden`), true);
    const initialVideo = await js(`window.__sidebarMedia = document.querySelector('video'); document.querySelector('video').currentTime`);
    const geometry = async selector => js(`[...document.querySelectorAll(${JSON.stringify(selector)})].filter(x=>x.getBoundingClientRect().width).map(x=>{
      const r=x.getBoundingClientRect();const st=getComputedStyle(x);return [Math.round(r.x),Math.round(r.width),st.paddingLeft,st.paddingRight];
    })`);
    const cards = await geometry('.review-section-surface, .review-rounds-card');
    assert.ok(cards.length >= 3 && cards.every(c => JSON.stringify(c)===JSON.stringify(cards[0])), JSON.stringify(cards));
    if(width===1420) await capture('01-match-review');
    await js(`(${tabs}).querySelector('button').focus(); true`);
    await key('ArrowRight','ArrowRight',39);
    assert.equal(await js(`(${exportWorkspace}).hidden === false && (${reviewWorkspace}).hidden &&
      document.activeElement === (${tabs}).lastElementChild && document.querySelector('video') === window.__sidebarMedia`),true);
    assert.equal(await js("document.querySelector('video').currentTime"),initialVideo);
    const panelCards = await geometry('.review-export-page > .review-side-card');
    // The export sidebar is deliberately export-only. The info card now belongs below the timeline.
    assert.deepEqual(panelCards, [cards[0]]);
    assert.ok(await js(`(() => {
      const info = ${clipInfo}, timeline = ${replayTimeline}, exportPanel = ${exportWorkspace};
      return !!info && !!timeline && !exportPanel.contains(info) &&
        info.getBoundingClientRect().top >= timeline.getBoundingClientRect().bottom &&
        info.querySelectorAll('dl > div').length === 4 && info.textContent.includes('hevc_nvenc') &&
        !exportPanel.textContent.includes('hevc_nvenc');
    })()`));
    assert.equal(await js(`(${side}).scrollWidth <= (${side}).clientWidth + 1`),true);
    const sizes = await js(`[...document.querySelectorAll('.review-discord-row button')].map(b=>[b.clientWidth,b.scrollWidth,b.clientHeight])`);
    assert.ok(sizes.every(([a,b,h]) => b<=a+1 && h<=38), JSON.stringify(sizes));
    if(width===1420 || width===510) {
      // Use a pointer state in the visual reference; keyboard focus visibility is tested separately.
      await js('document.activeElement.blur(); true');
      await capture(width===1420 ? '02-export-info' : '03-narrow-export-info');
    }
    if (width===968) {
      const region = `(${exportWorkspace})`;
      for (const name of ['Copy Clip','10 MBDiscord 10MB','25 MBDiscord 25MB','Export Clip']) await button(name,region);
      await until(() => js("JSON.parse(document.documentElement.dataset.exportCalls ?? '[]').length===4"), 'all native export requests');
      const calls = await js('JSON.parse(document.documentElement.dataset.exportCalls)');
      assert.ok(calls[0].method==='clips:copyToClipboard' || calls[0].args.clipboardOnly);
      assert.deepEqual(calls.slice(1).map(x=>[x.args.targetSizeMb??null,!!x.args.clipboardOnly]),[[10,false],[25,false],[null,false]]);
      assert.ok(calls.slice(1).every(x=>x.method==='clips:exportSelection' && x.args.ranges.length>0));
      await js(`(${exportWorkspace}).querySelector('button[aria-expanded]').click(); true`);
      const list = "document.getElementById('recent-exports')";
      await until(() => js(`!!(${list})`),'inline recent exports');
      await js(`(${list}).querySelectorAll('button')[1].click(); (${list}).querySelectorAll('button')[2].click(); (${list}).querySelector('button').click(); true`);
      assert.equal(await js('document.documentElement.dataset.openedExport'),'synthetic-export');
      assert.equal(await js('document.documentElement.dataset.deletedExport'),'synthetic-export');
      assert.equal(await js('JSON.parse(document.documentElement.dataset.exportCalls).at(-1).args.clipId'),'synthetic-export');
    }
    await js(`(${tabs}).lastElementChild.focus(); true`);
    await key('Home','Home',36);
    assert.ok(await js(`(${exportWorkspace}).hidden && !(${reviewWorkspace}).hidden`));
    // Switching away must not discard the loaded review or reset the player.
    assert.equal(await js('document.documentElement.dataset.reviewLoads'),'1');
  }
  await load('missing');
  assert.equal(await js(`!!(${tabs}) || (${exportWorkspace}).hidden || !!(${clipInfo})`), false);
  const missingUrl = `${fixture}?plugin=ready&fileMissing=true&exportProof&language=en`;
  await cdp('Page.navigate', {url:missingUrl});
  await until(() => js(`location.href===${JSON.stringify(missingUrl)} && !!(${tabs})`), 'missing file fixture');
  await js(`(${tabs}).lastElementChild.click(); true`);
  assert.ok(await js(`[...document.querySelectorAll('.review-file-actions button,.review-discord-row button')].length===4 &&
    [...document.querySelectorAll('.review-file-actions button,.review-discord-row button')].every(b=>b.disabled)`));
  console.log('PASS: review/export tabs, keyboard, four native export requests, history, shared card alignment, below-timeline clip facts and ordinary playback at three widths.');

  const selector = (attribute, value) => `document.querySelector('[${attribute}="${value}"]')`;
  const point = target => js(`(() => {
    const el=${target}; if (!el) return null;
    el.scrollIntoView({block:'nearest',inline:'nearest'});
    const {left,top,width,height}=el.getBoundingClientRect();
    const x=left+width/2, y=top+height/2;
    return {x,y,hits:el.contains(document.elementFromPoint(x,y))};
  })()`);
  const pointer = async target => {
    const p = await until(async () => { const p = await point(target); return p?.hits && p; }, `visible hit target: ${target}`);
    const { x, y } = p;
    await cdp('Input.dispatchMouseEvent', {type:'mousePressed',x,y,button:'left',buttons:1,clickCount:1});
    await cdp('Input.dispatchMouseEvent', {type:'mouseReleased',x,y,button:'left',buttons:0,clickCount:1});
  };
  const sought = async (time, label) => {
    const readState = () => js(`(() => { const v=document.querySelector('video'); return {
      time:v.currentTime,seeking:v.seeking,paused:v.paused,focus:document.activeElement.outerHTML.slice(0,180),
    }; })()`);
    try {
      await until(async () => { const state=await readState(); return !state.seeking && state.paused && Math.abs(state.time-time)<.035; }, label);
    } catch(error) { throw new Error(`${error.message}: ${JSON.stringify(await readState())}`,{cause:error}); }
  };
  const seekStage = selector('data-event-jump','stage-three');
  const picker = selector('data-event-cluster','stage-three');
  const shelf = query('tft-replay-event-lane');
  const popup = query('tft-replay-event-details');
  const jumpPath = `${fixture}?plugin=ready&progress=ready&language=en&timeline=jump&exportProof`;
  for (const [width,height] of [[1420,780],[510,660]]) {
    await resize(width,height);
    await cdp('Page.navigate', {url:jumpPath});
    await until(() => js(`location.href===${JSON.stringify(jumpPath)} && ${ready} && !!(${picker})`), 'new decoded replay and grouped stage');
    assert.match(await js(`(${seekStage}).getAttribute('aria-label')`), /Video 00:10 · Match 02:30$/);
    assert.ok(await js(`(() => {
      const lane=${shelf}, box=lane.closest('section').getBoundingClientRect();
      const boxes=[...lane.querySelectorAll('button')].map(el=>el.getBoundingClientRect()).sort((a,b)=>a.left-b.left);
      return boxes.every((r,i)=>r.left>=box.left-1 && r.right<=box.right+1 && (i===0 || boxes[i-1].right<=r.left+1));
    })()`), 'centered direct and picker hit targets neither overlap nor clip at either edge');
    await pointer(seekStage);
    await sought(12, 'direct grouped stage click at file 12, not compressed 10');
    assert.equal(await js(`!!(${popup})`),false,'primary click must not open a chooser');
    await js(`(${selector('data-event-jump','stage-two')}).focus(); true`);
    await key('Enter','Enter',13);
    await sought(2,'Enter selects direct stage 2-1');
    await js(`(${seekStage}).focus(); true`);
    await key(' ','Space',32);
    await sought(12,'Space seeks the grouped stage, without toggling video playback');
    await pointer(picker);
    await until(() => js(`!!(${popup}) && (${popup}).contains(document.activeElement)`), 'separate event picker');
    await sought(12,'opening the picker does not seek');
    await pointer(selector('data-event-choice','near-stage-three'));
    await sought(12.2,'choosing the augment uses its own different instant');
    assert.equal(await js(`!(${popup}) && document.activeElement===(${picker})`),true);
    await key('Enter','Enter',13);
    await until(() => js(`!!(${popup})`),'picker opens by keyboard');
    await key('Tab','Tab',9);
    assert.equal(await js(`document.activeElement.dataset.eventChoice`),'near-stage-three');
    await key('Escape','Escape',27);
    assert.equal(await js(`!(${popup}) && document.activeElement===(${picker})`),true);
    const allMarkerIds = new Set(await js(`[...(${shelf}).querySelectorAll('[data-event-jump]')].map(b=>b.dataset.eventJump)`));
    const pickers = await js(`[...(${shelf}).querySelectorAll('[data-event-cluster]')].map(b=>b.dataset.eventCluster)`);
    const groupsByChoice = new Map();
    for (const id of pickers) {
      await pointer(selector('data-event-cluster',id));
      await until(() => js(`!!(${popup})`), 'group menu for recorded IDs');
      for (const choice of await js(`[...(${popup}).querySelectorAll('[data-event-choice]')].map(b=>b.dataset.eventChoice)`)) {
        allMarkerIds.add(choice);
        groupsByChoice.set(choice,id);
      }
      await key('Escape','Escape',27);
    }
    assert.deepEqual([...allMarkerIds].sort(), ['stage-two','stage-three','near-stage-two','near-stage-three',
      'valid-start-of-slice','offset-only','last-bookmark','last-augment'].sort(), 'all and only events with recorded frames stay selectable');
    const seekId = async id => {
      const jump = selector('data-event-jump',id);
      if (await js(`!!(${jump})`)) await pointer(jump);
      else {
        await pointer(selector('data-event-cluster',groupsByChoice.get(id)));
        await pointer(selector('data-event-choice',id));
      }
    };
    await seekId('valid-start-of-slice');
    await sought(7,'exact opening of second chapter maps across physical and match gaps');
    await seekId('offset-only');
    await sought(13.2,'legacy event with no match timestamp uses verified file offset');
    await seekId('last-augment');
    await sought(16.95,'last selectable event still seeks within the final source slice');
    if (width===1420) {
      const dir = process.env.OWLREC_REVIEW_SCREENSHOTS;
      if (dir) {
        await pointer(picker);
        const shot = await cdp('Page.captureScreenshot',{format:'png'});
        await writeFile(join(dir,'04-tft-timeline-event-picker.png'),Buffer.from(shot.data,'base64'));
        await key('Escape','Escape',27);
      }
      await button('Trim Clip');
      const trimHandle = "document.querySelector('[title=\"Drag to set trim start\"]')";
      const start = await until(async () => { const p = await point(trimHandle); return p?.hits && p; }, 'visible trim handle');
      const {x,y}=start;
      await cdp('Input.dispatchMouseEvent',{type:'mousePressed',x,y,button:'left',buttons:1,clickCount:1});
      await cdp('Input.dispatchMouseEvent',{type:'mouseMoved',x:x+75,y,buttons:1});
      await cdp('Input.dispatchMouseEvent',{type:'mouseReleased',x:x+75,y,button:'left',buttons:0,clickCount:1});
      assert.equal(await js(`!(${replayTimeline}) && parseFloat((${trimHandle}).style.left)>0`),true,'trim handle still edits without the compact rail');
      await button('Save Trim');
      await until(() => js(`JSON.parse(document.documentElement.dataset.exportCalls ?? '[]').some(x=>x.args.ranges[0].startSeconds>0)`),'trim save keeps edited source ranges');
    }
  }
  await cdp('Page.navigate',{url:`${jumpPath}&fileMissing=true`});
  await until(() => js(`location.search.includes('fileMissing=true') && !!(${picker})`),'missing media still lists markers');
  assert.ok(await js(`[...(${shelf}).querySelectorAll('button')].every(b=>b.disabled)`));
  assert.equal(await js(`!!(${popup})`),false);
  await cdp('Page.navigate',{url:`${jumpPath}&game=generic`});
  await until(() => js(`location.search.includes('game=generic') && ${ready}`),'ordinary generic clip');
  assert.equal(await js(`!!(${replayTimeline}) || !!document.querySelector('[data-event-jump],[data-event-cluster]')`),false);
  await pointer("document.querySelector('button[aria-label=\"Ordinary bookmark\"]')");
  await sought(3,'generic event timeline seeks exactly as before');
  console.log('PASS: real pointer and Enter/Space quick jumps, distinct secondary events, keyboard focus restoration, physical/clock gap rejection, narrow edge collisions, unavailable media, trim drag/export, and unchanged ordinary playback.');

  await resize(1020,710);
  const augmentPath = `${jumpPath.replace('progress=ready','progress=busy')}&augmentTimeline`;
  await cdp('Page.navigate',{url:augmentPath});
  await until(() => js(`location.href===${JSON.stringify(augmentPath)} && ${ready} && document.body.innerText.includes('93%')`),'decoded replay while augment analysis is queued');
  assert.equal(await js(`!!document.querySelector('[data-event-jump^="tft-review-augment"],[data-event-choice^="tft-review-augment"]')`),false);
  await js(`window.dispatchEvent(new CustomEvent('fixture:analysisReady')); true`);
  await until(() => js(`document.body.innerText.includes('Golden Fixture') && !document.body.innerText.includes('93%')`), 'ready review hydrates existing replay');
  const augmented = new Map();
  const overview = `[...(${shelf}).querySelectorAll('[data-event-jump]')].map(b=>[b.dataset.eventJump,b.getAttribute('aria-label')])`;
  for (const [id,label] of await js(overview)) augmented.set(id,{label, jump:selector('data-event-jump',id)});
  for (const group of await js(`[...(${shelf}).querySelectorAll('[data-event-cluster]')].map(b=>b.dataset.eventCluster)`)) {
    const toggle = selector('data-event-cluster',group);
    await pointer(toggle);
    await until(() => js(`!!(${popup})`), 'review timestamp group');
    const choices = `[...(${popup}).querySelectorAll('[data-event-choice]')].map(b=>[b.dataset.eventChoice,b.getAttribute('aria-label')])`;
    for (const [id,label] of await js(choices)) if (!augmented.has(id)) augmented.set(id,{label,toggle,jump:selector('data-event-choice',id)});
    await key('Escape','Escape',27);
  }
  assert.deepEqual([...augmented.keys()].filter(id=>id.startsWith('tft-review-augment')).sort(), [
    'tft-review-augment:2-1:offered','tft-review-augment:2-1:selected',
    'tft-review-augment:3-2:offered','tft-review-augment:3-2:selected','tft-review-augment:4-2:offered',
  ]);
  assert.ok(!augmented.has('raw-2-1-augment') && ![...augmented.values()].some(({label})=>label.includes('No Recorded Pick')));
  for (const [id, label, at] of [
    ['3-2:offered', /Augment offers · Video 00:08 · Match 02:28$/, 10.1],
    ['3-2:selected', /Augment picked: Golden Fixture · Video 00:10 · Match 02:30$/, 12.6],
    ['4-2:offered', /Augment offers · Video 00:13 · Match 02:33$/, 15.1],
  ]) {
    const action = augmented.get(`tft-review-augment:${id}`);
    assert.match(action.label,label);
    if (action.toggle) await pointer(action.toggle);
    await pointer(action.jump);
    await sought(at, `review-only ${id} jumps to stored file position ${at}`);
  }
  assert.equal(await js('document.documentElement.dataset.reviewLoads'),'2','the existing panel loads once per Ready update, no extra timeline request');
  await js(`window.dispatchEvent(new CustomEvent('fixture:helperAvailability',{detail:false})); true`);
  await until(() => js(`!(${shelf}) && ${ready}`), 'review-only markers disappear without the optional Helper');
  console.log('PASS: Ready augments hydrate the replay from the existing review request, offers vs picks remain distinct, 3-2 picks seek exact source frames, and invalid gaps and nearby legacy duplicates are never displayed.');
} finally {
  socket?.close();
  for (const process of children) process.kill();
  if (dirname(resolve(profile)) === temporary && resolve(profile).startsWith(join(temporary, 'owl-playback-browser-'))) {
    await rm(profile, { recursive: true, force: true, maxRetries: 3, retryDelay: 100 }).catch(() => {});
  }
}
