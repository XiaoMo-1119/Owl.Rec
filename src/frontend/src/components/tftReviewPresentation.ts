import type { TftCompCatalogStatus, TftFinalBoard, TftFinalTrait, TftRecordedShopInput } from '../types/models';
import type { TftReferenceEffects } from './tftOfficialTraitReference';

export function tftActiveEffectTier(trait: TftFinalTrait, effects: TftReferenceEffects, matchingReference: boolean): number | null {
  if (!matchingReference || !Number.isInteger(trait.count) || trait.count <= 0 || !(trait.activeStyle > 0)) return null;
  // A recorded sidebar tier is highlighted only on an exact match. A final
  // board stores the roster total, which may sit between two effect tiers.
  if (effects.basis === 'units' && trait.source === 'left_bar') {
    return effects.rows.some(row => row.at === trait.count) ? trait.count : null;
  }
  if (trait.source !== 'final_board' ||
      !(effects.basis === 'units' || (effects.basis === 'stars' && trait.apiName.toLowerCase() === 'da_kda19'))) return null;
  if ((trait.nextBreakpoint ?? 0) > 0 && trait.nextBreakpoint! <= trait.count) return null;
  const thresholds = trait.breakpoints?.length ? trait.breakpoints : effects.rows.map(row => row.at);
  const reached = thresholds.reduce((highest, at) => at <= trait.count ? Math.max(highest, at) : highest, 0);
  return reached > 0 && effects.rows.some(row => row.at === reached) ? reached : null;
}

// Verified Set 19 solo traits with one catalog tier, not a rule for all [1]
// entries. The IDs also cover the Library projection, which omits breakpoints.
// https://teamfighttactics.leagueoflegends.com/en-ph/news/media/tft-set-19-prismatic-tour-overview/
const singleTierUniqueTraits = new Set([
  'da_malzahar19_uniquetrait', // Composer
  'da_garen19_uniquetrait', // Synthwave
  'da_nunu19_uniquetrait', // Disco
  'da_teemo19_uniquetrait', // Hype Man
]);

export function tftTraitBadgeCount(trait: TftFinalTrait): number | '?' | null {
  const exactObservedTrait = trait.source === 'left_bar' || trait.source === 'left_bar_name' ||
    trait.source === 'both' || trait.source === 'final_board';
  const singleTier = trait.breakpoints == null || (trait.breakpoints.length === 1 && trait.breakpoints[0] === 1);
  const noConflictingNextTier = trait.nextBreakpoint == null || trait.nextBreakpoint === 0 || trait.nextBreakpoint === 1;
  if (exactObservedTrait && singleTier && noConflictingNextTier && (trait.count === 0 || trait.count === 1) &&
      typeof trait.apiName === 'string' && singleTierUniqueTraits.has(trait.apiName.toLowerCase())) return null;
  return trait.count > 0 ? trait.count : '?';
}

// This only reports known insufficient data. The backend may reject even a
// longer recorded roster; it still decides whether a guide actually matches.
export function hasComparableTftBoard(board: TftFinalBoard | null | undefined): boolean {
  const identities = new Set<string>();
  for (const { championId } of board?.units ?? []) {
    if (!championId?.trim()) continue;
    const prefix = /^(?:DA_|TFT)\d{1,2}_([A-Z][A-Z0-9_]*)$/i.exec(championId);
    const suffix = /^DA_([A-Z][A-Z_]*?)\d{1,2}$/i.exec(championId);
    const id = prefix?.[1] ?? suffix?.[1] ??
      (championId.toLowerCase() === 'da_seraphine19_indie' ? 'seraphine' : championId.replace(/^Choko_/i, ''));
    const identity = id.normalize('NFKC').replace(/[^\p{L}\p{Nd}+]/gu, '').toLowerCase();
    if (identity) identities.add(identity);
    if (identities.size >= 2) return true;
  }
  return false;
}

export function tftProviderHasCatalog(status: TftCompCatalogStatus): boolean {
  return status === 'live' || status === 'cached' || status === 'stale';
}

export function countTftRecordedShopInputs(inputs?: readonly TftRecordedShopInput[] | null) {
  const counts = { reroll: { key: 0, click: 0 }, buy_xp: { key: 0, click: 0 } };
  const seen = new Set<string>();
  for (const input of inputs ?? []) {
    if (!input || !Number.isFinite(input.offsetSeconds) || input.offsetSeconds < 0) continue;
    const { action, source, offsetSeconds } = input;
    if ((action !== 'reroll' && action !== 'buy_xp') || (source !== 'key' && source !== 'click')) continue;
    const identity = [action, source, offsetSeconds].join(':');
    if (seen.has(identity)) continue;
    seen.add(identity);
    counts[action][source]++;
  }
  return counts;
}
