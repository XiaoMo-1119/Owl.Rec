import type { ClipRecord, TftQueueMode } from '../types/models';

// These members come from one exact recorded match. A missing category is
// not an ordinary queue and conflicting members must not choose a winner.
export function getRecordedTftQueueMode(
  sameMatch: readonly Pick<ClipRecord, 'gameId' | 'clipType' | 'metadata'>[],
): TftQueueMode | undefined {
  let category: TftQueueMode | undefined;
  for (const clip of sameMatch) {
    if (clip.gameId.toLowerCase() !== 'tft' || clip.clipType === 'TrimmedExport') continue;
    const mode = clip.metadata?.tftQueueMode;
    if (mode !== 'normal' && mode !== 'ranked') continue;
    if (category && category !== mode) return undefined;
    category = mode;
  }
  return category;
}
