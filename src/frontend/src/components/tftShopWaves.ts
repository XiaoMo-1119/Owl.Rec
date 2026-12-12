import { buildTftReplayLossMarkers, isVerifiedTftUpgrade } from './tftAugmentReplayEvents.ts';
import type { TftAugmentReview, TftShopDraw, TftShopRound, TftFinalBoard, TftShopLuck, TftShopLuckTarget, TftWaveGoal, TimelineEvent } from '../types/models';
import { offerRange, referenceUnit, set19LevelOdds } from './tftShopLevelOdds.ts';

const complete = (d: TftShopDraw) => Array.isArray(d.slots) && d.slots.length === 5 && d.slots.every(Boolean)
  && d.level != null && Number.isInteger(d.level) && d.level >= 1 && d.level <= 11;

// Targets inferred from the final board are a retrospective comparison.
// A shop offer is not a purchase. Only observed upgrades end the chase.
export function chaseModel(luck: TftShopLuck, board: TftFinalBoard | null | undefined, rounds: readonly TftShopRound[]) {
  const catalog = new Map(luck.targets.map(t => [t.championId,t]));
  const hits = rounds.flatMap(r => r.starHits ?? []).filter(isVerifiedTftUpgrade);
  const finished = new Map<string, number>();
  for (const unit of luck.targets) {
    const names = new Set([unit.championId, unit.name, ...Object.values(unit.names ?? {})].filter(Boolean));
    for (const stars of [2,3]) {
      const times = hits.filter(h => h.starLevel >= stars && names.has(h.unitName)).map(h => h.offsetSeconds);
      const first = unit.twoStarReroll?.firstObservedAtSeconds;
      if (stars === 2 && first != null && Number.isFinite(first) && first >= 0) times.push(first);
      if (times.length) finished.set(unit.championId + '/' + stars, Math.min(...times));
    }
  }
  const active = (g: TftWaveGoal, at: number) => (finished.get(g.championId + '/' + g.stars) ?? Infinity) > at;
  const lineup = board?.units?.length ? board.units.map(u => u.championId) : luck.playedChampionIds;
  const inferred = [...new Set(lineup)].filter(id => catalog.has(id)).map(championId => ({
    championId, owned: 0, stars: finished.has(championId + '/3') ||
      board?.units?.some(u => u.championId === championId && u.stars === 3) ? 3 : 2,
  })).sort((a,b) => b.stars - a.stars);
  const defaults = (at: number) => inferred.filter(g => active(g,at)).slice(0,5);
  function score(draws: readonly TftShopDraw[], goalsFor: (d:TftShopDraw) => TftWaveGoal[]) {
    const groups: {slots:number; p:number}[] = [];
    const seen = new Set<number>();
    const breakdown = new Map<string, { unit:TftShopLuckTarget; stars:number; shops:number; actual:number; expected:number }>();
    let actual = 0;
    for (const d of draws) {
      if (!complete(d) || !Number.isFinite(d.input) || d.input < 0 || !Number.isFinite(d.seen) || d.seen < d.input ||
          seen.has(d.input)) continue;
      seen.add(d.input);
      const ids = new Set<string>();
      let p = 0;
      for (const goal of goalsFor(d)) {
        if (!active(goal,d.seen) || ids.has(goal.championId)) continue;
        const unit = catalog.get(goal.championId);
        const model = unit && goalModel(unit,goal,true);
        if (!model) continue;
        const rate = set19LevelOdds[d.level! - 1][model.tier - 1];
        if (!rate && d.slots.includes(goal.championId)) return null;
        if (!rate || !unit) continue;
        ids.add(goal.championId);
        const chance = rate / 100 / model.divisor;
        p += chance;
        const key = unit.championId + '/' + goal.stars;
        const row = breakdown.get(key) ?? { unit, stars:goal.stars, shops:0, actual:0, expected:0 };
        row.shops++;
        row.expected += 5 * chance;
        row.actual += d.slots.filter(id => id === goal.championId).length;
        breakdown.set(key,row);
      }
      if (!ids.size) continue;
      const offers = d.slots.filter(id => ids.has(id!)).length;
      actual += offers;
      groups.push({slots:5,p});
      if (groups.length > 500) return null;
    }
    const range = groups.length ? offerRange(groups,actual,groups.length) : null;
    return range && {...range, shops:groups.length, breakdown:[...breakdown.values()]};
  }
  return {defaults,score,active};
}

type WaveScore = (NonNullable<ReturnType<typeof offerRange>> & { shops: number }) | null;

export function shopWaves(draws: readonly TftShopDraw[],
  scoreWave: (samples: TftShopDraw[], first: TftShopDraw) => WaveScore) {
  const groups: TftShopDraw[][] = [];
  for (const d of [...draws].sort((a,b) => a.input - b.input)) {
    if (!Number.isFinite(d.input) || d.input < 0 || !Number.isFinite(d.seen) || d.seen < d.input ||
        !d.stage?.trim() || !Array.isArray(d.slots)) continue;
    const last = groups.at(-1)?.at(-1);
    if (last?.input === d.input) continue;
    if (!last || last.segment !== d.segment || last.stage !== d.stage ||
        last.level !== d.level || d.input - last.input > 8) groups.push([]);
    groups.at(-1)!.push(d);
  }
  return groups.filter(g => g.length >= 3).map(group => {
    const first = group[0], samples = group.filter(complete);
    const score = scoreWave(samples, first);
    const paid = group.filter(d => (d.price ?? 0) > 0);
    return { group, samples, first, score, key: Math.round(first.input * 1000), end: group.at(-1)!.input,
      gold: paid.reduce((n,d) => n + d.price!, 0), paid: paid.length,
      free: group.filter(d => d.price === 0).length, unknown: group.filter(d => d.price == null).length };
  });
}

export type Wave = ReturnType<typeof shopWaves>[number];

export function highlights(waves: Wave[]) {
  const ranked = waves.filter(w => w.score && w.score.verdict !== 'limited' && w.samples.length * 2 >= w.group.length)
    .sort((a,b) => b.score!.percentile - a.score!.percentile);
  const expensive = [...waves].sort((a,b) => b.gold - a.gold)[0];
  type Tag = "best" | "worst" | "costliest";
  const picks = new Map<number, Tag[]>();
  function add(w: Wave, tag: Tag) { picks.set(w.key, [...(picks.get(w.key) ?? []), tag]); }
  if (expensive?.gold) add(expensive, 'costliest');
  if (ranked.length > 1 && ranked[0].score!.percentile !== ranked.at(-1)!.score!.percentile) {
    add(ranked[0], 'best');
    add(ranked.at(-1)!, 'worst');
  }
  return picks;
}

function goalModel(target: TftShopLuckTarget, goal: TftWaveGoal, supported: boolean) {
  const rule = referenceUnit(target.championId, target.cost);
  if (!supported || !rule?.ordinaryCount || target.championId !== goal.championId ||
      ![2,3].includes(goal.stars) || !Number.isInteger(goal.owned) || goal.owned < 0) return null;
  const needed = (goal.stars === 3 ? 9 : 3) - goal.owned;
  return needed > 0 ? { needed, tier: rule.tier, divisor: rule.ordinaryCount } : null;
}

// Absorbing state N retains the full "at least N" tail, even for very rare offers.
function probability(model: NonNullable<ReturnType<typeof goalModel>>, levels: number[]) {
  const {needed, tier, divisor} = model;
  const distribution = new Float64Array(needed + 1);
  distribution[0] = 1;
  let expected = 0;
  for (const level of levels) {
    const p = set19LevelOdds[level - 1][tier - 1] / 100 / divisor;
    expected += 5*p;
    for (let slot = 0; slot < 5; slot++) {
      distribution[needed] += distribution[needed - 1] * p;
      for (let k = needed - 1; k > 0; k--) distribution[k] += (distribution[k - 1] - distribution[k]) * p;
      distribution[0] *= 1 - p;
    }
  }
  return { needed, expected, chance: Math.min(1, distribution[needed]) };
}

export function targetOdds(wave: Wave, target: TftShopLuckTarget, goal: TftWaveGoal, supported: boolean,
  active?: (goal:TftWaveGoal, at:number) => boolean) {
  const model = goalModel(target,goal,supported);
  const eligible = (d:TftShopDraw) => !active || active(goal,d.seen);
  const samples = wave.samples.filter(eligible);
  if (!model || !samples.length) return null;
  const count = (draws: TftShopDraw[]) => draws.reduce((sum,d) =>
    sum + d.slots.filter(id => id === target.championId).length, 0);
  const offers = count(samples);
  const extra = count(wave.group.filter(eligible)) - offers;
  return { ...probability(model,samples.map(d => d.level!)), offers, extra, shops:samples.length };
}

// Reserve the full purchase price. This is a fixed-level budget scenario,
// independent of the historical number of readable shops.
export function simulateBudget(target: TftShopLuckTarget, goal: TftWaveGoal, supported: boolean,
  level: number, gold: number, cap: number) {
  const model = goalModel(target,goal,supported);
  if (!model || !Number.isInteger(level) || !set19LevelOdds[level - 1] ||
      ![gold,cap].every(n => Number.isInteger(n) && n >= 0 && n <= 999)) return null;
  const reserve = model.needed * target.cost;
  const rolls = Math.floor(Math.max(0, Math.min(cap, gold - reserve)) / 2);
  return { ...probability(model,Array(rolls).fill(level)), rolls, reserve,
    remaining: gold >= reserve ? gold - reserve - 2*rolls : null };
}

export function passedOffers(wave: Wave, goals: TftWaveGoal[], catalog: Map<string,TftShopLuckTarget>) {
  const ids = new Set(goals.map(g => g.championId));
  return wave.group.flatMap((d,i) => {
    const next = wave.group[i+1];
    if (!next || d.nextInput !== next.input || d.seen >= next.input || !Array.isArray(d.passedSlots)) return [];
    return [...new Set(d.passedSlots)].flatMap(slot => {
      const id = d.slots[slot-1];
      const unit = id && ids.has(id) && catalog.get(id);
      if (!unit || slot < 1 || slot > 5 || !Number.isInteger(slot) ||
          (d.gold != null && d.gold < unit.cost)) return [];
      return [{unit, slot, at:d.seen, gold:d.gold}];
    });
  });
}

export function reviewMoments(review: TftAugmentReview, waves: Wave[], goalsFor: (w: Wave) => TftWaveGoal[],
  catalog: Map<string,TftShopLuckTarget>, events?: readonly TimelineEvent[],
  recorded: (offset: number) => boolean = () => true) {
  type Moment = { at:number; stage:string; kind:'loss'|'upgrade'|'passed'|'best'|'worst'|'costliest';
    detail?:string; key?:number; secondary?:'best'|'worst'|'costliest' };
  const moments: Moment[] = [];
  const tags = highlights(waves);
  for (const wave of waves) {
    const [kind,secondary] = tags.get(wave.key) ?? [];
    if (kind) moments.push({at:wave.first.input,stage:wave.first.stage,kind,secondary,key:wave.key});
    const first = passedOffers(wave,goalsFor(wave),catalog)[0];
    if (first) moments.push({at:first.at,stage:wave.first.stage,kind:'passed',key:wave.key});
  }
  const upgrades = (review.shopRounds ?? []).flatMap(r => (r.starHits ?? []).filter(isVerifiedTftUpgrade)
    .filter(h => typeof h.unitName === 'string' && h.unitName.trim() && recorded(h.offsetSeconds))
    .map(h => ({at:h.offsetSeconds, stage:r.stage, kind:'upgrade' as const,
      detail:h.unitName + ' ' + h.starLevel + '★', stars:h.starLevel})));
  // Repeated evidence for the same upgrade should keep the first confirmed timestamp.
  const unique = new Map(upgrades.sort((a,b) => b.at-a.at).map(u => [u.detail,u]));
  moments.push(...[...unique.values()].sort((a,b) => b.stars-a.stars || b.at-a.at).slice(0,3));
  // Only explicit personal losses and corroborated replay results are
  // eligible. A red round icon alone can also be a draw.
  const losses = new Map<string, number>();
  for (const event of [...(events ?? []).filter(e => e.eventType === 'TftRoundLoss'),
      ...buildTftReplayLossMarkers(review.replayLosses, events, recorded)]) {
    const stage = /^Stage ([2-8]-[12356])$/.exec(event.label)?.[1];
    if (!stage || losses.has(stage) || !Number.isFinite(event.offsetSeconds) ||
        event.offsetSeconds < 0 || !recorded(event.offsetSeconds)) continue;
    if (events?.some(e => e.label === event.label &&
        (e.eventType === 'TftRoundDraw' || e.eventType === 'TftRoundWin' || e.eventType === 'TftRoundHudWin'))) continue;
    losses.set(stage,event.offsetSeconds);
  }
  for (const [stage,at] of losses) moments.push({kind:'loss',at,stage});
  return moments.filter(m => Number.isFinite(m.at) && m.at >= 0 && recorded(m.at)).sort((a,b) => a.at-b.at);
}
