import type { TftShopLuckTarget, TftShopTwoStarReroll } from '../types/models';

const count = (value: unknown): value is number =>
  typeof value === 'number' && Number.isSafeInteger(value) && value >= 0;
const offset = (value: unknown): value is number =>
  typeof value === 'number' && Number.isFinite(value) && value >= 0;

export const supportsTftTwoStarRoles = (version?: number | null) => version === 1;

export function tftTwoStarWindow(data?: TftShopTwoStarReroll | null) {
  if (!data || !offset(data.firstObservedAtSeconds) || !offset(data.startOffsetSeconds)
    || data.firstObservedAtSeconds < data.startOffsetSeconds
    || ![data.confirmedRerolls, data.confirmedPaidRerolls, data.confirmedFreeRerolls, data.unknownPriceRerolls,
      data.unmatchedInputRerolls, data.confirmedPaidGold, data.sampledRerolls, data.sampledSlots].every(count)
    || data.confirmedPaidRerolls + data.confirmedFreeRerolls + data.unknownPriceRerolls !== data.confirmedRerolls
    || (data.confirmedPaidRerolls === 0) !== (data.confirmedPaidGold === 0)
    || data.sampledRerolls > data.confirmedRerolls || data.sampledSlots !== data.sampledRerolls * 5) return null;
  return data;
}

export function tftTwoStarOfferComparison(data: TftShopTwoStarReroll) {
  const reference = data.equalTierReference;
  const actual = data.offeredCopies;
  if (data.sampledSlots <= 0 || !count(actual) || actual > data.sampledSlots || !reference
    || !count(reference.sameTierSlots) || reference.sameTierSlots === 0 || actual > reference.sameTierSlots
    || reference.sameTierSlots > data.sampledSlots || !count(reference.ordinaryChampionCount) || reference.ordinaryChampionCount === 0
    || typeof reference.expectedCopies !== 'number' || !Number.isFinite(reference.expectedCopies)
    || Math.abs(reference.expectedCopies - reference.sameTierSlots / reference.ordinaryChampionCount) > 0.001
    || typeof reference.catalogVersion !== 'string' || !reference.catalogVersion.trim()) return null;
  const delta = actual - reference.expectedCopies;
  return { reference, actual, delta: Math.abs(delta) < 0.0005 ? 0 : delta };
}

export function splitTftShopTargets(targets: readonly TftShopLuckTarget[], playedChampionIds?: readonly string[] | null) {
  const verified = new Set(playedChampionIds ?? []);
  return { played: targets.filter(target => verified.has(target.championId)),
    others: targets.filter(target => !verified.has(target.championId)) };
}

export type TftShopRole = 'carry' | 'tank';
export type TftShopRoleTargets = Record<TftShopRole, string>;
export const otherTftShopRole = (role: TftShopRole): TftShopRole => role === 'carry' ? 'tank' : 'carry';

export function chooseTftShopRoleTarget(current: TftShopRoleTargets, role: TftShopRole, championId: string): TftShopRoleTargets {
  return championId && current[otherTftShopRole(role)] === championId ? current : { ...current, [role]: championId };
}
