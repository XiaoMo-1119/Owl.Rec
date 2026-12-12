// node tests/editor-fullscreen.browser.mjs (Node 22+, npm ci, Chromium, FFmpeg).
// Uses the real EditorPage, a temporary Chromium profile and a generated video.
import assert from 'node:assert/strict';
import { execFileSync, spawn } from 'node:child_process';
import { once } from 'node:events';
import { createServer as createPortProbe } from 'node:net';
import { existsSync } from 'node:fs';
import { mkdir, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';

const cwd = fileURLToPath(new URL('../', import.meta.url));
const ffmpeg = resolve(cwd, '../../tools/ffmpeg/ffmpeg.exe');
const chrome = process.env.OWLREC_CHROME ?? 'C:/Program Files/Google/Chrome/Application/chrome.exe';
const temp = resolve(tmpdir());
const work = await mkdtemp(join(temp, 'owlrec-editor-fullscreen-'));
const screenshots = process.env.OWLREC_SCREENSHOTS;
const idle = () => delay(2800); // 2.4s inactivity plus the fade, with scheduling slack.
let browser, server, socket;
async function until(probe, label, ms = 7000) {
  const end = Date.now() + ms;
  while (Date.now() < end) {
    const result = await probe();
    if (result) return result;
    await delay(45);
  }
  throw new Error('Timed out: ' + label);
}
const pending = new Map();
let sequence = 0;
function cdp(method, params = {}) {
  return new Promise((resolve, reject) => {
    const id = ++sequence;
    const timeout = setTimeout(() => { pending.delete(id); reject(new Error('CDP timed out: ' + method)); }, 12_000);
    pending.set(id, ({ result, error }) => {
      clearTimeout(timeout);
      if (error) reject(new Error(error.message)); else resolve(result);
    });
    socket.send(JSON.stringify({ id, method, params }));
  });
}
const js = async expression => {
  const { result, exceptionDetails } = await cdp('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
  if (exceptionDetails) throw new Error(result.description ?? exceptionDetails.text);
  return result.value;
};
const project = '[...document.querySelectorAll(".clip-card")].find(el => el.textContent.includes("Fixture Montage"))';
const player = 'document.querySelector("[data-testid=editor-video-player]")';
const video = player + '.querySelector("video")';
const bar = player + '.querySelector("[data-testid=editor-video-controls]")';
const button = title => `${bar}.querySelector('button[aria-label="${title}"]')`;
const fullscreen = 'document.fullscreenElement === ' + player;
const visible = `Number(getComputedStyle(${bar}).opacity) >= .99`;
const hidden = `Number(getComputedStyle(${bar}).opacity) <= .01 && getComputedStyle(${bar}).pointerEvents === 'none'`;
const point = selector => js(`(() => {const r = (${selector}).getBoundingClientRect(); return [r.x+r.width/2,r.y+r.height/2]})()`);
const move = (x, y, buttons = 0) => cdp('Input.dispatchMouseEvent', { type: 'mouseMoved', x, y, buttons });
const mouse = (type, x, y) => cdp('Input.dispatchMouseEvent', {
  type, x, y, button: 'left', clickCount: 1, buttons: type === 'mousePressed' ? 1 : 0,
});
const click = async selector => {
  const [x, y] = await point(selector);
  await move(x, y); await mouse('mousePressed', x, y); await mouse('mouseReleased', x, y);
};
const press = async (key, windowsVirtualKeyCode) => {
  for (const type of ['rawKeyDown', 'keyUp']) {
    await cdp('Input.dispatchKeyEvent', { type, key, code: key, windowsVirtualKeyCode });
  }
};
let offset = 24;
const moveToPreview = async () => {
  const [x, y] = await point(video);
  offset = -offset;
  await move(x + offset, y - 55);
};
const show = () => until(() => js(visible), 'editor transport is visible');
const hide = async () => {
  try { await until(() => js(hidden), 'fullscreen editor transport hides'); }
  catch (error) {
    const state = await js(`({ fullscreen:${fullscreen}, paused:${video}.paused, ready:${video}.readyState,
      hover:${bar}.matches(':hover'), active:document.activeElement?.outerHTML.split('>')[0].slice(0,110) })`);
    throw new Error(error.message + ': ' + JSON.stringify(state));
  }
};
const screenshot = async name => {
  if (!screenshots) return;
  await mkdir(screenshots, { recursive: true });
  const { data } = await cdp('Page.captureScreenshot', { format: 'png' });
  await writeFile(join(screenshots, name + '.png'), Buffer.from(data, 'base64'));
};
async function stopBrowser() {
  if (!browser?.pid || browser.exitCode !== null || browser.signalCode !== null) return;
  const done = once(browser, 'exit');
  if (socket?.readyState === 1) {
    socket.send(JSON.stringify({ id: 0, method: 'Browser.close' }));
    if (await Promise.race([done.then(() => true), delay(3500, false, { ref: false })])) return;
  }
  browser.kill(); await done;
}
try {
  const file = join(work, 'video.webm');
  execFileSync(process.env.OWLREC_FFMPEG ?? (existsSync(ffmpeg) ? ffmpeg : 'ffmpeg'), [
    '-nostdin', '-v', 'error', '-f', 'lavfi', '-i', 'testsrc2=size=192x108:rate=8',
    '-t', '90', '-an', '-c:v', 'libvpx', '-deadline', 'realtime', '-b:v', '80k', file,
  ], { windowsHide: true });
  const media = await readFile(file);
  const probe = createPortProbe();
  probe.listen(0, '127.0.0.1');
  await once(probe, 'listening');
  const vitePort = probe.address().port;
  await new Promise((resolve, reject) => probe.close(error => error ? reject(error) : resolve()));
  server = await createServer({ root: cwd, logLevel: 'error', server: { host: '127.0.0.1', port: vitePort, hmr: false, watch: null },
    plugins: [{ name: 'editor-fixture-media', configureServer(vite) {
      vite.middlewares.use((req, res, next) => {
        if (req.url === '/thumb/fixture-editor-video') {
          res.setHeader('Content-Type', 'image/svg+xml');
          res.end('<svg xmlns="http://www.w3.org/2000/svg" width="160" height="90"><path fill="#334464" d="M0 0h160v90H0z"/></svg>');
          return;
        }
        if (req.url !== '/media/fixture-editor-video') return next();
        const range = /^bytes=(\d+)-(\d*)$/.exec(req.headers.range ?? '');
        const first = range ? Number(range[1]) : 0;
        const last = range?.[2] ? Math.min(Number(range[2]), media.length - 1) : media.length - 1;
        if (first > last) { res.writeHead(416, { 'Content-Range': 'bytes */' + media.length }); res.end(); return; }
        res.writeHead(range ? 206 : 200, {
          'Content-Type': 'video/webm', 'Content-Length': last - first + 1, 'Accept-Ranges': 'bytes',
          ...(range ? { 'Content-Range': `bytes ${first}-${last}/${media.length}` } : {}),
        });
        res.end(media.subarray(first, last + 1));
      });
    } }],
  });
  await server.listen();
  const origin = 'http://127.0.0.1:' + server.httpServer.address().port;
  const profile = join(work, 'chrome');
  const portOverride = process.env.OWLREC_CHROME_DEBUG_PORT;
  browser = spawn(chrome, ['--headless', '--disable-gpu', '--disable-background-networking', '--disable-component-update',
    '--no-first-run', '--window-size=1120,800', '--user-data-dir=' + profile, '--remote-debugging-port=' + (portOverride ?? '0'),
    ...(process.env.OWLREC_CHROME_NO_SANDBOX === '1' ? ['--no-sandbox'] : []), 'about:blank'],
  { stdio: 'ignore', windowsHide: true });
  browser.on('error', error => console.error(error.message));
  const endpoint = await until(async () => {
    try {
      const port = portOverride ?? (await readFile(join(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0].trim();
      const tabs = await (await fetch('http://127.0.0.1:' + port + '/json/list', { signal: AbortSignal.timeout(1500) })).json();
      return tabs.find(tab => tab.type === 'page' && tab.url === 'about:blank')?.webSocketDebuggerUrl;
    } catch {}
  }, 'isolated Chromium', 14_000);
  socket = new WebSocket(endpoint);
  await new Promise((resolve, reject) => { socket.onopen = resolve; socket.onerror = reject; });
  socket.onmessage = ({ data }) => {
    const response = JSON.parse(data), deliver = pending.get(response.id);
    pending.delete(response.id); deliver?.(response);
  };
  await cdp('Browser.setPermission', { permission: { name: 'fullscreen', allowWithoutGesture: true }, setting: 'granted', origin });
  await cdp('Page.navigate', { url: origin + '/tests/editor-fullscreen-fixture.html' });
  await cdp('Page.bringToFront');
  const openProject = async () => {
    await until(() => js(`Boolean(${project})`), 'project dashboard');
    await click(project);
    await until(() => js(`Boolean(${player}) && ${video}.duration === 90 && ${video}.readyState >= 2`), 'decoded montage preview');
  };
  await openProject();
  const textButton = name => "[...document.querySelectorAll('button')].find(b=>b.textContent.trim()==="+JSON.stringify(name)+")";
  let preset = 'Standard MP4 (1080p)';
  for (const [label,resolution,target] of [
    ['High Quality MP4 (1440p)','1440p',undefined],
    ['4K MP4 (2160p)','2160p',undefined],
    ['Discord (25MB)','1080p',25],
    ['Discord (10MB)','1080p',10],
    ['Standard MP4 (1080p)','1080p',undefined],
  ]) {
    await click(textButton(preset));
    await click(textButton(label));
    preset = label;
    await js('delete document.documentElement.dataset.montageRequest');
    await click(textButton('Export Video'));
    await until(()=>js('!!document.documentElement.dataset.montageRequest'),'Editor sent export preset');
    const request = await js('JSON.parse(document.documentElement.dataset.montageRequest)');
    assert.deepEqual([request.resolution, request.targetSizeMb, request.fps], [resolution,target,60]);
  }
  console.log('PASS: 1440p and 4K reach the export request, and standard and Discord presets retain their prior settings.');
  const outsideLayout = `!document.fullscreenElement && ${video}.getBoundingClientRect().bottom < ${bar}.getBoundingClientRect().top`;
  assert.ok(await js(outsideLayout), 'ordinary transport remains below the editing preview');
  await click(button('Play'));
  await until(() => js(`!${video}.paused && ${video}.currentTime > 0`), 'actual montage playback');
  await move(6, 6); await idle();
  assert.ok(await js(outsideLayout + ' && ' + visible), 'ordinary playback never hides its inline transport');
  await screenshot('editor-inline');

  await click(button('Fullscreen'));
  await until(() => js(fullscreen), 'the Editor preview owns native fullscreen');
  await moveToPreview(); await show();
  const exit = button('Exit Fullscreen');
  const [exitX, exitY] = await point(exit);
  assert.ok(await js(`document.elementFromPoint(${exitX},${exitY})?.closest('button') === ${exit}`), 'exit button is clickable in the browser top layer');
  await screenshot('editor-fullscreen-visible');
  const beforeIdle = await js(video + '.currentTime');
  await hide();
  assert.ok(await js(`!${video}.paused && ${video}.currentTime > ${beforeIdle} && !${bar}.contains(document.activeElement)`));
  await screenshot('editor-fullscreen-idle');
  await moveToPreview(); await show();
  await move(...await point(bar)); await idle();
  assert.ok(await js(visible), 'hovering over the transport holds it visible');

  await click(button('Pause'));
  await moveToPreview(); await idle();
  assert.ok(await js(`${video}.paused && ${visible}`), 'paused fullscreen holds the controls without input');
  await click(button('Play')); await moveToPreview(); await hide();
  await press('Tab', 9); await show(); await idle();
  assert.ok(await js(`${visible} && ${bar}.contains(document.activeElement) && document.activeElement.matches(':focus-visible')`),
    'tab reveals an idle transport and keyboard focus keeps it visible');
  const trim = bar + '.querySelector("input[type=number]")';
  await click(trim); await moveToPreview(); await idle();
  assert.ok(await js(`${visible} && document.activeElement === ${trim}`), 'numeric trim focus is not discarded by inactivity');

  const range = bar + '.querySelector("input[type=range]")';
  const [x, y] = await point(range);
  assert.ok(await js(`document.elementFromPoint(${x},${y}) === ${range}`), 'drag begins on the real volume range');
  const oldVolume = await js(video + '.volume');
  await move(x, y); await mouse('mousePressed', x, y);
  await move(x - 18, y, 1); await move(x - 19, y - 80, 1); await idle();
  assert.ok(await js(visible), 'drag holds the transport outside the controls');
  assert.notEqual(await js(video + '.volume'), oldVolume, 'native range drag adjusted volume');
  await mouse('mouseReleased', x - 19, y - 80);
  await hide();
  await moveToPreview(); await show();
  await click(exit);
  await until(() => js(outsideLayout + ' && ' + visible), 'inline transport restored by the real exit button');

  await click('[...document.querySelectorAll("button")].find(el => el.textContent.trim() === "Video Editor")');
  await openProject();
  await click(button('Fullscreen'));
  await until(() => js(fullscreen), 'reopened editor binds its new fullscreen element');
  await moveToPreview(); await idle();
  assert.ok(await js(`${video}.paused && ${visible}`), 'reopened, paused project stays operable in fullscreen');
  await click(button('Exit Fullscreen'));
  await until(() => js(outsideLayout + ' && ' + visible), 'second exit restores the editor');
  console.log('PASS: real montage Editor enter/exit, idle and pointer wake, normal layout, paused and hover holds, Tab and trim focus, range drag, and reopened project.');
} finally {
  await stopBrowser(); socket?.close(); await server?.close();
  if (dirname(resolve(work)) === temp && resolve(work).startsWith(join(temp, 'owlrec-editor-fullscreen-')))
    await rm(work, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 });
}
