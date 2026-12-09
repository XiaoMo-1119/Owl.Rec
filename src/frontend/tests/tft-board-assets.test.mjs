import test from 'node:test';
import assert from 'node:assert/strict';
import { cachedTftBoardPortrait, cachedTftTraitIcon, readableTftId, tftBoardUnitName } from '../src/components/tftBoardAssetPaths.ts';

const base = 'http://127.0.0.1:8123';

test('TFT match art references the local cache and original game ID, never a guessed filename', () => {
  assert.equal(cachedTftBoardPortrait(base, 'DA_Ahri19', 19), `${base}/tft-champion-icon/by-id/DA_Ahri19?set=19`);
  assert.equal(cachedTftBoardPortrait(`${base}/`, 'DA_19_Ahri'), `${base}/tft-champion-icon/by-id/DA_19_Ahri?set=19`);
  assert.equal(cachedTftBoardPortrait(base, 'DA_Ahri19'), `${base}/tft-champion-icon/by-id/DA_Ahri19?set=19`);
  assert.equal(cachedTftTraitIcon(base, 'DA_Jazz19.png'), `${base}/tft-trait-icon/DA_Jazz19.png?cached=1`);
});

test('old or unknown sets and malformed asset IDs are not sent to the current roster', () => {
  assert.equal(cachedTftBoardPortrait(base, 'DA_Ahri19', 18), null);
  assert.equal(cachedTftBoardPortrait(base, 'DA_18_Ahri', 19), null);
  assert.equal(cachedTftBoardPortrait(base, 'DA_Ahri', null), null);
  assert.equal(cachedTftBoardPortrait(base, 'DA_19_../Jinx', 19), null);
  assert.equal(cachedTftBoardPortrait(base, 'https://external.invalid/image.png', 19), null);
  assert.equal(cachedTftBoardPortrait('', 'DA_Ahri19', 19), null);
  assert.equal(cachedTftTraitIcon(base, null), null);
  assert.equal(cachedTftTraitIcon(base, '../dir/trait.png'), null);
  assert.equal(cachedTftTraitIcon(base, 'trait.png?fetch=1'), null);
});

test('portrait and item fallback labels remain readable in the absence of an icon', () => {
  assert.equal(tftBoardUnitName('DA_Ahri19', 19), 'Ahri');
  assert.equal(tftBoardUnitName('DA_19_Ahri', 19), 'Ahri');
  assert.equal(tftBoardUnitName('DA_19_Champion19', 19), 'Champion19');
  assert.equal(tftBoardUnitName('TFT18_MissFortune', 18), 'Miss Fortune');
  assert.equal(readableTftId('TFT_Item_InfinityEdge'), 'Infinity Edge');
});
