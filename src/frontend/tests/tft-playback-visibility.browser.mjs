// Browser regression for the real ClipDetailPage + Review panel. Requires Node 22+,
// installed frontend deps, Chromium (OWLREC_CHROME) and a local synthetic fixture.
// Generate the fixture first: node tests/generate-tft-review-fixture.mjs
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
    const timeout = setTimeout(() => { pending.delete(id); reject(new Error(`CDP timed out: ${method}`)); }, 12_000);
    pending.set(id, {
      resolve: value => { clearTimeout(timeout); resolve(value); },
      reject: error => { clearTimeout(timeout); reject(error); },
    });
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

  // Compare actual frames, not just the expand icon's changing label.
  const resizeButton = `document.querySelector('button[aria-label="Compact video"],button[aria-label="Larger video"]')`;
  const hitTarget = target => js(`(() => {
    const el=${target}; if(!el)return null;
    const r=el.getBoundingClientRect(); const p={x:r.left+r.width/2,y:r.top+r.height/2};
    return el.contains(document.elementFromPoint(p.x,p.y)) ? p : null;
  })()`);
  const directClick = async target => {
    const hit = await until(() => hitTarget(target), `visible without scrolling: ${target}`);
    await cdp('Input.dispatchMouseEvent',{type:'mousePressed',...hit,button:'left',buttons:1,clickCount:1});
    await cdp('Input.dispatchMouseEvent',{type:'mouseReleased',...hit,button:'left',buttons:0,clickCount:1});
  };
  const captureViewport = async name => {
    const dir = process.env.OWLREC_REVIEW_SCREENSHOTS;
    if (!dir) return;
    await mkdir(dir, {recursive:true});
    const {data} = await cdp('Page.captureScreenshot',{format:'png'});
    await writeFile(join(dir,name+'.png'),Buffer.from(data,'base64'));
  };
  const trimStartHandle = `document.querySelector('[data-owl-tip="Drag to set trim start"]')`;
  const editGeometry = () => js(`(() => {
    const a=${trimStartHandle}, rail=a.parentElement, ruler=rail.nextElementSibling;
    const wrap=rail.closest('.tft-review-timeline-tools');
    const photo=document.querySelector('[data-testid=clip-video-player]').getBoundingClientRect();
    const el=document.querySelector('[data-testid=tft-playback-clip-info]');
    const hit=(x,y)=>a.contains(document.elementFromPoint(x,y));
    const ar=a.getBoundingClientRect();
    return {
      player:photo.top, playerBottom:photo.bottom, width:photo.width, height:photo.height, viewport:innerHeight,
      editBottom:wrap.getBoundingClientRect().bottom, rulerBottom:ruler.getBoundingClientRect().bottom,
      metadataTop:el.getBoundingClientRect().top,
      gripTop:hit(ar.left+ar.width/2,ar.top+3), gripBottom:hit(ar.left+ar.width/2,ar.bottom-3),
      scroll:document.querySelector('[data-testid=tft-review-player-tools]').scrollTop,
      railWidth:rail.getBoundingClientRect().width, start: a.style.left,
    };
  })()`);
  const { verifyShopRescan, verifyShopOdds, verifyShopWaves } = await import('./tft-shop-rescan.browser-case.mjs');
  await verifyShopRescan({ cdp, js, until, button, fixture, resize });
  await verifyShopOdds({ cdp, js, until, button, fixture, resize });
  await verifyShopWaves({ cdp, js, until, button, fixture, resize });
  await resize(690,620);
  await load('ready');
  assert.equal(await js(`!!(${resizeButton})`), false, 'the old zoom shortcut is absent');

  await resize(835,355,1.5);
  await load('ready');
  await button('Trim Clip');
  await until(() => js(`!!(${trimStartHandle})`), 'real trim layout after entering editing');
  await delay(80);
  const shortEdit = await editGeometry();
  assert.ok(shortEdit.gripTop && shortEdit.gripBottom && shortEdit.rulerBottom <= shortEdit.editBottom &&
    shortEdit.rulerBottom <= shortEdit.metadataTop && shortEdit.rulerBottom <= shortEdit.viewport,
    JSON.stringify(shortEdit));
  const shortGrip = await hitTarget(trimStartHandle);
  assert.ok(shortGrip, 'start of the trim is draggable without a compensating scroll');
  const nextGrip = {...shortGrip,x:shortGrip.x+shortEdit.railWidth*.14};
  await cdp('Input.dispatchMouseEvent',{type:'mousePressed',...shortGrip,button:'left',buttons:1,clickCount:1});
  await cdp('Input.dispatchMouseEvent',{type:'mouseMoved',...nextGrip,buttons:1});
  await cdp('Input.dispatchMouseEvent',{type:'mouseReleased',...nextGrip,button:'left',buttons:0,clickCount:1});
  const edited = await editGeometry();
  assert.match(edited.start,/^1\d(?:\.\d+)?%$/,'a physical drag changes the short-window selection');
  await js(`window.__trimMedia=document.querySelector('video'); true`);
  assert.equal(await js(`!!(${resizeButton})`), false, 'zoom is also removed from trim mode');
  assert.equal(await js(`document.querySelector('video') === window.__trimMedia`),true);
  assert.ok(await hitTarget(`[...document.querySelectorAll('button')].find(b=>b.textContent.trim()==='Save Trim')`));
  await captureViewport('tft-trim-short');

  await resize(835, 355, 1.5);
  await load('ready');
  await until(() => js(`document.body.innerText.includes('93%') && !!(${side})`), 'real busy Review panel');
  const initial = await frame(130);
  await button('Trim Clip');
  await js(`${tools}.scrollTop=10000; ${side}.scrollTop=10000; true`);
  let measured = await frame(85);
  assert.ok(measured.toolsScroll > 0 && measured.reviewScroll > 90, JSON.stringify(measured));
  assert.equal(measured.top, initial.top);
  await js(`window.dispatchEvent(new CustomEvent('fixture:analysisProgress',{detail:96})); true`);
  await until(() => js(`document.body.innerText.includes('96%')`), 'rerendered progress');
  const progress = await frame(85);
  assert.equal(progress.top, initial.top);
  assert.ok(progress.reviewScroll > 90);
  await js(`window.dispatchEvent(new CustomEvent('fixture:analysisReady')); true`);
  await delay(350);
  await frame(85);

  await resize(1418, 710, 1.25);
  await delay(160);
  await frame(320);
  await resize(835, 355, 1.5);
  await delay(160);
  await frame(85);
  await button('Back');
  await button('Open fixture clip');
  await until(() => js(ready), 'reopened video');
  assert.equal((await frame(130)).reviewScroll, 0);
  await js(`${tools}.scrollTop=0; true`);
  const firstDense = "document.querySelector('[data-event-jump=dense-1]')";
  await until(() => js(`!!(${firstDense})`), 'individual dense event rendered');
  await js(`(${firstDense}).scrollIntoView({block:'nearest', inline:'nearest'}); true`);
  await until(() => js(`(() => { const b=${firstDense}; if (!b) return false; const r=b.getBoundingClientRect();
    return b.contains(document.elementFromPoint(r.left+r.width/2,r.top+r.height/2)); })()`), 'direct dense event inside the tools scrollport');
  await js(`(${firstDense}).click(); true`);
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
  const jumpToPanel = view => `document.querySelector('.tft-review-timeline-tools nav button[aria-controls$="-panel-${view}"]')`;
  const collapseInspector = `document.querySelector('button[aria-label="Collapse the side tools"]')`;
  const selectedPanelVisible = view => js(`(() => {
    const pane=${side}, p=(${view === 'review' ? reviewWorkspace : exportWorkspace});
    const r=p.getBoundingClientRect(), s=pane.getBoundingClientRect();
    const bar=(${tabs}).getBoundingClientRect();
    const t=(${tabs}).${view === 'review' ? 'firstElementChild' : 'lastElementChild'};
    const hit=document.elementFromPoint(r.left+Math.min(30,r.width/2),Math.max(bar.bottom,r.top)+12);
    return !p.hidden && !!hit && p.contains(hit) && t.getAttribute('aria-selected')==='true' &&
      document.activeElement===t && pane.scrollTop===0 && s.bottom<=innerHeight+1 &&
      document.querySelector('video') === window.__panelMedia;
  })()`);
  await resize(690,620);
  await load('ready');
  await until(() => js(`!!(${reviewWorkspace})?.querySelector('.review-rounds-card')`), 'real clip has a Review workspace');
  const sidebarHeight = (await read()).sideHeight;
  await js(`window.__panelMedia=document.querySelector('video'); (${side}).scrollTop=10000; true`);
  assert.equal(await js(`!!(${jumpToPanel('review')})`), false, 'there is no duplicate Review shortcut');
  await directClick(jumpToPanel('export'));
  await until(() => selectedPanelVisible('export'), 'the remaining Export shortcut opens and focuses the panel');
  const revealedHeight = (await read()).sideHeight;
  assert.ok(revealedHeight >= sidebarHeight + 40, 'the narrow inspector gains space when requested');
  await captureViewport('tft-review-revealed-narrow');
  await directClick(collapseInspector);
  await until(async () => (await read()).sideHeight === sidebarHeight, 'collapse restores previous playback layout');
  assert.ok(await js(`document.activeElement === ${jumpToPanel('export')}`));
  await resize(1420,780);
  await directClick(`(${tabs}).firstElementChild`);
  await js(`(${side}).scrollTop=0; true`);
  await until(() => selectedPanelVisible('review'), 'the right-side Review tab still switches its panel without reloading');
  assert.equal(await hitTarget(collapseInspector),null,'the wide right pane does not show a redundant collapse affordance');
  console.log('PASS: the extra zoom and Review shortcuts are gone; side tabs, Export and short-window trim still work.');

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
  assert.equal(await js(`!!(${tabs}) || (${exportWorkspace}).hidden || !!(${clipInfo}) || !!(${jumpToPanel('review')})`), false);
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
  const sought = async (time, label, tolerance = .035) => {
    const readState = () => js(`(() => { const v=document.querySelector('video'); return {
      time:v.currentTime,seeking:v.seeking,paused:v.paused,focus:document.activeElement.outerHTML.slice(0,180),
    }; })()`);
    try {
      await until(async () => { const state=await readState(); return !state.seeking && state.paused && Math.abs(state.time-time)<tolerance; }, label);
    } catch(error) { throw new Error(`${error.message}: ${JSON.stringify(await readState())}`,{cause:error}); }
  };
  const seekStage = selector('data-event-jump','stage-three');
  const shelf = query('tft-replay-event-lane');
  const allButtons = `[...(${shelf}).querySelectorAll('[data-event-jump]')]`;
  const tooltip = `document.querySelector('.tft-event-tooltip[role="tooltip"]')`;
  const eventLabel = `b => [b.getAttribute('aria-label'), b.getAttribute('aria-description') ??
    document.getElementById(b.getAttribute('aria-describedby'))?.getAttribute('aria-label')].join(' · ')`;
  const iconGeometry = scroll => js(`(() => {
    const lane=${shelf}, rail=lane.querySelector('[role=group]'), box=lane.closest('section').getBoundingClientRect();
    const viewport=lane.closest('[data-testid=tft-shared-timeline]'), r=viewport.getBoundingClientRect(), buttons=${allButtons}, boxes=buttons.map(el=>el.getBoundingClientRect());
    return lane.dataset.layout===${JSON.stringify(scroll ? 'scroll' : 'positioned')} &&
      (${scroll} ? lane.closest('section').scrollWidth > lane.closest('section').clientWidth + 1 : lane.closest('section').scrollWidth <= lane.closest('section').clientWidth + 1) &&
      r.left>=box.left-1 && r.right<=box.right+1 &&
      boxes.every((b,i)=>(${scroll} || b.left>=box.left-1 && b.right<=box.right+1) &&
        b.width>=18 && b.height>=20 && boxes.slice(0,i).every(a=>a.right<=b.left+1 || a.bottom<=b.top+1 || b.bottom<=a.top+1)) &&
      buttons.every(b=>!b.title && (b.dataset.eventKind==='stage'
        ? (() => {
            const pill = b.firstElementChild, digits = pill.firstElementChild;
            if (!/^[1-8]-[1-7]$/.test(digits.textContent.trim())) return false;
            const range = document.createRange(); range.selectNodeContents(digits);
            const bounds = pill.getBoundingClientRect();
            const text = range.getBoundingClientRect();
            const icon = pill.querySelector('svg')?.getBoundingClientRect();
            const mode = pill.querySelector('.tft-event-rail__round-mode');
            const badge = mode?.getBoundingClientRect();
            return bounds.width === b.getBoundingClientRect().width && range.getClientRects().length === 1 &&
              text.left >= bounds.left && text.right <= bounds.right &&
              (!icon || (icon.width >= 7 && icon.left >= text.right && icon.right <= bounds.right)) &&
              (b.dataset.roundKind === 'pve' ? mode?.textContent === 'PvE' && badge.top >= text.bottom - 1 &&
                badge.bottom <= bounds.bottom + 1 && badge.left >= bounds.left && badge.right <= bounds.right : !mode);
          })()
        : !!b.querySelector('svg') && b.firstElementChild.getBoundingClientRect().width===16));
  })()`);
  const hoverId = async id => {
    const target = selector('data-event-jump', id);
    const {x,y} = await until(async () => { const p=await point(target); return p?.hits && p; }, 'hovered icon hit');
    await cdp('Input.dispatchMouseEvent', {type:'mouseMoved',x,y});
    await until(() => js(`(${target}).getAttribute('aria-describedby') === (${tooltip})?.id &&
      getComputedStyle(${tooltip}).visibility==='visible'`), 'hover shows the matching accessible event tooltip');
  };
  const seekId = async id => {
    const direct = selector('data-event-jump',id);
    await js(`(${direct}).scrollIntoView({block:'nearest', inline:'nearest'}); true`);
    await pointer(direct);
  };
  const noPickers = () => js("!document.querySelector('[data-event-cluster],[data-event-choice],[data-testid=tft-replay-event-details]')");
  const jumpPath = `${fixture}?plugin=ready&progress=ready&language=en&timeline=jump&exportProof`;
  const scrubber = query('tft-replay-scrubber');
  const scrubGeometry = async () => {
    await until(async () => (await point(scrubber))?.hits,'the new scrubber is a distinct visible target');
    return js(`(() => {
      const r=${scrubber}.getBoundingClientRect(), icons=(${shelf}).querySelector('[role=group]').getBoundingClientRect();
      return { left:r.left,width:r.width,y:r.top+r.height/2,height:r.height,iconsTop:icons.top,bottom:r.bottom };
    })()`);
  };
  const mouseDown = p => cdp('Input.dispatchMouseEvent',{type:'mousePressed',...p,button:'left',buttons:1,clickCount:1});
  const mouseMove = p => cdp('Input.dispatchMouseEvent',{type:'mouseMoved',...p,button:'left',buttons:1});
  const mouseUp = p => cdp('Input.dispatchMouseEvent',{type:'mouseReleased',...p,button:'left',buttons:0,clickCount:1});
  const scrubPoint = (rect, fraction) => ({x:rect.left+rect.width*fraction,y:rect.y});
  for (const [width,height] of [[1420,780],[510,660]]) {
    await resize(width,height);
    await cdp('Page.navigate', {url:jumpPath});
    await until(() => js(`location.href===${JSON.stringify(jumpPath)} && ${ready} && !!(${seekStage})`), 'new decoded replay and direct stage');
    assert.match(await js(`(${eventLabel})(${seekStage})`), /Video 00:10 · Match 02:30 · Source file 00:12$/);
    assert.equal(await noPickers(), true);
    await until(() => iconGeometry(false), 'all ordinary markers keep visible, non-overlapping icons');
    const line = `(${scrubber}).parentElement.querySelector('.tft-compact-scrub__playhead')`;
    const lineGeometry = () => js(`(() => {
      const line=${line}, r=line.getBoundingClientRect(), style=getComputedStyle(line);
      return { x:r.left+r.width/2, y:r.top+r.height/2, width:r.width, height:r.height,
        pointerEvents:style.pointerEvents, guide:getComputedStyle(line,'::after').height };
    })()`);
    const originalLine = await lineGeometry();
    assert.ok(originalLine.width <= 3 && originalLine.height >= 32 && originalLine.guide === 'auto',
      'the vertical playhead extends from the ruler through the icon row');
    assert.equal(originalLine.pointerEvents,'none','the playhead guide does not eat event clicks');
    if (width === 1420) {
      const rect = await scrubGeometry();
      const at = seconds => scrubPoint(rect,seconds/15);
      assert.ok(rect.height >= 18 && rect.height <= 24 && rect.bottom <= rect.iconsTop,
        'compact scrub hit area does not overlap any direct event button');
      assert.deepEqual(await js(`[${scrubber}.getAttribute('aria-label'),${scrubber}.getAttribute('aria-valuetext')]`),
        ['Video Timeline','00:00 / 00:15']);
      await js(`window.fixtureScrubFrames=[]; document.querySelector('video').addEventListener('seeking', e =>
        window.fixtureScrubFrames.push(e.currentTarget.currentTime)); true`);
      await mouseDown(at(3.2));
      await sought(3.2,'mouse down starts a seek before passing the cut',.08);
      await mouseUp(at(3.2));
      await until(async () => Math.abs((await lineGeometry()).x-at(3.2).x)<1.5,
        'visible playhead tracks the actual replay position');
      const grip = await lineGeometry();
      assert.equal(await js(`(${scrubber}).parentElement.contains(document.elementFromPoint(${grip.x},${grip.y}))`),true,
        'the visible upright line is in the slider hit area');
      await mouseDown({x:grip.x,y:grip.y});
      await mouseMove(at(4.6));
      await sought(4.6,'mouse moves still update the paused preview in the first slice',.08);
      await mouseMove(at(5.4));
      await sought(7.4,'continuous dragging crosses to the next included physical frame',.08);
      await mouseMove(at(9.1));
      await sought(11.1,'dragging from the icon band previews another position without release',.08);
      await mouseUp({x:rect.left+rect.width+90,y:rect.y+40});
      await sought(16.999,'pointer capture clamps the release outside to the last playable frame');
      assert.ok(await js(`document.querySelector('video').currentTime < 17 &&
        window.fixtureScrubFrames.length >= 5 &&
        window.fixtureScrubFrames.every(s => s>=0 && (s<5 || (s>=7 && s<17)))`),
        'no scrub request lands in the omitted source gap or tail');
      assert.equal(await js(`${scrubber}.getAttribute('aria-valuetext')`),'00:15 / 00:15');
      assert.equal(await js(`document.activeElement === ${scrubber}`),true);
      await key('Home','Home',36);
      await sought(0,'Home selects the first playable position');
      for (let i=0; i<5; i++) {
        await key('ArrowRight','ArrowRight',39);
        await sought(i===4 ? 7 : i+1, 'one-second keyboard steps follow the compressed reel');
      }
      await key('End','End',35);
      await sought(16.999,'End stays inside the kept footage');

      const grab = await until(() => hitTarget(`(${seekStage})`), 'a real icon can start a drag');
      await mouseDown(grab);
      await sought(16.999, 'pressing an icon waits to distinguish a click from a drag');
      await mouseMove(at(7));
      await sought(9, 'dragging a real event icon seeks continuously');
      await mouseUp(at(7));
      await sought(9, 'releasing the icon drag does not re-seek its original marker');
      await mouseDown(at(2));
      await sought(2, 'mouse starts another gesture after keyboard use',.08);
      await js("window.dispatchEvent(new Event('blur')); true");
      await mouseMove(at(8)); await mouseUp(at(8));
      await sought(2,'losing focus clears capture and ignores the stale release',.08);
      await pointer(scrubber);
      await sought(9.5,'an ordinary track click works after cancellation',.08);

      await seekId('stage-two');
      await sought(2,'known source time before starting playback');
      await js("(async () => { const v=document.querySelector('video'); v.muted=true; await v.play(); return true; })()");
      await until(() => js(`!document.querySelector('video').paused && Number(${scrubber}.getAttribute('aria-valuenow'))>2.05`),
        'scrubber playhead follows real video playback');
      const playingRect = await scrubGeometry();
      const startDrag = scrubPoint(playingRect,3/15);
      assert.equal(await js(`${scrubber}.contains(document.elementFromPoint(${startDrag.x},${startDrag.y}))`),true,
        'the previous icon tooltip cannot cover the ruler hit area');
      await mouseDown(startDrag);
      await sought(3,'a drag pauses a video that was playing',.08);
      await mouseUp(scrubPoint(playingRect,7/15));
      await until(() => js(`!document.querySelector('video').paused && document.querySelector('video').currentTime >= 8.92`),
        'release resumes only the previously playing video from its new position');
      await js("document.querySelector('video').pause(); true");
    } else {
      const rect = await scrubGeometry();
      const from = scrubPoint(rect,.22), to = scrubPoint(rect,.62);
      await cdp('Emulation.setTouchEmulationEnabled',{enabled:true,maxTouchPoints:1});
      await cdp('Input.dispatchTouchEvent',{type:'touchStart', touchPoints:[from]});
      await sought(0,'touch down alone cannot seek while intent is unknown');
      await cdp('Input.dispatchTouchEvent',{type:'touchMove', touchPoints:[to]});
      await sought(11.3,'horizontal touch drag updates the compressed preview',.12);
      await cdp('Input.dispatchTouchEvent',{type:'touchEnd', touchPoints:[]});
      await sought(11.3,'touch release keeps a paused video paused',.12);
      await cdp('Input.dispatchTouchEvent',{type:'touchStart', touchPoints:[from]});
      await cdp('Input.dispatchTouchEvent',{type:'touchEnd', touchPoints:[]});
      await sought(3.3,'touch tap still seeks directly on the ruler',.12);
      await cdp('Emulation.setTouchEmulationEnabled',{enabled:false});
    }
    await hoverId('near-stage-two');
    assert.match(await js(`(${tooltip}).innerText`), /Stage 1-4.*Video 00:01\.9/s);
    const tipPoint = await js(`(() => {
      const r=(${tooltip}).getBoundingClientRect();
      return {x:r.left+r.width/2,y:r.top+r.height/2,
        fits:r.left>=7 && r.right<=innerWidth-7 && r.top>=7 && r.bottom<=innerHeight-7};
    })()`);
    assert.equal(tipPoint.fits, true, 'tooltip stays inside the viewport beside the left edge');
    await cdp('Input.dispatchMouseEvent',{type:'mouseMoved',x:tipPoint.x,y:tipPoint.y});
    await delay(160);
    assert.ok(await js(`!!(${tooltip})`), 'a pointer can cross into the tooltip to read it');
    await key('Escape','Escape',27);
    await until(() => js(`!(${tooltip})`), 'Escape dismisses the hovered tooltip without requiring focus');
    await seekId('stage-three');
    await sought(12, 'direct stage click at file 12, not compressed 10');
    await js(`(${selector('data-event-jump','stage-two')}).focus(); true`);
    await key('Enter','Enter',13);
    await sought(2,'Enter selects direct stage 2-1');
    await js(`(${seekStage}).focus(); true`);
    await key(' ','Space',32);
    await sought(12,'Space seeks the stage without toggling playback');
    await key('ArrowRight','ArrowRight',39);
    assert.equal(await js('document.activeElement.dataset.eventJump'), 'same-frame', 'exactly simultaneous events have independent focus targets');
    await key('ArrowRight','ArrowRight',39);
    assert.equal(await js('document.activeElement.dataset.eventJump'), 'near-stage-three');
    await sought(12,'moving focus to a nearby event does not scrub the video');
    await until(() => js(`document.activeElement.getAttribute('aria-describedby') === (${tooltip})?.id &&
      getComputedStyle(${tooltip}).visibility==='visible'`), 'keyboard focus shows the same tooltip');
    assert.match(await js(`(${eventLabel})(document.activeElement)`), /Video 00:10\.2 · Match 02:30\.2 · Source file 00:12\.2$/);
    await key('Escape','Escape',27);
    await until(() => js(`!(${tooltip}) && document.activeElement.dataset.eventJump==='near-stage-three'`),
      'Escape dismisses the tooltip while leaving focus and the one-key seek available');
    await key('Enter','Enter',13);
    await sought(12.2,'the augment at the neighboring marker uses its own source frame');
    await key('End','End',35);
    assert.equal(await js('document.activeElement.dataset.eventJump'), 'last-augment', 'keyboard reaches overflow without a chooser');
    const markerIds = await js(`${allButtons}.map(b=>b.dataset.eventJump)`);
    assert.deepEqual(markerIds, ['near-stage-two','stage-two','valid-start-of-slice','stage-three','same-frame',
      'near-stage-three','offset-only','last-bookmark','last-augment'], 'all and only playable events stay directly selectable in order');
    await seekId('valid-start-of-slice');
    await sought(7,'exact opening of second chapter maps across physical and match gaps');
    await seekId('offset-only');
    await sought(13.2,'legacy event with no match timestamp uses verified file offset');
    await seekId('last-augment');
    await sought(16.95,'last selectable event still seeks within the final source slice');
    if (width===510) {
      const tapTarget = selector('data-event-jump','same-frame');
      await cdp('Emulation.setTouchEmulationEnabled',{enabled:true,maxTouchPoints:1});
      await js(`(${tapTarget}).scrollIntoView({block:'nearest', inline:'nearest'}); true`);
      const {x,y}=await until(async () => { const p=await point(tapTarget); return p?.hits && p; },'independent simultaneous marker can be tapped');
      await cdp('Input.dispatchTouchEvent',{type:'touchStart', touchPoints:[{x,y}]});
      await cdp('Input.dispatchTouchEvent',{type:'touchEnd', touchPoints:[]});
      await sought(12,'single touch selects the bookmark on the same source frame as the stage, with no chooser');
      await cdp('Emulation.setTouchEmulationEnabled',{enabled:false});
    }
    if (width===1420) {
      await button('Trim Clip');
      const trimHandle = "document.querySelector('[data-owl-tip=\"Drag to set trim start\"]')";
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
  // A tall window has room for the complete dense rail and facts. Verify
  // actual clipping, not merely that the inner scrollbar was styled away.
  for (const [width, height] of [[1420, 930], [850, 1040]]) {
    await resize(width, height);
    const tallDense = jumpPath + '&timelineOverflow';
    await cdp('Page.navigate', {url:tallDense});
    await until(() => js(`location.href===${JSON.stringify(tallDense)} && ${ready} && !!(${seekStage})`),
      'tall replay with dense event stacks');
    await until(() => js(`(() => {
      const pane=${tools}, timeline=pane.querySelector('.tft-review-timeline-tools');
      const events=(${shelf}).getBoundingClientRect(), progress=(${scrubber}).getBoundingClientRect();
      const visible=pane.getBoundingClientRect(), facts=(${clipInfo}).getBoundingClientRect();
      return Number((${shelf}).dataset.rows)>=3 && timeline.scrollTop===0 &&
        pane.scrollTop===0 && pane.scrollHeight<=pane.clientHeight+1 &&
        progress.top >= visible.top-1 && events.bottom <= visible.bottom+1 &&
        facts.top >= events.bottom && facts.bottom <= visible.bottom+1;
    })()`), 'the ruler, every stacked icon row and the clip facts fit without vertical scrolling');
    await captureViewport('tft-dense-no-scroll-' + width);
  }
  // A short viewport gives the real playback tools room to scroll vertically.
  // Trusted Chromium wheel input exercises native scroll chaining.
  await resize(510, 305);
  const overflow = `${jumpPath}&timelineOverflow`;
  await cdp('Page.navigate',{url:overflow});
  await until(() => js(`location.href===${JSON.stringify(overflow)} && ${ready} && !!(${seekStage})`), 'narrow dense recording');
  await until(() => iconGeometry(false), 'all dense events are readable without horizontal scrolling');
  assert.equal(await js(`${allButtons}.length`), 51);
  const rail = query('tft-shared-timeline');
  const scrollState = () => js(`(() => { const r=${rail}.closest('section'), p=${tools}; return {
    left:r.scrollLeft, right:Math.max(0,r.scrollWidth-r.clientWidth-1), top:p.scrollTop, bottom:p.scrollHeight-p.clientHeight,
  }; })()`);
  const resetScroll = (_left, top = 0) => js(`${tools}.scrollTop=${top}; true`);
  const watchWheel = () => js(`window.addEventListener('wheel', e => {
    window.fixtureWheel = { prevented:e.defaultPrevented, trusted:e.isTrusted };
  }, {passive:true}); true`);
  const wheel = async (deltaX, deltaY) => {
    const p = await until(() => js(`(() => { const r=${rail}, a=r.getBoundingClientRect(), b=${tools}.getBoundingClientRect();
      const x=a.left+14, y=(Math.max(a.top,b.top)+Math.min(a.top+28,b.bottom))/2;
      return r.contains(document.elementFromPoint(x,y)) && {x,y};
    })()`), 'wheel points at the timeline inside the tools viewport');
    await js('delete window.fixtureWheel; true');
    await cdp('Input.dispatchMouseEvent', {type:'mouseWheel',...p,deltaX,deltaY});
    const result = await until(() => js('window.fixtureWheel'), 'trusted browser wheel reached the fixture');
    assert.equal(result.trusted,true);
    return result.prevented;
  };
  await seekId('dense-bookmark-41');
  await sought(11.55, 'a dense icon can be clicked directly without scrolling');
  const denseButton = selector('data-event-jump','dense-bookmark-41');
  await until(() => js(`(${denseButton}).getAttribute('aria-current')==='time'`), 'clicked dense event remains marked after seek');
  const aligned = () => js(`(() => {
    const ir=(${denseButton}).firstElementChild.getBoundingClientRect();
    const track=(${scrubber}).querySelector('.tft-compact-scrub__track'), tr=track.getBoundingClientRect();
    const tick=track.querySelector('[data-active-event-tick=true]'), t=tick.getBoundingClientRect();
    const p=(${scrubber}).parentElement.querySelector('.tft-compact-scrub__playhead').getBoundingClientRect();
    const main=document.querySelector('[data-testid=tft-video-seek]');
    return { iconX:ir.left+ir.width/2, playheadX:p.left+p.width/2,
      tickX:t.left+t.width/2, expectedX:tr.left+tr.width*(9.55/15),
      mainTime:main.valueAsNumber, selected: document.querySelectorAll('[data-near-playhead=true]').length };
  })()`);
  const alignment=await aligned();
  assert.ok(Math.abs(alignment.iconX-alignment.playheadX)<1 && Math.abs(alignment.tickX-alignment.expectedX)<1 &&
    Math.abs(alignment.iconX-alignment.tickX)<1, 'icon, compact playhead and true timestamp stay on one vertical line');
  assert.equal(alignment.selected,1);
  assert.ok(Math.abs(alignment.mainTime-9.55)<.01,'the main player also reports the same compressed video time');
  await watchWheel();
  await resetScroll(0);
  assert.equal(await wheel(0,80),false,'dense markers do not capture the wheel');
  await until(async () => (await scrollState()).top > 0,'wheel scrolls the tools normally');
  assert.deepEqual([(await scrollState()).left,(await scrollState()).right],[0,0]);
  await sought(11.55,'wheel does not move or seek the event timeline');
  await js(`(${denseButton}).focus(); true`);
  await key('End','End',35);
  assert.equal(await js('document.activeElement.dataset.eventJump'), 'last-augment');
  await key('Enter','Enter',13);
  await sought(16.95, 'keyboard also reaches and seeks the final dense icon');
  const fitting = jumpPath.replace('timeline=jump', 'timeline=sparse');
  await cdp('Page.navigate',{url:fitting});
  await until(() => js(`location.href===${JSON.stringify(fitting)} && ${ready} && (${shelf})?.dataset.layout==='positioned'`),
    'the same short viewport with ordinary, non-overflowing events');
  await until(() => iconGeometry(false), 'no horizontal overflow in the ordinary rail');
  await watchWheel();
  await resetScroll(0);
  assert.equal(await wheel(0,80),false,'a rail that fits does not capture the vertical wheel');
  await until(async () => (await scrollState()).top > 0, 'native vertical scroll over a non-overflowing rail');
  assert.equal((await scrollState()).left,0);
  await sought(0,'vertical scrolling a fitting rail never seeks');
  await resetScroll(0);
  const shortScrub = await scrubGeometry();
  const swipe = scrubPoint(shortScrub,.5);
  await cdp('Emulation.setTouchEmulationEnabled',{enabled:true,maxTouchPoints:1});
  await cdp('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[swipe]});
  for (const distance of [18,38,65]) await cdp('Input.dispatchTouchEvent',
    {type:'touchMove',touchPoints:[{x:swipe.x,y:swipe.y-distance}]});
  await cdp('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[]});
  await cdp('Emulation.setTouchEmulationEnabled',{enabled:false});
  await until(async () => (await scrollState()).top > 0,'vertical touch motion over the slider still scrolls the tools');
  await sought(0,'a touch swipe that scrolls the viewport never seeks');
  console.log('PASS: 51 icons retain their shapes on the shared timeline without a horizontal scrollbar; the wheel scrolls normally.');
  await cdp('Page.navigate',{url:`${jumpPath}&fileMissing=true`});
  await until(() => js(`location.search.includes('fileMissing=true') && !!(${seekStage})`),'missing media still lists markers');
  assert.ok(await js(`${allButtons}.every(b=>b.disabled)`));
  assert.deepEqual(await js(`[${scrubber}.getAttribute('aria-disabled'),${scrubber}.tabIndex]`),['true',-1]);
  assert.equal(await noPickers(),true);
  await cdp('Page.navigate',{url:`${jumpPath}&game=generic`});
  await until(() => js(`location.search.includes('game=generic') && ${ready}`),'ordinary generic clip');
  assert.equal(await js(`!!(${replayTimeline}) || !!document.querySelector('[data-event-jump],[data-event-cluster]')`),false);
  await pointer("document.querySelector('button[aria-label=\"Ordinary bookmark\"]')");
  await sought(3,'generic event timeline seeks exactly as before');
  const trimActions = query('trim-discord-actions');
  assert.equal(await js('!!(' + trimActions + ')'), false, 'trim commands stay hidden during normal playback');
  await resize(1420, 930);
  await button('Trim Clip');
  await until(() => js('!!(' + trimActions + ')'), 'both trim quick exports are visible in trim mode');
  await until(() => js('(() => { const h=(' + query('clip-shortcut-hints') + ').getBoundingClientRect(); const a=(' +
    trimActions + ').getBoundingClientRect(); return a.left>=h.right && h.top<a.bottom && a.top<h.bottom; })()'),
    'shortcut hints and Discord actions share one row, with actions to the right');
  assert.deepEqual(await js('[...(' + trimActions + ').querySelectorAll("button")].map(b=>getComputedStyle(b).backgroundColor)'),
    ['rgb(130, 219, 247)', 'rgb(179, 154, 248)']);
  const genericTrimHandle = 'document.querySelector(' + JSON.stringify('[data-owl-tip="Drag to set trim start"]') + ')';
  const trimEdge = await until(async () => { const p = await point(genericTrimHandle); return p?.hits && p; }, 'usable generic trim handle');
  const {x: trimX,y: trimY}=trimEdge;
  await cdp('Input.dispatchMouseEvent',{type:'mousePressed',x:trimX,y:trimY,button:'left',buttons:1,clickCount:1});
  await cdp('Input.dispatchMouseEvent',{type:'mouseMoved',x:trimX+50,y:trimY,buttons:1});
  await cdp('Input.dispatchMouseEvent',{type:'mouseReleased',x:trimX+50,y:trimY,button:'left',buttons:0,clickCount:1});
  const captureTrimRequests = 'JSON.parse(document.documentElement.dataset.exportCalls ?? "[]")';
  const beforeTrimRequests = await js(captureTrimRequests + '.length');
  for (const mb of [10,25]) {
    await button('Discord '+mb+' MB', '('+trimActions+')');
  }
  await button('Save Trim');
  await until(() => js(captureTrimRequests + '.length >= ' + (beforeTrimRequests+3)), 'two compressions and uncompressed trim save');
  const trimRequests = (await js(captureTrimRequests)).slice(beforeTrimRequests);
  assert.deepEqual(trimRequests.map(c=>[c.method,c.args.targetSizeMb??null,!!c.args.clipboardOnly]), [
    ['clips:exportSelection',10,false], ['clips:exportSelection',25,false], ['clips:exportSelection',null,false],
  ]);
  assert.ok(trimRequests[0].args.ranges[0].startSeconds>0,'compression uses the edited start, not the whole source');
  assert.deepEqual(trimRequests[0].args.ranges,trimRequests[1].args.ranges);
  assert.deepEqual(trimRequests[0].args.ranges,trimRequests[2].args.ranges);
  console.log('PASS: generic trim action placement/colors and both limits use the identical edited range as Save Trim.');

  await resize(1418,710);
  const sparse = jumpPath.replace('timeline=jump', 'timeline=sparse');
  await cdp('Page.navigate',{url:sparse});
  await until(() => js(`location.href===${JSON.stringify(sparse)} && ${ready} && (${shelf})?.dataset.layout==='positioned'`),
    'sparse buttons keep true timeline positions');
  assert.ok(await js(`(() => { const rail=(${shelf}).querySelector('[role=group]').getBoundingClientRect();
    const b=(${seekStage}).getBoundingClientRect(), actual=(b.left+b.width/2-rail.left)/rail.width;
    return Math.abs(actual-10/17)<.01; })()`), 'sparse marker is aligned to its compressed video time');
  const empty = sparse.replace('timeline=sparse','timeline=empty');
  await cdp('Page.navigate',{url:empty});
  await until(() => js(`location.href===${JSON.stringify(empty)} && ${ready} && !!(${replayTimeline})`), 'empty TFT recording still has its playback controls');
  assert.equal(await js(`!(${shelf})`),true,'no saved events means no fabricated milestone controls');
  await pointer(scrubber);
  await sought(8.5,'a recording with zero event markers still has a working continuous scrubber',.08);
  console.log('PASS: the independent compact ruler drags/clicks/taps through kept footage, preserves playback state, handles keyboard and lost focus, and lets vertical touch scroll through.');
  console.log('PASS: compact icons, bounded hover/focus tooltips, individual pointer/touch/keyboard seeks, stacked dense icons, gap rejection, unavailable media, trim and ordinary playback.');

  await resize(1020,710);
  for (const [language, timelineLabels, cardLabels] of [
    ['en', ['Double','Triple','Quadra','Penta','Hexa'], ['Hexa','Penta','Quadra ×2','Triple','Double ×2']],
    ['zh-TW', ['雙殺','三殺','四殺','五殺','六殺'], ['六殺','五殺','四殺 ×2','三殺','雙殺 ×2']],
    ['zh-CN', ['双杀','三杀','四杀','五杀','六杀'], ['六杀','五杀','四杀 ×2','三杀','双杀 ×2']],
  ]) {
    await resize(1420, 930);
    const labelSelector = '[data-testid="league-timeline-multikill"]';
    const labels = 'Array.from(document.querySelectorAll(' + JSON.stringify(labelSelector) + '))';
    const leaguePath = fixture + '?game=lol&leagueProof&language=' + language;
    await cdp('Page.navigate', {url:leaguePath});
    await until(() => js('location.href===' + JSON.stringify(leaguePath) + ' && ' + ready + ' && ' + labels + '.length===5 && ' + labels + '.every(b=>b.style.width)'), 'League timeline uses five multikill labels');
    assert.deepEqual(await js(labels + '.map(b=>b.textContent.trim())'), timelineLabels);
    const tlRects = await js(labels + '.map(b=>{const r=b.getBoundingClientRect();return [r.left,r.right,r.top,r.bottom,getComputedStyle(b).borderTopWidth]})');
    assert.ok(tlRects.every((a,i)=>a[4]==='1px' && tlRects.every((b,j)=>i===j || a[1]<=b[0] || b[1]<=a[0] || a[3]<=b[2] || b[3]<=a[2])), 'Gold-bordered timeline labels never overlap: ' + JSON.stringify(tlRects));
    const leftmost = 'document.querySelector(' + JSON.stringify(labelSelector) + ')';
    await pointer(leftmost);
    await sought(1,'League multikill still seeks to its actual source time',.08);

    const cardPath = fixture.replace('tft-review-fixture.html','tft-library-fixture.html') + '?leagueProof&language=' + language;
    const cardSelector = '[data-testid="league-library-multikill"]';
    const card = 'Array.from(document.querySelectorAll(' + JSON.stringify(cardSelector) + '))';
    await cdp('Page.navigate', {url:cardPath});
    await until(() => js('location.href===' + JSON.stringify(cardPath) + ' && ' + card + '.length===5'), 'League library groups each multi once');
    assert.deepEqual(await js(card + '.map(b=>b.textContent.trim())'), cardLabels);
    const cardRects = await js(card + '.map(b=>{const r=b.getBoundingClientRect();return [r.left,r.right,r.top,r.bottom,b.scrollWidth,b.clientWidth]})');
    assert.ok(cardRects.every((a,i)=>a[4]<=a[5]+1 && cardRects.every((b,j)=>i===j || a[1]<=b[0] || b[1]<=a[0] || a[3]<=b[2] || b[3]<=a[2])), 'card tags fit without overlapping: ' + JSON.stringify(cardRects));
  }
  console.log('PASS: League timeline and library multikill labels, counts, borders, separate hitboxes and true seeks in three languages.');
  await resize(1020,710);

  const augmentPath = `${jumpPath.replace('progress=ready','progress=busy')}&augmentTimeline&timelineEvidence&recordedAugmentPhase&unlockCueProof`;
  await cdp('Page.navigate',{url:augmentPath});
  await until(() => js(`location.href===${JSON.stringify(augmentPath)} && ${ready} && document.body.innerText.includes('93%')`),'decoded replay while analysis is queued');
  assert.equal(await js(`!!document.querySelector('[data-event-jump^="tft-review-"]')`),false);
  const unlocks = 'document.querySelector("[data-testid=tft-recorded-unlocks]")';
  await until(() => js(unlocks + '?.querySelectorAll("button").length === 2'), 'unlock log cues visible without OCR');
  assert.deepEqual(await js('[...' + unlocks + '.querySelectorAll("button")].map(b => b.textContent)'), ['Alune · 00:11', 'Jinx · 00:11']);
  assert.equal(await js('!!document.querySelector("[data-event-jump=unlock-0]")'), false, 'unlock cues do not clutter the timeline');
  await js(unlocks + '.querySelector("button").click()');
  await sought(11.6, 'unlock cue seeks to the saved source frame');
  const recordedPhase = 'tft-recorded-augment:recorded-augment-3-2';
  assert.match(await js(`document.querySelector('[data-event-jump="${recordedPhase}"]').getAttribute('aria-label')`), /3-2 Augment round/);
  await seekId(recordedPhase);
  await sought(11.6,'recorded augment is clickable at the kept file frame before OCR');
  await js(`window.dispatchEvent(new CustomEvent('fixture:analysisReady')); true`);
  await until(() => js(`!!document.querySelector('[data-event-jump="tft-review-augment:3-2:selected"]') && !document.body.innerText.includes('93%')`), 'ready review hydrates existing replay');
  assert.equal(await js(`${allButtons}.some(b=>b.dataset.eventJump===${JSON.stringify(recordedPhase)})`),false,'confirmed pick replaces recorded phase');
  const reviewed = new Map(await js(`${allButtons}.map(b=>[b.dataset.eventJump,(${eventLabel})(b)])`));
  assert.deepEqual([...reviewed.keys()].filter(id=>id.startsWith('tft-review-')).sort(), [
    'tft-review-augment:2-1:selected','tft-review-augment:3-2:selected','tft-review-augment:4-2:offered',
  ].sort());
  assert.ok(reviewed.has('stage-two') && !reviewed.has('raw-2-1-augment') &&
    ![...reviewed.values()].some(label=>/Shop snapshot|Free reroll|No Recorded Pick|Unverified Hero|offers changed/.test(label)));
  assert.equal(await js(`document.querySelector('[data-event-jump=stage-two]').dataset.roundOutcome`),'win');
  assert.match(reviewed.get('stage-two'),/2-1.*Round won/);
  assert.equal(await js(`document.querySelector('[data-event-jump=near-stage-three]').dataset.roundOutcome`),'loss');
  assert.match(reviewed.get('near-stage-three'),/3-4.*Round lost/);
  assert.equal(await js(`document.querySelector('[data-event-jump=same-frame]').dataset.roundOutcome`),'draw');
  assert.match(reviewed.get('same-frame'),/3-3.*Round drawn/);
  assert.equal(await js(`document.querySelector('[data-event-jump=offset-only]').hasAttribute('data-round-outcome')`),false);
  assert.doesNotMatch(reviewed.get('offset-only'),/Round (?:not won|lost|drawn)/);
  assert.equal(await js(`document.querySelector('[data-event-jump=near-stage-two]').dataset.roundKind`),'pve');
  assert.match(reviewed.get('near-stage-two'),/1-4.*PvE monster round/);
  assert.equal(await js(`document.querySelector('[data-event-jump=near-stage-two] .tft-event-rail__round-mode').textContent`),'PvE');
  assert.ok(!reviewed.has('settled-hud-nonwin'), 'outcome decorates the earlier round, not a new jump target');
  assert.equal(await js(`document.querySelector('[data-event-jump=stage-three]').hasAttribute('data-round-outcome')`),false);
  for (const [id, label, at] of [
    ['tft-review-augment:3-2:selected', /Augment picked: Golden Fixture · Video 00:10\.6 · Match 02:30\.6 · Source file 00:12\.6$/, 12.6],
    ['tft-review-augment:4-2:offered', /Augment offers · Video 00:13\.1 · Match 02:33\.1 · Source file 00:15\.1$/, 15.1],
  ]) {
    assert.match(reviewed.get(id),label);
    await seekId(id);
    await sought(at, `review-only ${id} jumps to stored file position ${at}`);
  }
  assert.equal(await noPickers(), true);
  assert.equal(await js('document.documentElement.dataset.reviewLoads'),'2','the existing panel loads once per Ready update, no extra timeline request');
  for (const [width,height] of [[1420,860],[690,830]]) {
    await resize(width,height);
    await until(() => iconGeometry(false), `all review markers fit without scrolling at ${width}px`);
  }
  const dir = process.env.OWLREC_REVIEW_SCREENSHOTS;
  if (dir) {
    await resize(1420,860);
    const screenshotPath = augmentPath.replace('language=en','language=zh-TW').replace('progress=busy','progress=ready');
    await cdp('Page.navigate',{url:screenshotPath});
    await until(() => js(`location.href===${JSON.stringify(screenshotPath)}&&${ready}&&!!document.querySelector('[data-event-jump="tft-review-augment:3-2:selected"]')`), 'localized screenshot with direct playback');
    await seekId('tft-review-augment:3-2:selected');
    await sought(12.6,'selected augment frame for screenshot');
    await cdp('Input.dispatchMouseEvent',{type:'mouseMoved',x:5,y:5});
    await until(() => js(`!(${tooltip})`), 'wide preview shows only event icons');
    const shot = await cdp('Page.captureScreenshot',{format:'png'});
    await writeFile(join(dir,'04-tft-timeline-event-icons-wide.png'),Buffer.from(shot.data,'base64'));
    await resize(690,830);
    await until(() => iconGeometry(false), 'compact preview has finished repacking the visible icons');
    await seekId('tft-review-augment:3-2:selected');
    await sought(12.6,'separate augment frame in the compact layout');
    await hoverId('tft-review-augment:3-2:selected');
    await until(() => js(`(() => {
      const icon=(${selector('data-event-jump','tft-review-augment:3-2:selected')}).getBoundingClientRect();
      const bubble=(${tooltip}).getBoundingClientRect();
      const wanted=Math.max(8, Math.min(icon.left+(icon.width-bubble.width)/2,document.documentElement.clientWidth-8-bubble.width));
      return Math.abs(bubble.left-wanted)<1;
    })()`), 'the compact tooltip stays anchored to its actual icon on the shared axis');
    const compactShot = await cdp('Page.captureScreenshot',{format:'png'});
    await writeFile(join(dir,'05-tft-timeline-event-icons-compact.png'),Buffer.from(compactShot.data,'base64'));
  }
  await js(`window.dispatchEvent(new CustomEvent('fixture:helperAvailability',{detail:false})); true`);
  await until(() => js(`!(${shelf}) && ${ready}`), 'review-only markers disappear without the optional Helper');
  const lossPath = augmentPath.replace('progress=busy','progress=ready') + '&replayLossProof';
  await cdp('Page.navigate',{url:lossPath});
  await until(() => js(`location.href===${JSON.stringify(lossPath)} && ${ready} && document.querySelector('[data-event-jump=offset-only]')?.dataset.roundOutcome === 'loss'`),
    'saved paired loss is shown on the stage rail after review');
  assert.match(await js(`document.querySelector('[data-event-jump=offset-only]').getAttribute('aria-label')`), /3-5.*Round lost/);
  assert.equal(await js(`!!document.querySelector('[data-event-jump^=tft-replay-loss]')`),false,'evidence does not add a second visual marker');
  console.log('PASS: playback rail shows stages and selected augment times (with offer fallback); shops, replacements and upgrades no longer crowd the rail.');

  await resize(1420,860);
  const traitPath = `${fixture}?plugin=ready&progress=ready&language=en&board=wide&traits=official`;
  await cdp('Page.navigate',{url:traitPath});
  const hyperpop = "document.querySelector('button[aria-label=Hyperpop]')";
  const unknownTrait = "document.querySelector('button[aria-label=\"Unknown set trait\"]')";
  await until(() => js(`location.href===${JSON.stringify(traitPath)} && ${ready} && !!(${hyperpop})`), 'official final traits in playback');
  await js(`(${hyperpop}).scrollIntoView({block:'center'});true`);
  await delay(150);
  const hyperpopBox=await js(`(${hyperpop}).getBoundingClientRect().toJSON()`);
  await cdp('Input.dispatchMouseEvent',{type:'mouseMoved',x:hyperpopBox.x+hyperpopBox.width/2,y:hyperpopBox.y+hyperpopBox.height/2});
  await until(() => js(`document.querySelector('[role=tooltip]:not([hidden]) [data-testid=tft-trait-effects] tr[aria-current=true]')?.innerText.includes('33%')`),
    'playback displays and highlights the real Hyperpop five-unit tier even without a signed reference pack');
  const actualTable = await js("document.querySelector('[role=tooltip]:not([hidden]) [data-testid=tft-trait-effects]').innerText");
  assert.match(actualTable,/Hype multiplier/);
  assert.match(actualTable,/350/);
  await js(`(${hyperpop}).click();true`);
  await sought(15,'clicking Hyperpop still jumps to the recorded time');
  await js(`(${unknownTrait}).scrollIntoView({block:'center'});(${unknownTrait}).focus();true`);
  await until(() => js("document.querySelector('[role=tooltip]:not([hidden])')?.innerText.includes('Unknown set trait')"),
    'unknown older trait has its own tooltip');
  assert.equal(await js("!!document.querySelector('[role=tooltip]:not([hidden]) [data-testid=tft-trait-effects]')"),false);
  console.log('PASS: playback shows verified Hyperpop tiers and preserves click-to-seek without inferring unknown-set effects.');
} finally {
  socket?.close();
  for (const process of children) process.kill();
  if (dirname(resolve(profile)) === temporary && resolve(profile).startsWith(join(temporary, 'owl-playback-browser-'))) {
    await rm(profile, { recursive: true, force: true, maxRetries: 3, retryDelay: 100 }).catch(() => {});
  }
}
