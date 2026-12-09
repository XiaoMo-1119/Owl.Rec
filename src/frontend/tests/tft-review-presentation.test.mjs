import test from 'node:test';
import assert from 'node:assert/strict';
import { hasComparableTftBoard, tftProviderHasCatalog, tftTraitBadgeCount } from '../src/components/tftReviewPresentation.ts';
import { getTftTraitReference } from '../src/components/tftOfficialTraitReference.ts';

const rail = (apiName, count, extra = {}) => ({
  apiName, count, name: 'Localized title', source: 'left_bar_name', breakpoints: [1], activeStyle: 0, offsetSeconds: 12,
  ...extra,
});
const board = (...championIds) => ({ units: championIds.map(championId => ({ championId, stars: 1 })) });

test('verified canonical solo traits are unnumbered without changing observed evidence', () => {
  for (const id of ['DA_Malzahar19_UniqueTrait', 'DA_Garen19_UniqueTrait', 'DA_Nunu19_UniqueTrait', 'DA_Teemo19_UniqueTrait']) {
    const row = Object.freeze(rail(id, 0));
    assert.equal(tftTraitBadgeCount(row), null);
    assert.equal(row.count, 0);
    assert.equal(tftTraitBadgeCount(rail(id.toUpperCase(), 1, { source: 'left_bar' })), null);
    // Existing compact Library rows carry approved canonical IDs but strip optional catalog fields.
    assert.equal(tftTraitBadgeCount(rail(id, 1, { source: 'left_bar', breakpoints: null })), null);
  }
});

test('similar IDs, other single-tier traits, conflicting metadata and unexpected counts fail closed', () => {
  const composer = 'DA_Malzahar19_UniqueTrait';
  assert.equal(tftTraitBadgeCount(rail('different-single-tier-trait', 0, { name: '作曲' })), '?');
  assert.equal(tftTraitBadgeCount(rail('DA_Malzahar18_UniqueTrait', 0)), '?');
  assert.equal(tftTraitBadgeCount(rail('DA_RnB19', 1)), 1);
  assert.equal(tftTraitBadgeCount(rail(composer, 0, { breakpoints: [1, 2] })), '?');
  assert.equal(tftTraitBadgeCount(rail(composer, 1, { nextBreakpoint: 2 })), 1);
  assert.equal(tftTraitBadgeCount(rail(composer, 1, { source: 'deduced' })), 1);
  assert.equal(tftTraitBadgeCount(rail(composer, 2)), 2);
});

test('verified board must contain at least two distinct identities for a no-match verdict', () => {
  assert.equal(hasComparableTftBoard(undefined), false);
  assert.equal(hasComparableTftBoard(board()), false);
  assert.equal(hasComparableTftBoard(board('DA_19_Ahri')), false);
  assert.equal(hasComparableTftBoard(board('DA_19_Ahri', 'DA_Ahri19', '  ', '')), false);
  assert.equal(hasComparableTftBoard(board('DA_19_Ahri', 'TFT19_Ahri')), false);
  assert.equal(hasComparableTftBoard(board('DA_19_Ahri', 'DA_Bard19')), true);
  assert.equal(hasComparableTftBoard(board('TFT18_MissFortune', 'TFT18_Draven')), true);
});

test('an unavailable or not-analyzed provider does not imply comparison of a retrieved catalog', () => {
  for (const status of ['live', 'cached', 'stale']) assert.equal(tftProviderHasCatalog(status), true);
  for (const status of ['unavailable', 'notAnalyzed']) assert.equal(tftProviderHasCatalog(status), false);
});


test('Riot trait references are localized and preserve mode-specific thresholds', () => {
  for (const [locale, effect] of [['zh-TW', '禮物'], ['zh-CN', '礼物'], ['en', 'gifts']]) {
    const reference = getTftTraitReference('DA_IonicSpark19', locale, 19);
    assert.match(reference.description, new RegExp(effect, 'i'));
    assert.deepEqual(reference.breakpoints, [3, 5, 7]);
  }
  assert.deepEqual(getTftTraitReference('DA_RnB19', 'zh-TW', 19).breakpoints, [1, 2]);
  assert.match(getTftTraitReference('DA_KDA19', 'en', 19).description, /stars/);
  assert.equal(getTftTraitReference('DA_MysticInstrument19', 'en', 19).breakpoints, null);
});

test('exact Riot IDs can identify old Set 19 saves but cannot override a conflicting set', () => {
  assert.match(getTftTraitReference('DA_Garen19_UniqueTrait', 'zh-TW', null).description, /護盾/);
  assert.equal(getTftTraitReference('DA_Garen19_UniqueTrait', 'zh-TW', 18), null);
  for (const id of ['TFT18_IonicSpark', 'Choko_IonicSpark', 'Ionic Spark', '__proto__', 'DA_IonicSpark19 ']) {
    assert.equal(getTftTraitReference(id, 'zh-TW', 19), null);
  }
  assert.equal(getTftTraitReference('DA_IonicSpark19', 'fr', 19), null);
});

test('pinned trait effect tables agree with canonical thresholds and never claim unverified splits', () => {
  const expected = {
    DA_Frontman19: [['15%', '25%'], ['22%', '40%'], ['35%', '60%']],
    DA_Arcanist19: [['12%'], ['18%'], ['30%']],
    DA_Bodyguard19: [['22'], ['55'], ['105']],
    DA_Choreographer19: [['150', '6%'], ['225', '9%'], ['375', '13%'], ['550', '18%']],
    DA_Jazz19: [['1%', '1%'], ['1.5%', '1.5%'], ['2%', '1.75%']],
  };
  for (const language of ['zh-TW', 'zh-CN', 'en']) {
    for (const [id, rows] of Object.entries(expected)) {
      const { breakpoints, effects } = getTftTraitReference(id, language, 19);
      assert.deepEqual(effects.rows.map(row => row.at), breakpoints);
      assert.deepEqual(effects.rows.map(row => row.values), rows);
      assert.equal(effects.columns.length, rows[0].length);
      assert.ok(effects.intro.length > 0 && effects.columns.every(Boolean));
      assert.equal(getTftTraitReference(id, language, 18), null);
    }
  }
  assert.match(getTftTraitReference('DA_Frontman19', 'zh-TW', 19).effects.intro, /100/);
  assert.match(getTftTraitReference('DA_Heartsteel19', 'en', 19).effects.rows.at(-1).values[0], /120%/);
  assert.equal(getTftTraitReference('DA_KDA19', 'zh-TW', 19).effects, null);
  assert.equal(getTftTraitReference('Frontman', 'en', undefined), null);
});
