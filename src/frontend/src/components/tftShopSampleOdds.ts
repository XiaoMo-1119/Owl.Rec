import type { TftShopEarlierOffer, TftShopLuckTarget } from '../types/models';

type EqualTierReference = NonNullable<TftShopLuckTarget['equalTierReference']>;

const slotsPerShop = 5;

export function validatedEarlierShopOffer(offer: TftShopEarlierOffer | null | undefined, total: number) {
  if (!offer || !Number.isFinite(offer.firstObservedAtSeconds) || offer.firstObservedAtSeconds <= 0 ||
    !Number.isSafeInteger(total) || !Number.isSafeInteger(offer.earlierConfirmedRerolls) ||
    !Number.isSafeInteger(offer.earlierCompleteRerolls) || !Number.isSafeInteger(offer.earlierUnmatchedInputs) ||
    offer.earlierConfirmedRerolls < 0 || offer.earlierConfirmedRerolls >= total ||
    offer.earlierCompleteRerolls < 0 || offer.earlierCompleteRerolls > offer.earlierConfirmedRerolls ||
    offer.earlierUnmatchedInputs < 0 || !['continuous', 'stitched', 'segment'].includes(offer.scope)) return null;
  return offer;
}

export function verifiedShopSampleSlots(sampledShops: number, confirmedRerolls: number, slots: number): number | null {
  return Number.isSafeInteger(sampledShops) && Number.isSafeInteger(confirmedRerolls) && Number.isSafeInteger(slots)
    && sampledShops > 0 && sampledShops <= confirmedRerolls && slots === sampledShops * slotsPerShop ? slots : null;
}

export function parseShopSlotRate(input: string): number | null {
  const decimal = input.trim().replace(',', '.');
  if (!/^(?:\d{1,3}(?:\.\d{0,3})?|\.\d{1,3})$/.test(decimal)) return null;
  const percent = Number(decimal);
  return percent >= 0 && percent <= 100 ? percent / 100 : null;
}

// This intentionally models a hypothetical sample of independent slots, not
// draws from the actual finite shared pool. Missing shops are never counted.
export function modelShopSample(slots: number, rate: number) {
  if (!Number.isSafeInteger(slots) || slots <= 0 || !Number.isFinite(rate) || rate < 0 || rate > 1) return null;
  const atLeastOne = rate === 0 ? 0 : rate === 1 ? 1 : -Math.expm1(slots * Math.log1p(-rate));
  return { expectedCopies: slots * rate, atLeastOne };
}

export function modelEqualTierShopSample(reference: EqualTierReference | null | undefined, completeSlots: number | null) {
  if (!reference || completeSlots === null || !Number.isSafeInteger(reference.ordinaryChampionCount)
    || reference.ordinaryChampionCount <= 0 || reference.sameTierSlots > completeSlots) return null;
  const model = modelShopSample(reference.sameTierSlots, 1 / reference.ordinaryChampionCount);
  // Check old cached results before comparing estimates across unrelated evidence.
  return model && Number.isFinite(reference.expectedCopies)
    && Math.abs(reference.expectedCopies - model.expectedCopies) <= 1e-9 ? model : null;
}
