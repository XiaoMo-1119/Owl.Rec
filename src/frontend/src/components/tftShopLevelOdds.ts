import type { TftFinalBoard, TftShopEarlierOffer, TftShopLuck, TftShopLuckTarget, TftShopRound } from '../types/models';

// Per *ordinary slot* cost odds. Pinned to Set 19, patch 19.1; do not follow
// today's table when opening an old recording. The two published tables agree:
// https://tftflow.com/tables/set19/shop-odds-pool-size-xp-table (updated 19.1)
// https://tftacademy.com/tools/tables/shop-odds (Set 19, checked 2026-12-11)
export const set19LevelOdds = [
  [100, 0, 0, 0, 0], [100, 0, 0, 0, 0], [75, 25, 0, 0, 0], [55, 30, 15, 0, 0],
  [45, 33, 20, 2, 0], [30, 40, 25, 5, 0], [16, 30, 43, 10, 1], [15, 20, 32, 30, 3],
  [10, 17, 25, 33, 15], [5, 10, 20, 40, 25], [1, 2, 12, 50, 35],
] as const;

// Exact Riot IDs, not translated names. Tests reconcile all 94 costs, tiers and
// unlock flags against the checked-in Riot Data Dragon 16.24.1 reference pack.
const ordinary = [
  'DA_Elise19 DA_Gnar19 DA_Katarina19 DA_Kayn19 DA_Kennen19 DA_Lillia19 DA_Neeko19 DA_Olaf19 DA_Sett19 DA_Taric19 DA_Varus19 DA_Yunara19 DA_Ziggs19 DA_Zoe19',
  'DA_Annie19 DA_Camille19 DA_Ezreal19 DA_Gragas19 DA_Illaoi19 DA_Jax19 DA_Karthus19 DA_Lucian19 DA_Lux19 DA_Nasus19 DA_Qiyana19 DA_RenataGlasc19 DA_Renekton19',
  'DA_Amumu19 DA_Bard19 DA_Braum19 DA_Briar19 DA_Draven19 DA_Ekko19 DA_Galio19 DA_KSante19 DA_Kaisa19 DA_Malzahar19 DA_Senna19 DA_Swain19 DA_Syndra19 DA_Viego19',
  'DA_19_Ahri DA_Aurora19 DA_Garen19 DA_Graves19 DA_Jhin19 DA_Leona19 DA_Locke19 DA_Mel19 DA_Shyvana19 DA_Xayah19 DA_Yone19 DA_Yorick19 DA_Yuumi19',
  'DA_DrMundo19 DA_MissFortune19 DA_Nidalee19 DA_Nunu19 DA_Rell19 DA_TwistedFate19 DA_Vi19 DA_Zeri19',
];
const locked = [
  'DA_Kobuko19',
  'DA_Ashe19 DA_Lulu19 DA_Samira19 DA_Seraphine19_Indie DA_Tristana19',
  'DA_Evelynn19 DA_Tibbers19',
  'DA_Alistar19 DA_Alune19 DA_Jinx19 DA_Kayle19 DA_Thresh19 DA_Vayne19 DA_Wukong19 DA_Yasuo19 DA_Zac19',
  'DA_AkaliKDA19 DA_Akali_TrueDamage19 DA_Aphelios19 DA_BaronNashor19 DA_Gwen19 DA_Janna19 DA_LeeSin19 DA_Mordekaiser19 DA_Pyke19 DA_Rakan19 DA_Smeech19 DA_Sona19 DA_Taliyah19 DA_Teemo19 DA_Vladimir19',
];
const sevenCost = new Set(['DA_BaronNashor19', 'DA_Rakan19', 'DA_Smeech19', 'DA_Sona19']);
interface UnitRule { tier: number; price: number; ordinaryCount: number | null }
const rules = new Map<string, UnitRule>();
for (let i = 0; i < ordinary.length; i++) {
  const normal = ordinary[i].split(' ');
  for (const [id, unlock] of [...normal.map(id => [id, false] as const),
    ...locked[i].split(' ').map(id => [id, true] as const)])
    rules.set(id.toLowerCase(), { tier: i + 1, price: sevenCost.has(id) ? 7 : i + 1, ordinaryCount: unlock ? null : normal.length });
}
export function referenceUnit(id: string, price: number) {
  const rule = rules.get(id.toLowerCase());
  return rule && rule.price === price ? rule : null;
}

export function observedTierCopies(luck: TftShopLuck, tier: number): number | null {
  if (!Number.isInteger(tier) || tier < 1 || tier > 5 || !validCount(luck.sampledSlots) ||
    !luck.sampledSlots || luck.sampledSlots !== 5 * luck.sampledRerolls) return null;
  const unique = new Set<string>();
  let observed = 0, all = 0;
  for (const target of luck.targets) {
    const id = target.championId.toLowerCase(), copies = target.offeredCopies;
    if (unique.has(id) || copies == null || !validCount(copies)) return null;
    unique.add(id);
    if (!copies) continue;
    const rule = referenceUnit(id, target.cost);
    if (!rule) return null;
    all += copies;
    if (rule.tier === tier) observed += copies;
  }
  return all === luck.sampledSlots ? observed : null;
}

export function levelTableScope(board: TftFinalBoard | null | undefined, queue: string | null | undefined, luck: TftShopLuck) {
  if (board?.setNumber !== 19 || (queue !== 'ranked' && queue !== 'normal') ||
    luck.earlierOfferStatus !== 'analyzed' || !['unknownPatch', 'available', 'noCompleteSamples'].includes(luck.baselineStatus)) return null;
  if (board.gamePatch == null) return 'reference' as const;
  return ['19.1', '16.24'].includes(board.gamePatch) ? 'matched' as const : null;
}

const validCount = (n: number) => Number.isSafeInteger(n) && n >= 0;
const validLevel = (n: number | undefined | null): n is number => !!n && Number.isInteger(n) && n >= 1 && n <= 11;
const histogram = () => Array<number>(11).fill(0);
const sum = (a: readonly number[]) => a.reduce((n, x) => n + x, 0);
function nativeHistogram(values: readonly number[], count: number) {
  return Array.isArray(values) && values.length === 11 && values.every(validCount) && sum(values) <= count ? values : null;
}

// Older reports kept an input's physical order and complete-shop prefix count in
// first-offer receipts, but did not persist the levels. Recover exact indices
// only when ALL roll ordinals reconcile. Stage rollCount/visuals alone are not
// D evidence; stage-end levels cannot be projected back over a level-up.
export function recoverArchiveSampleLevels(luck: TftShopLuck, rounds: readonly TftShopRound[]) {
  const n = luck.confirmedRerolls;
  if (luck.earlierOfferStatus !== 'analyzed' || !validCount(n) || n === 0 || n > 4096 ||
    !validCount(luck.sampledRerolls) || luck.sampledRerolls > n || luck.sampledSlots !== luck.sampledRerolls * 5) return null;
  const receipts = new Map<number,TftShopEarlierOffer>();
  for (const target of luck.targets) {
    const r = target.earlierOffer;
    if (!r) continue;
    if ((r.scope !== 'continuous' && r.scope !== 'stitched') || !validCount(r.earlierConfirmedRerolls) ||
      r.earlierConfirmedRerolls >= n || !validCount(r.earlierCompleteRerolls) || r.earlierCompleteRerolls > r.earlierConfirmedRerolls ||
      !validCount(r.earlierUnmatchedInputs) || !Number.isFinite(r.firstObservedAtSeconds) || r.firstObservedAtSeconds <= 0) return null;
    const prior = receipts.get(r.earlierConfirmedRerolls);
    if (prior && (r.firstObservedAtSeconds !== prior.firstObservedAtSeconds || r.scope !== prior.scope ||
      r.earlierCompleteRerolls !== prior.earlierCompleteRerolls || r.earlierUnmatchedInputs !== prior.earlierUnmatchedInputs)) return null;
    receipts.set(r.earlierConfirmedRerolls, r);
  }
  if (receipts.size !== n || receipts.get(0)?.earlierCompleteRerolls !== 0) return null;
  const unique = new Map<number,{ level: number | null; full: boolean } | null>();
  for (const round of rounds) {
    const level = validLevel(round.startLevel) && round.startLevel === round.endLevel &&
      round.startLevel === round.level ? round.level : null;
    for (const snap of round.snapshots ?? []) {
      const t = snap.offsetSeconds;
      if (!Number.isFinite(t) || t <= 0) continue;
      const cards = snap.cards ?? [];
      const full = cards.length === 5 && cards.every(card => Number.isInteger(card.slot) && card.slot >= 1 && card.slot <= 5 &&
        !!card.name?.trim()) && new Set(cards.map(card => card.slot)).size === 5;
      unique.set(t, unique.has(t) || !validCount(snap.rollIndex) || snap.rollIndex === 0 ? null : { level, full });
    }
  }
  const complete: (number | null)[] = [];
  for (let i = 0; i < n; i++) {
    const r = receipts.get(i)!;
    const next = receipts.get(i + 1);
    if (next && (next.scope !== r.scope || next.earlierUnmatchedInputs < r.earlierUnmatchedInputs ||
      next.firstObservedAtSeconds <= r.firstObservedAtSeconds)) return null;
    const delta = (next?.earlierCompleteRerolls ?? luck.sampledRerolls) - r.earlierCompleteRerolls;
    if (delta !== 0 && delta !== 1) return null;
    const s = unique.get(r.firstObservedAtSeconds);
    complete.push(delta === 1 && s?.full ? s.level : null);
  }
  return complete;
}

export function sampleLevelHistogram(luck: TftShopLuck, archive: (number | null)[] | null, prefix?: TftShopEarlierOffer) {
  const count = prefix?.earlierCompleteRerolls ?? luck.sampledRerolls;
  if (!validCount(count) || count <= 0 || !validCount(luck.confirmedRerolls) || count > luck.confirmedRerolls ||
    !validCount(luck.sampledRerolls) || luck.sampledRerolls > luck.confirmedRerolls || luck.sampledSlots !== luck.sampledRerolls * 5) return null;
  const fresh = prefix ? prefix.completeShopLevels : luck.completeShopLevels;
  if (fresh != null) return nativeHistogram(fresh, count); // Never repair malformed new data with guesses.
  if (!archive || (prefix && prefix.scope !== 'continuous' && prefix.scope !== 'stitched')) return null;
  const end = prefix?.earlierConfirmedRerolls ?? archive.length;
  if (!validCount(end) || end > archive.length) return null;
  const levels = histogram();
  for (const level of archive.slice(0, end)) if (validLevel(level)) levels[level - 1]++;
  return sum(levels) <= count ? levels : null;
}

// Independent ordinary slots, initial equal weights. NOT a live simulator of
// contested pools, unlocked/guaranteed slots, headliners or other shop modifiers.
export function levelSampleModel(levels: readonly number[] | null, tier: number, divisor = 1) {
  if (!levels || levels.length !== 11 || !levels.every(validCount) || !sum(levels) ||
    !Number.isInteger(tier) || tier < 1 || tier > 5 || !Number.isSafeInteger(divisor) || divisor < 1) return null;
  let expectedCopies = 0, logMiss = 0, shops = 0;
  for (const [i, n] of levels.entries()) if (n) {
    const p = set19LevelOdds[i][tier-1] / 100 / divisor;
    expectedCopies += 5*n*p;
    logMiss += 5*n*Math.log1p(-p);
    shops += n;
  }
  return { expectedCopies, atLeastOne: logMiss === 0 ? 0 : -Math.expm1(logMiss), shops };
}

// Use a fixed outcome independent of the units the player kept after seeing the shops.
// Each slot has its own level-specific rate. Convolve the Bernoulli draws to avoid a
// normal approximation for low odds and small samples.
export function highTierLuck(luck: TftShopLuck, levels: readonly number[] | null) {
  if (!levels || levels.length !== 11 || !levels.every(validCount) ||
      sum(levels) !== luck.sampledRerolls || luck.sampledRerolls > 500 ||
      !validCount(luck.confirmedRerolls) || luck.sampledRerolls > luck.confirmedRerolls) return null;
  const four = observedTierCopies(luck, 4);
  const five = observedTierCopies(luck, 5);
  const missed = luck.priceCoverage?.unmatchedInputRerolls ?? 0;
  if (four === null || five === null || !validCount(missed)) return null;
  const actual = four + five;
  const attempts = luck.confirmedRerolls + missed;
  const distribution = offerRange(levels.map((shops, i) => ({
    slots: shops * 5, p: (set19LevelOdds[i][3] + set19LevelOdds[i][4]) / 100,
  })), actual, luck.sampledRerolls);
  if (!distribution) return null;
  return { ...distribution, four, five, attempts, lowCoverage: luck.sampledRerolls * 2 < attempts };
}

// A roster is selected in hindsight, so compare its offers separately from general shop luck.
export function rosterOfferRange(targets: readonly TftShopLuckTarget[], levels: readonly number[] | null, shops: number) {
  if (!targets.length || !validCount(shops) || shops === 0 || shops > 500) return null;
  const weights = [0, 0, 0, 0, 0];
  const seen = new Set<string>();
  let actual = 0;
  for (const unit of targets) {
    const rule = referenceUnit(unit.championId, unit.cost);
    const id = unit.championId.toLowerCase();
    if (!rule?.ordinaryCount || seen.has(id) || unit.offeredCopies == null || !validCount(unit.offeredCopies)) return null;
    seen.add(id);
    weights[rule.tier - 1] += 1 / rule.ordinaryCount;
    actual += unit.offeredCopies;
  }
  if (!levels || levels.length !== 11 || !levels.every(validCount) || sum(levels) !== shops) return null;
  return offerRange(levels.map((n, i) => ({
    slots: n * 5,
    p: set19LevelOdds[i].reduce<number>((rate, percent, tier) => rate + percent * weights[tier] / 100, 0),
  })), actual, shops);
}

export function offerRange(groups: { slots: number; p: number }[], actual: number, sampledShops: number) {
  const probabilities = new Float64Array(sampledShops * 5 + 1);
  probabilities[0] = 1;
  let eligibleSlots = 0;
  let expected = 0;
  for (const { slots, p } of groups) {
    if (!p || !slots) continue;
    expected += slots * p;
    for (let slot = 0; slot < slots; slot++) {
      eligibleSlots++;
      for (let k = eligibleSlots; k > 0; k--) {
        probabilities[k] = probabilities[k] * (1 - p) + probabilities[k - 1] * p;
      }
      probabilities[0] *= 1 - p;
    }
  }
  if (actual > eligibleSlots) return null;
  let cumulative = 0, percentile = 0;
  let low = 0;
  let high = 0;
  for (const [k, probability] of probabilities.entries()) {
    if (k === actual) percentile = cumulative + probability / 2;
    cumulative += probability;
    if (cumulative < 0.1) low = k + 1;
    if (cumulative < 0.9) high = k + 1;
  }
  // This verdict is for observed shops. Coverage is reported separately.
  const enough = sampledShops >= 10 && expected >= 3;
  const verdict = !enough ? 'limited' : percentile >= .95 ? 'hot' : percentile <= .05 ? 'cold'
    : percentile >= .80 ? 'lucky' : percentile <= .20 ? 'unlucky' : 'typical';
  return { actual, expected, low, high, percentile, verdict } as const;
}
