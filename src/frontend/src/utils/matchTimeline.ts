import type { ClipRecord, HighlightChapter, TimelineEvent } from '../types/models';
import type { ReplayMarker } from '../components/tftAugmentReplayEvents';

export interface MatchSlice {
  segmentId?: string;
  sourceClipId?: string;
  gameStart: number;
  gameEnd: number;
  videoStart: number;
  videoEnd: number;
  playbackStart: number;
  playbackEnd: number;
}

export interface MatchSegment {
  id: string;
  gameStart: number;
  gameEnd: number;
  labels: string[];
  slices: MatchSlice[];
  duration: number;
}

const clamp = (value: number, min: number, max: number) => Math.min(max, Math.max(min, value));

export function videoTimeAt(slice: MatchSlice, gameTime: number) {
  const fraction = (clamp(gameTime, slice.gameStart, slice.gameEnd) - slice.gameStart) / (slice.gameEnd - slice.gameStart);
  return slice.videoStart + fraction * (slice.videoEnd - slice.videoStart);
}

export function gameTimeAt(slice: MatchSlice, videoTime: number) {
  const fraction = (clamp(videoTime, slice.videoStart, slice.videoEnd) - slice.videoStart) / (slice.videoEnd - slice.videoStart);
  return slice.gameStart + fraction * (slice.gameEnd - slice.gameStart);
}

export function buildMatchTimeline(clip: ClipRecord, chapters: HighlightChapter[], duration: number) {
  if (clip.clipType === 'TrimmedExport' && !clip.metadata?.hasRebasedChapters) return null;

  const ranges = chapters.flatMap((chapter) => {
    const { gameStartSeconds: gameStart, gameEndSeconds: gameEnd, startSeconds: videoStart, endSeconds: videoEnd } = chapter;
    if (gameStart == null || gameEnd == null || gameEnd <= gameStart || videoEnd <= videoStart) return [];
    return [{ id: chapter.id, label: chapter.label, gameStart, gameEnd, videoStart, videoEnd }];
  });

  if (ranges.length === 0 && chapters.length === 0) {
    const multipleMatches = clip.events.filter((event) => event.eventType === 'MissionStart').length > 1;
    const anchor = clip.gameId === 'generic' || multipleMatches ? undefined : clip.events.find((event) =>
      event.gameTimeSeconds != null && (event.eventType !== 'Bookmark' || clip.metadata?.matchDurationSeconds != null));
    const gameStart = clip.metadata?.recordingStartGameSeconds ??
      (anchor?.gameTimeSeconds != null ? anchor.gameTimeSeconds - anchor.offsetSeconds : null);
    if (gameStart == null) return null;
    ranges.push({ id: clip.id, label: '', gameStart, gameEnd: gameStart + duration, videoStart: 0, videoEnd: duration });
  }
  if (ranges.length === 0) return null;

  const durationFromMatch = clip.metadata?.matchDurationSeconds;
  const lastRecordedTime = Math.max(...ranges.map((range) => range.gameEnd));
  const knownMatchEnd = durationFromMatch != null && Number.isFinite(durationFromMatch) && durationFromMatch > 0
    ? durationFromMatch : lastRecordedTime;
  // Some League highlight records have a reset end clock (e.g. 4s for a five-minute match).
  // Never discard independently anchored chapters because of that stale clock.
  const total = clip.gameId === 'lol' && chapters.length > 0
    ? Math.max(knownMatchEnd, lastRecordedTime) : knownMatchEnd;
  const sourceSlices = ranges.flatMap(({ gameStart, gameEnd, videoStart, videoEnd, ...chapter }) => {
    const source: MatchSlice = { gameStart, gameEnd, videoStart, videoEnd, playbackStart: 0, playbackEnd: 0 };
    const start = Math.max(0, gameStart, gameTimeAt(source, 0));
    const end = Math.min(total, gameEnd, gameTimeAt(source, duration));
    if (end <= start) return [];
    return [{
      ...chapter, ...source,
      gameStart: start,
      gameEnd: end,
      videoStart: clamp(videoTimeAt(source, start), 0, duration),
      videoEnd: clamp(videoTimeAt(source, end), 0, duration),
    }];
  });

  return mergeMatchRanges(sourceSlices, total);
}

export function mergeMatchRanges(sourceSlices: (MatchSlice & { id: string; label: string })[], total: number) {
  const segments: MatchSegment[] = [];
  const ordered = [...sourceSlices].sort((a, b) => a.gameStart - b.gameStart || b.gameEnd - a.gameEnd);
  for (const range of ordered) {
    let segment = segments.at(-1);
    if (!segment || range.gameStart >= segment.gameEnd) {
      segment = { id: range.id, gameStart: range.gameStart, gameEnd: range.gameStart, labels: [], slices: [], duration: 0 };
      segments.push(segment);
    }
    if (range.label && !segment.labels.includes(range.label)) segment.labels.push(range.label);
    if (range.gameEnd <= segment.gameEnd) continue;

    // The earlier slice already contains the part of this chapter that overlaps it.
    const gameStart = Math.max(range.gameStart, segment.gameEnd);
    const videoStart = videoTimeAt(range, gameStart);
    const playbackEnd = segment.duration + (range.videoEnd - videoStart);
    segment.slices.push({ ...range, segmentId: segment.id, gameStart, videoStart, playbackStart: segment.duration, playbackEnd });
    segment.duration = playbackEnd;
    segment.gameEnd = range.gameEnd;
  }

  return segments.length ? { duration: total, segments, sourceSlices } : null;
}

export type MatchTimeline = NonNullable<ReturnType<typeof buildMatchTimeline>>;

export function segmentAt(timeline: MatchTimeline, gameTime: number) {
  return timeline.segments.find((segment) => gameTime >= segment.gameStart && gameTime < segment.gameEnd) ??
    timeline.segments.find((segment) => gameTime === segment.gameEnd);
}

type EventClock = Pick<TimelineEvent, 'offsetSeconds' | 'gameTimeSeconds'>;

export function matchEventTime(timeline: MatchTimeline, event: EventClock) {
  if (event.gameTimeSeconds != null && segmentAt(timeline, event.gameTimeSeconds)) return event.gameTimeSeconds;
  const slice = timeline.sourceSlices.find((part) => event.offsetSeconds >= part.videoStart && event.offsetSeconds <= part.videoEnd);
  return slice ? gameTimeAt(slice, event.offsetSeconds) : undefined;
}

// A compact video timeline for both editing and sharing. Keep the physical file
// offsets on each slice so preview and exports skip exactly the same frames.
export function buildHighlightReel(timeline: MatchTimeline, events: TimelineEvent[]) {
  const slices: MatchSlice[] = [];
  const chapters: HighlightChapter[] = [];
  let duration = 0;
  for (const segment of timeline.segments) {
    chapters.push({
      id: segment.id, label: segment.labels.join(' · '),
      startSeconds: duration, endSeconds: duration + segment.duration,
      gameStartSeconds: segment.gameStart, gameEndSeconds: segment.gameEnd,
    });
    for (const slice of segment.slices) {
      slices.push({ ...slice, segmentId: segment.id,
        playbackStart: duration + slice.playbackStart, playbackEnd: duration + slice.playbackEnd });
    }
    duration += segment.duration;
  }
  const mappedEvents = events.flatMap((ev) => {
    const gameTime = matchEventTime(timeline, ev);
    if (gameTime == null) return [];
    const slice = slices.find((s) => gameTime >= s.gameStart && gameTime <= s.gameEnd);
    if (!slice) return [];
    return [{ ...ev, offsetSeconds: slice.playbackStart + (videoTimeAt(slice, gameTime) - slice.videoStart) }];
  }).sort((a, b) => a.offsetSeconds - b.offsetSeconds);
  const playback = { slices, duration };
  return { playback, chapters, events: mappedEvents };
}

/** TFT's clickable rail uses only recorded frames, even when the stored game
 * clock and physical offset disagree. A slice end is exclusive: its synthetic
 * reel position may already refer to the start of the next recorded round. */
export function mapTftReplayEvents<T extends EventClock>(slices: readonly MatchSlice[], events: readonly T[]) {
  return events.flatMap(event => {
    const matchTime = event.gameTimeSeconds;
    const slice = matchTime == null
      ? slices.find(part => event.offsetSeconds >= part.videoStart && event.offsetSeconds < part.videoEnd)
      : slices.find(part => matchTime >= part.gameStart && matchTime < part.gameEnd);
    if (!slice) return [];
    const sourceOffset = matchTime == null ? event.offsetSeconds : videoTimeAt(slice, matchTime);
    if (sourceOffset >= slice.videoEnd) return [];
    return [{
      sourceOffset,
      event: {
        ...event,
        gameTimeSeconds: matchTime ?? gameTimeAt(slice, sourceOffset),
        offsetSeconds: slice.playbackStart + (sourceOffset - slice.videoStart),
      },
    }];
  });
}

export function hasNearbyRecordedAugmentOffer(event: ReplayMarker, sourceOffset: number, recorded: readonly ReplayMarker[]) {
  if (event.eventType !== 'Objective') return false;
  const stage = event.label.match(/^增幅裝置 \(Stage (2-1|3-2|4-2)\)$/)?.[1];
  return stage != null && recorded.some(offer => offer.augment?.kind === 'offered' && offer.augment.stage === stage &&
    Math.abs(offer.offsetSeconds - sourceOffset) <= 2);
}

export interface VideoRange {
  startSeconds: number;
  endSeconds: number;
  gameStartSeconds?: number;
  gameEndSeconds?: number;
  segmentId?: string;
  sourceClipId?: string;
}

export function selectionRanges(playback: { slices: MatchSlice[] } | undefined, start: number, end: number): VideoRange[] {
  if (end <= start) return [];
  if (!playback) return [{ startSeconds: start, endSeconds: end }];
  return playback.slices.flatMap((slice) => {
    const from = Math.max(slice.playbackStart, start);
    const to = Math.min(slice.playbackEnd, end);
    if (to - from < 0.000001) return [];
    const startSeconds = slice.videoStart + (from - slice.playbackStart);
    const endSeconds = slice.videoStart + (to - slice.playbackStart);
    return [{
      startSeconds, endSeconds, segmentId: slice.segmentId,
      ...(slice.sourceClipId ? { sourceClipId: slice.sourceClipId } : {}),
      gameStartSeconds: gameTimeAt(slice, startSeconds), gameEndSeconds: gameTimeAt(slice, endSeconds),
    }];
  });
}
