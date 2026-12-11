import test from 'node:test';
import assert from 'node:assert/strict';
import { hasComparableTftBoard, tftProviderHasCatalog, tftTraitBadgeCount, tftActiveEffectTier, countTftRecordedShopInputs } from '../src/components/tftReviewPresentation.ts';
import { getTftTraitReference } from '../src/components/tftOfficialTraitReference.ts';
import { set19EffectDetails } from '../src/components/tftSet19EffectDetails.ts';
import { readFileSync } from 'node:fs';

const rail = (apiName, count, extra = {}) => ({
  apiName, count, name: 'Localized title', source: 'left_bar_name', breakpoints: [1], activeStyle: 0, offsetSeconds: 12,
  ...extra,
});
const board = (...championIds) => ({ units: championIds.map(championId => ({ championId, stars: 1 })) });

test('effect table highlights the highest reached verified board tier, not a lower or unknown tier', () => {
  const id = 'DA_Pentakill19';
  const effects = getTftTraitReference(id, 'zh-TW', 19).effects;
  const trait = rail(id, 7, { source: 'final_board', activeStyle: 4, breakpoints: null });
  assert.equal(tftActiveEffectTier(trait, effects, true), 7);
  assert.equal(tftActiveEffectTier({ ...trait, count: 6, nextBreakpoint: 7 }, effects, true), 5);
  assert.equal(tftActiveEffectTier({ ...trait, breakpoints: [3, 5, 6] }, effects, true), null);
  assert.equal(tftActiveEffectTier({ ...trait, nextBreakpoint: 7 }, effects, true), null);
  assert.equal(tftActiveEffectTier({ ...trait, activeStyle: 0 }, effects, true), null);
  assert.equal(tftActiveEffectTier(trait, effects, false), null);
  assert.equal(tftActiveEffectTier({ ...trait, source: 'deduced' }, effects, true), null);
  assert.equal(tftActiveEffectTier({ ...trait, source: 'left_bar', count: 6 }, effects, true), null);
  assert.equal(tftActiveEffectTier({ ...trait, source: 'left_bar' }, effects, true), 7);
  const kda = getTftTraitReference('DA_KDA19', 'zh-TW', 19).effects;
  const stars = { ...trait, count: 13, apiName: 'DA_KDA19' };
  assert.equal(tftActiveEffectTier(stars, kda, true), 13);
  assert.equal(tftActiveEffectTier({ ...stars, source: 'left_bar' }, kda, true), null);
});

test('verified canonical solo traits are unnumbered without changing observed evidence', () => {
  for (const id of ['DA_Malzahar19_UniqueTrait', 'DA_Garen19_UniqueTrait', 'DA_Nunu19_UniqueTrait', 'DA_Teemo19_UniqueTrait']) {
    const row = Object.freeze(rail(id, 0));
    assert.equal(tftTraitBadgeCount(row), null);
    assert.equal(row.count, 0);
    assert.equal(tftTraitBadgeCount(rail(id.toUpperCase(), 1, { source: 'left_bar' })), null);
    assert.equal(tftTraitBadgeCount(rail(id, 1, { source: 'final_board' })), null);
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

test('pinned effect tables preserve the verified 19.1 values', () => {
  const expected = {
    DA_Frontman19: [['15%', '25%'], ['22%', '40%'], ['35%', '60%']],
    DA_Arcanist19: [['12%', '25%'], ['18%', '50%'], ['30%', '75%']],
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
  assert.equal(getTftTraitReference('Frontman', 'en', undefined), null);
});

test('all 50 official Set 19 IDs have localized effect coverage and no invented independent tiers', () => {
  const { ids } = JSON.parse(readFileSync(new URL('./fixtures/riot-tft-traits-16.24.1.json', import.meta.url), 'utf8'));
  assert.equal(new Set(ids).size, 50);
  assert.deepEqual(Object.keys(set19EffectDetails).sort(), ids);
  const describe = [];
  for (const language of ['zh-TW', 'zh-CN', 'en']) {
    for (const id of ids) {
      const { breakpoints, effects } = getTftTraitReference(id, language, 19);
      assert.ok(effects, id + ' missing in ' + language);
      assert.ok(effects.intro || effects.notes.length > 0, id);
      assert.ok(effects.notes.every(note => note.label && note.text), id);
      assert.equal(getTftTraitReference(id, language, 18), null);
      if (effects.basis === 'unique' || effects.basis === 'related') {
        assert.deepEqual(breakpoints, effects.basis === 'unique' ? [1] : null, id);
        assert.equal(effects.rows.length, 0, id);
      } else {
        assert.deepEqual(effects.rows.map(row => row.at), breakpoints, id);
        assert.ok(effects.rows.length > 0 && effects.columns.every(Boolean), id);
        assert.ok(effects.rows.every(row => row.values.length === effects.columns.length && row.values.every(Boolean)), id);
      }
      if (language === 'en') describe.push(effects.basis);
    }
  }
  assert.deepEqual(describe.reduce((counts, kind) => ({ ...counts, [kind]: (counts[kind] ?? 0) + 1 }), {}),
    { units: 27, stars: 1, unique: 21, related: 1 });
});

test('single-trait effects, star tiers, and Dec 8 changes stay distinct from observed counts', () => {
  const effects = id => getTftTraitReference(id, 'en', 19).effects;
  assert.equal(effects('DA_Garen19_UniqueTrait').basis, 'unique');
  assert.match(effects('DA_Garen19_UniqueTrait').notes.map(n => n.text).join(' '), /35%.*50% → 40%.*6 s → 4 s/);
  assert.equal(effects('DA_MysticInstrument19').basis, 'related');
  assert.match(effects('DA_Seraphine19_SuperstarTrait').notes[0].text, /four/);
  assert.deepEqual(effects('DA_Illbeats19').rows.map(row => row.values), [['10', '—'], ['15 → 16', '—'], ['18', '+65% → +50%']]);
  assert.equal(effects('DA_KDA19').basis, 'stars');
  assert.match(effects('DA_KDA19').rows[0].values[0], /10% → 8%/);
  assert.equal(effects('DA_KDA19').dec8, true);
  assert.equal(effects('DA_Frontman19').dec8, false);
});
// Load the optional review component itself; both the compact panel and standalone
// view use this slot resolver. No browser, network, user clips or live game needed.
test('augment picked badges use the final offer identity, not the first same-name row', async () => {
  const { createServer } = await import('vite');
  const { fileURLToPath } = await import('node:url');
  const root = fileURLToPath(new URL('../', import.meta.url));
  const vite = await createServer({ configFile: false, root, logLevel: 'error', appType: 'custom',
    server: { middlewareMode: true, hmr: false, watch: null } });
  try {
    const { getPickedAugmentSlot: picked } = await vite.ssrLoadModule('/src/components/TftAugmentTools.tsx');
    const c = (catalogId, name = '複製') => ({ catalogId, name, offsetSeconds: 504 });
    const item = c('DA_Replication'), econ = c('DA_Cloning'), old = c(null), synthetic = c('name:複製');
    const round = (selected, cards) => ({ stage: '3-2', offsetSeconds: 504, selected,
      slots: cards.map((initial, i) => ({ slot: i + 1, initial, replacements: [] })) });
    const pickedAt = choice => ({ ...choice, offsetSeconds: 510 });
    assert.equal(picked(round(pickedAt(item), [econ, null, item])), 3);
    assert.equal(picked(round(c(item.catalogId, 'Replication'), [econ, null, item])), 3); // localized summary
    assert.equal(picked(round(pickedAt(econ), [econ, null, item])), 1);
    assert.equal(picked(round(old, [econ, null, item])), null);
    assert.equal(picked(round(synthetic, [econ, null, item])), null);
    assert.equal(picked(round(item, [old, null, econ])), null);
    assert.equal(picked(round(item, [item, null, item])), null);
    assert.equal(picked(round(item, [econ])), null); // unique but conflicting: no name fallback
    assert.equal(picked(round(null, [econ, null, item])), null);
    assert.equal(picked(round(pickedAt(old), [null, null, item])), 3); // preserve unique legacy matches
    assert.equal(picked(round(item, [null, old])), 2);
    assert.equal(picked(round(synthetic, [null, null, old])), 3);
    const rerolled = round(pickedAt(item), [item, econ, null]);
    rerolled.slots[0].replacements.push(c('other', '另一張'));
    assert.equal(picked(rerolled), null); // initial offer is no longer selectable
    rerolled.slots[1].initial = old;
    assert.equal(picked(rerolled), null); // no reattribution of a known replaced ID to a name-only lane
    rerolled.slots[2].replacements.push(item);
    assert.equal(picked(rerolled), 3);
  } finally { await vite.close(); }
});

test('recorded D, F and shop clicks are visible without review or OCR evidence', () => {
  const d = { action: 'reroll', source: 'key', offsetSeconds: 12.32 };
  const f = { action: 'buy_xp', source: 'key', offsetSeconds: 15.71 };
  assert.deepEqual(countTftRecordedShopInputs([
    d, d, { ...d, offsetSeconds: 12.64 }, { ...d, source: 'click' },
    f, { ...f, source: 'click' }, { ...f, action: 'shop_slot_1' },
    { ...d, source: 'ocr' }, { ...d, offsetSeconds: NaN }, { ...f, offsetSeconds: -1 },
  ]), { reroll: { key: 2, click: 1 }, buy_xp: { key: 1, click: 1 } });
});
