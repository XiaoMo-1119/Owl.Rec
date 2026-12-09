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
const profile = await mkdtemp(join(temporary, 'owl-darktide-browser-'));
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
  const fixture = `http://127.0.0.1:${vitePort}/tests/darktide-badges-fixture.html`;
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


  await cdp('Page.navigate', {url: fixture});
  await until(() => js("document.querySelectorAll('[data-clip]').length === 12"), 'Darktide badges');
  const rows = await js("Array.from(document.querySelectorAll('[data-clip]')).map(x=>{const badge=x.querySelector('[data-darktide-class]');return {role:badge?.dataset.darktideClass ?? null,label:badge?.getAttribute('aria-label') ?? null,path:badge?.querySelector('path')?.getAttribute('d') ?? null,remote:[...x.querySelectorAll('img')].some(i=>i.src.startsWith('https:'))};})");
  assert.deepEqual(rows.slice(0,8).map(row=>row.role), ['veteran','zealot','psyker','ogryn','adamant','broker','cryptic','dauntless']);
  assert.equal(new Set(rows.slice(0,8).map(row=>row.path)).size, 8);
  assert.ok(rows.slice(0,10).every(row=>row.path && !row.remote));
  assert.ok(rows.slice(6,7).concat(rows.slice(8,10)).every(row=>row.role==='cryptic' && row.label==='護教軍'));
  assert.ok(rows.slice(10).every(row=>!row.role));
  console.log('PASS: all 8 distinct built-in Darktide badges, Skitarii aliases and unknown-class fallback.');
} finally {
  socket?.close();
  for (const child of children) child.kill();
  if (dirname(resolve(profile)) === temporary && resolve(profile).startsWith(join(temporary, 'owl-darktide-browser-'))) {
    await rm(profile, {recursive:true,force:true,maxRetries:3,retryDelay:100}).catch(()=>{});
  }
}
