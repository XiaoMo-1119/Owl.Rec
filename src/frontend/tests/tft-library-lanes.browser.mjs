// Real LibraryPage at desktop, fractional scale, and compact widths. From src/frontend:
//   node tests/tft-library-lanes.browser.mjs
// Set OWLREC_CHROME to a Chromium binary; OWLREC_SCREENSHOTS optionally captures the synthetic rows.
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdtemp, readFile, writeFile, mkdir, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { resolve, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';

const cwd = fileURLToPath(new URL('../', import.meta.url));
const screenshots = process.env.OWLREC_SCREENSHOTS;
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
    // A missing art cache deliberately exercises the normal placeholder. This
    // fixture never reads a real library or requests images from the Internet.
    server.middlewares.use(async (req, res, next) => {
      const path = req.url?.split('?')[0] ?? '';
      if (!/^\/(?:tft-champion-icon\/by-id\/(?:DA_[A-Za-z0-9_]+)|tft-trait-icon\/DA_[A-Za-z0-9_]+\.png)$/.test(path)) return next();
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
    '--user-data-dir=' + profile, '--remote-debugging-port=0', 'about:blank'], { windowsHide: true, stdio: 'ignore' });
let ws;
try {
  const debug = await eventually(async () => { try { return parseInt(await readFile(join(profile, 'DevToolsActivePort'), 'utf8'), 10); } catch {} }, 'isolated Chromium');
  const targets = await (await fetch('http://127.0.0.1:' + debug + '/json/list')).json();
  ws = new WebSocket(targets.find(t => t.type === 'page').webSocketDebuggerUrl);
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
    const id = ++idx; pending.set(id, { done, fail }); ws.send(JSON.stringify({ id, method, params }));
  });
  const evaluate = async fn => {
    const v = await cdp('Runtime.evaluate', { expression:'(' + fn.toString() + ')()', returnByValue:true, awaitPromise:true });
    if (v.exceptionDetails) throw Error(v.result.description || v.exceptionDetails.text);
    return v.result.value;
  };
  const load = async enabled => {
    await cdp('Page.navigate', { url: base + '/tests/tft-library-fixture.html?lanes=1&age=11h&plugin=' + (enabled ? 'ready':'missing') });
    await eventually(() => evaluate(() => document.querySelectorAll('.match-row').length >= 5), 'real LibraryPage rows');
    if (enabled) await eventually(() => evaluate(() => document.querySelectorAll('[data-testid=tft-library-summary]').length === 3 &&
      document.querySelectorAll('[data-testid=tft-visible-traits]').length > 0), 'merged fixture traits and board');
  };
  const getMetrics = () => evaluate(() => [...document.querySelectorAll('.match-row')].map(row => {
    const q = s => row.querySelector(s), summary = q('[data-testid=tft-library-summary]');
    const rect = el => el?.getBoundingClientRect(), r=rect(row), tail=rect(q('.match-tail'));
    const lane = selector => {
      const el = q(selector), chip = rect(el?.firstElementChild);
      return chip && { x:chip.x, y:chip.y-r.y, count:el.childElementCount,
        end:rect(el.lastElementChild).right, iconX:rect(el.firstElementChild.querySelector('img'))?.x };
    };
    return { width:r.width, x:r.x, tail:tail.x, tailEnd:tail.right, right:r.right, meta:rect(q('.match-info')).x,
      result:rect(q('.match-stats')).x, summary:rect(summary)?.x, summaryEnd:rect(summary)?.right,
      button:rect(summary?.querySelector('button'))?.x, label:summary?.querySelector('button').textContent.trim(),
      traits:lane('[data-testid=tft-visible-traits]'), units:lane('[data-testid=tft-visible-units]'),
      totalTraits:summary?.querySelector('.invisible > div:first-child')?.childElementCount,
      totalUnits:summary?.querySelector('.invisible > div:last-child')?.childElementCount };
  }));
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
      assert.ok(r.tail-r.summaryEnd >= 0 && r.tail-r.summaryEnd <= 16, width + ': unused gutter '+(r.tail-r.summaryEnd));
      for (const lane of [r.traits,r.units]) if(lane) assert.ok(lane.end <= r.button+1, width + ': clipped chip');
      const hidden = r.totalTraits+r.totalUnits-(r.traits?.count||0)-(r.units?.count||0);
      assert.equal(r.label, hidden ? '+'+hidden : '', width + ': overflow count');
    }
    if (mixed.traits && traitOnly.traits) { near(mixed.traits.x,traitOnly.traits.x,'trait origin'); near(mixed.traits.y,traitOnly.traits.y,'trait height'); }
    if (mixed.units && boardOnly.units) { near(mixed.units.x,boardOnly.units.x,'portrait origin'); near(mixed.units.y,boardOnly.units.y,'portrait height'); }
    if (mixed.traits && mixed.units) near(mixed.traits.x,mixed.units.x,'both rails have same leading edge');
    if (width >= 1115) { assert.ok(mixed.traits.count >= (width >= 1422 ? 6 : 4),'unchoked traits at ' + width); assert.equal(mixed.units.count,9); }
    console.log(JSON.stringify({width,scale,card:mixed.width,traits:mixed.traits?.count??0,units:mixed.units?.count??0,gutter:mixed.tail-mixed.summaryEnd}));
    if (screenshots && (width === 1422 || width === 500)) {
      await mkdir(screenshots,{recursive:true});
      const { data } = await cdp('Page.captureScreenshot',{format:'png'});
      await writeFile(join(screenshots,'library-'+width+'.png'),Buffer.from(data,'base64'));
    }
  }
  // The actual overflow/details control remains operable without opening the clip.
  await evaluate(() => { const b=document.querySelector('[data-testid=tft-library-summary] button'); b.focus(); b.click(); });
  await eventually(() => evaluate(() => !!document.querySelector('section[role=region][tabindex="-1"]')), 'keyboard details');
  await cdp('Input.dispatchKeyEvent',{type:'keyDown',key:'Escape',code:'Escape',windowsVirtualKeyCode:27});
  await eventually(() => evaluate(() => !document.querySelector('section[role=region][tabindex="-1"]') && !document.documentElement.dataset.rowOpened), 'dismissed details, clip unopened');
  await load(false);
  assert.equal(await evaluate(() => document.querySelectorAll('[data-testid=tft-library-summary],.match-details--fluid').length),0);
  console.log('PASS: mixed, single-lane, empty, non-TFT, no Helper, exact overflow and keyboard details.');
} finally {
  ws?.close();
  chrome.kill();
  await vite.close();
  await rm(profile,{recursive:true,force:true,maxRetries:3,retryDelay:100}).catch(() => {});
}
