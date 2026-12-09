import type { TftBoardUnit, TftShopLuckTarget, TftShopTwoStarReroll } from '../types/models';

const count = (value: unknown): value is number =>
  typeof value === 'number' && Number.isSafeInteger(value) && value >= 0;
const offset = (value: unknown): value is number =>
  typeof value === 'number' && Number.isFinite(value) && value >= 0;

export const supportsTftTwoStarAnalysis = (version?: number | null) => version === 1;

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

/** The saved postgame board is the list. Shop samples only annotate matching members. */
export function getTftPlayedRoster(targets: readonly TftShopLuckTarget[], playedChampionIds?: readonly string[] | null,
  units?: readonly TftBoardUnit[]) {
  const byId = new Map(targets.map(target => [target.championId, target]));
  const played = new Set((Array.isArray(playedChampionIds) ? playedChampionIds : [])
    .filter(id => typeof id === 'string' && /^[A-Za-z0-9_]{1,160}$/.test(id)));
  return [...played].map(championId => {
    const boardCopies = units?.filter(unit => unit.championId === championId) ?? [];
    const stars = boardCopies.length === 1 && count(boardCopies[0].stars)
      && boardCopies[0].stars >= 1 && boardCopies[0].stars <= 4 ? boardCopies[0].stars : null;
    return { championId, target: byId.get(championId), stars };
  });
}

export function summarizeTftRosterOffers(roster: ReturnType<typeof getTftPlayedRoster>, sampledSlots: number,
  sampledRerolls: number) {
  const total = roster.length;
  const absent = { compared: 0, total, actual: null, expected: null, delta: null, referenceCompared: 0 };
  if (!total || !count(sampledRerolls) || sampledRerolls === 0 || sampledSlots !== 5 * sampledRerolls) return absent;
  const comparable = roster.filter(({ target }) => count(target?.offeredCopies) && target.offeredCopies <= sampledSlots);
  const compared = comparable.length;
  if (compared !== total) return { ...absent, compared };
  const seen = comparable.reduce((sum, { target }) => sum + target!.offeredCopies!, 0);
  if (seen > sampledSlots) return absent;

  const validReference = comparable.filter(({ target }) => {
    const ref = target!.equalTierReference;
    return ref && count(ref.sameTierSlots) && ref.sameTierSlots > 0 && ref.sameTierSlots <= sampledSlots
      && target!.offeredCopies! <= ref.sameTierSlots && count(ref.ordinaryChampionCount) && ref.ordinaryChampionCount > 0
      && Number.isFinite(ref.expectedCopies) && Math.abs(ref.expectedCopies - ref.sameTierSlots / ref.ordinaryChampionCount) <= 0.001
      && typeof ref.catalogVersion === 'string' && ref.catalogVersion.trim();
  });
  const observed = { ...absent, actual: seen, compared, referenceCompared: validReference.length };
  if (validReference.length !== total) return observed;
  const versions = new Set<string>();
  const cohorts = new Map<number, { slots: number; denominator: number; seen: number; units: number }>();
  let expected = 0;
  for (const { target } of validReference) {
    const ref = target!.equalTierReference!;
    const cost = target!.cost;
    versions.add(ref.catalogVersion);
    expected += ref.expectedCopies;
    const cohort = cohorts.get(cost) ?? { slots: ref.sameTierSlots, denominator: ref.ordinaryChampionCount, seen: 0, units: 0 };
    cohort.seen += target!.offeredCopies!;
    cohort.units++;
    if (cohort.slots !== ref.sameTierSlots || cohort.denominator !== ref.ordinaryChampionCount
      || cohort.seen > cohort.slots || cohort.units > cohort.denominator) return { ...observed, referenceCompared: 0 };
    cohorts.set(cost, cohort);
  }
  if (versions.size !== 1 || expected > sampledSlots || [...cohorts.values()].reduce((sum, tier) => sum + tier.slots, 0) > sampledSlots) {
    return { ...observed, referenceCompared: 0 };
  }
  const delta = seen - expected;
  return { ...observed, expected, delta: Math.abs(delta) < 0.0005 ? 0 : delta };
}

export function toggleTftRosterFocus(ids: readonly string[], id: string) {
  return ids.includes(id) ? ids.filter(previous => previous !== id) : ids.length < 3 ? [...ids, id] : ids;
}
