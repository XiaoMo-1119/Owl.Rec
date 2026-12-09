import assert from 'node:assert/strict';
import test from 'node:test';
import { canUseTftFeatures, createTftPluginAvailability, isTftPluginInstalled } from '../src/utils/tftPluginAvailability.ts';

const pending = () => {
  let resolve;
  let reject;
  const promise = new Promise((yes, no) => { resolve = yes; reject = no; });
  return { promise, resolve, reject };
};

test('a missing package never probes UI assets; an installed legacy package stays manageable without mounting them', async () => {
  const states = [];
  let uiQueries = 0;
  const availability = createTftPluginAvailability(async () => false, async () => { uiQueries++; return true; }, s => states.push(s));
  await availability.refresh();
  assert.deepEqual(states, ['checking', 'missing']);
  assert.equal(uiQueries, 0);
  availability.receive({ installed: true });
  availability.receive({ installed: true, uiAvailable: false });
  availability.receive({ installed: true, uiAvailable: true });
  availability.receive({ checking: true });
  availability.receive({ installed: false, uiAvailable: true });
  assert.deepEqual(states, ['checking', 'missing', 'uiUnknown', 'updateRequired', 'ready', 'checking', 'missing']);
  assert.deepEqual(states.map(canUseTftFeatures), [false, false, false, false, true, false, false]);
  assert.deepEqual(states.map(isTftPluginInstalled), [false, false, true, true, true, false, false]);
});

test('a stale successful lookup cannot undo removal', async () => {
  const request = pending();
  let current;
  const availability = createTftPluginAvailability(async () => true, () => request.promise, s => { current = s; });
  const refreshing = availability.refresh();
  await Promise.resolve();
  availability.receive({ installed: false });
  request.resolve(true);
  await refreshing;
  assert.equal(current, 'missing');
  assert.equal(canUseTftFeatures(current), false);
});

test('a stale missing result cannot undo installation', async () => {
  const request = pending();
  let current;
  const availability = createTftPluginAvailability(() => request.promise, async () => false, s => { current = s; });
  const refreshing = availability.refresh();
  availability.receive({ installed: true, uiAvailable: true });
  request.resolve(false);
  await refreshing;
  assert.equal(current, 'ready');
  assert.equal(canUseTftFeatures(current), true);
});

test('query failure or malformed status fails closed; a closed WebView does not publish late results', async () => {
  const request = pending();
  const states = [];
  const availability = createTftPluginAvailability(() => request.promise, async () => false, s => states.push(s));
  const refresh = availability.refresh();
  request.reject(new Error('bridge unavailable'));
  await refresh;
  availability.receive({ installed: 'true' });
  availability.close();
  availability.receive({ installed: true });
  assert.deepEqual(states, ['checking', 'unknown', 'unknown']);
  assert.ok(states.every(s => !canUseTftFeatures(s)));
});

test('a normal old to current upgrade only becomes ready after the separate bridge check', async () => {
  let assets = false;
  let fail = false;
  const states = [];
  const availability = createTftPluginAvailability(async () => true, async () => {
    if (fail) throw new Error('UI status unavailable');
    return assets;
  }, s => states.push(s));
  await availability.refresh();
  fail = true;
  await availability.refresh();
  assets = true;
  fail = false;
  await availability.refresh();
  assert.deepEqual(states, ['checking', 'updateRequired', 'checking', 'uiUnknown', 'checking', 'ready']);
});
