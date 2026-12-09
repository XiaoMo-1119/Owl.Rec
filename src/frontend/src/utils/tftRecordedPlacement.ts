import type { ClipRecord } from '../types/models';

/** The recorder stores placement in its own MissionEnd event, not in the
 * customizable title or binary Win/Lose metadata (which never gives rank). */
export function getRecordedTftPlacement(sameMatch: readonly Pick<ClipRecord, 'gameId' | 'events'>[]) {
  let placement: number | undefined;
  for (const clip of sameMatch) {
    if (clip.gameId.toLowerCase() !== 'tft') continue;
    for (const { eventType, label } of clip.events) {
      if (eventType !== 'MissionEnd') continue;
      // Exact historical labels emitted by TeamfightTacticsIntegration.CreatePlacementEvent.
      const recorded = /^(?:第 ([1-4]) 名 · 前四勝出|第 ([5-8]) 名)$/.exec(label);
      if (!recorded || recorded[0] !== label) continue;
      const rank = Number(recorded[1] ?? recorded[2]);
      if (placement != null && placement !== rank) return undefined;
      placement = rank;
    }
  }
  return placement;
}

export function englishTftPlacement(rank: number) {
  return `${rank}${rank === 1 ? 'st' : rank === 2 ? 'nd' : rank === 3 ? 'rd' : 'th'}`;
}
