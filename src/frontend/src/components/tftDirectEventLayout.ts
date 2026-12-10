export const tftEventHitSize = 30;
export const tftEventRowHeight = 22;
const pitch = tftEventHitSize + 1;

export type TftEventSlot = { x: number; row: number };

/** Keep recognizable icon silhouettes and the true horizontal time: only stack collisions. */
export function layoutTftEvents(times: readonly number[], width: number, duration: number): TftEventSlot[] {
  const laneEnds: number[] = [];
  return times.map(time => {
    const x = width * time / Math.max(.001, duration);
    const open = laneEnds.findIndex(end => end <= x);
    const row = open < 0 ? laneEnds.length : open;
    laneEnds[row] = x + pitch;
    return { x, row };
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
