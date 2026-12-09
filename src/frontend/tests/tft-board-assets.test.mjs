import test from 'node:test';
import assert from 'node:assert/strict';
import { cachedTftBoardItemIcon, cachedTftBoardPortrait, cachedTftTraitIcon, readableTftId, tftBoardEquipmentSet, tftBoardUnitName } from '../src/components/tftBoardAssetPaths.ts';

const base = 'http://127.0.0.1:8123';

test('TFT match art references the local cache and original game ID, never a guessed filename', () => {
  assert.equal(cachedTftBoardPortrait(base, 'DA_Ahri19', 19), `${base}/tft-champion-icon/by-id/DA_Ahri19?set=19`);
  assert.equal(cachedTftBoardPortrait(`${base}/`, 'DA_19_Ahri'), `${base}/tft-champion-icon/by-id/DA_19_Ahri?set=19`);
  assert.equal(cachedTftBoardPortrait(base, 'DA_Ahri19'), `${base}/tft-champion-icon/by-id/DA_Ahri19?set=19`);
  assert.equal(cachedTftBoardPortrait(base, 'DA_Seraphine19_Indie'), `${base}/tft-champion-icon/by-id/DA_Seraphine19_Indie?set=19`);
  assert.equal(cachedTftTraitIcon(base, 'DA_Jazz19.png'), `${base}/tft-trait-icon/DA_Jazz19.png?cached=1`);
});

test('archived equipment recovers a missing set only from an exact Set 19 board champion', () => {
  assert.equal(cachedTftBoardItemIcon(base, 'DA_JeweledGauntlet', tftBoardEquipmentSet('DA_Katarina19')),
    `${base}/tft-item-icon/by-id/DA_JeweledGauntlet?set=19`);
  assert.equal(tftBoardEquipmentSet('DA_Katarina19', 18), 18);
  assert.equal(tftBoardEquipmentSet('TFT18_MissFortune'), null);
  assert.equal(tftBoardEquipmentSet('DA_Unsupported19'), null);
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

test('saved champion names follow the app language using only exact official Set 19 IDs', () => {
  assert.equal(tftBoardUnitName('DA_19_Ahri', 19, 'zh-TW'), '阿璃');
  assert.equal(tftBoardUnitName('DA_19_Ahri', 19, 'zh-CN'), '阿狸');
  assert.equal(tftBoardUnitName('DA_19_Ahri', 19, 'en'), 'Ahri');
  assert.equal(tftBoardUnitName('DA_19_Ahri', null, 'zh-TW'), '阿璃');
  assert.equal(tftBoardUnitName('DA_Akali_TrueDamage19', 19, 'zh-TW'), '阿卡莉');
  assert.equal(tftBoardUnitName('DA_19_Ahri', 18, 'zh-TW'), 'Ahri');
  assert.equal(tftBoardUnitName('TFT18_MissFortune', 18, 'zh-TW'), 'Miss Fortune');
  assert.equal(tftBoardUnitName('DA_Ahri19', 19, 'zh-TW'), 'Ahri');
  assert.equal(tftBoardUnitName('DA_19_Ahri', 19, 'fr'), 'Ahri');
});

test('item icons request only safe exact IDs for Set 19 via the local-only endpoint', () => {
  assert.equal(cachedTftBoardItemIcon(`${base}/`, 'TFT_Item_InfinityEdge', 19),
    `${base}/tft-item-icon/by-id/TFT_Item_InfinityEdge?set=19`);
  assert.equal(cachedTftBoardItemIcon(base, 'TFT19_Exact_Identifier', 19),
    `${base}/tft-item-icon/by-id/TFT19_Exact_Identifier?set=19`);
  assert.equal(cachedTftBoardItemIcon(base, 'DA_ExactID', 19), `${base}/tft-item-icon/by-id/DA_ExactID?set=19`);
  for (const id of ['', 'Infinity Edge', 'TFT_Item_A?cached=0', 'TFT_Item_..', 'TFT/123', 'TFT_' + 'A'.repeat(157)]) {
    assert.equal(cachedTftBoardItemIcon(base, id, 19), null);
  }
  assert.equal(cachedTftBoardItemIcon(base, 'TFT_Item_InfinityEdge', 18), null);
  assert.equal(cachedTftBoardItemIcon(base, 'TFT_Item_InfinityEdge'), null);
  assert.equal(cachedTftBoardItemIcon('', 'TFT_Item_InfinityEdge', 19), null);
});
