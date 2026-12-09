export const tftEventHitSize = 28;

export type TftEventSlot = { x: number; offset: number; width: number; compact: boolean };

/** Use the ruler's linear coordinates. Crowded events become small ticks, not displaced icons. */
export function layoutTftEvents(times: readonly number[], width: number, duration: number): TftEventSlot[] {
  const centers = times.map(time => width * time / Math.max(.001, duration));
  return centers.map((x, index) => {
    const adjacent = Math.min(x - (centers[index - 1] ?? -Infinity), (centers[index + 1] ?? Infinity) - x);
    const compact = adjacent < tftEventHitSize + 2;
    if (!compact) return { x, offset: 0, width: tftEventHitSize, compact };
    // Same-frame markers share the same click position (and seek the same frame).
    // Use their nearest distinct neighbors for the hit area; each remains keyboard accessible.
    let left = index - 1, right = index + 1;
    while (centers[left] === x) left--;
    while (centers[right] === x) right++;
    const nearest = Math.min(x - (centers[left] ?? -Infinity), (centers[right] ?? Infinity) - x);
    const width = Math.max(1, Math.min(tftEventHitSize, nearest)) / (right - left - 1);
    return { x, offset: (index - (left + right) / 2) * width, width, compact };
  });
}

/** One event at the current frame, preferring the clicked icon when events share a frame. */
export function activeTftEventIndex(times: readonly number[], currentTime: number, preferredIndex = -1): number {
  const frameWindow = 0.055;
  if (Math.abs(times[preferredIndex] - currentTime) < frameWindow) return preferredIndex;
  let index = -1, nearest = frameWindow;
  for (let i = 0; i < times.length; i++) {
    const distance = Math.abs(times[i] - currentTime);
    if (distance < nearest) { index = i; nearest = distance; }
  }
  return index;
}
