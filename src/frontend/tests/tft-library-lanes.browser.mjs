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
    const url = base + '/tests/tft-library-fixture.html?lanes=1&spacing=1&age=11h&plugin=' + (enabled ? 'ready':'missing') + options;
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
      return chip && { x:chip.x, y:chip.y-r.y, height:chip.height, center:chip.y + chip.height / 2 - r.y,
        count:el.childElementCount, end:rect(el.lastElementChild).right, iconX:rect(el.firstElementChild.querySelector('img'))?.x };
    };
    const details = summary?.querySelector('button[aria-expanded]');
    const d = rect(details);
    return { width:r.width, height:r.height, x:r.x, tail:tail.x, tailEnd:tail.right, right:r.right, meta:rect(q('.match-info')).x,
      metaWidth:rect(q('.match-info')).width, hasStats:!!q('.match-stats'),
      modeFits:q('.match-type').scrollWidth <= q('.match-type').clientWidth + 1,
      summary:rect(summary)?.x, summaryEnd:rect(summary)?.right,
      button:d?.x, buttonCenter:d && d.y + d.height / 2 - r.y, label:details?.textContent.trim(),
      traits:lane('[data-testid=tft-visible-traits]'), units:lane('[data-testid=tft-visible-units]'),
      totalTraits:summary?.querySelector('.invisible > div:first-child')?.childElementCount,
      totalUnits:summary?.querySelector('.invisible > div:last-child')?.childElementCount };
  }));
  const key = (name, code) => cdp('Input.dispatchKeyEvent', {type:'keyDown',key:name,code:name,windowsVirtualKeyCode:code});
  const toolbarMetrics = () => evaluate(() => {
    const root = document.querySelector('.library-controls');
    const box = s => {
      const el = root.querySelector(s), r = el.getBoundingClientRect();
      return { left:r.left, right:r.right, top:r.top, bottom:r.bottom };
    };
    const r = root.getBoundingClientRect();
    return { left:r.left, right:r.right, width:r.width, scrollWidth:root.scrollWidth,
      scope:box('.library-game-scope'), search:box('.library-search'), select:box('.library-select') };
  });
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
    const toolbar = await toolbarMetrics();
    near(toolbar.left,mixed.x,'filter bar and list start together');
    near(toolbar.right,mixed.right,'filter bar and list end together');
    assert.ok(toolbar.scrollWidth <= toolbar.width+1.1, width + ': toolbar scrolls sideways');
    near(toolbar.search.top,toolbar.select.top,'search and selection stay grouped');
    assert.ok(toolbar.search.right+5 <= toolbar.select.left, width + ': search crowds selection');
    if (width < 620) assert.ok(toolbar.search.top > toolbar.scope.bottom, 'narrow controls stack in reading order');
    else near(toolbar.search.top,toolbar.scope.top,'desktop controls use one line');
    assert.equal(mixed.hasStats,false,'TFT outcome is part of metadata instead of reserving a KDA column');
    assert.ok(mixed.modeFits,'keep recording mode readable beside the age');
    assert.ok(rows.some(row => row.hasStats),'non-TFT keeps its own stats column');
    for (const r of rows) {
      near(r.tail, mixed.tail, 'file actions aligned across games'); near(r.meta, mixed.meta,'same metadata start');
      assert.ok(r.tailEnd <= r.right+1.1, width + ': actions off card');
      if (r.summary == null) continue;
      near(r.summary, mixed.summary, 'common evidence column');
      near(r.buttonCenter, r.height / 2, 'overflow centered in card');
      assert.ok(r.tail-r.summaryEnd >= 0 && r.tail-r.summaryEnd <= 16, width + ': unused gutter '+(r.tail-r.summaryEnd));
      const lanes = [r.traits,r.units].filter(Boolean);
      for (const lane of lanes) assert.ok(lane.end <= r.button+1, width + ': clipped chip');
      near(r.button, (lanes.length > 0 ? Math.max(...lanes.map(lane => lane.end)) : r.summary) + 6,
        'overflow stays beside visible evidence rather than file actions');
      if (lanes.length > 0) near((Math.min(...lanes.map(lane => lane.y)) +
        Math.max(...lanes.map(lane => lane.y + lane.height))) / 2, r.buttonCenter,
        lanes.length === 1 ? 'single visible rail centered' : 'two rails grouped around center');
      const hidden = r.totalTraits+r.totalUnits-(r.traits?.count||0)-(r.units?.count||0);
      assert.equal(r.label, hidden ? '+'+hidden : '', width + ': overflow count');
    }
    if (mixed.traits && traitOnly.traits) near(mixed.traits.x,traitOnly.traits.x,'trait origin');
    if (mixed.units && boardOnly.units) near(mixed.units.x,boardOnly.units.x,'portrait origin');
    if (mixed.traits && mixed.units) {
      near(mixed.traits.x,mixed.units.x,'both rails have same leading edge');
      near(mixed.units.y - mixed.traits.y - mixed.traits.height, 4, 'traits stay above portraits with the original gap');
    }
    if (traitOnly.traits && boardOnly.units) near(traitOnly.traits.center, boardOnly.units.center, 'single rails have same vertical position');
    if (width >= 1115) { assert.ok(mixed.traits.count >= (width >= 1422 ? 6 : 4),'unchoked traits at ' + width); assert.equal(mixed.units.count,9); }
    if (width >= 1422) {
      assert.ok(mixed.units.height >= 31 && mixed.traits.height >= 27, 'large rows use the space for readable evidence');
      assert.ok(mixed.metaWidth >= 260, 'wide rows allocate real space to long titles');
      assert.ok(mixed.tail-mixed.button-28 < 340, 'unbalanced void before right-side actions');
    }
    console.log(JSON.stringify({width,scale,card:mixed.width,traits:mixed.traits?.count??0,units:mixed.units?.count??0,
      centers:{mixed:[mixed.traits?.center,mixed.units?.center],traits:traitOnly.traits?.center,units:boardOnly.units?.center,overflow:mixed.buttonCenter},
      metadata:mixed.metaWidth, traitsPx:mixed.traits?.height, portraitsPx:mixed.units?.height - 5,
      detailsX:mixed.button, fileActionsX:mixed.tail, gutter:mixed.tail-mixed.summaryEnd}));
    assert.ok(await evaluate(() => [...document.querySelectorAll('[data-testid=tft-visible-traits] button')].every(b =>
      !b.innerText.trim() && !b.closest('[aria-hidden=true]') && !b.disabled &&
      b.offsetWidth >= 24 && b.offsetWidth <= 30 && !!b.getAttribute('aria-label') && !!b.querySelector('img,svg'))), 'icons without visible labels, with accessible names');
    if (screenshots && (width === 1422 || width === 500 || width === 375)) {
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
  await eventually(async () => (await tooltipText())?.includes('120%'), 'pointer reveals localized verified tier effects');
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
  await evaluate(() => [...document.querySelectorAll('section[role=region] button')].find(b=>b.innerText.includes('心鋼之聲')).focus());
  await eventually(() => evaluate(() => document.querySelector('[data-testid=tft-library-trait-description] [data-testid=tft-trait-effects]')?.innerText.includes('120%')),
    'expanded detail uses the same tier data');
  await key('Escape',27);
  await eventually(() => evaluate(() => !document.querySelector('section[role=region][tabindex="-1"]') && !document.documentElement.dataset.rowOpened), 'dismissed details, clip unopened');
  await load(true, '&art=wrongset');
  await moveToFirstTrait();
  await eventually(async () => (await tooltipText())?.includes('心鋼之聲'), 'old clip still identifies observed trait');
  assert.doesNotMatch(await tooltipText(), /120%|19\.1|Riot Games/, 'known old set cannot borrow Set 19 description or tiers');
  assert.equal(await evaluate(() => !!document.querySelector('[role=tooltip] [data-testid=tft-trait-effects]')), false);
  await load(true, '&details=tier-effects');
  await moveToFirstTrait();
  await eventually(async () => (await tooltipText())?.includes('25%'), 'Frontman shows tier-specific pre/post cast values');
  const frontman = await evaluate(() => {
    const tip = document.querySelector('[role=tooltip]');
    return {
      rows: [...tip.querySelectorAll('tbody tr')].map(row => [...row.cells].map(cell => cell.innerText)),
      marked: tip.querySelector('[aria-current=true] th')?.textContent,
    };
  });
  assert.deepEqual(frontman.rows.map(row => row.slice(1)), [['15%', '25%'], ['22%', '40%'], ['35%', '60%']]);
  assert.match(frontman.marked, /2.*與影片辨識數量相符/);
  assert.match(await tooltipText(), /100.*生命/);
  assert.match(await tooltipText(), /參考效果，不是對局實測值/);
  if (screenshots) {
    const { data } = await cdp('Page.captureScreenshot',{format:'png'});
    await writeFile(join(screenshots,'library-frontman-effect.png'),Buffer.from(data,'base64'));
  }
  await evaluate(() => document.querySelector('[aria-label^="K/DA"]').focus());
  await eventually(async () => (await tooltipText())?.includes('分階效果數值未核實'), 'generic mechanics preserved for a trait with no verified values');
  await load(true, '&details=tier-effects&evidence=deduced&language=en');
  await cdp('Emulation.setDeviceMetricsOverride',{width:500,height:480,deviceScaleFactor:1,mobile:false});
  await eventually(() => evaluate(() => document.querySelector('[data-testid=tft-visible-traits]')?.childElementCount >= 2), 'narrow trait rail');
  await moveToFirstTrait();
  await eventually(async () => (await tooltipText())?.includes('Before first cast'), 'narrow localized table');
  assert.ok(await evaluate(() => {
    const tip = document.querySelector('[role=tooltip]');
    const pos = tip.getBoundingClientRect();
    return !tip.querySelector('[aria-current=true]') && pos.left >= 0 && pos.top >= 0 && pos.right <= innerWidth && pos.bottom <= innerHeight;
  }), 'narrow inferred evidence table remains visible and not marked as observed');
  if (screenshots) {
    const { data } = await cdp('Page.captureScreenshot',{format:'png'});
    await writeFile(join(screenshots,'library-frontman-effect-narrow.png'),Buffer.from(data,'base64'));
  }
  await load(false);
  assert.equal(await evaluate(() => document.querySelectorAll('[data-testid=tft-library-summary],.match-details--fluid').length),0);
  await load(true);
  await evaluate(() => document.querySelector('.library-game-scope button[aria-expanded]').click());
  await eventually(() => evaluate(() => !!document.querySelector('.library-game-scope button[aria-expanded=true]')), 'game filter menu');
  await evaluate(() => [...document.querySelectorAll('button')].find(b => b.closest('.dpm-glass-popover') && b.innerText.includes('英雄聯盟')).click());
  await eventually(() => evaluate(() => document.querySelectorAll('.match-row').length === 1 &&
    document.querySelector('.match-title').innerText.includes('一般遊戲')), 'filter finds the existing clip');
  await evaluate(() => document.querySelector('.library-game-scope button').click());
  await eventually(() => evaluate(() => document.querySelectorAll('.match-row').length === 5), 'clear game filter');
  await evaluate(() => document.querySelector('.library-search input').focus());
  await cdp('Input.insertText', {text:'決勝回合'});
  await eventually(() => evaluate(() => document.querySelectorAll('.match-row').length === 1 &&
    document.querySelector('.match-title').innerText.includes('決勝回合')), 'search finds clip by title');
  await evaluate(() => document.querySelector('.library-select button').click());
  await evaluate(() => document.querySelector('.match-row').click());
  assert.ok(await evaluate(() => !document.documentElement.dataset.rowOpened && document.querySelector('.match-row').classList.contains('ring-2')));
  await evaluate(() => document.querySelector('.library-select button').click());
  await evaluate(() => document.querySelector('.match-title').click());
  assert.equal(await evaluate(() => document.documentElement.dataset.rowOpened),'tft-one','normal row opens chosen recording');
  console.log('PASS: full Library selection, filtering and search; responsive title/evidence/actions; mixed, single-lane, empty, non-TFT, no Helper; adjacent overflow, exact counts, icon-only, hover/focus/Tab/Escape, verified tier tables and expanded labels.');
} finally {
  ws?.close();
  chrome.kill();
  await vite.close();
  const profilePath = resolve(profile);
  if (dirname(profilePath) === resolve(tmpdir()) && basename(profilePath).startsWith('owl-library-lanes-'))
    await rm(profilePath,{recursive:true,force:true,maxRetries:3,retryDelay:100}).catch(() => {});
}
