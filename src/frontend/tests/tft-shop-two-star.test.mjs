import assert from 'node:assert/strict';
import test from 'node:test';
import { getTftPlayedRoster, summarizeTftRosterOffers, supportsTftTwoStarAnalysis, tftTwoStarOfferComparison, tftTwoStarWindow, toggleTftRosterFocus } from '../src/components/tftShopTwoStar.ts';

const reference = { expectedCopies: 8 / 11, sameTierSlots: 8, ordinaryChampionCount: 11, catalogVersion: '16.24.1' };
const window = {
  firstObservedAtSeconds: 16, startOffsetSeconds: 5, stage: '3-2',
  confirmedRerolls: 6, confirmedPaidRerolls: 4, confirmedFreeRerolls: 1,
  unknownPriceRerolls: 1, unmatchedInputRerolls: 1, confirmedPaidGold: 8,
  sampledRerolls: 3, sampledSlots: 15, offeredCopies: 3, equalTierReference: reference,
};

test('valid old and unverified targets remain without a 2-star window', () => {
  assert.equal(tftTwoStarWindow(), null);
  assert.equal(tftTwoStarWindow(null), null);
  assert.equal(tftTwoStarWindow({ ...window, firstObservedAtSeconds: '16' }), null);
  assert.equal(tftTwoStarWindow({ ...window, startOffsetSeconds: 21 }), null);
});

test('legacy serialized nulls are distinct from a completed v1 analysis without evidence', () => {
  assert.equal(supportsTftTwoStarAnalysis(), false);
  assert.equal(supportsTftTwoStarAnalysis(null), false);
  assert.equal(supportsTftTwoStarAnalysis(2), false);
  assert.equal(supportsTftTwoStarAnalysis(1), true);
});

test('priced, free, and unknown confirmed rerolls are distinct; inputs do not count as verified', () => {
  assert.equal(tftTwoStarWindow(window), window);
  assert.equal(tftTwoStarWindow({ ...window, confirmedRerolls: 7 }), null);
  assert.equal(tftTwoStarWindow({ ...window, confirmedPaidGold: -1 }), null);
  const noConfirmedSpend = { ...window, confirmedPaidGold: 0, confirmedPaidRerolls: 0, confirmedFreeRerolls: 5 };
  assert.equal(tftTwoStarWindow(noConfirmedSpend), noConfirmedSpend);
});

test('comparison uses the same clean complete shop samples and a labeled equal-cost baseline', () => {
  assert.deepEqual(tftTwoStarOfferComparison(window), { reference, actual: 3, delta: 3 - 8 / 11 });
  const fewer = tftTwoStarOfferComparison({ ...window, offeredCopies: 0 });
  assert.equal(fewer.delta, -8 / 11);
  const oneExpected = { ...reference, ordinaryChampionCount: 8, expectedCopies: 1 };
  assert.equal(tftTwoStarOfferComparison({ ...window, equalTierReference: oneExpected, offeredCopies: 1 }).delta, 0);
  assert.equal(tftTwoStarWindow({ ...window, sampledSlots: 14 }), null);
  assert.equal(tftTwoStarOfferComparison({ ...window, sampledSlots: 0 }), null);
  assert.equal(tftTwoStarOfferComparison({ ...window, offeredCopies: null }), null);
  assert.equal(tftTwoStarOfferComparison({ ...window, equalTierReference: null }), null);
  assert.equal(tftTwoStarOfferComparison({ ...window, equalTierReference: { ...reference, expectedCopies: 4 } }), null);
});

test('the saved final-board order is canonical; include fighters with no shop result and not off-board offers', () => {
  const ahri = { championId: 'DA_19_Ahri', name: 'Ahri' };
  const jax = { championId: 'DA_Jax19', name: 'Jax' };
  const board = [{ championId: ahri.championId, stars: 2 }, { championId: 'DA_Bard19', stars: 3 }];
  assert.deepEqual(getTftPlayedRoster([jax, ahri], ['DA_Bard19', ahri.championId, ahri.championId, '?'], board), [
    { championId: 'DA_Bard19', target: undefined, stars: 3 },
    { championId: ahri.championId, target: ahri, stars: 2 },
  ]);
  assert.equal(getTftPlayedRoster([ahri], ['tft18_Ahri'])[0].target, undefined);
  assert.equal(getTftPlayedRoster([ahri], [ahri.championId], [...board, ...board])[0].stars, null);
  assert.deepEqual(getTftPlayedRoster([jax, ahri]), []);
});

test('aggregate consumes only whole-clip offers, not individual cutoffs, gold, or hypothetical input', () => {
  const ahri = { championId: 'DA_19_Ahri', cost: 4, offeredCopies: 2, equalTierReference: reference, twoStarReroll: window };
  const bard = { championId: 'DA_Bard19', cost: 2, offeredCopies: 0,
    equalTierReference: { ...reference, sameTierSlots: 4, ordinaryChampionCount: 8, expectedCopies: 0.5 } };
  const results = summarizeTftRosterOffers(getTftPlayedRoster([ahri, bard], [ahri.championId, bard.championId, ahri.championId]), 15, 3);
  assert.equal(results.total, 2);
  assert.equal(results.actual, 2); // No disjoint cutoff's 3 copies or 8g included.
  assert.equal(results.expected, 8 / 11 + 0.5);
  const absent = summarizeTftRosterOffers(getTftPlayedRoster([ahri], [ahri.championId, bard.championId]), 15, 3);
  assert.equal(absent.compared, 1); assert.equal(absent.actual, null); assert.equal(absent.delta, null);
  const noBaseline = summarizeTftRosterOffers(getTftPlayedRoster([ahri, { ...bard, equalTierReference: null }],
    [ahri.championId, bard.championId]), 15, 3);
  assert.equal(noBaseline.actual, 2); assert.equal(noBaseline.expected, null); assert.equal(noBaseline.delta, null);
  const mismatch = summarizeTftRosterOffers(getTftPlayedRoster([ahri, { ...bard, cost: 4 }],
    [ahri.championId, bard.championId]), 15, 3);
  assert.equal(mismatch.actual, 2); assert.equal(mismatch.expected, null);
});

test('focus selections toggle exact IDs, stay distinct, and stop at three', () => {
  const full = ['X', 'Y', 'Z'];
  assert.equal(toggleTftRosterFocus(full, 'W'), full);
  assert.deepEqual(toggleTftRosterFocus(full, 'Y'), ['X', 'Z']);
  assert.deepEqual(toggleTftRosterFocus(['X'], 'W'), ['X', 'W']);
});
