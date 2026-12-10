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
import { readFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { exactBoardEquipment } from '../src/components/tftBoardAssetPaths.ts';
import { set19Equipment } from '../src/components/tftSet19Equipment.ts';

test('all 171 locked Riot items have one offline tile and exact names in three languages', () => {
  const lock = JSON.parse(readFileSync(new URL('../../../scripts/tft-reference-source/set19-19.1/equipment-source.lock.json', import.meta.url)));
  const ids = Object.keys(lock.art).sort();
  assert.equal(lock.build, '16.24.1');
  assert.equal(ids.length, 171);
  assert.equal(ids.filter(id => /Radiant/.test(id) && id !== 'DA_RadiantLuckyItemChest').length, 36);
  assert.equal(ids.filter(id => /Emblem/.test(id)).length, 21);
  assert.deepEqual(Object.keys(set19Equipment).sort(), ids);
  for (const [i, id] of ids.entries()) {
    const [tile, tw, cn, en] = set19Equipment[id];
    assert.equal(tile, i);
    for (const [language, name] of [['zh-TW',tw],['zh-CN',cn],['en',en]]) {
      assert.ok(name.trim());
      assert.equal(exactBoardEquipment(id, 19, '19.1', language).name, name);
    }
  }
  const art = readFileSync(new URL('../src/components/tft-set19-equipment.png', import.meta.url));
  assert.equal(art.toString('hex', 0, 8), '89504e470d0a1a0a');
  assert.deepEqual([art.readUInt32BE(16), art.readUInt32BE(20)], [512, 352]);
  assert.equal(createHash('sha256').update(art).digest('hex'), 'd0ef2e78c62addcf314b9df7eb539fceb097fccdb5d8df6298706e9478c59384');
});

test('Mel/Yuumi archive equipment uses official tooltips even offline; no aliases or wrong patches', () => {
  assert.equal(exactBoardEquipment('DA_RabadonsDeathcap', 19, null, 'zh-TW').name, '死亡之帽');
  assert.equal(exactBoardEquipment('DA_RabadonsDeathcap', 19, '19.1', 'en').name, "Rabadon's Deathcap");
  assert.equal(exactBoardEquipment('DA_RabadonsDeathcap_Radiant', 19, '19.1', 'zh-TW').name, '聖光死亡之帽');
  assert.equal(exactBoardEquipment('DA_IllBeats19_Emblem', 19, null, 'zh-TW').name, 'ILLBEATS徽章');
  assert.equal(exactBoardEquipment('TFT_Emblem_CHANGEME', 19, '19.1', 'zh-TW').name, '不世之才徽章');
  for (const [id,set,patch] of [['DA_RabadonsDeathcap',18,'19.1'],['DA_RabadonsDeathcap',null,null],
    ['DA_RabadonsDeathcap',19,'19.2'],['TFT_Item_RabadonsDeathcap',19,'19.1'],['__proto__',19,'19.1']]) {
    assert.equal(exactBoardEquipment(id,set,patch,'zh-TW'), null);
  }
});
