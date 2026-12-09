import type { TftAugmentChoice, TftAugmentReview, TimelineEvent } from '../types/models';

export type ReplayMarker = Pick<TimelineEvent, 'id' | 'label' | 'eventType' | 'offsetSeconds' | 'gameTimeSeconds'> & {
  augment?: { stage: string; kind: 'offered' | 'selected'; name?: string };
};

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
  return [...events.values()];
}
