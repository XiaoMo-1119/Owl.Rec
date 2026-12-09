// Real LibraryPage at desktop, fractional scale, and compact widths. From src/frontend:
//   node tests/tft-library-lanes.browser.mjs
// Set OWLREC_CHROME to a Chromium binary; OWLREC_SCREENSHOTS optionally captures the synthetic rows.
// OWLREC_CHROME_DEBUG_PORT can select a known free port on hosts that do not write DevToolsActivePort.
// For an already-sandboxed executor, OWLREC_CHROME_NO_SANDBOX=1 allows this localhost-only fixture.
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdtemp, readFile, writeFile, mkdir, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { basename, dirname, resolve, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';

const cwd = fileURLToPath(new URL('../', import.meta.url));
const screenshots = process.env.OWLREC_SCREENSHOTS;
const debugPort = process.env.OWLREC_CHROME_DEBUG_PORT;
const delay = ms => new Promise(done => setTimeout(done, ms));
async function eventually(check, label) {
  for (let tries = 0; tries < 200; tries++) {
    const result = await check(); if (result) return result;
    await delay(65);
  }
  throw Error('Timed out: ' + label);
}
const vite = await createServer({ root: cwd, logLevel: 'error', server: { host: '127.0.0.1', port: 0, strictPort: true },
  plugins: [{ name: 'offline-library-art', configureServer(server) {
    // One absent asset guarantees the normal fallback, even with staged art.
    // This fixture never reads a real library or downloads images.
    server.middlewares.use(async (req, res, next) => {
      const path = req.url?.split('?')[0] ?? '';
      if (!/^\/(?:tft-champion-icon\/by-id\/(?:DA_[A-Za-z0-9_]+)|tft-trait-icon\/DA_[A-Za-z0-9_]+\.png)$/.test(path)) return next();
      if (path === '/tft-trait-icon/DA_Illbeats19.png') { res.writeHead(404); res.end(); return; }
      try {
        const bytes = await readFile(join(cwd, 'node_modules/.cache/owl-layout-art', path.slice(1)));
        res.writeHead(200, { 'Content-Type': 'image/png' }); res.end(bytes);
      } catch { res.writeHead(404); res.end(); }
    });
  } }] });
await vite.listen();
const base = 'http://127.0.0.1:' + vite.httpServer.address().port;
const profile = await mkdtemp(join(tmpdir(), 'owl-library-lanes-'));
const chrome = spawn(process.env.OWLREC_CHROME || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
  ['--headless', '--disable-gpu', '--no-first-run', '--disable-background-networking',
    ...(process.env.OWLREC_CHROME_NO_SANDBOX === '1' ? ['--no-sandbox'] : []),
    '--user-data-dir=' + profile, '--remote-debugging-port=' + (debugPort ?? '0'), 'about:blank'], { windowsHide: true, stdio: 'ignore' });
chrome.on('error', error => console.error(error.message));
let ws;
try {
  const tab = await eventually(async () => {
    try {
      const debug = debugPort ?? parseInt(await readFile(join(profile, 'DevToolsActivePort'), 'utf8'), 10);
      const targets = await (await fetch('http://127.0.0.1:' + debug + '/json/list', { signal: AbortSignal.timeout(1000) })).json();
      return targets.find(t => t.type === 'page' && t.url === 'about:blank');
    } catch {}
  }, 'isolated Chromium');
  ws = new WebSocket(tab.webSocketDebuggerUrl);
  await new Promise((done, fail) => { ws.onopen = done; ws.onerror = fail; });
  let idx = 0;
  const pending = new Map();
  ws.onmessage = ({data}) => {
    const msg = JSON.parse(data), cb = pending.get(msg.id);
    if (!cb) return;
    pending.delete(msg.id);
    if (msg.error) cb.fail(Error(msg.error.message)); else cb.done(msg.result);
  };
  const cdp = (method, params = {}) => new Promise((done, fail) => {
    const id = ++idx;
    const timer = setTimeout(() => { pending.delete(id); fail(Error('CDP timed out: ' + method)); }, 10_000);
    pending.set(id, { done: msg => { clearTimeout(timer); done(msg); }, fail: error => { clearTimeout(timer); fail(error); } });
    ws.send(JSON.stringify({ id, method, params }));
  });
  const evaluate = async fn => {
    const v = await cdp('Runtime.evaluate', { expression:'(' + fn.toString() + ')()', returnByValue:true, awaitPromise:true });
    if (v.exceptionDetails) throw Error(v.result.description || v.exceptionDetails.text);
    return v.result.value;
  };
  const load = async (enabled, options = '') => {
    const url = base + '/tests/tft-library-fixture.html?lanes=1&age=11h&plugin=' + (enabled ? 'ready':'missing') + options;
    await cdp('Page.navigate', { url });
    await eventually(() => evaluate(() => document.readyState !== 'loading'), 'fixture page loaded');
    await eventually(() => evaluate(() => document.querySelectorAll('.match-row').length >= 5), 'real LibraryPage rows');
    if (enabled) await eventually(() => evaluate(() => document.querySelectorAll('[data-testid=tft-library-summary]').length === 3 &&
      document.querySelectorAll('[data-testid=tft-visible-traits]').length > 0), 'merged fixture traits and board');
  };
  const getMetrics = () => evaluate(() => [...document.querySelectorAll('.match-row')].map(row => {
    const q = s => row.querySelector(s), summary = q('[data-testid=tft-library-summary]');
    const rect = el => el?.getBoundingClientRect(), r=rect(row), tail=rect(q('.match-tail'));
    const lane = selector => {
      const el = q(selector), chip = rect(el?.firstElementChild);
      return chip && { x:chip.x, y:chip.y-r.y, center:chip.y + chip.height / 2 - r.y, count:el.childElementCount,
        end:rect(el.lastElementChild).right, iconX:rect(el.firstElementChild.querySelector('img'))?.x };
    };
    const details = summary?.querySelector('button[aria-expanded]');
    const d = rect(details);
    return { width:r.width, height:r.height, x:r.x, tail:tail.x, tailEnd:tail.right, right:r.right, meta:rect(q('.match-info')).x,
      result:rect(q('.match-stats')).x, summary:rect(summary)?.x, summaryEnd:rect(summary)?.right,
      button:d?.x, buttonCenter:d && d.y + d.height / 2 - r.y, label:details?.textContent.trim(),
      traits:lane('[data-testid=tft-visible-traits]'), units:lane('[data-testid=tft-visible-units]'),
      totalTraits:summary?.querySelector('.invisible > div:first-child')?.childElementCount,
      totalUnits:summary?.querySelector('.invisible > div:last-child')?.childElementCount };
  }));
  const key = (name, code) => cdp('Input.dispatchKeyEvent', {type:'keyDown',key:name,code:name,windowsVirtualKeyCode:code});
  const tooltipText = () => evaluate(() => document.querySelector('[role="tooltip"]:not([hidden])')?.innerText);
  const moveToFirstTrait = async () => {
    const point = await evaluate(() => {
      const r = document.querySelector('[data-testid=tft-visible-traits] button').getBoundingClientRect();
      return { x:Math.floor(r.x+r.width/2), y:Math.floor(r.y+r.height/2) };
    });
    await cdp('Input.dispatchMouseEvent', { type:'mouseMoved', ...point });
    return point;
  };
  await load(true);
  const cases = [[1422,1],[1115,1.25],[820,1],[675,1],[500,1],[375,1.5]];
  for (const [width,scale] of cases) {
    await cdp('Emulation.setDeviceMetricsOverride',{width,height:710,deviceScaleFactor:scale,mobile:false});
    await evaluate(() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(() => r(true)))));
    await delay(80);
    const rows = await getMetrics();
    const mixed = rows.find(r => r.totalTraits && r.totalUnits), traitOnly = rows.find(r => r.totalTraits && !r.totalUnits),
      boardOnly = rows.find(r => !r.totalTraits && r.totalUnits);
    assert.ok(mixed && traitOnly && boardOnly && rows.filter(r => r.summary!=null).length === 3);
    const near = (a,b,msg) => assert.ok(Math.abs(a-b) <= 1.1, [width,msg,a,b].join(': '));
    for (const r of rows) {
      near(r.tail, mixed.tail, 'file actions aligned across games'); near(r.meta, mixed.meta,'same metadata start');
      assert.ok(r.tailEnd <= r.right+1.1, width + ': actions off card');
      if (r.summary == null) continue;
      near(r.summary, mixed.summary, 'common evidence column');
      near(r.button, mixed.button, 'common overflow column');
      near(r.buttonCenter, r.height / 2, 'overflow centered in card');
      assert.ok(r.tail-r.summaryEnd >= 0 && r.tail-r.summaryEnd <= 16, width + ': unused gutter '+(r.tail-r.summaryEnd));
      const lanes = [r.traits,r.units].filter(Boolean);
      for (const lane of lanes) assert.ok(lane.end <= r.button+1, width + ': clipped chip');
      if (lanes.length > 0) near(lanes.reduce((sum, lane) => sum + lane.center, 0) / lanes.length, r.buttonCenter,
        lanes.length === 1 ? 'single visible rail centered' : 'two rails grouped around center');
      const hidden = r.totalTraits+r.totalUnits-(r.traits?.count||0)-(r.units?.count||0);
      assert.equal(r.label, hidden ? '+'+hidden : '', width + ': overflow count');
    }
    if (mixed.traits && traitOnly.traits) near(mixed.traits.x,traitOnly.traits.x,'trait origin');
    if (mixed.units && boardOnly.units) near(mixed.units.x,boardOnly.units.x,'portrait origin');
    if (mixed.traits && mixed.units) {
      near(mixed.traits.x,mixed.units.x,'both rails have same leading edge');
      near(mixed.units.center - mixed.traits.center, 28, 'traits stay above portraits with the original gap');
    }
    if (traitOnly.traits && boardOnly.units) near(traitOnly.traits.center, boardOnly.units.center, 'single rails have same vertical position');
    if (width >= 1115) { assert.ok(mixed.traits.count >= (width >= 1422 ? 6 : 4),'unchoked traits at ' + width); assert.equal(mixed.units.count,9); }
    console.log(JSON.stringify({width,scale,card:mixed.width,traits:mixed.traits?.count??0,units:mixed.units?.count??0,
      centers:{mixed:[mixed.traits?.center,mixed.units?.center],traits:traitOnly.traits?.center,units:boardOnly.units?.center,overflow:mixed.buttonCenter},
      gutter:mixed.tail-mixed.summaryEnd}));
    assert.ok(await evaluate(() => [...document.querySelectorAll('[data-testid=tft-visible-traits] button')].every(b =>
      !b.innerText.trim() && !b.closest('[aria-hidden=true]') && !b.disabled &&
      Math.abs(b.offsetWidth - 24) < 1 && !!b.getAttribute('aria-label') && !!b.querySelector('img,svg'))), 'icons without visible labels, with accessible names');
    if (screenshots && (width === 1422 || width === 500)) {
      await mkdir(screenshots,{recursive:true});
      const { data } = await cdp('Page.captureScreenshot',{format:'png'});
      await writeFile(join(screenshots,'library-'+width+'.png'),Buffer.from(data,'base64'));
    }
  }
  await cdp('Emulation.setDeviceMetricsOverride',{width:1422,height:710,deviceScaleFactor:1,mobile:false});
  await eventually(() => evaluate(() => document.querySelector('[data-testid=tft-visible-traits]')?.childElementCount === 8), 'all icon-only traits at desktop');
  await eventually(() => evaluate(() => !!document.querySelector('[aria-label^="不世之才"] svg')), 'neutral fallback for absent asset');
  assert.equal(await tooltipText(), undefined, 'no tooltip before inspection');
  await moveToFirstTrait();
  await eventually(async () => (await tooltipText())?.includes('1 / 3 / 5 / 7'), 'pointer reveals localized verified description and breakpoints');
  assert.match(await tooltipText(), /心鋼之聲[\s\S]+數量：3/);
  assert.ok(await evaluate(() => {
    const bubble = document.querySelector('[role=tooltip]'), rect = bubble.getBoundingClientRect();
    return rect.x >= 0 && rect.y >= 0 && rect.right <= innerWidth && rect.bottom <= innerHeight;
  }), 'tooltip remains within viewport');
  if (screenshots) {
    const { data } = await cdp('Page.captureScreenshot',{format:'png'});
    await writeFile(join(screenshots,'library-trait-hover.png'),Buffer.from(data,'base64'));
  }
  await cdp('Input.dispatchMouseEvent', {type:'mouseMoved',x:15,y:15});
  await eventually(async () => !(await tooltipText()), 'pointer leave closes tooltip');
  await evaluate(() => document.querySelector('[data-testid=tft-visible-traits] button')?.focus());
  await eventually(async () => (await tooltipText())?.includes('心鋼之聲'), 'focus reveals details');
  await key('Tab',9);
  await eventually(async () => (await tooltipText())?.includes('編舞者'), 'Tab reaches adjacent trait without opening clip');
  assert.equal(await evaluate(() => document.querySelectorAll('[role=tooltip]:not([hidden])').length),1);
  await key('Escape',27);
  await eventually(async () => !(await tooltipText()), 'Escape dismisses focused tooltip');
  assert.ok(await evaluate(() => document.activeElement.getAttribute('aria-label')?.startsWith('編舞者')), 'Escape retains focus');
  await evaluate(() => [...document.querySelectorAll('[data-testid=tft-visible-traits] button')].find(b=>b.getAttribute('aria-label')?.startsWith('作曲'))?.focus());
  await eventually(async () => (await tooltipText())?.includes('作曲'), 'unique trait label');
  assert.doesNotMatch(await tooltipText(),/數量：1|數量未知/);
  const point = await moveToFirstTrait();
  await cdp('Input.dispatchMouseEvent', {type:'mousePressed',button:'left',clickCount:1,...point});
  await cdp('Input.dispatchMouseEvent', {type:'mouseReleased',button:'left',clickCount:1,...point});
  await eventually(async () => (await tooltipText())?.includes('心鋼之聲'), 'click is an inspection, not playback');
  assert.ok(await evaluate(() => !document.documentElement.dataset.rowOpened), 'trait click does not open clip');
  // The actual overflow/details control keeps its named chips and interaction.
  await evaluate(() => { const b=document.querySelector('[data-testid=tft-library-summary] button[aria-expanded]'); b.focus(); b.click(); });
  await eventually(() => evaluate(() => !!document.querySelector('section[role=region][tabindex="-1"]')), 'keyboard details');
  assert.ok(await evaluate(() => [...document.querySelectorAll('section[role=region] button')].some(b=>b.innerText.includes('心鋼之聲'))), 'expanded trait badges retain labels');
  await key('Escape',27);
  await eventually(() => evaluate(() => !document.querySelector('section[role=region][tabindex="-1"]') && !document.documentElement.dataset.rowOpened), 'dismissed details, clip unopened');
  await load(true, '&art=wrongset');
  await moveToFirstTrait();
  await eventually(async () => (await tooltipText())?.includes('心鋼之聲'), 'old clip still identifies observed trait');
  assert.doesNotMatch(await tooltipText(), /1 \/ 3 \/ 5 \/ 7|Riot Games/, 'known old set cannot borrow Set 19 description or thresholds');
  await load(false);
  assert.equal(await evaluate(() => document.querySelectorAll('[data-testid=tft-library-summary],.match-details--fluid').length),0);
  console.log('PASS: mixed, single-lane, empty, non-TFT, no Helper, exact overflow; icon-only, hover/focus/Tab/Escape, Set 19 and older set descriptions, missing art, expanded labels.');
} finally {
  ws?.close();
  chrome.kill();
  await vite.close();
  const profilePath = resolve(profile);
  if (dirname(profilePath) === resolve(tmpdir()) && basename(profilePath).startsWith('owl-library-lanes-'))
    await rm(profilePath,{recursive:true,force:true,maxRetries:3,retryDelay:100}).catch(() => {});
}
