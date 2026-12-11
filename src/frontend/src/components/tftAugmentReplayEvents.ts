import type { TftAugmentChoice, TftAugmentReview, TftShopRound, TftStarHit, TimelineEvent } from '../types/models';

export type ReplayMarker = Pick<TimelineEvent, 'id' | 'label' | 'eventType' | 'offsetSeconds' | 'gameTimeSeconds'> & {
  sourceOffsetSeconds?: number;
  roundOutcome?: 'win' | 'loss' | 'draw';
  verifiedReplayLoss?: boolean;
  roundKind?: 'pve';
  augment?: { stage: string; kind: 'phase' | 'offered' | 'replacement' | 'selected'; name?: string };
  shop?: { stage?: string; kind: 'snapshot' | 'freeReroll' };
  upgrade?: { name: string; stars: 2 | 3 };
};

export function isVerifiedTftUpgrade(hit: TftStarHit): hit is TftStarHit & { starLevel: 2 | 3 } {
  return (hit.source === 'ownedLog' || hit.source === 'ownedHudFeed') && (hit.starLevel === 2 || hit.starLevel === 3) &&
    Number.isFinite(hit.offsetSeconds) && hit.offsetSeconds >= 0;
}

/** Review offsets are physical positions in this clip, not live hints,
 * estimates such as round.offsetSeconds, or timestamps in exported reel time. */
export function buildTftAugmentReplayEvents(
  rounds: TftAugmentReview['rounds'], isRecordedOffset: (offset: number) => boolean,
): ReplayMarker[] {
  const events = new Map<string, ReplayMarker>();
  const valid = (choice: TftAugmentChoice | null | undefined): choice is TftAugmentChoice => Boolean(
    choice && typeof choice.name === 'string' && choice.name.trim() && Number.isFinite(choice.offsetSeconds) &&
    choice.offsetSeconds >= 0 && isRecordedOffset(choice.offsetSeconds));
  const add = (stage: string, kind: 'offered' | 'selected', choice: TftAugmentChoice) => {
    const id = `tft-review-augment:${stage}:${kind}`;
    const current = events.get(id);
    if (current && current.offsetSeconds <= choice.offsetSeconds) return;
    events.set(id, { id, eventType: 'Objective', label: `Augment ${stage}`, offsetSeconds: choice.offsetSeconds,
      augment: { stage, kind, ...(kind === 'selected' ? { name: choice.name.trim() } : {}) } });
  };
  for (const round of rounds) {
    if (!/^(?:2-1|3-2|4-2)$/.test(round.stage)) continue;
    if (valid(round.selected)) add(round.stage, 'selected', round.selected);
    for (const slot of round.slots ?? []) {
      for (const choice of [slot.initial, ...(slot.replacements ?? [])]) {
        if (valid(choice)) add(round.stage, 'offered', choice);
      }
    }
  }
  for (const round of rounds) {
    const firstOffer = events.get(`tft-review-augment:${round.stage}:offered`);
    if (!firstOffer) continue;
    for (const slot of round.slots ?? []) {
      for (const replacement of slot.replacements ?? []) {
        if (!valid(replacement) || replacement.offsetSeconds <= firstOffer.offsetSeconds) continue;
        // Multiple changed slots at the same physical frame are one observed screen, not multiple button presses.
        const id = `tft-review-augment:${round.stage}:replacement:${replacement.offsetSeconds}`;
        events.set(id, { id, label: `Augment ${round.stage}`, eventType: 'Objective', offsetSeconds: replacement.offsetSeconds,
          augment: { stage: round.stage, kind: 'replacement' } });
      }
    }
  }
  return [...events.values()];
}

/** A saved replay proof is bound to the independent red HUD event, not a new jump target. */
export function buildTftReplayLossMarkers(losses: TftAugmentReview['replayLosses'],
  raw: readonly TimelineEvent[] | undefined, isRecordedOffset: (offset: number) => boolean): ReplayMarker[] {
  return (losses ?? []).flatMap(({stage, offsetSeconds}) => {
    if (!/^[2-8]-[12356]$/.test(stage) || !Number.isFinite(offsetSeconds) || offsetSeconds < 0 || !isRecordedOffset(offsetSeconds)) return [];
    const anchor = raw?.find(e => e.eventType === 'TftRoundNonWin' && e.label === `Stage ${stage}` &&
      Math.abs(e.offsetSeconds - offsetSeconds) < 0.01);
    return anchor ? [{ ...anchor, id: `tft-replay-loss:${anchor.id}`, verifiedReplayLoss: true }] : [];
  });
}

/** Only frame-timed saved observations are eligible. Roll/XP totals are not timestamps. */
export function buildTftShopReplayEvents(rounds: readonly TftShopRound[], isRecordedOffset: (offset: number) => boolean,
  hasFreeRerollEvidence: boolean): ReplayMarker[] {
  const events = new Map<string, ReplayMarker>();
  const inRecording = (offset: number) => Number.isFinite(offset) && offset >= 0 && isRecordedOffset(offset);
  for (const round of rounds) {
    const stage = /^[1-8]-[1-7]$/.test(round.stage) ? round.stage : undefined;
    for (const snap of round.snapshots ?? []) {
      const free = hasFreeRerollEvidence && snap.isFreeRoll === true;
      if (!inRecording(snap.offsetSeconds) || (!free && !snap.cards?.some(card =>
        Number.isInteger(card.slot) && card.slot >= 1 && card.slot <= 5 && typeof card.name === 'string' && card.name.trim()))) continue;
      const id = `tft-review-shop:${snap.offsetSeconds}`;
      if (events.has(id) && !free) continue;
      events.set(id, { id, label: 'Shop snapshot', eventType: 'Objective', offsetSeconds: snap.offsetSeconds,
        shop: { stage, kind: free ? 'freeReroll' : 'snapshot' } });
    }
    for (const hit of round.starHits ?? []) {
      if (!isVerifiedTftUpgrade(hit) || !inRecording(hit.offsetSeconds) || typeof hit.unitName !== 'string' || !hit.unitName.trim()) continue;
      const name = hit.unitName.trim();
      const id = `tft-review-upgrade:${hit.offsetSeconds}:${hit.starLevel}:${name}`;
      events.set(id, { id, label: name, eventType: 'Multikill', offsetSeconds: hit.offsetSeconds, upgrade: { name, stars: hit.starLevel } });
    }
  }
  return [...events.values()];
}
