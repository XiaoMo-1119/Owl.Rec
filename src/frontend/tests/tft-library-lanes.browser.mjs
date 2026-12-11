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
const exampleArt = {
  tft: ['#1C3252','#6AA5D4','#AFDDDD','M18 37h103v37H18z M45 14h97v31H45z'],
  'tft-missing': ['#2D2447','#7763B5','#BD9FDD','M62 12h75v58H62z M12 23h39v41H12z'],
  lol: ['#243D38','#96AF72','#B2D7C0','M0 68Q40 34 82 45T157 10 M7 92Q61 58 98 58T160 44'],
  valorant: ['#362637','#BD7068','#F9B596','M0 80L76 14l17 18L38 80 M84 80l27-32 49-3v35'],
  darktide: ['#292C37','#8D825E','#CFB876','M8 0v90 M30 0v90 M120 0v90 M142 0v90 M5 60h155'],
};
function illustrativeThumb(kind) {
  const [dark, mid, accent, geometry] = exampleArt[kind];
  return `<svg xmlns="http://www.w3.org/2000/svg" width="160" height="90" viewBox="0 0 160 90">
  <defs><linearGradient id="shade"><stop stop-color="${dark}"/><stop offset="1" stop-color="#151826"/></linearGradient>
  <pattern id="lines" width="13" height="13" patternUnits="userSpaceOnUse"><path d="M0 13V0h13" fill="none" stroke="${mid}" opacity=".18"/></pattern></defs>
  <rect width="160" height="90" fill="url(#shade)"/><rect width="160" height="90" fill="url(#lines)"/>
  <path d="${geometry}" fill="${mid}" fill-opacity=".25" stroke="${mid}" stroke-width="3"/>
  <path d="M29 61h13v-8h9v-9h13v9h12v8h10 M98 28h27 M108 35h38" fill="none" stroke="${accent}" stroke-opacity=".8" stroke-width="2"/>
  <circle cx="56" cy="52" r="5" fill="${accent}"/><circle cx="95" cy="45" r="3" fill="${accent}" opacity=".65"/>
  </svg>`;
}
const vite = await createServer({ root: cwd, logLevel: 'error', server: { host: '127.0.0.1', port: Number(process.env.OWLREC_LIBRARY_FIXTURE_PORT || 0), strictPort: true },
  plugins: [{ name: 'offline-library-art', configureServer(server) {
    // One absent asset guarantees the normal fallback, even with staged art.
    // This fixture never reads a real library or downloads images.
    server.middlewares.use(async (req, res, next) => {
      const path = req.url?.split('?')[0] ?? '';
      const example = path.match(/^\/thumb\/example-(tft|tft-missing|lol|lol-empty|valorant|darktide)$/)?.[1]
        ?? (/^\/thumb\/tft-(one|trait-only|empty)$/.test(path) ? 'tft' : undefined);
      if (example === 'lol-empty') {
        res.writeHead(200, { 'Content-Type': 'image/svg+xml' }); res.end(illustrativeThumb('lol')); return;
      }
      if (example) { res.writeHead(200, { 'Content-Type': 'image/svg+xml' }); res.end(illustrativeThumb(example)); return; }
      if (path === '/tests/owlrec-logo.png') {
        res.writeHead(200, { 'Content-Type': 'image/png' }); res.end(await readFile(join(cwd,'public','owlrec-logo.png'))); return;
      }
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
    await eventually(async () => await evaluate(() => location.href) === url, 'new fixture navigation');
    await eventually(() => evaluate(() => document.readyState !== 'loading'), 'fixture page loaded');
    await eventually(() => evaluate(() => document.querySelectorAll('.match-row').length >= 5), 'real LibraryPage rows');
    if (enabled && !options.includes('&placement=') && !options.includes('&example=')) await eventually(() => evaluate(() => document.querySelectorAll('[data-testid=tft-library-summary]').length === 3 &&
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
      metaWidth:rect(q('.match-info')).width, statsX:rect(q('.match-stats')).x, statsWidth:rect(q('.match-stats')).width,
      detailsX:rect(q('.match-details')).x, detailsWidth:rect(q('.match-details')).width,
      modeFits:q('.match-type').scrollWidth <= q('.match-type').clientWidth + 1,
      summary:rect(summary)?.x, summaryEnd:rect(summary)?.right,
      button:d?.x, buttonCenter:d && d.y + d.height / 2 - r.y, label:details?.textContent.trim(),
      traits:lane('[data-testid=tft-visible-traits]'), units:lane('[data-testid=tft-visible-units]'),
      totalTraits:summary?.querySelector('.invisible > div:first-child')?.childElementCount,
      totalUnits:summary?.querySelector('.invisible > div:last-child')?.childElementCount };
  }));
  const key = (name, code) => cdp('Input.dispatchKeyEvent', {type:'keyDown',key:name,code:name,windowsVirtualKeyCode:code});
  const activateButton = async () => {
    const space = { key:' ', code:'Space', windowsVirtualKeyCode:32, nativeVirtualKeyCode:32 };
    await cdp('Input.dispatchKeyEvent', { type:'keyDown',...space,text:' ',unmodifiedText:' ' });
    await cdp('Input.dispatchKeyEvent', { type:'keyUp',...space });
  };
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
  const tooltipBox = () => evaluate(() => {
    const tip = document.querySelector('[role=tooltip]:not([hidden])');
    const trigger = tip && [...document.querySelectorAll('[data-testid=tft-visible-traits] button')]
      .find(el => el.getAttribute('aria-describedby') === tip.id);
    if (!trigger || getComputedStyle(tip).visibility === 'hidden') return null;
    const a = trigger.getBoundingClientRect(), p = tip.getBoundingClientRect();
    return { name:trigger.getAttribute('aria-label'), y:a.top, x:a.left, right:a.right, height:a.height,
      tipTop:p.top, tipBottom:p.bottom, tipLeft:p.left, tipRight:p.right, scrollTop:tip.scrollTop,
      maxScroll:tip.scrollHeight-tip.clientHeight,
      inView:p.left>=0 && p.top>=0 && p.right<=document.documentElement.clientWidth+1 && p.bottom<=innerHeight+1 };
  });
  const assertAbove = (name) => eventually(async () => {
    const box = await tooltipBox();
    return box?.name.startsWith(name) && box.inView && Math.abs(box.y - box.tipBottom - 6) < 1 && box;
  }, name + ': tooltip stays immediately above its own icon');
  const inspectVisibleTrait = label => eventually(async () => {
    const selector = JSON.stringify('[data-testid=tft-visible-traits] button[aria-label^="' + label + '"]');
    const { result } = await cdp('Runtime.evaluate', { expression: `(() => {
      const badge = document.querySelector(${selector});
      if (!badge) return false;
      badge.focus({ preventScroll:true });
      badge.click();
      return true;
    })()`, returnByValue:true });
    return result.value;
  }, 'visible trait after lane resize: ' + label);
  const moveToFirstTrait = async () => {
    const point = await evaluate(() => {
      const r = document.querySelector('[data-testid=tft-visible-traits] button').getBoundingClientRect();
      return { x:Math.floor(r.x+r.width/2), y:Math.floor(r.y+r.height/2) };
    });
    await cdp('Input.dispatchMouseEvent', { type:'mouseMoved', ...point });
    return point;
  };
  // The actual Library receives inert, verified content via the synthetic WebView bridge.
  // Unknown metadata, mismatched native responses and an absent Helper must retain the stock path.
  await cdp('Emulation.setDeviceMetricsOverride',{width:1422,height:710,deviceScaleFactor:1,mobile:false});
  const championTitle = () => evaluate(() => document.querySelector('[data-testid=tft-visible-units] [data-testid=tft-library-champion]')?.dataset.owlTip);
  const readLog = () => evaluate(() => JSON.parse(document.documentElement.dataset.contentReads ?? '[]'));
  const publishedScope = {setNumber:19,gamePatch:'16.24'};
  await load(true, '&immediateTraits=1&language=en');
  const traitAppeared = () => evaluate(() =>
    !!document.querySelector('[data-testid=tft-visible-traits] button[aria-label^="Late Board Trait"]'));
  assert.equal(await traitAppeared(), false);
  assert.equal(await evaluate(() => document.documentElement.dataset.tftRequests), '1');
  await evaluate(() => window.dispatchEvent(new Event('fixture:boardArrived')));
  await eventually(traitAppeared, 'a late clip:updated board refreshes the Library without any OCR completion event');
  assert.equal(await evaluate(() => document.documentElement.dataset.tftRequests), '2');
  assert.equal(await evaluate(() => document.documentElement.dataset.unexpectedAnalysis), undefined);
  await load(true, '&content=exact&language=en');
  await eventually(async () => (await championTitle())?.includes('Reference Nunu r1'), 'localized champion from exact pack');
  assert.match(await championTitle(), /Synthetic ability/);
  await moveToFirstTrait();
  await eventually(async () => (await tooltipText())?.includes('Signed fixture tier r1'), 'signed trait in real row');
  assert.match(await tooltipText(), /game patch 16\.24 · data r1/);
  assert.deepEqual(await readLog(),[publishedScope], 'one local read shared by all matching cards, no read for unknown trait-only clip');
  await evaluate(() => window.dispatchEvent(new Event('fixture:nextContent')));
  await eventually(async () => (await tooltipText())?.includes('Signed fixture tier r2') && (await championTitle())?.includes('Reference Nunu r2'), 'visible trait and champion refresh in place');
  assert.deepEqual(await readLog(),[publishedScope,publishedScope]);
  await evaluate(() => document.querySelector('[data-testid=tft-library-summary] button[aria-expanded]').click());
  await eventually(() => evaluate(() => [...document.querySelectorAll('[data-testid=tft-board-grid] span[data-owl-tip]')].some(el => el.dataset.owlTip === 'Synthetic ability' && el.textContent === 'Reference Nunu r2')), 'expanded board uses same pack without replacing stars or item IDs');
  assert.equal((await readLog()).length,2);
  for (const scenario of ['split','unknown','mismatch']) {
    await load(true, '&content='+scenario+'&language=en');
    await moveToFirstTrait();
    await eventually(async () => (await tooltipText())?.includes('120%'), 'stock curated tier table for '+scenario);
    assert.doesNotMatch(await tooltipText(), /Signed fixture/);
    assert.equal((await championTitle()).includes('Reference Nunu'), scenario==='split', 'board has its own scope: '+scenario);
    assert.equal((await readLog()).length,scenario==='unknown'?0:1);
  }
  await load(false, '&content=exact');
  assert.deepEqual(await readLog(),[]);
  await load(true, '&details=tier-effects&evidence=final-board&language=en');
  await moveToFirstTrait();
  await eventually(async () => (await tooltipText())?.includes('Derived from the final board'),
    'roster-derived Library tooltip explicitly identifies its source');
  await load(true, '&details=tier-effects&evidence=kda-board&language=en');
  await moveToFirstTrait();
  await eventually(async () => (await tooltipText())?.includes('Final board total: 13★'),
    'real Library tooltip names the K/DA total from the board');
  assert.match(await evaluate(() =>
    document.querySelector('[role=tooltip]:not([hidden]) tr[aria-current=true] th')?.textContent ?? ''), /^13\b/);
  await load(true, '&details=tier-effects&evidence=pentakill-board');
  await moveToFirstTrait();
  await eventually(async () => (await tooltipText())?.includes('已開啟'), 'active tier label on the library badge');
  assert.deepEqual(await evaluate(() => {
    const trigger = document.querySelector('[data-testid=tft-visible-traits] button');
    const tip = document.getElementById(trigger.getAttribute('aria-describedby'));
    return [...tip.querySelectorAll('tr[aria-current=true]')]
      .map(row => [row.cells[0].firstChild.textContent, getComputedStyle(row).backgroundColor, row.innerText.includes('35% → 40%')]);
  }),
    [['7', 'rgb(34, 61, 80)', true]], 'only the reached Pentakill 7 row is shaded');
  const reviewUrl = base+'/tests/tft-library-fixture.html?plugin=ready&content=exact&preview=contentReview&language=en';
  await cdp('Page.navigate',{url:reviewUrl});
  await eventually(() => evaluate(() => document.body.innerText.includes('Verified augment r1')), 'enriched augment in standalone review');
  const readCount = () => evaluate(() => JSON.parse(document.documentElement.dataset.reviewMethods).filter(x=>x==='tft-augments:review').length);
  const firstReviewReads=await readCount();
  await evaluate(() => window.dispatchEvent(new Event('fixture:otherContent'))); await delay(70);
  assert.equal(await readCount(), firstReviewReads,'no refresh for another patch');
  await evaluate(() => window.dispatchEvent(new Event('fixture:nextContent')));
  await eventually(() => evaluate(() => document.body.innerText.includes('Verified augment r2')), 'already open review re-reads host text');
  assert.equal(await readCount(), firstReviewReads+1);
  assert.ok(await evaluate(() => !JSON.parse(document.documentElement.dataset.reviewMethods).includes('tft-augments:reanalyze')));
  console.log('PASS: exact-scope signed references in Library; revision 1→2 in place; invalid/legacy/split/no-Helper safe');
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
    assert.ok(mixed.modeFits,'keep recording mode readable beside the age');
    for (const r of rows) {
      near(r.tail, mixed.tail, 'file actions aligned across games'); near(r.meta, mixed.meta,'same metadata start');
      near(r.statsX, mixed.statsX, 'TFT placement and other-game KDA share a column');
      near(r.statsWidth, mixed.statsWidth, 'same responsive stats-lane width');
      near(r.detailsX, mixed.detailsX, 'all games share the same event start');
      near(r.detailsWidth, mixed.detailsWidth, 'same evidence width even when an entire lane is empty');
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
      assert.ok(mixed.metaWidth >= 180 && mixed.metaWidth <= 192, 'readable title width without pushing the stats right');
      assert.ok(mixed.detailsWidth > 650, 'desktop event track benefits from reclaiming file-size and fixed-title width');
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
      rows: [...tip.querySelectorAll('tbody tr')].map(row => [...row.cells].map(cell => cell.firstChild?.textContent)),
      marked: tip.querySelector('[aria-current=true] th')?.textContent,
    };
  });
  assert.deepEqual(frontman.rows.map(row => row.slice(1)), [['15%', '25%'], ['22%', '40%'], ['35%', '60%']]);
  assert.match(frontman.marked, /2.*與影片辨識數量相符/);
  assert.match(await tooltipText(), /100.*生命/);
  assert.match(await tooltipText(), /參考效果，不是對局實測值/);
  await assertAbove('主唱');
  if (screenshots) {
    const { data } = await cdp('Page.captureScreenshot',{format:'png'});
    await writeFile(join(screenshots,'library-frontman-effect.png'),Buffer.from(data,'base64'));
  }
  // Real pointer hover on the longer of the reported tooltips. More empty
  // space below the first row is not permission to flip down.
  const pentakillPoint = await evaluate(() => {
    const r = document.querySelector('[data-testid=tft-visible-traits] [aria-label^="殺五社"]').getBoundingClientRect();
    return {x:r.x+r.width/2,y:r.y+r.height/2};
  });
  await cdp('Input.dispatchMouseEvent',{type:'mouseMoved',...pentakillPoint});
  const pentakill = await assertAbove('殺五社');
  assert.ok(pentakill.maxScroll > 0 && pentakill.y < 710/2, 'long first-row note must scroll above, never expand below');
  if (screenshots) {
    const { data } = await cdp('Page.captureScreenshot',{format:'png'});
    await writeFile(join(screenshots,'library-pentakill-above.png'),Buffer.from(data,'base64'));
  }
  const inside = {x:(pentakill.tipLeft+pentakill.tipRight)/2,y:pentakill.tipBottom-12};
  await cdp('Input.dispatchMouseEvent',{type:'mouseMoved',...inside});
  await cdp('Input.dispatchMouseEvent',{type:'mouseWheel',deltaX:0,deltaY:130,...inside});
  await eventually(async () => (await tooltipBox())?.scrollTop > 0, 'pointer can enter the tooltip and wheel through the trait table');
  assert.equal((await assertAbove('殺五社')).y,pentakill.y, 'scroll does not move the clip');
  await evaluate(() => [...document.querySelectorAll('[data-testid=tft-visible-traits] [aria-label^="主唱"]')].at(-1).focus({preventScroll:true}));
  assert.equal((await assertAbove('主唱')).maxScroll,0, 'lower row keeps the full short description above without a scrollbar');
  await evaluate(() => document.querySelector('[aria-label^="K/DA"]').focus());
  await eventually(async () => (await tooltipText())?.includes('10% → 8%'), 'K/DA separates 19.1 launch and the Dec 8 value');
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
  await cdp('Emulation.setDeviceMetricsOverride',{width:375,height:392,deviceScaleFactor:1,mobile:false});
  await load(true, '&details=all-effects');
  await inspectVisibleTrait('K/DA');
  await eventually(() => evaluate(() => !!document.querySelector('[role=tooltip] [data-testid=tft-trait-hotfix]')),
    'long star-tier tooltip opens');
  assert.ok(await evaluate(() => {
    const tip = document.querySelector('[role=tooltip]');
    return tip.scrollHeight > tip.clientHeight;
  }), 'long star-tier tooltip is scrollable');
  assert.ok(await evaluate(() => {
    const tip = document.querySelector('[role=tooltip]'), box = tip.getBoundingClientRect();
    return tip.innerText.includes('星等') &&
      tip.innerText.includes('10% → 8%') && !tip.querySelector('[aria-current=true]') &&
      box.left >= 0 && box.top >= 0 && box.right <= innerWidth && box.bottom <= innerHeight;
  }), 'clamped star tooltip does not claim an observed unit tier');
  if (screenshots) {
    const { data } = await cdp('Page.captureScreenshot',{format:'png'});
    await writeFile(join(screenshots,'library-kda-375.png'),Buffer.from(data,'base64'));
  }
  await key('End',35);
  assert.ok(await evaluate(() => document.activeElement.getAttribute('aria-label').startsWith('K/DA') &&
    document.querySelector('[role=tooltip]').scrollTop > 0), 'keyboard can reach the bottom while retaining the anchor');
  if (screenshots) {
    const { data } = await cdp('Page.captureScreenshot',{format:'png'});
    await writeFile(join(screenshots,'library-kda-375-bottom.png'),Buffer.from(data,'base64'));
  }
  await key('Escape',27);
  await eventually(async () => !(await tooltipText()), 'long tooltip still dismisses with Escape');

  // Expose the upper edge by scrolling the fixture's outer host. The Library
  // component, badge, clipped rails, tooltip portal and pointer events are real.
  await evaluate(() => {
    document.body.style.overflow = document.documentElement.style.overflow = 'visible';
    const spacer = document.createElement('div');
    spacer.style.height = '100vh'; document.body.append(spacer);
    const badge = document.querySelector('[data-testid=tft-visible-traits] button');
    window.scrollBy(0, badge.getBoundingClientRect().top - 4);
  });
  await moveToFirstTrait();
  const dock = await eventually(async () => {
    const box = await tooltipBox();
    return box?.name.startsWith('K/DA') && box.y >= 0 && box.y < 10 && box.inView && box.tipTop <= box.y &&
      (box.tipRight <= box.x || box.tipLeft >= box.right) && box;
  }, 'flush-top icon opens a compact top-docked tooltip beside the icon, not below it');
  assert.ok(dock.maxScroll > 0 && dock.tipBottom-dock.tipTop < 200);
  if (screenshots) {
    const { data } = await cdp('Page.captureScreenshot',{format:'png'});
    await writeFile(join(screenshots,'library-top-edge-375.png'),Buffer.from(data,'base64'));
  }
  await key('End',35);
  await eventually(async () => {
    const box = await tooltipBox();
    return box?.y === dock.y && box.scrollTop >= box.maxScroll - 1;
  }, 'top-docked reference scrolls through the footer without moving the badge or losing focus');
  await evaluate(() => window.scrollTo(0,0));
  const restored = await assertAbove('K/DA');
  assert.ok(restored.y > dock.y && restored.scrollTop > 0, 'same open reference follows host scroll without resetting reading position');
  await key('Home',36);
  assert.equal((await tooltipBox()).scrollTop,0);
  await key('Escape',27);
  await eventually(async () => !(await tooltipText()), 'narrow reference still closes with Escape');
  console.log('PASS: short and tall trait notes above their own badges; first-row Pentakill y=' +
    pentakill.y.toFixed(1) + ', tooltip bottom=' + pentakill.tipBottom.toFixed(1) +
    '; 375px top-edge badge y=' + dock.y.toFixed(1) + ', top-docked reader y=' + dock.tipTop.toFixed(1) +
    '; real hover, wheel, scroll tracking, Home/End and Escape.');
  await load(true, '&details=all-effects');

  await cdp('Emulation.setDeviceMetricsOverride',{width:500,height:520,deviceScaleFactor:1,mobile:false});
  await inspectVisibleTrait('合成波');
  await eventually(async () => (await tooltipText())?.includes('50% → 40%'), 'unique effect exposes exact shield changes');
  assert.ok(await evaluate(() => {
    const tip = document.querySelector('[role=tooltip]');
    return tip.innerText.includes('6 秒 → 4 秒') && !tip.innerText.includes('數量：1') &&
      !tip.querySelector('table') && !!tip.querySelector('dl');
  }), 'unique effect is an explanation, never a synthetic tier');
  if (screenshots) {
    const { data } = await cdp('Page.captureScreenshot',{format:'png'});
    await writeFile(join(screenshots,'library-synthwave-500.png'),Buffer.from(data,'base64'));
  }
  await cdp('Emulation.setDeviceMetricsOverride',{width:1422,height:710,deviceScaleFactor:1,mobile:false});
  await inspectVisibleTrait('神祕樂器');
  await eventually(async () => (await tooltipText())?.includes('非獨立的人數羈絆'), 'related mechanic explained without its own tier');
  assert.ok(await evaluate(() => !document.querySelector('[role=tooltip] table')));
  await inspectVisibleTrait('電子舞曲');
  await eventually(async () => (await tooltipText())?.includes('50／75／115%'), 'single regular tier has both champion-specific effects');
  assert.ok((await tooltipText()).includes('15%'));
  await load(false);
  assert.equal(await evaluate(() => document.querySelectorAll('[data-testid=tft-library-summary],.match-row--tft').length),0);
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

  for (const [width,locale,enabled,third,sixth,lol] of [
    [1422,'zh-TW',true,'第 3 名','第 6 名','勝利'], [500,'en',true,'3rd','6th','VICTORY'],
    [375,'zh-CN',true,'第 3 名','第 6 名','胜利'], [820,'en',false,'3rd','6th','VICTORY'],
  ]) {
    await cdp('Emulation.setDeviceMetricsOverride',{width,height:710,deviceScaleFactor:1,mobile:false});
    await load(enabled, `&placement=1&language=${locale}`);
    await eventually(() => evaluate(() => document.querySelectorAll('[data-testid=tft-library-placement]').length === 2), 'canonical current and sibling placement');
    await eventually(async () => enabled === await evaluate(() => Boolean(document.querySelector('[data-testid=tft-library-summary]'))), 'optional summary follows Helper state');
    const placement = await evaluate(() => [...document.querySelectorAll('.match-row')].map(row => {
      const q = selector => row.querySelector(selector);
      const place = q('[data-testid=tft-library-placement]');
      const lane = q('.match-stats').getBoundingClientRect(), card = row.getBoundingClientRect(), badge = place?.getBoundingClientRect();
      return { name:q('.match-title span').textContent, game:q('.match-game').textContent.trim(),
        stats:q('.match-stats').textContent.trim(), rank:place?.textContent, tooltip:place?.dataset.libraryTip, x:lane.x, width:lane.width,
        center:badge && badge.y + badge.height / 2 - (card.y + card.height / 2), fits:!badge ||
          (badge.left >= lane.left && badge.right <= lane.right && lane.right <= q('.match-tail').getBoundingClientRect().left && card.right <= innerWidth) };
    }));
    const primary = placement.find(row=>row.name==='自訂標題 · 第 8 名');
    const merged = placement.find(row=>row.name==='同場精華片段');
    const league = placement.find(row=>row.name==='一般遊戲的事件列');
    assert.ok(primary && merged && league, JSON.stringify(placement));
    assert.equal(primary.rank,third);
    assert.equal(merged.rank,sixth,'same-match highlight can read the saved end result from its sibling');
    assert.equal(primary.tooltip,locale==='en' ? `${third} place`:undefined);
    assert.ok(!placement.some(row=>row.name==='同場含結局的片段'),'shared match still renders exactly one row');
    assert.ok(placement.filter(row=>row.rank).length===2 && placement.every(row=>row.fits));
    for (const row of [primary,merged]) {
      assert.ok(Math.abs(row.x-league.x)<1 && Math.abs(row.width-league.width)<1 && Math.abs(row.center)<1,
        `TFT rank remains centered in the same KDA lane at ${width}: ${JSON.stringify(row)}`);
    }
    for (const row of placement.filter(row=>row!==league)) assert.doesNotMatch(row.game + row.stats,/勝利|胜利|勝出|败|敗|VICTORY|DEFEAT/);
    assert.equal(league.stats,`8/2/11${lol}`, 'LoL KDA and victory unchanged');
    if (screenshots && enabled && width !== 375) {
      const { data } = await cdp('Page.captureScreenshot',{format:'png'});
      await writeFile(join(screenshots,`library-rank-${width}.png`),Buffer.from(data,'base64'));
    }
  }

  for (const [width, height, enabled] of [[1422,1000,true],[1422,1000,false],[500,1010,true],[500,1010,false],[375,1010,true],[375,1010,false]]) {
    await cdp('Emulation.setDeviceMetricsOverride',{width,height,deviceScaleFactor:1,mobile:false});
    await load(enabled, '&example=uniformCards' + (width < 900 ? '&compact=1' : ''));
    if (enabled) await eventually(() => evaluate(() =>
      document.querySelectorAll('[data-testid=tft-library-summary]').length === 2), 'uniform example contains both TFT evidence cases');
    const data = await evaluate(() => [...document.querySelectorAll('.match-row')].map(row => {
      const q = s => row.querySelector(s), rect = element => element?.getBoundingClientRect();
      const coords = el => {
        const r = rect(el); return r && { left:r.left, top:r.top, right:r.right, bottom:r.bottom, width:r.width, height:r.height };
      };
      const title = q('.match-title span'), size = q('.match-size'), box = rect(row);
      const visible = [...row.querySelectorAll('.match-event,.match-more')].filter(element => rect(element).width > 0);
      return {
        title:title.textContent, titleTooltip:title.dataset.libraryTip, titleTruncates:title.scrollWidth > title.clientWidth,
        boxes:Object.fromEntries(['info','stats','details','tail','actions','size'].map(part => [part, coords(q('.match-'+part))])),
        card:coords(row), size:size.textContent.trim(), iconless: !q('[data-testid=tft-library-summary]'),
        rank:q('[data-testid=tft-library-placement]')?.textContent, score:q('.match-score')?.textContent.replace(/\s+/g,''),
        buttons:[...row.querySelectorAll('.match-actions button')].map(b => ({ ...coords(b), name:b.getAttribute('aria-label'),
          disabled:b.disabled })), events:visible.filter(e => e.classList.contains('match-event')).map(coords),
        overflow:visible.find(e=>e.classList.contains('match-more'))?.getAttribute('aria-label'),
        eventFits:visible.every(e => rect(e).right <= rect(q('.match-details')).right + 1 &&
          rect(e).top >= box.top && rect(e).bottom <= box.bottom),
      };
    }));
    assert.equal(data.length, 7);
    assert.equal(data.filter(r => !r.iconless).length, enabled ? 2 : 0);
    assert.equal(data.find(r=>r.title.startsWith('心鋼之聲')).rank, '第 3 名');
    assert.equal(data.find(r=>r.title.startsWith('霓虹町')).score, '16/12/5');
    const anchor = data[0], long = data.find(r => r.title.startsWith('下路雙排')), empty = data.find(r => r.title.startsWith('沒有事件'));
    assert.ok(long.titleTruncates && long.title === long.titleTooltip);
    assert.ok(long.overflow?.split('\n').length >= 13 && long.events.length > 0, JSON.stringify(long));
    assert.ok(long.events.length >= (width >= 900 ? 11 : width === 500 ? 3 : 1), 'room for ordinary event badges');
    assert.equal(empty.events.length, 0);
    assert.equal(empty.overflow, undefined);
    assert.ok(empty.buttons[1].disabled);
    for (const r of data) {
      const { info,stats,details,tail,actions,size } = r.boxes;
      for (const part of ['info','stats','details','tail','actions']) {
        const target = anchor.boxes[part];
        assert.ok(Math.abs(r.boxes[part].left - target.left) <= 1 && Math.abs(r.boxes[part].width - target.width) <= 1,
          `column ${part} doesn't drift: ${width}px, Helper=${enabled}, ${r.title}`);
      }
      assert.ok(tail.width <= 85 && info.right <= stats.left && stats.left - info.right <= 12
        && stats.right <= details.left && details.right <= tail.left && tail.right < r.card.right,
        `stable title/stat/event/action order with narrow rail at ${width}: ${JSON.stringify(r.boxes)}`);
      assert.ok(size.top >= actions.bottom && size.left >= tail.left && size.right <= tail.right
        && size.height >= 11 && /[\d.]+ (?:KB|MB|GB)$/.test(r.size), 'size lives below icons and stays visible');
      assert.ok(r.buttons.every(b=>b.width >= 26 && b.height >= 26 && b.name) && r.eventFits, 'action hitboxes and clips stay inside the row');
    }
    if (screenshots && width !== 375) {
      await evaluate(() => Promise.race([
        Promise.all([...document.querySelectorAll('.match-row img')].filter(img=>img.offsetWidth).map(img=>img.decode().catch(()=>{}))),
        new Promise(resolve => setTimeout(resolve, 500)),
      ]));
      const { data } = await cdp('Page.captureScreenshot',{format:'png'});
      await writeFile(join(screenshots,`library-uniform-${width}-${enabled ? 'helper' : 'no-helper'}.png`),Buffer.from(data,'base64'));
    }
    console.log(`Shared columns ${width}px Helper=${enabled}: title ${Math.round(anchor.boxes.info.width)}, stats ${Math.round(anchor.boxes.stats.width)}, events ${Math.round(anchor.boxes.details.width)}, actions ${anchor.boxes.tail.width}; ordinary events ${long.events.length}+overflow`);
    if (width === 375 && !enabled) {
      await evaluate(() => document.querySelector('.match-row .match-actions button').focus());
      await activateButton();
      await eventually(() => evaluate(() => document.documentElement.dataset.favorite === 'tft-one'), 'keyboard favorites the correct clip');
      await key('Tab',9);
      assert.ok(await evaluate(() => document.activeElement === document.querySelectorAll('.match-row .match-actions button')[1]));
      await activateButton();
      await eventually(() => evaluate(() => document.documentElement.dataset.copied === 'tft-one'), 'keyboard copies the correct clip');
      await key('Tab',9);
      await activateButton();
      await eventually(() => evaluate(() => document.documentElement.dataset.deleted === 'tft-one'), 'keyboard deletes the correct synthetic clip');
      assert.ok(await evaluate(() => !document.documentElement.dataset.rowOpened));
    }
  }
  await load(false, '&example=uniformCards&compact=1&trash=1');
  assert.ok(await evaluate(() => [...document.querySelectorAll('.match-row')].every(row => {
    const rect = selector => row.querySelector(selector).getBoundingClientRect();
    return rect('.match-actions').bottom <= rect('.match-size').top &&
      rect('.match-size').bottom <= rect('.match-expiry').top && rect('.match-expiry').bottom <= row.getBoundingClientRect().bottom;
  })), 'trash keeps restore/delete, size and expiry visible at 375px');
  await evaluate(() => document.querySelector('.match-row .match-actions button').click());
  await eventually(() => evaluate(() => !!document.documentElement.dataset.restored &&
    !document.documentElement.dataset.rowOpened), 'restore action still reaches its original handler');

  for (const [width,language,enabled,ranked,normal,rankedTip] of [
    [1422,'zh-TW',true,'積分','一般','積分模式'], [500,'zh-TW',false,'積分','一般','積分模式'],
    [375,'zh-CN',true,'排位','普通','排位模式'], [375,'en',false,'Ranked','Normal','Ranked TFT match'],
  ]) {
    await cdp('Emulation.setDeviceMetricsOverride',{width,height:1010,deviceScaleFactor:1,mobile:false});
    await load(enabled, `&example=uniformCards&queueMode=1&language=${language}` + (width < 900 ? '&compact=1' : ''));
    await eventually(() => evaluate(() => document.querySelectorAll('[data-testid=tft-library-queue-mode]').length === 2),
      'two canonically classified TFT rows');
    if (enabled) await eventually(() => evaluate(() =>
      document.querySelectorAll('[data-testid=tft-library-summary]').length === 2), 'separate optional TFT artwork state');
    const queues = await evaluate(() => [...document.querySelectorAll('.match-row')].map(row => {
      const game = row.querySelector('.match-game'), badge = game.querySelector('[data-testid=tft-library-queue-mode]');
      const q = badge?.getBoundingClientRect(), name = game.querySelector('span[data-tip-clipped]')?.getBoundingClientRect();
      const type = row.querySelector('.match-recording').getBoundingClientRect(), cell = game.getBoundingClientRect();
      const details = row.querySelector('.match-details').getBoundingClientRect();
      return {
        name:row.querySelector('.match-title span').textContent, label:badge?.textContent, title:badge?.dataset.libraryTip,
        fit:!q || name.right <= q.left && q.right <= cell.right + 0.5 && q.bottom <= type.top,
        start:details.left, end:details.right, type: row.querySelector('.match-type').textContent,
        age: row.querySelector('time').textContent,
      };
    }));
    const rankedRow = queues.find(r=>r.name.startsWith('心鋼之聲'));
    const normalRow = queues.find(r=>r.name.startsWith('爵士樂'));
    assert.equal(rankedRow.label, ranked);
    assert.equal(normalRow.label, normal);
    assert.equal(rankedRow.title, rankedTip);
    for (const row of queues) {
      assert.ok(row.fit && row.type && row.age, `queue on the game line and not displacing time: ${width}, ${row.name}`);
      assert.ok(Math.abs(row.start-rankedRow.start) < 1 && Math.abs(row.end-rankedRow.end) < 1,
        'mode label does not move the shared evidence column');
    }
    assert.equal(queues.filter(r=>r.label).length, 2, 'unverified TFT and the stale non-TFT projection stay unlabelled');
    if (!enabled) assert.equal(await evaluate(() => !!document.documentElement.dataset.tftRequests), false);
    if (screenshots && language === 'zh-TW') {
      await evaluate(() => Promise.race([
        Promise.all([...document.querySelectorAll('.match-row img')].filter(img=>img.offsetWidth).map(img=>img.decode().catch(()=>{}))),
        new Promise(resolve => setTimeout(resolve, 500)),
      ]));
      const { data } = await cdp('Page.captureScreenshot',{format:'png'});
      await writeFile(join(screenshots,`library-tft-queue-${width}.png`),Buffer.from(data,'base64'));
    }
  }
  console.log('PASS: normal/ranked labels beside the TFT game name, independent of the recording type, optional Helper, and shared geometry.');
  if (screenshots) {
    await cdp('Emulation.setDeviceMetricsOverride',{width:1510,height:820,deviceScaleFactor:1,mobile:false});
    await load(false,'&example=withoutHelper&language=zh-TW');
    await eventually(() => evaluate(() => document.querySelectorAll('.match-thumb img').length===5 &&
      [...document.querySelectorAll('.match-thumb img')].every(img=>img.complete && img.naturalWidth>0)), 'all five offline synthetic thumbnails');
    assert.ok(await evaluate(() => document.querySelector('aside')?.textContent.includes('Owl.Rec') &&
      document.querySelector('[data-testid=tft-library-placement]')?.textContent==='第 3 名' &&
      document.querySelectorAll('[data-testid=tft-library-placement]').length===1 &&
      !document.querySelector('[data-testid=tft-library-summary]') && !document.documentElement.dataset.tftRequests &&
      document.body.innerText.includes('VALORANT') && document.body.innerText.includes('8/2/11') &&
      document.body.innerText.includes('Warhammer 40,000: Darktide') &&
      [...document.querySelectorAll('.match-row')].every(row=>row.getBoundingClientRect().bottom<=innerHeight)));
    const { data } = await cdp('Page.captureScreenshot',{format:'png'});
    await writeFile(join(screenshots,'Owl.Rec-影片庫-未安裝TFT輔助-示意.png'),Buffer.from(data,'base64'));
  }
  await cdp('Emulation.setDeviceMetricsOverride',{width:1450,height:980,deviceScaleFactor:1,mobile:false});
  for (const language of ['zh-TW', 'zh-CN', 'en']) {
    for (const width of [1450, 900, 500]) {
      await cdp('Emulation.setDeviceMetricsOverride',{width,height:980,deviceScaleFactor:1,mobile:false});
      await load(false, '&leagueProof=1&language='+language+(width===500?'&compact=1':''));
      const layout = await eventually(() => evaluate(() => {
        const rail=document.querySelector('.match-events--league');
        if (!rail) return null;
        const bounds=rail.getBoundingClientRect();
        const visible=[...rail.children].filter(el=>el.getBoundingClientRect().width>0);
        const all=visible.map(el=>el.getBoundingClientRect());
        return {gap:getComputedStyle(rail).columnGap,
          fits:all.every(r=>r.right<=bounds.right+.5 && r.top>=bounds.top-.5 && r.bottom<=bounds.bottom+.5),
          gaps:all.slice(1).flatMap((rect,i)=>rect.top===all[i].top?[rect.left-all[i].right]:[]),
          widths:visible.filter(el=>el.matches('[data-testid=league-library-multikill]')).map(el=>el.getBoundingClientRect().width)};
      }), 'League multikill library fixture');
      assert.equal(layout.gap,'4px');
      assert.ok(layout.fits && layout.gaps.every(gap=>Math.abs(gap-4)<.6), JSON.stringify({language,width,layout}));
      if (width===1450) assert.ok(layout.widths.length===5 && new Set(layout.widths).size>1, JSON.stringify({language,width,layout}));
    }
  }
  console.log('PASS: League multikill badges use intrinsic widths and their original 4px gap, without covering adjacent card content.');
  await cdp('Emulation.setDeviceMetricsOverride',{width:1450,height:980,deviceScaleFactor:1,mobile:false});
  await load(false,'&valorantPortraitProof=1&language=zh-TW');
  const valCards = await eventually(() => evaluate(async () => {
    const rows = [...document.querySelectorAll('.match-row')];
    const match = title => rows.find(row=>row.textContent.includes(title));
    const confirmed = match('Confirmed VALORANT fixture');
    const unknown = match('Unconfirmed VALORANT fixture');
    if (!confirmed || !unknown) return null;
    const img = confirmed.querySelector('.match-character img');
    return {
      name: confirmed.querySelector('[data-testid=library-character-label]')?.textContent ?? null,
      alt: img?.alt ?? null, src: img?.getAttribute('src') ?? null,
      unknownName: unknown.querySelector('[data-testid=library-character-label]')?.textContent ?? null,
      unknownGame: unknown.querySelector('.match-character [role=img]')?.getAttribute('aria-label') ?? null,
    };
  }),'VALORANT portrait/name fixture and unknown fallback');
  assert.deepEqual(valCards, {
    name: 'Jett', alt: 'Jett', src: 'https://media.valorant-api.com/agents/add6443a-41bd-e414-f6ad-e58d267f4e95/displayicon.png',
    unknownName: null, unknownGame: 'VALORANT',
  });
  console.log('PASS: VALORANT saved agent renders an exact portrait and name; unknown identity uses only the game icon.');
  console.log('PASS: canonical current and grouped TFT rank in the LoL column, distinct localized ordinal, no rank guessed from custom titles/results/conflicts, narrow and absent Helper, no change in LoL outcome/KDA.');
  console.log('PASS: shared mixed-game column geometry, long/empty/dense evidence, always-visible size below the same three actions, overflow, keyboard activation and trash controls.');
  console.log('PASS: full Library selection, filtering and search; responsive title/evidence/actions; mixed, single-lane, empty, non-TFT, no Helper; adjacent overflow, exact counts, icon-only, hover/focus/Tab/Escape, verified tier tables and expanded labels.');
} finally {
  ws?.close();
  chrome.kill();
  await vite.close();
  const profilePath = resolve(profile);
  if (dirname(profilePath) === resolve(tmpdir()) && basename(profilePath).startsWith('owl-library-lanes-'))
    await rm(profilePath,{recursive:true,force:true,maxRetries:3,retryDelay:100}).catch(() => {});
}
