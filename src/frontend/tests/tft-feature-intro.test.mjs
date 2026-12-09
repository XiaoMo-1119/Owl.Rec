import assert from 'node:assert/strict';
import test from 'node:test';
import {
  observeInstalledUpgrade, dismissInstalledIntro, mayShowTftIntro, parseFeatureIntro,
} from '../src/utils/optionalFeatureIntro.ts';

const store = () => {
  const data = new Map();
  return { getItem: (key) => data.get(key) ?? null, setItem: (key, value) => data.set(key, value) };
};
const idle = { state: 'Idle', activeGameId: '', activeGameName: '', isManualRecording: false, isSavingReplay: false };
const upgraded = (storage = store()) => observeInstalledUpgrade(storage, '2.9.23', '2.9.22', true);

test('a verified upgrade defers instead of dismissing during play, recorder startup, buffering, manual recording or replay save', () => {
  const storage = store();
  const pending = upgraded(storage);
  assert.ok(pending?.pending);
  for (const busy of [
    null, { ...idle, state: 'Buffering' }, { ...idle, state: 'RecordingMatch' }, { ...idle, state: 'Error' },
    { ...idle, activeGameId: 'tft' }, { ...idle, activeGameName: 'starting' },
    { ...idle, isManualRecording: true }, { ...idle, isSavingReplay: true },
  ]) {
    assert.equal(mayShowTftIntro(pending, 'ready', true, busy, true), false);
  }
  const afterRelaunch = observeInstalledUpgrade(storage, '2.9.23', '2.9.23', true);
  assert.equal(mayShowTftIntro(afterRelaunch, 'ready', true, idle, true), true);
});

test('fresh installation, unchanged version and downgrade never count as upgrades', () => {
  assert.equal(observeInstalledUpgrade(store(), '2.9.23', undefined, true)?.pending, false);
  assert.equal(observeInstalledUpgrade(store(), '2.9.23', '2.9.23', true)?.pending, false);
  assert.equal(observeInstalledUpgrade(store(), '2.9.23', '2.9.24', true)?.pending, false);
  assert.equal(observeInstalledUpgrade(store(), '2.9.23', 'unverified prior version', true)?.pending, false);
  assert.equal(observeInstalledUpgrade(store(), '2.9.23-beta', '2.9.22', true), null);
});

test('absent, unknown or disabled assistance and background UI suppress the introduction', () => {
  const pending = upgraded();
  for (const status of ['missing', 'unknown', 'checking']) {
    assert.equal(mayShowTftIntro(pending, status, true, idle, true), false);
  }
  assert.equal(mayShowTftIntro(pending, 'ready', false, idle, true), false);
  assert.equal(mayShowTftIntro(pending, 'ready', true, idle, false), false);
  const storage = store();
  assert.equal(observeInstalledUpgrade(storage, '2.9.23', '2.9.22', false)?.pending, false);
  assert.equal(observeInstalledUpgrade(storage, '2.9.23', '2.9.22', true)?.pending, false);
});

test('explicit dismissal survives same-version relaunch; a newer eligible version is independent', () => {
  const storage = store();
  const prior = upgraded(storage);
  const dismissed = dismissInstalledIntro(storage, prior);
  assert.equal(dismissed.pending, false);
  assert.deepEqual(observeInstalledUpgrade(storage, '2.9.23', '2.9.22', true), dismissed);
  assert.equal(observeInstalledUpgrade(storage, '2.9.24', '2.9.23', true)?.pending, true);
});

test('plugin intro is bounded, localized text, with no assumption about legacy analyzers', () => {
  assert.equal(parseFeatureIntro(null), null);
  assert.equal(parseFeatureIntro('garbage'), null);
  assert.equal(parseFeatureIntro(' '.repeat(16385)), null);
  assert.equal(parseFeatureIntro(JSON.stringify({ id: 'tft', locales: { en: { title: 'Test', items: [] } } })), null);
  const descriptor = { id: 'tft', locales: { en: { title: 'Test', items: [{ title: 'Example', body: 'Plain <>& text' }] } } };
  assert.deepEqual(parseFeatureIntro(JSON.stringify(descriptor)), descriptor);
});
