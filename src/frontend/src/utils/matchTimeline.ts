import type { ClipRecord, HighlightChapter, TimelineEvent } from '../types/models';

export interface MatchSlice {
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
  const total = durationFromMatch != null && durationFromMatch > 0
    ? durationFromMatch
    : Math.max(...ranges.map((range) => range.gameEnd));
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
    segment.slices.push({ ...range, gameStart, videoStart, playbackStart: segment.duration, playbackEnd });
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

export function matchEventTime(timeline: MatchTimeline, event: TimelineEvent) {
  if (event.gameTimeSeconds != null && segmentAt(timeline, event.gameTimeSeconds)) return event.gameTimeSeconds;
  const slice = timeline.sourceSlices.find((part) => event.offsetSeconds >= part.videoStart && event.offsetSeconds <= part.videoEnd);
  return slice ? gameTimeAt(slice, event.offsetSeconds) : undefined;
}
