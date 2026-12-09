export const tftEventHitSize = 28;
export const tftEventGap = 2;
const pitch = tftEventHitSize + tftEventGap;

/** Keep sorted events as close as possible to their true time while making hit targets disjoint.
 * A null result means this one row cannot fit and must scroll; never drop a marker. */
export function packTftEventCenters(times: readonly number[], width: number, duration: number): number[] | null {
  if (!times.length) return [];
  const min = tftEventHitSize / 2;
  const max = width - min - (times.length - 1) * pitch;
  if (max < min) return null;

  // Subtract each slot's minimum pitch; the remaining coordinates only need
  // to be nondecreasing. Pool overlapping groups at their shared mean so a
  // cluster spreads to both sides instead of shifting every later marker.
  const groups: { end: number; sum: number; count: number }[] = [];
  for (let i = 0; i < times.length; i++) {
    const group = { end: i, sum: times[i] / duration * width - i * pitch, count: 1 };
    while (groups.length) {
      const previous = groups[groups.length - 1];
      if (previous.sum / previous.count <= group.sum / group.count) break;
      groups.pop();
      group.sum += previous.sum;
      group.count += previous.count;
    }
    groups.push(group);
  }

  const centers = new Array<number>(times.length);
  for (const { end, sum, count } of groups) {
    const x = Math.min(max, Math.max(min, sum / count));
    for (let i = end - count + 1; i <= end; i++) centers[i] = x + i * pitch;
  }
  return centers;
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
