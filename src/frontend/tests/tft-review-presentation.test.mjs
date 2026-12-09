import test from 'node:test';
import assert from 'node:assert/strict';
import { hasComparableTftBoard, tftProviderHasCatalog, tftTraitBadgeCount } from '../src/components/tftReviewPresentation.ts';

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
