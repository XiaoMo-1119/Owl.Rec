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
const profile = await mkdtemp(join(temporary, 'owl-recording-rules-browser-'));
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
  const fixture = `http://127.0.0.1:${vitePort}/tests/recording-rules-fixture.html`;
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


  for (const language of ['zh-TW','zh-CN','en']) {
    await cdp('Page.navigate', { url: fixture+'?language='+language });
    await until(() => js("document.querySelectorAll('[data-testid=recording-mode-row]').length === 11"), 'recording rules');
    const matches = await js(`Object.fromEntries([...document.querySelectorAll('[data-testid=recording-mode-row]')].map(row=>[row.closest('.neon-edge-left').querySelector('h2').textContent, !(row.querySelectorAll('button')[row.querySelectorAll('button').length === 4 ? 0 : 1]).disabled]))`);
    assert.deepEqual(matches, { generic: false, darktide: true, tft: true, lol: true, riot_valorant: true, riot_lor: true, cs2: true, overwatch2: true, apex_legends: false, pubg: false, r6_siege: false });
    const valorantRow = await js("(() => { const card=[...document.querySelectorAll('.neon-edge-left')].find(c=>c.querySelector('h2')?.textContent==='riot_valorant' && c.querySelector('[data-testid=recording-mode-row]')); return { events:[...card.querySelectorAll('button[role=switch]')].map(b=>b.textContent.trim()), hint:card.querySelector('[data-testid=valorant-event-limit]')?.textContent }; })()");
    assert.deepEqual(valorantRow.events, {
      'zh-TW': ['回合勝利', '回合失利', '賽點 / 延長賽'],
      'zh-CN': ['回合胜利', '回合失利', '赛点 / 加时赛'],
      en: ['Round Wins', 'Round Losses', 'Match Point / Overtime'],
    }[language]);
    assert.ok(valorantRow.hint?.length > 0);
    assert.ok(await js("(() => { const row=[...document.querySelectorAll('[data-testid=recording-mode-row]')].find(row=>row.closest('.neon-edge-left').querySelector('h2').textContent==='riot_valorant'); return row.children.length===4 && row.firstElementChild.getAttribute('aria-pressed')==='true'; })()"), 'legacy VALORANT highlights select match-only; no highlights tile');
    for (const width of [1450, 1020, 900, 730, 550, 400]) {
      await cdp('Emulation.setDeviceMetricsOverride', {width,height:940,deviceScaleFactor:1.25,mobile:false});
      await js('new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)))');
      const report = await js(`[...document.querySelectorAll('[data-testid=recording-mode-row]')].map(row=>{
        const buttons=[...row.querySelectorAll('button')];
        const rects=buttons.map(b=>b.getBoundingClientRect());
        const scroll=row.parentElement;
        return {valorant:row.closest('.neon-edge-left').querySelector('h2').textContent==='riot_valorant',count:buttons.length,rows:new Set(rects.map(r=>r.top)).size,
          widthDelta: Math.max(...rects.map(r=>r.width))-Math.min(...rects.map(r=>r.width)),
          outerWidth: scroll.getBoundingClientRect().width, scrollWidth: scroll.scrollWidth, clientWidth:scroll.clientWidth};
      })`);
      assert.ok(report.every(x=>x.count===(x.valorant ? 4 : 5) && x.rows===1 && x.widthDelta<1), language+' '+width+': '+JSON.stringify(report));
      if (width===400) assert.ok(report.every(x=>x.scrollWidth>x.clientWidth && x.outerWidth<=width));
      if (width>=900) assert.ok(report.every(x=>x.scrollWidth<=x.clientWidth+1));
    }
    const result = await js(`(() => {
      const grid = document.querySelector('[data-testid=recording-mode-row]');
      const scroll = grid.parentElement;
      scroll.scrollLeft=scroll.scrollWidth;
      const target=grid.querySelector('button:last-child');
      target.click();
      return {scrollLeft:scroll.scrollLeft, right:target.getBoundingClientRect().right, scrollRight:scroll.getBoundingClientRect().right};
    })()`);
    assert.ok(result.scrollLeft>0 && result.right<=result.scrollRight+1, JSON.stringify(result));
    await until(() => js("document.querySelector('[data-testid=recording-mode-row] button:last-child').getAttribute('aria-pressed')==='true'"), 'selection persists in form');
  }
  console.log('PASS: equal recording-mode columns without wrapping, contained scrolling and selectable last mode across all three languages.');
} finally {
  socket?.close();
  for (const child of children) child.kill();
  if (dirname(resolve(profile)) === temporary && resolve(profile).startsWith(join(temporary, 'owl-recording-rules-browser-'))) {
    await rm(profile, {recursive:true,force:true,maxRetries:3,retryDelay:100}).catch(()=>{});
  }
}
