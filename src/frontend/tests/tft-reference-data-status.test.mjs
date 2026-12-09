import assert from 'node:assert/strict';
import test from 'node:test';
import { parseTftReferenceDataStatus } from '../src/utils/tftReferenceDataStatus.ts';

const first = { setNumber: 19, gamePatch: '19.1', revision: 2 };
const valid = { state: 'verified', revisions: [first], hasFallbackScopes: false };

test('the Settings summary uses only verified exact-scope revision fields', () => {
  assert.deepEqual(parseTftReferenceDataStatus({ ...valid, revisions: [{ ...first, internalPath: 'ignored' }] }), valid);
  assert.deepEqual(parseTftReferenceDataStatus({ ...valid, state: 'deferred' }), { ...valid, state: 'deferred' });
});

test('unknown scope, malformed status, and duplicate versions never look like installed data', () => {
  for (const value of [
    null, { ...valid, state: 'current' }, { ...valid, revisions: [] }, { ...valid, state: 'noScope' },
    { ...valid, revisions: [first, first] }, { ...valid, revisions: [{ ...first, revision: 0 }] },
    { ...valid, revisions: [{ ...first, gamePatch: 'latest' }] },
    { ...valid, revisions: [{ ...first, gamePatch: '19.1\n' }] },
  ]) assert.equal(parseTftReferenceDataStatus(value), null);
  assert.deepEqual(parseTftReferenceDataStatus({ state: 'noScope', revisions: [], hasFallbackScopes: false }),
    { state: 'noScope', revisions: [], hasFallbackScopes: false });
});
