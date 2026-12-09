import assert from 'node:assert/strict';
import test from 'node:test';
import { createTftReviewToolUpdates } from '../src/utils/tftReviewToolUpdates.ts';

const status = (state, availableVersion = null) => ({
  state, installedVersion: '2.10.17', availableVersion, hostVersion:'2.10.17',
  compatibleHostVersion: '2.10.17', installedSource: 'hostPinned', independentUpdatesSupported:true,
});
const deferred = () => {
  let resolve;
  const promise = new Promise(r => { resolve = r; });
  return { promise, resolve };
};

function harness(read = async () => status('idle'), check = async () => status('available', '1.0.0-beta'), apply = async () => status('restartRequired', '1.0.0-beta')) {
  const calls = [];
  const changes = [];
  const trace = (name, run) => async () => { calls.push(name); return run(); };
  const controller = createTftReviewToolUpdates(trace('cache', read), trace('check', check), trace('apply', apply), next => changes.push(next));
  return { controller, calls, changes, state: () => changes.at(-1)?.state };
}

test('opening Settings reads local status; neither a cold start nor an available event applies anything', async () => {
  const { controller, calls, state } = harness();
  await controller.readCached();
  assert.equal(state(), 'idle');
  controller.receive(status('available', '1.0.0-beta'));
  assert.equal(state(), 'available');
  assert.deepEqual(calls, ['cache']);
});

test('only explicit actions can check or download; a compatible update waits for the next launch', async () => {
  const { controller, calls, state } = harness();
  await controller.invoke('apply');
  assert.deepEqual(calls, []);
  const checking = controller.invoke('check');
  assert.equal(state(), 'checking');
  await controller.invoke('check');
  await checking;
  assert.equal(state(), 'available');
  const installing = controller.invoke('apply');
  assert.equal(state(), 'installing');
  await controller.invoke('apply');
  await installing;
  assert.equal(state(), 'restartRequired');
  await controller.invoke('check');
  await controller.invoke('apply');
  assert.deepEqual(calls, ['check', 'apply']);
});

test('late cached and check replies never overwrite newer pushed states', async () => {
  const cached = deferred();
  const network = deferred();
  const { controller, state } = harness(() => cached.promise, () => network.promise);
  const loading = controller.readCached();
  controller.receive(status('upToDate'));
  cached.resolve(status('idle'));
  await loading;
  assert.equal(state(), 'upToDate');
  const checking = controller.invoke('check');
  controller.receive({ ...status('hostUpdateRequired', '1.0.0-beta'), compatibleHostVersion:'2.10.18' });
  network.resolve(status('available', '1.0.0-beta'));
  await checking;
  assert.equal(state(), 'hostUpdateRequired');
});

test('active progress messages do not suppress a final request reply', async () => {
  const network = deferred();
  const { controller, state } = harness(undefined, () => network.promise);
  const checking = controller.invoke('check');
  controller.receive(status('checking'));
  network.resolve(status('upToDate'));
  await checking;
  assert.equal(state(), 'upToDate');
});

test('apply coalesces its signed recheck and publishes one stable progress state before staging', async () => {
  const network = deferred();
  const { controller, changes, calls } = harness(undefined, undefined, () => network.promise);
  controller.receive(status('available', '1.0.0-beta'));
  const applying = controller.invoke('apply');
  controller.receive(status('checking'));
  controller.receive(status('available', '1.0.0-beta'));
  controller.receive(status('installing', '1.0.0-beta'));
  await controller.invoke('apply');
  assert.deepEqual(changes.map(x => x.state), ['available', 'installing']);
  controller.receive(status('restartRequired', '1.0.0-beta'));
  network.resolve(status('checking'));
  await applying;
  assert.deepEqual(changes.map(x => x.state), ['available', 'installing', 'restartRequired']);
  assert.deepEqual(calls, ['apply']);
});

test('Settings Check can repair the current host package without exposing a separate Apply action', async () => {
  const outcomes = ['waitingForIdle', 'standardLaunchRequired', 'captureUnavailable', 'hostCompatible'];
  const { controller, calls, state } = harness(undefined, async () => status(outcomes.shift()));
  for (const expected of ['waitingForIdle', 'standardLaunchRequired', 'captureUnavailable', 'hostCompatible']) {
    await controller.invoke('check');
    assert.equal(state(), expected);
    await controller.invoke('apply');
  }
  assert.deepEqual(calls, ['check', 'check', 'check', 'check']);
});

test('unsupported or malformed host data is not treated as an authentic or available update', async () => {
  const { controller, calls, state } = harness(async () => null, async () => status('available', '<invalid>'));
  await controller.readCached();
  assert.equal(state(), 'unavailable');
  await controller.invoke('check');
  await controller.invoke('apply');
  assert.equal(state(), 'unavailable');
  assert.deepEqual(calls, ['cache', 'check']);
  controller.receive(status('notInstalled'));
  await controller.invoke('check');
  assert.deepEqual(calls, ['cache', 'check']);
});

test('network failures can be retried and closing the controller discards in-flight replies', async () => {
  const { controller, changes, state } = harness(undefined, async () => { throw new Error('offline'); });
  await controller.invoke('check');
  assert.equal(state(), 'error');
  const checking = controller.invoke('check');
  assert.equal(state(), 'checking');
  const observed = changes.length;
  controller.close();
  await checking;
  controller.receive(status('available', '1.0.0-beta'));
  assert.equal(changes.length, observed);
});

test('a truly deferred TFT-client update shows its own restart state and cannot be manually applied', async () => {
  const network = deferred();
  const { controller, calls, state } = harness(undefined, () => network.promise);
  const checking = controller.invoke('check');
  controller.receive(status('restartTftRequired'));
  network.resolve(status('waitingForIdle'));
  await checking;
  assert.equal(state(), 'restartTftRequired');
  await controller.invoke('check');
  await controller.invoke('apply');
  assert.deepEqual(calls, ['check']);
  controller.receive(status('hostCompatible'));
  assert.equal(state(), 'hostCompatible');
});

test('Check cannot offer Apply for a different exact host or without an enabled signed channel', async () => {
  const replies = [
    { ...status('available', '1.0.0-beta'), compatibleHostVersion:'2.10.18' },
    { ...status('available', '1.0.0-beta'), independentUpdatesSupported:false },
    { state:'available', availableVersion:'1.0.0-beta' },
    status('available', '1.0.0-beta.01'),
  ];
  const { controller, calls, state } = harness(undefined, async () => replies.shift());
  for (let i = 0; i < 4; i++) {
    await controller.invoke('check');
    assert.equal(state(), 'unavailable');
    await controller.invoke('apply');
  }
  assert.deepEqual(calls, ['check','check','check','check']);
});

test('the active Helper beta version and staged version never overwrite host identity', async () => {
  const { controller, changes } = harness();
  controller.receive({ ...status('restartRequired', '1.0.0-beta.1'), installedSource:'signed', installedVersion:'1.0.0-beta' });
  assert.deepEqual(changes.at(-1), {
    state:'restartRequired', installedVersion:'1.0.0-beta', availableVersion:'1.0.0-beta.1',
    hostVersion:'2.10.17', compatibleHostVersion:'2.10.17', installedSource:'signed', independentUpdatesSupported:true,
  });
});
