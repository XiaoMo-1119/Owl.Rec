// node tests/video-player-fullscreen.browser.mjs (Node 22+, npm ci, Chromium, FFmpeg).
// Uses a disposable browser profile and generated, seekable video. No installed app or recording.
import assert from 'node:assert/strict';
import { execFileSync, spawn } from 'node:child_process';
import { once } from 'node:events';
import { createServer as createPortProbe } from 'node:net';
import { existsSync } from 'node:fs';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';

const cwd = fileURLToPath(new URL('../', import.meta.url));
const chrome = process.env.OWLREC_CHROME ?? 'C:/Program Files/Google/Chrome/Application/chrome.exe';
const ffmpeg = resolve(cwd, '../../tools/ffmpeg/ffmpeg.exe');
const temp = resolve(tmpdir());
const work = await mkdtemp(join(temp, 'owlrec-fullscreen-proof-'));
let server, browser, socket;
let cdp;
async function until(fn, subject, budget = 14000) {
  const end = Date.now() + budget;
  while (Date.now() < end) {
    const value = await fn();
    if (value) return value;
    await delay(40);
  }
  throw new Error('Timeout: ' + subject);
}
async function browserStart() {
  const profile = join(work, 'chrome');
  const switches = ['--headless', '--disable-gpu', '--disable-background-networking', '--disable-component-update',
    '--no-first-run', '--remote-debugging-port=0', '--window-size=1120,800', '--user-data-dir=' + profile];
  if (process.env.OWLREC_CHROME_NO_SANDBOX === '1') switches.push('--no-sandbox');
  browser = spawn(chrome, [...switches, 'about:blank'], { stdio: 'ignore', windowsHide: true });
  browser.on('error', error => console.error(error.message));
  const endpoint = await until(async () => {
    try {
      const port = (await readFile(join(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0].trim();
      return (await (await fetch('http://127.0.0.1:' + port + '/json/list')).json())
        .find(page => page.type === 'page')?.webSocketDebuggerUrl;
    } catch { return null; }
  }, 'Chromium startup');
  socket = new WebSocket(endpoint);
  await new Promise((ok, fail) => { socket.onopen = ok; socket.onerror = fail; });
  const pending = new Map();
  let sequence = 0;
  socket.onmessage = ({ data }) => {
    const { id, result, error } = JSON.parse(data);
    clearTimeout(pending.get(id)?.timer);
    const callback = pending.get(id);
    if (!callback) return;
    pending.delete(id);
    if (error) callback.fail(new Error(error.message)); else callback.ok(result);
  };
  cdp = (method, params = {}) => new Promise((ok, fail) => {
    const id = ++sequence;
    const timer = setTimeout(() => { pending.delete(id); fail(new Error('CDP timeout: ' + method)); }, 20000);
    pending.set(id, { ok, fail, timer });
    socket.send(JSON.stringify({ id, method, params }));
  });
}
const player = 'document.querySelector("[data-testid=clip-video-player]")';
const video = player + '.querySelector("video")';
const controls = player + '.querySelector("[data-testid=clip-video-controls]")';
const ownFullscreen = 'document.fullscreenElement === ' + player;
const keyboardFocus = `${controls}.contains(document.activeElement) && document.activeElement.matches(':focus-visible')`;
const shown = `Number(getComputedStyle(${controls}).opacity) >= .99`;
const hidden = `Number(getComputedStyle(${controls}).opacity) <= .01 && getComputedStyle(${controls}).pointerEvents === 'none'`;
const testURL = layout => 'http://127.0.0.1:' + server.httpServer.address().port + '/tests/video-player-fullscreen-fixture.html?layout=' + layout;
const js = async (expression, userGesture = false) => {
  const { result, exceptionDetails } = await cdp('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true, userGesture });
  if (exceptionDetails) throw new Error(result.description ?? exceptionDetails.text);
  return result.value;
};
const waitShown = () => until(() => js(shown), 'visible controls');
const waitHidden = async () => {
  try { return await until(() => js(hidden), 'idle controls hidden'); }
  catch (error) {
    const state = await js(`({fullscreen:${ownFullscreen}, paused:${video}.paused, ready:${video}.readyState,
      seeking:${video}.seeking, time:${video}.currentTime, hover:${controls}.matches(':hover'),
      focused:document.activeElement?.outerHTML.split('>')[0].slice(0,160),
      focusVisible:document.activeElement?.matches(':focus-visible')})`);
    throw new Error(error.message + ': ' + JSON.stringify(state));
  }
};
const waitForIdle = () => delay(2780); // beyond the 2.4s timer and the fade
const press = (key, code, keyCode) => cdp('Input.dispatchKeyEvent', { type: 'rawKeyDown', key, code,
  windowsVirtualKeyCode: keyCode }).then(() => cdp('Input.dispatchKeyEvent', { type: 'keyUp', key, code, windowsVirtualKeyCode: keyCode }));
const move = (x, y, left = false) => cdp('Input.dispatchMouseEvent', { type: 'mouseMoved', x, y, buttons: left ? 1 : 0 });
const mouse = (type, x, y) => cdp('Input.dispatchMouseEvent', { type, button: 'left', clickCount: 1, x, y,
  buttons: type === 'mousePressed' ? 1 : 0 });
const point = expression => js(`(()=>{const r=${expression}.getBoundingClientRect(); return [r.x+r.width/2, r.y+r.height/2]})()`);
const click = async expression => {
  const [x, y] = await point(expression);
  await move(x, y); await mouse('mousePressed', x, y); await mouse('mouseReleased', x, y);
};
let centerOffset = 22;
const moveToVideo = async () => {
  const [x, y] = await point(video);
  centerOffset = -centerOffset;
  await move(x + centerOffset, y);
};
async function start(layout) {
  await cdp('Page.navigate', { url: testURL(layout) });
  await cdp('Page.bringToFront');
  await until(() => js(`!!(${player}) && ${video}.readyState >= 2 && ${video}.duration === 90`), 'decoded synthetic video');
  await js(video + '.play()', true);
  await until(() => js(video + '.currentTime > 0 && !' + video + '.paused'), 'real media playback');
}
async function enter() {
  const button = controls + '.querySelector("button[aria-label=Fullscreen]")';
  const [x, y] = await point(button);
  assert.equal(await js(`document.elementFromPoint(${x}, ${y})?.closest('button') === ${button}`), true,
    'fullscreen control has a real pointer target');
  await js(`(()=>{
    const original = Element.prototype.requestFullscreen;
    Element.prototype.requestFullscreen = function (...args) {
      window.lastFullscreenAttempt = { active: navigator.userActivation.isActive, enabled: document.fullscreenEnabled };
      return original.call(this, ...args).catch(error=>{
        window.lastFullscreenAttempt.error = String(error);
        throw error;
      });
    };
  })()`);
  await click(button);
  try { await until(() => js(ownFullscreen), 'actual Fullscreen API element', 3500); }
  catch (error) { throw new Error(error.message + ': ' + JSON.stringify(await js('window.lastFullscreenAttempt ?? null'))); }
  await moveToVideo();
  await waitShown();
}
async function exit() {
  await js('document.exitFullscreen()');
  await until(() => js('document.fullscreenElement === null'), 'fullscreen exit');
  await waitShown();
}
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
  const path = join(work, 'video.webm');
  execFileSync(process.env.OWLREC_FFMPEG ?? (existsSync(ffmpeg) ? ffmpeg : 'ffmpeg'), [
    '-nostdin', '-v', 'error', '-f', 'lavfi', '-i', 'testsrc2=size=96x54:rate=8',
    '-t', '90', '-c:v', 'libvpx', '-deadline', 'realtime', '-b:v', '35k', '-an', path,
  ], { windowsHide: true });
  const media = await readFile(path);
  const probe = createPortProbe();
  probe.listen(0, '127.0.0.1');
  await once(probe, 'listening');
  const vitePort = probe.address().port;
  await new Promise((resolve, reject) => probe.close(error => error ? reject(error) : resolve()));
  server = await createServer({ root: cwd, logLevel: 'error', server: { host: '127.0.0.1', port: vitePort, hmr: false, watch: null },
    plugins: [{ name: 'synthetic-fullscreen-media', configureServer(vite) {
      vite.middlewares.use((req, res, next) => {
        if (req.url !== '/synthetic-fullscreen-video.webm') return next();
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
  await server.listen(); await browserStart();
  // Automated browser users have no permission UI to acknowledge. Limit the grant to this
  // temporary profile's localhost fixture, while still exercising the actual Fullscreen API.
  await cdp('Browser.setPermission', {
    permission: { name: 'fullscreen', allowWithoutGesture: true }, setting: 'granted',
    origin: new URL(testURL('compact')).origin,
  });

  await start('compact'); await enter(); await waitHidden();
  assert.equal(await js(`${controls}.contains(document.activeElement)`), false, 'no invisible pointer-focused fullscreen button');
  await move(80, 100); await waitShown();
  await move(...await point(controls)); await waitForIdle();
  assert.equal(await js(shown), true, 'hover on playback controls holds the bar');
  await moveToVideo(); await waitHidden();
  await press('z', 'KeyZ', 90); await waitShown(); await waitHidden();
  await press('Tab', 'Tab', 9);
  await waitShown();
  // Chromium may focus the video (or leave focus on the fullscreen element) first.
  for (let step = 0; step < 5 && !await js(keyboardFocus); ++step) await press('Tab', 'Tab', 9);
  assert.equal(await js(keyboardFocus), true, 'keyboard reaches a revealed fullscreen control');
  await waitForIdle();
  assert.equal(await js(shown), true, 'keyboard-visible focus cannot disappear');
  await js('document.activeElement.blur()');
  await waitHidden();
  await js(video + '.pause()');
  await waitShown(); await waitForIdle();
  assert.equal(await js(shown), true, 'paused player never auto-hides');
  await js(video + '.play()', true); await waitHidden();

  await moveToVideo(); await waitShown();
  const seek = player + '.querySelector("[data-testid=tft-video-seek]")';
  const [x, y] = await point(seek);
  await js(`${video}.addEventListener('seeking',()=>window.sought=(window.sought??0)+1)`);
  await move(x, y); await mouse('mousePressed', x, y); await move(x / 1.25, y - 95, true);
  await until(() => js('window.sought > 0 && ' + video + '.currentTime > 15'), 'native seek from a real tracked pointer drag');
  await waitForIdle();
  assert.equal(await js(shown), true, 'seek stays visible with pointer held away from toolbar');
  await mouse('mouseReleased', x / 1.25, y - 95);
  await moveToVideo(); await waitHidden();

  await cdp('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 1 });
  await cdp('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x: 120, y: 110 }] });
  await waitShown();
  assert.equal(await js(video + '.paused'), false, 'touch wake does not toggle before release');
  await cdp('Input.dispatchTouchEvent', { type: 'touchCancel', touchPoints: [] });
  await cdp('Emulation.setTouchEmulationEnabled', { enabled: false });
  await waitHidden(); await exit(); await waitForIdle();
  assert.equal(await js(shown), true, 'on exit the ordinary toolbar stays visible');

  await start('expanded'); await enter(); await waitHidden();
  await move(80, 100); await waitShown();
  const speed = `[...${controls}.querySelectorAll('button')].find(button=>button.textContent.trim()==='1x')`;
  await click(speed); await moveToVideo(); await waitForIdle();
  assert.equal(await js(shown), true, 'opened speed choices stay visible');
  const choose = `[...${controls}.querySelectorAll('button')].find(button=>button.textContent.trim()==='1.25x')`;
  await click(choose); await moveToVideo(); await waitHidden();
  assert.equal(await js(video + '.playbackRate'), 1.25, 'speed editing still works');
  await exit();

  await start('standard'); await move(1040, 40); await waitForIdle();
  assert.equal(await js(shown), true, 'ordinary non-TFT video does not hide even after pointer leave');
  await js('document.getElementById("other-fullscreen").requestFullscreen()', true);
  await until(() => js('document.fullscreenElement?.id === "other-fullscreen"'), 'unrelated fullscreen element');
  await waitForIdle();
  assert.equal(await js(shown), true, 'an unrelated fullscreen element never arms the player timer');
  await exit();
  await enter(); await waitHidden();
  await move(70, 80); await waitShown();
  await exit();
  console.log('PASS real fullscreen in TFT compact/expanded and ordinary playback, idle and pointer/touch/keyboard reveal, focus, pause, drag, speed menu, exit reset, and external fullscreen scope.');
} finally {
  await stopBrowser(); socket?.close(); await server?.close();
  if (dirname(resolve(work)) === temp && resolve(work).startsWith(join(temp, 'owlrec-fullscreen-proof-')))
    await rm(work, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 });
}
