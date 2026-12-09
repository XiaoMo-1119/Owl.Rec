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
  const zoomClick = () => directClick(resizeButton);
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
  await resize(690,620);
  await load('ready');
  await until(() => js(`(${resizeButton})?.ariaLabel==='Compact video'`), 'ordinary playback size switch');
  const wideImage = (await read()).width;
  await zoomClick();
  await until(() => js(`(${resizeButton})?.ariaLabel==='Larger video'`), 'switch to the compact image');
  const smallImage = (await read()).width;
  await zoomClick();
  await until(() => js(`(${resizeButton})?.ariaLabel==='Compact video'`), 'restore the larger image');
  const restoredImage = (await read()).width;

  await resize(835,355,1.5);
  await load('ready');
  await button('Trim Clip');
  await until(() => js(`!!(${trimStartHandle})`), 'real trim layout after entering editing');
  await delay(80);
  const shortEdit = await editGeometry();
  assert.ok(wideImage - smallImage > 32 && Math.abs(restoredImage - wideImage) < 2 &&
    shortEdit.gripTop && shortEdit.gripBottom && shortEdit.rulerBottom <= shortEdit.editBottom &&
    shortEdit.rulerBottom <= shortEdit.metadataTop && shortEdit.rulerBottom <= shortEdit.viewport,
    JSON.stringify({wideImage,smallImage,restoredImage,shortEdit}));
  const shortGrip = await hitTarget(trimStartHandle);
  assert.ok(shortGrip, 'start of the trim is draggable without a compensating scroll');
  const nextGrip = {...shortGrip,x:shortGrip.x+shortEdit.railWidth*.14};
  await cdp('Input.dispatchMouseEvent',{type:'mousePressed',...shortGrip,button:'left',buttons:1,clickCount:1});
  await cdp('Input.dispatchMouseEvent',{type:'mouseMoved',...nextGrip,buttons:1});
  await cdp('Input.dispatchMouseEvent',{type:'mouseReleased',...nextGrip,button:'left',buttons:0,clickCount:1});
  const edited = await editGeometry();
  assert.match(edited.start,/^1\d(?:\.\d+)?%$/,'a physical drag changes the short-window selection');
  await js(`window.__trimMedia=document.querySelector('video'); true`);
  await zoomClick();
  const editingSmall = await editGeometry();
  await zoomClick();
  const editingRestored = await editGeometry();
  assert.ok(edited.width - editingSmall.width > 16 && Math.abs(editingRestored.width-edited.width)<2,
    JSON.stringify({edited,editingSmall,editingRestored}));
  assert.equal(editingRestored.start,edited.start);
  assert.equal(editingRestored.railWidth,edited.railWidth);
  assert.ok(editingRestored.gripTop && editingRestored.gripBottom);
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
  await directClick(jumpToPanel('review'));
  await until(() => selectedPanelVisible('review'), 'the timeline Review button opens and focuses the actual Review below');
  const revealedHeight = (await read()).sideHeight;
  assert.ok(revealedHeight >= sidebarHeight + 40,'the narrow review gains usable space when requested');
  assert.ok(await js(`(() => {
    const button=${jumpToPanel('review')}, r=button.getBoundingClientRect();
    const track=button.closest('.tft-review-timeline-tools').getBoundingClientRect();
    return r.top>=track.top-1 && r.bottom<=track.bottom+1;
  })()`), 'the complete timeline Review button stays visible after revealing its panel');
  await captureViewport('tft-review-revealed-narrow');
  await directClick(collapseInspector);
  await until(async () => (await read()).sideHeight === sidebarHeight, 'collapse restores the previous playback layout');
  assert.ok(await js(`document.activeElement === ${jumpToPanel('review')}`));
  await resize(1420,780);
  await until(() => hitTarget(jumpToPanel('export')), 'wide timeline actions');
  await directClick(jumpToPanel('export'));
  await until(() => selectedPanelVisible('export'), 'timeline Export switches the actual right pane');
  await directClick(jumpToPanel('review'));
  await until(() => selectedPanelVisible('review'), 'timeline Review returns to the visible panel without reloading the video');
  assert.equal(await hitTarget(collapseInspector),null,'the wide right pane does not show a redundant collapse affordance');
  console.log(`PASS: video changes ${wideImage.toFixed(1)}→${smallImage.toFixed(1)}→${restoredImage.toFixed(1)}px; short trim keeps its edited range; Review grows ${sidebarHeight}→${revealedHeight}px on narrow and switches visibly on wide.`);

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
    const r=rail.getBoundingClientRect(), buttons=${allButtons}, boxes=buttons.map(el=>el.getBoundingClientRect());
    return lane.dataset.layout===${JSON.stringify(scroll ? 'scroll' : 'positioned')} &&
      (${scroll} ? rail.scrollWidth > rail.clientWidth : rail.scrollWidth <= rail.clientWidth + 1) &&
      r.left>=box.left-1 && r.right<=box.right+1 &&
      boxes.every((b,i)=>(${scroll} || b.left>=r.left-1 && b.right<=r.right+1) &&
        b.width>=28 && b.height>=28 && (i===0 || boxes[i-1].right<=b.left+1)) &&
      buttons.every(b=>!b.textContent.trim() && !b.title && b.querySelector('svg') &&
        b.firstElementChild.getBoundingClientRect().width===18);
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
    await until(() => iconGeometry(false), 'all ordinary markers fit as 18px icons with honest, separate 28px targets');
    const line = `(${scrubber}).querySelector('.tft-compact-scrub__playhead')`;
    const lineGeometry = () => js(`(() => {
      const line=${line}, r=line.getBoundingClientRect(), style=getComputedStyle(line);
      return { x:r.left+r.width/2, y:r.top+r.height/2, width:r.width, height:r.height,
        pointerEvents:style.pointerEvents, guide:getComputedStyle(line,'::after').height };
    })()`);
    const originalLine = await lineGeometry();
    assert.ok(originalLine.width <= 3 && originalLine.height >= 14 && originalLine.guide === 'auto',
      'a narrow vertical playhead stays inside the ruler; no misleading extension into the icon row');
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
      assert.equal(await js(`document.elementFromPoint(${grip.x},${grip.y}) === ${scrubber}`),true,
        'the visible upright line is in the slider hit area');
      await mouseDown({x:grip.x,y:grip.y});
      await mouseMove(at(4.6));
      await sought(4.6,'mouse moves still update the paused preview in the first slice',.08);
      await mouseMove(at(5.4));
      await sought(7.4,'continuous dragging crosses to the next included physical frame',.08);
      await mouseMove(at(9.1));
      await sought(11.1,'continuous dragging previews a second position without release',.08);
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
    assert.match(await js(`(${tooltip}).innerText`), /Shop refresh.*Video 00:01\.9/s);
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
  // A short viewport gives the real playback tools room to scroll vertically.
  // Trusted Chromium wheel input exercises native scroll chaining.
  await resize(510, 305);
  const overflow = `${jumpPath}&timelineOverflow`;
  await cdp('Page.navigate',{url:overflow});
  await until(() => js(`location.href===${JSON.stringify(overflow)} && ${ready} && !!(${seekStage})`), 'narrow dense recording');
  await until(() => iconGeometry(true), 'only unusually dense recordings use a contained scrollbar without losing icon hit targets');
  assert.equal(await js(`${allButtons}.length`), 51);
  const rail = `(${shelf}).querySelector('[role=group]')`;
  const scrollState = () => js(`(() => { const r=${rail}, p=${tools}; return {
    left:r.scrollLeft, right:r.scrollWidth-r.clientWidth, top:p.scrollTop, bottom:p.scrollHeight-p.clientHeight,
    page:window.scrollY,
  }; })()`);
  const resetScroll = (left, top = 0) => js(`${rail}.scrollLeft=${left}; ${tools}.scrollTop=${top}; true`);
  const watchWheel = () => js(`window.addEventListener('wheel', e => {
    window.fixtureWheel = { prevented:e.defaultPrevented, trusted:e.isTrusted };
  }, {passive:true}); true`);
  const wheel = async (deltaX, deltaY) => {
    const p = await until(() => js(`(() => { const r=${rail}, a=r.getBoundingClientRect(), b=${tools}.getBoundingClientRect();
      const x=a.left+14, y=(Math.max(a.top,b.top)+Math.min(a.top+28,b.bottom))/2;
      return r.contains(document.elementFromPoint(x,y)) && {x,y};
    })()`), 'wheel points at the icon rail inside the tools viewport');
    await js('delete window.fixtureWheel; true');
    await cdp('Input.dispatchMouseEvent', {type:'mouseWheel',...p,deltaX,deltaY});
    const result = await until(() => js('window.fixtureWheel'), 'trusted browser wheel reached the fixture');
    assert.equal(result.trusted,true);
    return result.prevented;
  };
  await seekId('stage-three');
  await sought(12, 'known paused playhead before the wheel');
  await watchWheel();
  await resetScroll(0);
  const initialScroll = await scrollState();
  assert.ok(initialScroll.bottom > 12 && initialScroll.right > 400, JSON.stringify(initialScroll));
  assert.equal(await wheel(0,95),true,'vertical wheel pans a rail that has more events');
  await until(async () => (await scrollState()).left > 0, 'wheel moves toward later events');
  const firstPan = await scrollState();
  assert.equal(await wheel(0,75),true,'continues horizontally from the middle');
  await until(async () => (await scrollState()).left > firstPan.left, 'forward pan from the middle');
  const secondPan = await scrollState();
  assert.equal(await wheel(0,-60),true,'opposite wheel direction pans toward earlier events');
  await until(async () => (await scrollState()).left < secondPan.left, 'reverse pan from the middle');
  assert.equal((await scrollState()).top,0,'panning never moves the surrounding tools vertically');

  const beforeTrackpad = await scrollState();
  assert.equal(await wheel(90,0),false,'native horizontal touchpad wheel is not intercepted');
  await until(async () => (await scrollState()).left > beforeTrackpad.left, 'native horizontal handling still moves icons');
  const beforeDiagonal = await scrollState();
  assert.equal(await wheel(65,8),false,'diagonal touchpad wheel is not converted to horizontal-only');
  await until(async () => (await scrollState()).left > beforeDiagonal.left, 'native diagonal input still has horizontal movement');

  const localWheel = init => js(`(() => { const e=new WheelEvent('wheel',{bubbles:true,cancelable:true,...${JSON.stringify(init)}});
    const rail=${rail}, before=rail.scrollLeft;
    rail.querySelector('button').dispatchEvent(e);
    return { prevented:e.defaultPrevented, moved:rail.scrollLeft-before };
  })()`);
  for (const modifier of ['ctrlKey','metaKey','shiftKey','altKey']) {
    assert.deepEqual(await localWheel({deltaY:100,[modifier]:true}),{prevented:false,moved:0},
      `${modifier} uses the existing browser/app behavior`);
  }
  assert.deepEqual(await localWheel({deltaY:2,deltaMode:1}),{prevented:true,moved:32},'line wheel deltas converted to pixels');

  await resetScroll(initialScroll.right);
  assert.equal(await wheel(0,80),false,'at the right edge the next downward wheel remains native');
  await until(async () => (await scrollState()).top > 0, 'right edge passes the wheel into the vertical tools');
  assert.equal((await scrollState()).left,initialScroll.right);
  await resetScroll(0,12);
  assert.equal(await wheel(0,-80),false,'at the left edge the next upward wheel remains native');
  await until(async () => (await scrollState()).top < 12, 'left edge passes the wheel into the vertical tools');
  assert.equal((await scrollState()).left,0);
  assert.equal((await scrollState()).page,0);
  await sought(12,'scrolling, native gestures and wheel edge handoff never seek or play');
  await resetScroll(0);
  await seekId('dense-bookmark-41');
  await sought(11.55, 'a far-offscreen dense icon can be revealed and clicked directly');
  const denseButton = selector('data-event-jump','dense-bookmark-41');
  await until(() => js(`(${denseButton}).getAttribute('aria-current')==='time'`), 'clicked dense event remains marked after seek');
  const aligned = () => js(`(() => {
    const icon=${denseButton}, ir=icon.getBoundingClientRect(), marker=getComputedStyle(icon,'::before');
    const track=(${scrubber}).querySelector('.tft-compact-scrub__track'), tr=track.getBoundingClientRect();
    const tick=track.querySelector('[data-active-event-tick=true]'), t=tick.getBoundingClientRect();
    return { iconX:ir.left+ir.width/2, markX:ir.left+parseFloat(marker.left)+parseFloat(marker.width)/2,
      tickX:t.left+t.width/2, expectedX:tr.left+tr.width*(9.55/15),
      selected: document.querySelectorAll('[data-near-playhead=true]').length };
  })()`);
  const initialAlignment=await aligned();
  assert.ok(Math.abs(initialAlignment.iconX-initialAlignment.markX)<1,'the event cue is centered on the clicked icon');
  assert.ok(Math.abs(initialAlignment.tickX-initialAlignment.expectedX)<1,'the ruler tick stays at the true playback timestamp');
  assert.equal(initialAlignment.selected,1,'neighboring dense icons do not all look selected');
  const prevRailOffset=(await scrollState()).left;
  await resetScroll(Math.max(0,prevRailOffset-36));
  const scrolledAlignment=await aligned();
  assert.ok(Math.abs(scrolledAlignment.iconX-scrolledAlignment.markX)<1,'the cue scrolls horizontally with its icon');
  assert.equal(scrolledAlignment.tickX,initialAlignment.tickX,'scrolling the icon row never moves the actual playback tick');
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
  console.log('PASS: trusted wheel pans 51 overflowing icons without seeking, hands off at both edges, and leaves native horizontal and fitting-rail scroll alone.');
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
  console.log('PASS: compact icons, bounded hover/focus tooltips, individual pointer/touch/keyboard seeks, true dense overflow, gap rejection, unavailable media, trim and ordinary playback.');

  await resize(1020,710);
  const augmentPath = `${jumpPath.replace('progress=ready','progress=busy')}&augmentTimeline&timelineEvidence`;
  await cdp('Page.navigate',{url:augmentPath});
  await until(() => js(`location.href===${JSON.stringify(augmentPath)} && ${ready} && document.body.innerText.includes('93%')`),'decoded replay while analysis is queued');
  assert.equal(await js(`!!document.querySelector('[data-event-jump^="tft-review-"]')`),false);
  await js(`window.dispatchEvent(new CustomEvent('fixture:analysisReady')); true`);
  await until(() => js(`!!document.querySelector('[data-event-jump="tft-review-shop:8.5"]') && !document.body.innerText.includes('93%')`), 'ready review hydrates existing replay');
  const reviewed = new Map(await js(`${allButtons}.map(b=>[b.dataset.eventJump,(${eventLabel})(b)])`));
  assert.deepEqual([...reviewed.keys()].filter(id=>id.startsWith('tft-review-')).sort(), [
    'tft-review-augment:2-1:offered','tft-review-augment:2-1:selected',
    'tft-review-augment:3-2:offered','tft-review-augment:3-2:replacement:11.25','tft-review-augment:3-2:selected','tft-review-augment:4-2:offered',
    'tft-review-shop:8.5','tft-review-shop:9.5','tft-review-shop:13',
    'tft-review-upgrade:12.75:2:Ahri','tft-review-upgrade:15.5:3:Bard',
  ].sort());
  assert.ok(reviewed.has('stage-two') && !reviewed.has('raw-2-1-augment') && ![...reviewed.values()].some(label=>/No Recorded Pick|Unverified Hero/.test(label)));
  for (const [id, label, at] of [
    ['tft-review-augment:3-2:offered', /Augment offers · Video 00:08\.1 · Match 02:28\.1 · Source file 00:10\.1$/, 10.1],
    ['tft-review-augment:3-2:replacement:11.25', /offers changed.*Source file 00:11\.25$/, 11.25],
    ['tft-review-augment:3-2:selected', /Augment picked: Golden Fixture · Video 00:10\.6 · Match 02:30\.6 · Source file 00:12\.6$/, 12.6],
    ['tft-review-augment:4-2:offered', /Augment offers · Video 00:13\.1 · Match 02:33\.1 · Source file 00:15\.1$/, 15.1],
    ['tft-review-shop:8.5', /Shop snapshot.*Source file 00:08\.5$/, 8.5],
    ['tft-review-shop:9.5', /Free reroll.*Source file 00:09\.5$/, 9.5],
    ['tft-review-upgrade:12.75:2:Ahri', /Ahri reached 2 stars.*Source file 00:12\.75$/, 12.75],
    ['tft-review-upgrade:15.5:3:Bard', /Bard reached 3 stars.*Source file 00:15\.5$/, 15.5],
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
    await until(() => js(`location.href===${JSON.stringify(screenshotPath)}&&${ready}&&!!document.querySelector('[data-event-jump="tft-review-shop:9.5"]')`), 'localized screenshot with direct playback');
    await seekId('tft-review-shop:9.5');
    await sought(9.5,'illustrated shop frame for screenshot');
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
    })()`), 'the compact tooltip stays anchored to its actual icon after repacking');
    const compactShot = await cdp('Page.captureScreenshot',{format:'png'});
    await writeFile(join(dir,'05-tft-timeline-event-icons-compact.png'),Buffer.from(compactShot.data,'base64'));
  }
  await js(`window.dispatchEvent(new CustomEvent('fixture:helperAvailability',{detail:false})); true`);
  await until(() => js(`!(${shelf}) && ${ready}`), 'review-only markers disappear without the optional Helper');
  console.log('PASS: Ready data hydrates once, direct changed/offered/chosen augment, shop/free reroll and verified upgrades reach separate source frames, while gaps/guesses/duplicate screens stay out.');
} finally {
  socket?.close();
  for (const process of children) process.kill();
  if (dirname(resolve(profile)) === temporary && resolve(profile).startsWith(join(temporary, 'owl-playback-browser-'))) {
    await rm(profile, { recursive: true, force: true, maxRetries: 3, retryDelay: 100 }).catch(() => {});
  }
}
