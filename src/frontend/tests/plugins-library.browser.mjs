// Run from frontend with Node 22+ and Chromium.
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const cwd = fileURLToPath(new URL('../', import.meta.url));
const delay = ms => new Promise(done => setTimeout(done, ms));
const chrome = process.env.OWLREC_CHROME ?? 'C:/Program Files/Google/Chrome/Application/chrome.exe';

const temporary = resolve(tmpdir());
const profile = await mkdtemp(join(temporary, 'owl-plugins-browser-'));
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
  const fixture = `http://127.0.0.1:${vitePort}/tests/tft-settings-fixture.html`;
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
    const deadline = setTimeout(() => { pending.delete(id); reject(Error('CDP timed out: ' + method)); }, 12_000);
    pending.set(id, {
      resolve: r => { clearTimeout(deadline); resolve(r); },
      reject: e => { clearTimeout(deadline); reject(e); },
    });
    socket.send(JSON.stringify({ id, method, params }));
  });
  const js = async (expression) => {
    const { result, exceptionDetails } = await cdp('Runtime.evaluate', { expression, returnByValue:true, awaitPromise:true });
    if (exceptionDetails) throw new Error(result.description ?? exceptionDetails.text);
    return result.value;
  };

  const resize = width => cdp('Emulation.setDeviceMetricsOverride', {width,height:820,deviceScaleFactor:1,mobile:false});
  async function load(page, ready) {
    const url = 'http://127.0.0.1:' + vitePort + '/tests/' + page;
    await cdp('Page.navigate', {url});
    await until(() => js('location.href===' + JSON.stringify(url) + ' && !!document.documentElement && (' + ready + ')'), url);
  }
  const gear = 'document.querySelector("section button[aria-haspopup=dialog]")';
  const modal = 'document.querySelector("dialog[open]")';
  const planner = 'document.querySelector("dialog [data-testid=tft-planner-position]")';
  const sendKey = async (key, code, windowsVirtualKeyCode, modifiers = 0) => {
    for (const type of ['rawKeyDown', 'keyUp']) {
      await cdp('Input.dispatchKeyEvent', { type, key, code, windowsVirtualKeyCode, modifiers });
    }
  };
  const openSettings = async () => {
    await js(gear + '.click()');
    await until(() => js(planner + ' !== null'), 'open installed plugin settings');
  };
  // Actual General settings controls: preserve the old accent colors, native
  // Space and label activation, and dependent settings' disabled states.
  await load('tft-settings-fixture.html?section=general&language=en',
    "document.querySelectorAll('input[type=checkbox]').length >= 7");
  const switches = 'document.querySelectorAll("input[type=checkbox]")';
  const startup = switches + '[0]';
  const tray = switches + '[1]';
  const shape = await js(`Array.from(${switches}, el => {
    const cs=getComputedStyle(el), rect=el.getBoundingClientRect();
    return { w:rect.width,h:rect.height,round:parseFloat(cs.borderRadius),
      appearance:cs.appearance,thumb:getComputedStyle(el,'::before').content,
      accent:cs.accentColor,track:cs.backgroundColor,on:el.checked,
      label:!!el.labels?.length };
  })`);
  assert.ok(shape.every(x=>x.w>=1.7*x.h && x.round>=x.h/2 && x.appearance==='none' && x.thumb!=='none' && x.label), JSON.stringify(shape));
  assert.ok(shape[0].on && shape[0].accent===shape[0].track, JSON.stringify(shape[0]));
  for (const color of ['rgb(166, 176, 242)','rgb(130, 219, 247)','rgb(255, 212, 125)']) {
    assert.ok(shape.some(x => x.accent===color), color);
  }
  assert.equal(await js(tray+'.disabled'),false);
  // Using the keyboard should leave a visible focus indicator and switch off;
  // its dependent tray control must not respond to clicks while disabled.
  await js(startup+'.focus()');
  await sendKey(' ', 'Space', 32);
  await until(()=>js(tray+'.disabled && !'+startup+'.checked'),'Space on startup switch');
  assert.equal(await js(`getComputedStyle(${startup}).outlineStyle`),'solid');
  await js(tray+'.click()');
  assert.equal(await js(tray+'.checked'),false);
  await js(startup+'.labels[0].click()');
  await until(()=>js(startup+'.checked && !'+tray+'.disabled'),'label activation');
  for (const [language, title, card, general] of [
    ['zh-TW','插件','聯盟戰棋-輔助工具','通用設定'],
    ['zh-CN','插件','云顶之弈-辅助工具','通用设置'],
    ['en','Plugins','Teamfight Tactics - Helper Tools','General'],
  ]) {
    const query = new URLSearchParams({language, plugin:'missing', section:'general', sidebar:''});
    await resize(1400);
    await load('tft-settings-fixture.html?' + query, "document.querySelector('aside button[aria-label]') !== null");
    const order = await js("Array.from(document.querySelectorAll('aside button')).slice(0,5).map(e=>e.textContent.trim())");
    assert.equal(order[3], title);
    assert.equal(order[4], general);
    assert.equal(await js("document.querySelector('aside [role=group][aria-label=ADDONS] .lucide-puzzle') !== null"), true);
    await js("document.querySelector('aside [role=group] button').click()");
    await until(() => js('document.querySelector("h1")?.textContent===' + JSON.stringify(title)), 'Plugins heading');
    assert.equal(await js('document.body.innerText.includes(' + JSON.stringify(card) + ')'), true);
    assert.equal(await js("document.querySelector('aside [role=group] button').getAttribute('aria-current')"), 'page');
    assert.equal(await js("document.querySelector('aside .lucide-lock') === null"), true);

    const heading = '[...document.querySelectorAll("section h2")].find(h=>h.textContent===' + JSON.stringify(card) + ')';
    const mark = heading + '?.querySelector("[data-game-mark=tft]")';
    const missingMarkup = await js(mark + '?.outerHTML');
    assert.ok(missingMarkup && await js(mark + '?.getAttribute("aria-hidden")==="true"'), 'TFT mark beside the plugin name before installation');
    assert.equal(await js(mark + '.getBoundingClientRect().width'), 18);
    assert.equal(await js(gear + ' === null'), true, 'no settings gear before installation');
    // Exercise both installed states. Recognition must not depend on an enabled optional module.
    for (const plugin of ['outdated', 'ready']) {
      await load('tft-settings-fixture.html?' + new URLSearchParams({language, plugin, sidebar:''}),
        'document.querySelector("[data-testid=tft-review-tool-update]") !== null');
      assert.equal(await js(mark + '?.outerHTML'), missingMarkup);
      assert.equal(await js(gear + '.disabled'), plugin !== 'ready');
      assert.equal(await js(gear + '.getAttribute("aria-label").includes(' + JSON.stringify(card) + ')'), true);
      assert.equal(await js('document.querySelector("fieldset, dialog") === null'), true, 'no inline settings or mounted dialog');
      assert.equal(await js('JSON.parse(document.documentElement.dataset.requests).includes("tft-augments:desktopPlannerStatus")'), false);
      if (plugin === 'ready') {
        assert.equal(await js(gear + '.nextElementSibling.tagName'), 'BUTTON', 'gear directly before removal');
        const point = await js("(()=>{const r="+gear+".getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+r.height/2}})()");
        await cdp('Input.dispatchMouseEvent',{type:'mouseMoved',...point});
        const tip = "document.querySelector('[data-owl-hover-tip]')";
        await until(()=>js('!!'+tip),'settings gear custom tooltip');
        assert.equal(await js(gear+".hasAttribute('title')"),false,'gear no longer uses a native tooltip');
        assert.equal(await js(tip+'.textContent.trim() === '+gear+'.getAttribute("aria-label")'),true);
        assert.equal(await js('getComputedStyle('+tip+').borderTopWidth'),'0px');
        await openSettings();
        assert.equal(await js(modal + '.matches(":modal")'), true);
        assert.equal(await js('document.getElementById(' + modal + '.getAttribute("aria-labelledby")).textContent'), card);
        assert.equal(await js('document.activeElement === ' + modal + '.querySelector("header button")'), true);
        await js(modal + '.querySelector("header button").click()');
        await until(() => js(modal + ' === null && document.activeElement === ' + gear), 'focus restored to plugin gear');
      }
      assert.equal(await js("!!document.querySelector('aside [role=group][aria-label=ADDONS] .lucide-puzzle')"), true);
    }

    for (const width of [1400, 970, 700, 490, 390]) {
      await resize(width);
      await load('tft-library-fixture.html?language=' + language + '&modeTime&age=33m', "document.querySelectorAll('.match-recording').length >= 7");
      const rows = await js("Array.from(document.querySelectorAll('.match-recording')).map(row=>{const [mode, dot, time]=row.children;const m=mode.getBoundingClientRect(),d=dot.getBoundingClientRect(),t=time.getBoundingClientRect(),r=row.getBoundingClientRect();return {label:mode.textContent.trim(),dot:dot.textContent.trim(),time:time.textContent.trim(),a:d.left-m.right,b:t.left-d.right,overflow:t.right-r.right,w:Math.round(r.width)};})");
      assert.ok(new Set(rows.map(r=>r.label)).size >= 4);
      assert.equal(new Set(rows.map(r=>r.w)).size, 1);
      for (const row of rows) {
        assert.equal(row.dot, '·');
        assert.ok(row.time && row.a >= 0 && row.a < 12 && row.b >= 0 && row.b < 12 && row.overflow <= 1, JSON.stringify({language,width,row}));
      }
    }
  }
  // Exercise the actual host Plugins page from missing -> install -> configure -> remove;
  // keep the updater on the card and prove real hotkey editors see Escape before the dialog.
  await cdp('Emulation.setDeviceMetricsOverride', { width: 520, height: 470, deviceScaleFactor: 1, mobile: false });
  await load('tft-settings-fixture.html?language=en&plugin=missing',
    '[...document.querySelectorAll("section button")].some(b=>b.textContent==="Install plugin")');
  await js('[...document.querySelectorAll("section button")].find(b=>b.textContent==="Install plugin").click()');
  await until(() => js(gear + '?.disabled === false'), 'gear after install');
  assert.equal(await js(gear + '.nextElementSibling.textContent'), 'Remove plugin');
  await openSettings();
  assert.equal(await js('document.querySelector("[data-testid=tft-review-tool-update]").closest("dialog") === null'), true);
  const rect = await js('(() => { const d=' + modal + ', r=d.getBoundingClientRect(), body=d.lastElementChild; return { centeredX:Math.abs((r.left+r.right)/2-innerWidth/2), centeredY:Math.abs((r.top+r.bottom)/2-innerHeight/2), height:r.height, width:r.width, overflow:getComputedStyle(body).overflowY, scrollable:body.scrollHeight>body.clientHeight }; })()');
  assert.ok(rect.centeredX < 2 && rect.centeredY < 2 && rect.width <= 520 && rect.height <= 470 && rect.overflow === 'auto' && rect.scrollable, JSON.stringify(rect));
  await sendKey('Tab', 'Tab', 9, 8);
  assert.equal(await js('document.activeElement === ' + modal + '.querySelector("footer a")'), true);
  await sendKey('Tab', 'Tab', 9);
  assert.equal(await js('document.activeElement === ' + modal + '.querySelector("header button")'), true);

  const toggle = 'document.querySelector("dialog input[type=checkbox]")';
  await js(toggle + '.click()');
  await js('document.querySelector("dialog input[value=tftacademy]").parentElement.click()');
  await js(planner + '.querySelector("input[value=bottomLeft]").parentElement.click()');
  const reroll = 'document.querySelector(\'dialog button[aria-label="Reroll (Roll-Down)"]\')';
  await js(reroll + '.click()');
  await sendKey('Escape', 'Escape', 27);
  assert.equal(await js(modal + ' !== null && ' + reroll + '.textContent==="D"'), true, 'capture Escape cancels only capture');
  await js(reroll + '.click()');
  await sendKey('g', 'KeyG', 71);
  await until(() => js(reroll + '.textContent==="G"'), 'captured reroll key');
  const shortcut = 'document.querySelector("dialog [data-hotkey-capture]")';
  await js(shortcut + '.focus();' + shortcut + '.click()');
  await until(() => js('document.documentElement.dataset.plannerCapture === "true"'), 'host shortcut capture started');
  await sendKey('Escape', 'Escape', 27);
  await until(() => js('document.documentElement.dataset.plannerCapture === "false" && ' + modal + ' !== null'), 'Escape cancels planner capture only');
  await sendKey('Escape', 'Escape', 27);
  await until(() => js(modal + ' === null && document.activeElement === ' + gear), 'Escape dismisses the settings dialog');
  await openSettings();
  assert.equal(await js(toggle + '.checked'), false);
  assert.equal(await js('document.querySelector("dialog input[value=tftacademy]").checked'), true);
  assert.equal(await js(reroll + '.textContent'), 'G');
  assert.equal(await js(planner + '.querySelector("input[value=bottomLeft]").checked'), true);
  await cdp('Input.dispatchMouseEvent', { type:'mousePressed', button:'left', x:2, y:2, clickCount:1 });
  await cdp('Input.dispatchMouseEvent', { type:'mouseReleased', button:'left', x:2, y:2, clickCount:1 });
  await until(() => js(modal + ' === null && document.activeElement === ' + gear), 'backdrop dismissal');
  await js(gear + '.nextElementSibling.click()');
  await until(() => js(gear + ' === null && [...document.querySelectorAll("section button")].some(b=>b.textContent==="Install plugin")'), 'removed plugin no longer exposes settings');
  await load('tft-settings-fixture.html?language=en&plugin=ready', gear + '?.disabled === false');
  await openSettings();
  assert.equal(await js(planner + '.querySelector("input[value=bottomLeft]").checked'), true, 'saved planner position survives reload');
  const titleLanguage = 'document.querySelector("dialog select:has(option[value=auto]):has(option[value=zh]):has(option[value=en])")';
  assert.equal(await js(titleLanguage + '.labels[0].textContent'), 'Automatic title language');
  assert.equal(await js(titleLanguage + '.value'), 'auto');
  const chooseTitleLanguage = value => js(`(() => {
    const field = ${titleLanguage};
    field.value = ${JSON.stringify(value)};
    field.dispatchEvent(new Event('change', { bubbles: true }));
  })()`);
  await chooseTitleLanguage('zh');
  await until(() => js("sessionStorage.getItem('fixture-title-language')==='zh'"), 'Chinese preference saved');
  await chooseTitleLanguage('en');
  await until(() => js("sessionStorage.getItem('fixture-title-language')==='en'"), 'English preference saved');
  await load('tft-settings-fixture.html?language=en&plugin=ready', gear + '?.disabled === false');
  await openSettings();
  assert.equal(await js(titleLanguage + '.value'), 'en', 'saved title language survives reload');
  assert.equal(await js('document.querySelector("dialog input[value=both]").checked'), true, 'naming never changes which guides are displayed');
  console.log('PASS: installed-only plugin gear, host-owned modal, settings persistence, native focus and dismissal, and real shortcut editors across three languages.');

  for (const [language, notice] of [
    ['zh-TW', '打完後請關閉再開啟聯盟戰棋'],
    ['zh-CN', '打完后请退出再打开云顶之弈'],
    ['en', 'After the match, close and reopen Teamfight Tactics'],
  ]) {
    await resize(760);
    await load('tft-settings-fixture.html?' + new URLSearchParams({language, plugin:'outdated', update:'restartTftRequired'}),
      '[...document.querySelectorAll("[role=status]")].some(node=>node.textContent.includes(' + JSON.stringify(notice) + '))');
    const control = "document.querySelector('[data-testid=tft-review-tool-update]')";
    assert.equal(await js(control + '.disabled'), true);
    assert.equal(await js("JSON.parse(document.documentElement.dataset.requests ?? '[]').some(method=>method.endsWith('check-update') || method.endsWith('apply-update'))"), false);
  }
  await load('tft-settings-fixture.html?language=en&plugin=outdated&update=waitingForIdle&check=hostCompatible',
    'document.body.innerText.includes("when the game or recording is idle")');
  const updateControl = "document.querySelector('[data-testid=tft-review-tool-update]')";
  assert.equal(await js(updateControl + '.disabled'), false);
  await js(updateControl + '.click()');
  await until(() => js('document.body.innerText.includes("compatible with this version of Owl.Rec")'), 'compatible after idle');
  assert.equal(await js('document.body.innerText.includes("Independent updates are not enabled.")'), true);
  await resize(390);
  const installedVersion = 'document.querySelector("[data-testid=tft-update-installed-version]")?.textContent';
  await load('tft-settings-fixture.html?language=zh-TW&plugin=ready&signedChannel&check=available',
    'document.querySelector("[data-testid=tft-update-host]")?.textContent.includes("2.10.17")');
  assert.equal(await js(installedVersion), '主程式相容版 2.10.17');
  assert.equal(await js('document.body.innerText.includes("主程式相容版")'), true);
  const requests = 'JSON.parse(document.documentElement?.dataset.requests ?? "[]")';
  assert.equal(await js(requests + '.filter(m=>m.endsWith("check-update")||m.endsWith("apply-update")).length'), 0);
  await js(updateControl + '.click()');
  await until(() => js(updateControl + '.textContent.includes("更新輔助工具")'), 'signed beta available for exact host');
  assert.equal(await js(updateControl + '.closest("[data-testid=tft-helper-update-row]").querySelector("[data-testid=tft-helper-update-status]").textContent.includes("1.0.0-beta")'), true);
  await js(updateControl + '.click()');
  await until(() => js(updateControl + '.textContent.includes("立即重啟") && document.body.innerText.includes("從系統匣完全結束 Owl.Rec")'),
    'independent update waits for real Owl.Rec restart');
  assert.equal(await js(installedVersion), '主程式相容版 2.10.17', 'pending Helper must not replace the active version');
  assert.equal(await js('document.body.innerText.includes("主程式相容版")'), true, 'staging is not activation');
  assert.deepEqual(await js(requests + '.filter(m=>m.endsWith("check-update")||m.endsWith("apply-update"))'),
    ['tft-augments:check-update','tft-augments:apply-update']);
  await load('tft-settings-fixture.html?language=en&plugin=ready&signedChannel&activeHelper=1.0.0-beta&update=hostUpdateRequired',
    'document.body.innerText.includes("matches only Owl.Rec 2.10.19")');
  assert.equal(await js(installedVersion), 'Helper 1.0.0-beta');
  assert.equal(await js('document.body.innerText.includes("Helper 1.0.0-beta") && document.querySelector("[data-testid=tft-update-host]").textContent.includes("2.10.17")'), true);
  assert.equal(await js(updateControl + '.textContent.includes("Check for updates")'), true);
  await load('tft-settings-fixture.html?language=en&plugin=missing&signedChannel',
    'document.body.innerText.includes("Teamfight Tactics - Helper Tools")');
  assert.equal(await js(updateControl + ' === null'), true);
  assert.equal(await js(requests + '.some(m=>m.endsWith("update-status")||m.endsWith("check-update")||m.endsWith("apply-update"))'), false);
  const dataRow = 'document.querySelector("[data-testid=tft-reference-data-status]")';
  const dataText = `(${dataRow})?.querySelector('[role=status]')?.textContent`;
  const dataVersion = `(${dataRow})?.querySelector('[data-testid=tft-reference-data-version]')?.textContent`;
  for (const [language, title, expected] of [
    ['zh-TW','羈絆、英雄與海克斯資料','賽季 19 · 19.1 · r1'],
    ['zh-CN','羁绊、英雄与海克斯资料','赛季 19 · 19.1 · r1'],
    ['en','Traits, champions and augments','Set 19 · 19.1 · r1'],
  ]) {
    await resize(390);
    await load('tft-settings-fixture.html?' + new URLSearchParams({ language, plugin:'ready', reference:'verified', activeHelper:'1.0.0-beta', signedChannel:'' }),
      `${dataVersion}===${JSON.stringify(expected)}`);
    assert.equal(await js(`(${dataRow}).querySelector('h3').textContent`), title);
    assert.ok(await js(`(${dataRow}).closest('section') === (${updateControl}).closest('section') &&
      !(${dataRow}).querySelector('button') && document.querySelectorAll('[data-testid=tft-review-tool-update]').length===1 &&
      (${dataRow}).scrollWidth <= (${dataRow}).clientWidth + 1`), 'two status rows, one control on the same narrow card');
    assert.equal(await js(`${requests}.filter(m=>m==='tft-content:update-status').length`),1);
    assert.equal(await js(`${requests}.some(m=>m.endsWith('check-update')||m.endsWith('apply-update'))`),false);
  }
  const whatsNew = "document.querySelector('[data-testid=tft-whats-new]')";
  const whatsNewPanel = "document.querySelector('[data-testid=tft-whats-new-panel]')";
  const screenshotDir = process.env.OWLREC_TFT_SETTINGS_PROOF;
  for (const width of [1115, 420]) {
    await resize(width);
    await load('tft-settings-fixture.html?language=en&plugin=ready&signedChannel&update=available&activeHelper=1.0.0-beta&notes=Fix%20Duplicate%20recognition&installedNotes=Improve%20Smeech%20portraits',
      `!!(${whatsNew}) && (${whatsNew}).closest('div').innerText.includes('1.0.0-beta')`);
    assert.equal(await js(`(${whatsNewPanel}).hidden && (${whatsNew}).getAttribute('aria-expanded')==='false'`),true);
    await js(`(${whatsNew}).focus();true`);
    await sendKey(' ', 'Space', 32);
    await until(() => js(`!(${whatsNewPanel}).hidden`),'keyboard opens release notes');
    assert.match(await js(`(${whatsNewPanel}).querySelector('[data-release=candidate]').innerText`),/Update 1\.0\.0-beta\.1[\s\S]*Fix Duplicate recognition/);
    assert.match(await js(`(${whatsNewPanel}).querySelector('[data-release=installed]').innerText`),/Installed version 1\.0\.0-beta[\s\S]*Improve Smeech portraits/);
    assert.equal(await js(`(${whatsNewPanel}).scrollWidth <= (${whatsNewPanel}).clientWidth+1 && document.activeElement===(${whatsNew})`),true);
    assert.equal(await js(`${requests}.some(m=>m.endsWith('check-update')||m.endsWith('apply-update'))`),false);
    if (screenshotDir) {
      await mkdir(screenshotDir,{recursive:true});
      const shot = await cdp('Page.captureScreenshot',{format:'png'});
      await writeFile(join(screenshotDir,`tft-whats-new-${width}.png`),Buffer.from(shot.data,'base64'));
    }
    await js(`(${whatsNew}).click();true`);
    assert.equal(await js(`(${whatsNewPanel}).hidden && (${whatsNew}).getAttribute('aria-expanded')==='false'`),true);
  }
  await load('tft-settings-fixture.html?language=en&plugin=ready&update=hostCompatible',`!!(${whatsNew})`);
  await js(`(${whatsNew}).click();true`);
  assert.equal(await js(`(${whatsNewPanel}).innerText.trim()`),'No TFT Helper release notes are available yet.');
  console.log("PASS: What's new reopens exact versioned notes across widths, with keyboard access and no update requests.");
  if (screenshotDir) {
    await mkdir(screenshotDir,{recursive:true});
    for (const [width, sidebar] of [[1115,'&sidebar'],[480,'']]) {
      await resize(width);
      await load('tft-settings-fixture.html?language=zh-TW&plugin=ready&reference=verified&signedChannel&hostVersion=2.10.22' + sidebar,
        `${dataVersion}?.includes('r1')`);
      const shot = await cdp('Page.captureScreenshot',{format:'png'});
      await writeFile(join(screenshotDir,`tft-helper-data-${width}.png`),Buffer.from(shot.data,'base64'));
    }
  }
  await resize(630);
  await load('tft-settings-fixture.html?language=en&plugin=ready&reference=verified&signedChannel&check=available&deferData',
    `${dataVersion}?.endsWith('r1')`);
  await js(updateControl + '.click()');
  await until(() => js(`${dataText}?.includes('Checking reference data')`), 'shared Check starts data discovery');
  await until(() => js(`(${updateControl}).textContent.trim()==='Update TFT Helper'`), 'binary candidate can be ready before data');
  await until(() => js(`${dataVersion}?.endsWith('r2') && ${dataText}?.includes('No restart needed for the data')`),
    'data revision advances without making a native restart claim');
  await js(updateControl + '.click()');
  await until(() => js(`(${updateControl}).textContent.trim()==='Restart now' &&
    ${dataText}?.includes('when the game or recorder is idle')`), 'shared Apply separates staged executable from deferred reference data');
  assert.equal(await js(`${dataVersion}`), 'Set 19 · 19.1 · r2');
  assert.deepEqual(await js(`${requests}.filter(m=>m.endsWith('check-update')||m.endsWith('apply-update'))`),
    ['tft-augments:check-update','tft-augments:apply-update']);
  await load('tft-settings-fixture.html?language=en&plugin=ready&reference=verified&referenceRace',
    `${requests}.includes('tft-content:update-status')`);
  await js("window.dispatchEvent(new Event('fixture:referenceRace')); true");
  await until(() => js(`${dataVersion}?.endsWith('r2')`), 'pushed invalidation reads the newer data revision');
  await delay(900);
  assert.equal(await js(`${dataVersion}`), 'Set 19 · 19.1 · r2', 'late first read cannot replace a newer verified revision');
  await load('tft-settings-fixture.html?language=en&plugin=ready&reference=missing',
    `${dataText}?.includes('Using the built-in reference')`);
  assert.equal(await js(`!!(${dataVersion})`), false);
  await load('tft-settings-fixture.html?language=en&plugin=outdated&reference=verified', `!!(${updateControl})`);
  assert.equal(await js(`!(${dataRow}) && !${requests}.includes('tft-content:update-status')`), true);
  await load('tft-settings-fixture.html?language=en&plugin=missing&reference=verified',
    'document.body.innerText.includes("Teamfight Tactics - Helper Tools")');
  assert.equal(await js(`!(${dataRow}) && !${requests}.includes('tft-content:update-status')`), true);
  console.log('PASS: one Check and Apply workflow, verified separate reference revisions, truthful independent waiting, stale reply protection, and no data requests without a ready Helper.');

  const notice = 'document.querySelector("[data-testid=tft-update-notice]")';
  const announcement = 'document.querySelector("[data-testid=tft-update-announcement]")';
  const nativeLine = `(${updateControl}).closest('[data-testid=tft-helper-update-row]').querySelector('[data-testid=tft-helper-update-status]')`;
  const mainReady = '!!document.querySelector("main .library-search input")';
  const globalPage = 'tft-settings-fixture.html?mainApp&language=en&hostVersion=2.10.22';
  const emit = (name, detail) => js(`window.dispatchEvent(new CustomEvent(${JSON.stringify('fixture:' + name)},{detail:${JSON.stringify(detail ?? null)}}));true`);
  const nativePush = (state, cachedOnly = false) => emit('tftUpdateState',{state,cachedOnly});
  const watchAnnouncements = () => js(`(() => {
    const el=${announcement}; window.fixtureAnnouncements=el.textContent ? [el.textContent] : [];
    new MutationObserver(()=>{ if(el.textContent) window.fixtureAnnouncements.push(el.textContent); })
      .observe(el,{childList:true,subtree:true,characterData:true});
    return true;
  })()`);
  const quiet = () => js(`!(${notice}) && (${announcement})?.textContent===''`);
  const reloadMain = async () => {
    const old = await js('performance.timeOrigin');
    await cdp('Page.reload');
    await until(() => js(`performance.timeOrigin!==${old} && ${mainReady} && !!(${announcement}) &&
      ${requests}.includes('tft-augments:update-status')`), 'new App instance with the same browser storage');
  };
  const watchText = () => js(`(() => {
    const line=${nativeLine}, data= (${dataRow}).querySelector('[role=status]');
    window.__updateCopy=[line.textContent]; window.__referenceCopy=[data.textContent];
    const track=(node,out)=>new MutationObserver(()=>{if(out.at(-1)!==node.textContent)out.push(node.textContent)});
    track(line,window.__updateCopy).observe(line,{childList:true,subtree:true,characterData:true});
    track(data,window.__referenceCopy).observe(data,{childList:true,subtree:true,characterData:true});
    return true;
  })()`);
  await resize(1050);
  await load(globalPage + '&plugin=ready&signedChannel&update=available&applyRechecks&reference=verified&notes=Improved%20Smeech%20planner',
    `${mainReady} && (${notice})?.dataset.kind==='available'`);
  assert.equal(await js(`!(${updateControl}) && ${mainReady}`),true);
  assert.equal(await js(`${requests}.filter(x=>x==='tft-augments:update-status').length`),1,'startup alone reads the cached actionable result');
  assert.equal(await js(`(${notice}).querySelector('[data-testid=tft-update-notes]').textContent`),'Improved Smeech planner');
  assert.ok(await js(`!(${notice}).closest('main') && !(${notice}).contains(document.activeElement)`),'overlay does not reflow Library or take focus');
  await watchAnnouncements();
  await js(`window.initialUpdateCard=${notice};true`);
  for (const state of ['checking','available','checking','available']) {
    await nativePush(state);
    await delay(70);
    assert.equal(await js(`${notice} === window.initialUpdateCard`),true,'same verified notice does not flash during background checks');
  }
  assert.equal(await js('window.fixtureAnnouncements.length'),1,'no repeated live-region text for the same update');
  await js(`(${notice}).querySelector('button').click();true`);
  await until(() => js(`!!(${updateControl}) && !(${notice}) && ${dataVersion}?.endsWith('r1')`),
    'CTA opens the real Plugin card without duplicating the notice or refreshing the feed');
  assert.equal(await js(`${requests}.filter(x=>x==='tft-augments:update-status').length`),1);
  await emit('nav','library');
  await until(() => js(mainReady), 'return to Library from the current update card');
  await emit('tftResume');
  await delay(170);
  assert.equal(await quiet(),true,'opening Settings already consumes this global alert, including after resume');
  assert.equal(await js('window.fixtureAnnouncements.length'),1);
  await emit('nav','settings-tft');
  await until(() => js(`(${updateControl})?.textContent.trim()==='Update TFT Helper'`),
    'silent global notice does not hide the still-available Settings action');
  await js(`(${whatsNew}).click();true`);
  assert.equal(await js(`(${whatsNewPanel}).querySelector('[data-testid=tft-update-notes]').textContent`),'Improved Smeech planner');
  await watchText();
  await js(`(${updateControl}).click();true`);
  assert.equal(await js(`(${updateControl}).disabled && (${updateControl}).getAttribute('aria-busy')==='true' &&
    (${updateControl}).textContent.trim()==='Update TFT Helper'`),true);
  await until(() => js(`(${updateControl}).textContent.trim()==='Restart now'`), 'real staged terminal');
  await until(() => js(`${dataVersion}?.endsWith('r3')`), 'data completion is separate while staying in Plugins');
  assert.deepEqual(await js('window.__updateCopy.length'),3);
  assert.match((await js('window.__updateCopy'))[1], /Downloading and verifying/);
  assert.doesNotMatch((await js('window.__updateCopy')).join(' '), /Checking for/);
  assert.match(await js(`(${nativeLine}).textContent`), /system tray/);
  assert.equal(await js(`!(${notice})`),true,'no duplicate global or data notification in Plugins');
  await emit('nav','library');
  await until(() => js(`(${notice})?.dataset.kind==='restartOwl'`), 'staged native action follows the user to Library');
  assert.equal(await js(`${requests}.includes('tft-augments:restart-app')`),false,'staging never restarts automatically');
  await js(`[...(${notice}).querySelectorAll('button')].find(b=>b.textContent.trim()==='Later').click();true`);
  await nativePush('checking');
  await nativePush('restartRequired');
  await delay(220);
  assert.equal(await js(`!(${notice})`),true,'dismissal survives repeat and transient feed events');

  await load(globalPage + '&plugin=ready&signedChannel&update=restartRequired',
    `${mainReady} && ${requests}.includes('tft-augments:update-status')`);
  await delay(120);
  assert.equal(await quiet(),true,'the same staged package does not pop up after a true App reopen');
  await emit('nav','settings-tft');
  await until(() => js(`(${updateControl})?.textContent.trim()==='Restart now'`),'staged status remains accurate in Settings');
  await load(globalPage + '&plugin=ready&signedChannel&update=available',
    `${mainReady} && ${requests}.includes('tft-augments:update-status')`);
  await delay(120);
  assert.equal(await quiet(),true,'the prior available version stays quiet after reopen even without an explicit X');

  await load(globalPage + '&plugin=ready&signedChannel&update=available&activeHelper=1.0.0-beta.1',
    `${mainReady} && ${requests}.includes('tft-augments:update-status')`);
  await delay(120);
  assert.equal(await quiet(),true,'a payload repeating the already installed label never presents an alert');
  await load(globalPage + '&plugin=ready&signedChannel&update=available&activeHelper=1.0.0-beta&notes=Fixed%20the%20Duplicate%20augment',
    `${mainReady} && (${notice})?.dataset.kind==='available'`);
  assert.match(await js(`(${notice}).textContent`),/1\.0\.0-beta\.1/);
  assert.equal(await js(`(${notice}).querySelector('[data-testid=tft-update-notes]').textContent`),'Fixed the Duplicate augment');
  await watchAnnouncements();
  await nativePush('available');
  await emit('tftResume');
  await delay(160);
  assert.equal(await js('window.fixtureAnnouncements.length'),1,'a different verified candidate alerts once, not on each restore');
  await reloadMain(); // A new WebView document from the same URL, no simulated X.
  await delay(120);
  assert.equal(await quiet(),true,'an acknowledged visible version stays quiet across a document reload');

  await load(globalPage + '&plugin=ready&signedChannel&reference=verified&fastCheck',
    `${mainReady} && !(${notice})`);
  await emit('nav','settings-tft');
  await until(() => js(`${dataVersion}?.endsWith('r1')`),'real ready Settings');
  await watchText();
  await js(`(${updateControl}).click();true`);
  await until(() => js(`(${nativeLine}).textContent.includes('latest version') && ${dataVersion}?.endsWith('r2')`),
    'fast check displays both true terminal results');
  await delay(350);
  assert.doesNotMatch((await js('window.__updateCopy')).join(' '), /Checking for/);
  assert.doesNotMatch((await js('window.__referenceCopy')).join(' '), /Checking reference data/);
  assert.match(await js(`(${nativeLine}).textContent`), /latest version/);
  await load(globalPage + '&plugin=ready&signedChannel&reference=verified&fastCheck&check=error',mainReady);
  await emit('nav','settings-tft');
  await until(() => js(`!!(${updateControl})`),'retry test Plugin card');
  await js(`(${updateControl}).click();true`);
  await until(() => js(`(${nativeLine}).textContent.includes('Try again')`),'terminal failure is visible');
  await delay(350);
  assert.match(await js(`(${nativeLine}).textContent`), /Try again/);
  assert.equal(await js(`(${updateControl}).disabled`),false,'failure can be retried without dismissing a notification');

  await load(globalPage + '&plugin=ready&signedChannel', `${mainReady} && !(${notice})`);
  const libraryRect=await js('document.querySelector("main").getBoundingClientRect().toJSON()');
  await nativePush('waitingForIdle');
  assert.equal(await js(`!(${notice})`),true,'ordinary busy state is not an actionable restart');
  await nativePush('restartTftRequired',true);
  assert.equal(await js(`!(${notice})`),true);
  await emit('tftResume');
  await delay(180);
  assert.equal(await quiet(),true,'a cached compatibility repair does not become an update popup on resume');
  await nativePush('restartTftRequired');
  await nativePush('checking');
  await nativePush('restartTftRequired');
  await delay(170);
  assert.equal(await quiet(),true,'host repair and repeated checks do not announce a Helper release');
  assert.deepEqual(await js('document.querySelector("main").getBoundingClientRect().toJSON()'),libraryRect);
  assert.equal(await js(`${requests}.some(x=>x.endsWith("check-update")||x.endsWith("apply-update"))`),false);
  await emit('tftPluginRemoved');
  await until(() => js(`!(${notice})`),'late native event cannot retain a removed notice');
  await load(globalPage + '&plugin=outdated&update=restartTftRequired',
    `${mainReady} && ${requests}.includes('tft-augments:update-status')`);
  await delay(100);
  assert.equal(await quiet(),true,'host compatibility repair is quiet across reopen');
  await emit('nav','settings-tft');
  await until(() => js(`(${nativeLine})?.textContent.includes('compatibility repair')`),'repair guidance remains actionable in Plugins');

  await load(globalPage + '&plugin=ready&signedChannel&hostVersion=2.10.18&previousHost=2.10.17&enabledTft&update=hostCompatible', mainReady);
  await delay(530);
  assert.equal(await quiet(),true,'a main app upgrade alone never advertises a Helper update');
  assert.equal(await js(`${requests}.includes('tft-augments:featureIntro')`),false);
  await load(globalPage + '&plugin=ready&signedChannel&enabledTft&update=upToDate&activeHelper=1.0.0-beta.2&installedNotes=Fixed%20Smeech%20portraits',
    `${mainReady} && (${notice})?.dataset.kind==='installed'`);
  assert.equal(await js(`(${notice}).querySelector('[data-testid=tft-update-notes]').textContent`),'Fixed Smeech portraits');
  await reloadMain();
  await delay(180);
  assert.equal(await quiet(),true,'the installed version is shown once after real Helper activation');

  await load('tft-settings-fixture.html?language=zh-TW&plugin=ready&signedChannel&update=restartRequired&restartResult=busy&activeHelper=1.0.0-beta&installedNotes=' + encodeURIComponent('改善規劃器。 / Improve planner.'),
    `(${updateControl})?.textContent.trim()==='立即重啟'`);
  await js(`(${whatsNew}).click();true`);
  assert.equal(await js(`(${whatsNewPanel}).querySelector('[data-testid=tft-update-notes]').textContent`),'改善規劃器。');
  await js(`(${updateControl}).click();true`);
  await until(() => js("document.body.innerText.includes('請稍後再重啟。')"),'native busy blocks restart and explains why');
  await load('tft-settings-fixture.html?language=en&plugin=ready&signedChannel&update=restartRequired',
    `(${updateControl})?.textContent.trim()==='Restart now'`);
  await js(`[...(${updateControl}).parentElement.querySelectorAll('button')].find(b=>b.textContent.trim()==='Later').click();true`);
  assert.equal(await js(`${requests}.includes('tft-augments:restart-app')`),false,'Later does not restart');
  await js(`(${updateControl}).click();(${updateControl}).click();true`);
  await until(() => js(`(${updateControl}).textContent.includes('Restarting')`),'verified reset accepted');
  assert.equal(await js(`${requests}.filter(m=>m==='tft-augments:restart-app').length`),1,'repeated click cannot dispatch multiple restarts');

  await load(globalPage + '&plugin=ready&signedChannel&update=restartRequired&wrongHost',
    `${mainReady} && ${requests}.includes('tft-augments:update-status')`);
  assert.equal(await js(`!(${notice})`),true,'wrong-exact-host staged metadata never prompts a restart');
  await load(globalPage + '&plugin=missing&signedChannel&update=available',mainReady);
  await nativePush('restartTftRequired');
  await emit('referenceCompleted',{setNumber:19,gamePatch:'19.1',revision:1});
  await delay(200);
  assert.equal(await js(`!(${notice}) && !${requests}.includes('tft-augments:update-status')`),true);

  await load(globalPage + '&plugin=ready&reference=verified', `${mainReady} && ${requests}.includes('tft-augments:update-status')`);
  assert.ok(await js(`!(${notice})`),'verified cache alone is not a new data-update notification');
  await emit('referenceCompleted',{setNumber:19,gamePatch:'latest',revision:2});
  await delay(190);
  assert.ok(await js(`!(${notice})`));
  const r2 = {setNumber:19,gamePatch:'19.1',revision:2};
  await emit('referenceCompleted',r2);
  await until(() => js(`(${notice})?.dataset.kind==='data' && (${notice}).textContent.includes('19.1 · r2')`),
    'one verified data completion outside Settings');
  assert.match(await js(`(${notice}).textContent`), /No restart needed/);
  await js(`(${notice}).querySelector('button').click();true`);
  await emit('referenceCompleted',r2);
  await delay(200);
  assert.ok(await js(`!(${notice})`),'duplicate data revision is not announced again');
  await reloadMain();
  await watchAnnouncements();
  await emit('referenceCompleted',r2);
  await emit('referenceCompleted',{...r2,revision:1});
  await emit('referenceRace'); // A Settings-summary status change, not an atomic install event.
  await delay(210);
  assert.equal(await quiet(),true,'same/older reference data and a cached summary stay quiet after reload');
  assert.equal(await js('window.fixtureAnnouncements.length'),0);
  await emit('referenceCompleted',{...r2,revision:3});
  await until(() => js(`(${notice})?.dataset.kind==='data' && (${notice}).textContent.includes('r3')`),
    'a genuinely newer verified revision gets one new alert');
  assert.equal(await js('window.fixtureAnnouncements.length'),1);
  await reloadMain(); // This data completion was shown, but not dismissed.
  await emit('referenceCompleted',{...r2,revision:3});
  await delay(210);
  assert.equal(await quiet(),true,'an already shown data revision is not dependent on dismissal');
  if (screenshotDir) {
    await resize(1050);
    await load('tft-settings-fixture.html?mainApp&language=zh-TW&hostVersion=2.10.22&plugin=ready&signedChannel&update=available&candidate=1.0.0-beta.99',
      `${mainReady} && (${notice})?.dataset.kind==='available'`);
    const shot=await cdp('Page.captureScreenshot',{format:'png'});
    await writeFile(join(screenshotDir,'tft-global-notice-library.png'),Buffer.from(shot.data,'base64'));
  }
  console.log('PASS: real App startup, cache recovery on restore, unfocused out-of-flow notification, single workflow, subdued rapid progress, and scope/Helper/dismissal guards.');
  console.log('PASS: shown version/transition notices and installed data revision receipts survive reload without repeat overlays or live-region announcements; Settings remains accurate.');
  console.log('PASS: host upgrades and compatibility repairs are quiet; Helper-specific notes display on availability and activation.');
  console.log('PASS: standalone beta and exact host labels; no request until Check, explicit staging, full Owl.Rec exit, no incompatible Apply, and no updater UI for an absent Helper.');
  console.log('PASS: Addons navigation and Plugins page in three languages; adjacent mode/dot/time across five widths and all four recording modes.');
} finally {
  socket?.close();
  for (const child of children) child.kill();
  if (dirname(resolve(profile)) === temporary && resolve(profile).startsWith(join(temporary, 'owl-plugins-browser-'))) {
    await rm(profile, {recursive:true,force:true,maxRetries:3,retryDelay:100}).catch(()=>{});
  }
}
