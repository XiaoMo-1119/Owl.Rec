import assert from 'node:assert/strict';
import test from 'node:test';
import { chooseTftShopRoleTarget, splitTftShopTargets, supportsTftTwoStarRoles, tftTwoStarOfferComparison, tftTwoStarWindow } from '../src/components/tftShopTwoStar.ts';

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
  assert.equal(supportsTftTwoStarRoles(), false);
  assert.equal(supportsTftTwoStarRoles(null), false);
  assert.equal(supportsTftTwoStarRoles(2), false);
  assert.equal(supportsTftTwoStarRoles(1), true);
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

test('verified final-board exact IDs group only matching manual choices', () => {
  const ahri = { championId: 'DA_19_Ahri', name: 'Ahri' };
  const jax = { championId: 'DA_Jax19', name: 'Jax' };
  assert.deepEqual(splitTftShopTargets([jax, ahri], ['DA_19_Ahri', 'DA_Bard19', 'DA_19_Ahri']),
    { played: [ahri], others: [jax] });
  assert.deepEqual(splitTftShopTargets([jax, ahri], ['tft18_Ahri']),
    { played: [], others: [jax, ahri] });
  assert.deepEqual(splitTftShopTargets([jax, ahri]), { played: [], others: [jax, ahri] });
});

test('carry and tank manual choices remain independent and cannot share a champion', () => {
  const assigned = chooseTftShopRoleTarget({ carry: '', tank: '' }, 'carry', 'DA_19_Ahri');
  assert.equal(chooseTftShopRoleTarget(assigned, 'tank', 'DA_19_Ahri'), assigned);
  const both = chooseTftShopRoleTarget(assigned, 'tank', 'DA_Bard19');
  assert.deepEqual(both, { carry: 'DA_19_Ahri', tank: 'DA_Bard19' });
  assert.deepEqual(chooseTftShopRoleTarget(both, 'carry', ''), { carry: '', tank: 'DA_Bard19' });
});
