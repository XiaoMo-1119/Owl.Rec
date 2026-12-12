import { buildTftReplayLossMarkers, isVerifiedTftUpgrade } from './tftAugmentReplayEvents.ts';
import type { TftAugmentReview, TftShopDraw, TftShopLuckTarget, TftWaveGoal, TimelineEvent } from '../types/models';
import { offerRange, referenceUnit, set19LevelOdds } from './tftShopLevelOdds.ts';

const complete = (d: TftShopDraw) => d.slots.length === 5 && d.slots.every(Boolean)
  && d.level != null && Number.isInteger(d.level) && d.level >= 1 && d.level <= 11;

export function shopWaves(draws: readonly TftShopDraw[], targets: readonly TftShopLuckTarget[], supported: boolean) {
  const tiers = new Map(targets.map(t => [t.championId, referenceUnit(t.championId, t.cost)?.tier]));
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
    const slots = samples.flatMap(d => d.slots.map(id => tiers.get(id!)));
    const odds = set19LevelOdds[(first.level ?? 0) - 1];
    const score = supported && odds && slots.length && samples.length <= 500 && slots.every(Boolean)
      ? offerRange([{ slots: slots.length, p: (odds[3] + odds[4]) / 100 }],
          slots.filter(tier => tier! >= 4).length, samples.length) : null;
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

export function targetOdds(wave: Wave, target: TftShopLuckTarget, goal: TftWaveGoal, supported: boolean) {
  const model = goalModel(target,goal,supported);
  if (!model || !wave.samples.length) return null;
  const count = (draws: TftShopDraw[]) => draws.reduce((sum,d) =>
    sum + d.slots.filter(id => id === target.championId).length, 0);
  const offers = count(wave.samples);
  const extra = count(wave.group) - offers;
  return { ...probability(model,wave.samples.map(d => d.level!)), offers, extra };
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
  const loss = buildTftReplayLossMarkers(review.replayLosses, events, recorded)
    .sort((a,b) => b.offsetSeconds-a.offsetSeconds)[0];
  if (loss) moments.push({kind:'loss',at:loss.offsetSeconds,stage:loss.label.slice('Stage '.length)});
  return moments.filter(m => Number.isFinite(m.at) && m.at >= 0 && recorded(m.at)).sort((a,b) => a.at-b.at);
}
