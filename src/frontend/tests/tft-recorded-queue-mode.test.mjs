import assert from 'node:assert/strict';
import test from 'node:test';
import { getRecordedTftQueueMode } from '../src/utils/tftRecordedQueueMode.ts';

const clip = (tftQueueMode, extra = {}) => ({
  gameId: 'tft', clipType: 'AutoHighlight', metadata: { tftQueueMode, gameMode: 'TFT', result: 'Win' },
  title: 'Ranked game · 故意放積分的影片名稱', ...extra,
});

test('mode comes only from the canonical stored TFT category, never titles, rank or clip type', () => {
  assert.equal(getRecordedTftQueueMode([clip('ranked')]), 'ranked');
  assert.equal(getRecordedTftQueueMode([clip('normal')]), 'normal');
  for (const value of [undefined, null, 1090, '1100', 'Ranked', 'double-up']) {
    assert.equal(getRecordedTftQueueMode([clip(value)]), undefined);
  }
  assert.equal(getRecordedTftQueueMode([clip('ranked', { gameId: 'lol' })]), undefined);
  assert.equal(getRecordedTftQueueMode([clip('normal', { clipType: 'TrimmedExport' })]), undefined);
});

test('same-match siblings fill missing data but conflicting observations do not label the card', () => {
  assert.equal(getRecordedTftQueueMode([clip(null), clip('ranked', { clipType: 'FullMatch' })]), 'ranked');
  assert.equal(getRecordedTftQueueMode([clip('normal'), clip('normal')]), 'normal');
  assert.equal(getRecordedTftQueueMode([clip('normal'), clip('ranked')]), undefined);
});
