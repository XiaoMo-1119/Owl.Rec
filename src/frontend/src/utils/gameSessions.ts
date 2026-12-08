import type { ClipRecord, TimelineEvent } from '../types/models';
import { mergeMatchRanges, segmentAt, videoTimeAt, type MatchSegment, type MatchTimeline } from './matchTimeline';

export function gameSessionKey(clip: ClipRecord): string | undefined {
  const session = clip.metadata?.gameSessionId;
  if (!session || clip.clipType === 'TrimmedExport') return undefined;

  if (clip.gameId === 'tft' || clip.gameId === 'overwatch2' || clip.gameId === 'darktide') {
    const matchStart = timestamp(clip.metadata?.matchStartedAtUtc);
    return matchStart == null ? undefined : `${clip.gameId}:${session}:${matchStart}`;
  }

  return `${clip.gameId}:${session}`;
}

export interface LibraryEntry {
  key: string;
  clip: ClipRecord;
  members: ClipRecord[];
}

export function gameSessionRepresentative(clips: ClipRecord[]) {
  return clips.find(c => !c.fileMissing && c.clipType === 'AutoHighlight')
    ?? clips.find(c => !c.fileMissing && c.clipType === 'FullMatch' && c.metadata?.recordingMode !== 'ManualOnly')
    ?? clips.find(c => !c.fileMissing && c.clipType === 'FullMatch')
    ?? clips.find(c => !c.fileMissing) ?? clips[0];
}

export function groupGameSessionClips(clips: ClipRecord[], enabled: boolean): LibraryEntry[] {
  const groups = new Map<string, ClipRecord[]>();
  for (const clip of clips) {
    const session = enabled ? gameSessionKey(clip) : undefined;
    const key = session ? `session:${session}` : `clip:${clip.id}`;
    const members = groups.get(key);
    if (members) members.push(clip);
    else groups.set(key, [clip]);
  }
  return [...groups].map(([key, members]) => {
    if (members.length === 1) return { key, clip: members[0], members };
    const representative = gameSessionRepresentative(members);
    const session = buildGameSessionTimeline(members);
    return {
      key,
      members,
      clip: {
        ...representative,
        createdAtUtc: members[0].createdAtUtc,
        fileSizeBytes: members.reduce((sum, c) => sum + c.fileSizeBytes, 0),
        durationSeconds: session?.timeline.segments.reduce((sum, segment) => sum + segment.duration, 0)
          ?? representative.durationSeconds,
        events: session?.events ?? representative.events,
        isFavorite: members.every(c => c.isFavorite),
      },
    };
  });
}

interface RecordedRange {
  id: string;
  clip: ClipRecord;
  label: string;
  startUtc: number;
  endUtc: number;
  videoStart: number;
  matchStart?: number;
}

function timestamp(value: string | null | undefined) {
  const time = Date.parse(value ?? '');
  return Number.isFinite(time) ? time : undefined;
}

function recordedRanges(clips: ClipRecord[]): RecordedRange[] {
  return clips.flatMap((clip) => {
    if (clip.fileMissing) return [];
    const matchStart = timestamp(clip.metadata?.matchStartedAtUtc);
    const sources = clip.metadata?.chapters?.length ? clip.metadata.chapters : [{
      id: clip.id, label: '', startSeconds: 0, endSeconds: clip.durationSeconds,
      recordedAtUtc: clip.metadata?.recordedAtUtc,
    }];
    return sources.flatMap((source) => {
      const startUtc = timestamp(source.recordedAtUtc);
      const duration = Math.min(source.endSeconds, clip.durationSeconds) - source.startSeconds;
      if (startUtc == null || !(duration > 0)) return [];
      return [{
        id: `${clip.id}:${source.id}`, clip, label: source.label, startUtc, matchStart,
        endUtc: startUtc + duration * 1000, videoStart: source.startSeconds,
      }];
    });
  });
}

export function buildGameSessionTimeline(clips: ClipRecord[], clock?: 'session' | number) {
  const ranges = recordedRanges(clips);
  if (!ranges.length) return null;

  const observedStarts = [...new Set(ranges.flatMap(range => range.matchStart ?? []))].sort((a, b) => a - b);
  // Estimates from the live game API can differ slightly after restarting capture in the same match.
  const starts: number[] = [];
  const normalizedStart = new Map<number, number>();
  for (const observed of observedStarts) {
    const previous = starts.at(-1);
    if (previous != null && observed - previous <= 2000) {
      normalizedStart.set(observed, previous);
    } else {
      starts.push(observed);
      normalizedStart.set(observed, observed);
    }
  }
  const matches = starts.map((startUtc, index) => ({
      startUtc,
      endUtc: Math.min(starts[index + 1] ?? Infinity, Math.max(
        ...ranges.filter(range => range.matchStart != null && normalizedStart.get(range.matchStart) === startUtc)
          .map(range => range.endUtc),
        ...clips.flatMap(clip => {
          const observed = timestamp(clip.metadata?.matchStartedAtUtc);
          return observed != null && normalizedStart.get(observed) === startUtc
            ? [observed + (clip.metadata?.matchDurationSeconds ?? 0) * 1000] : [];
        }),
      )),
    }));
  const defaultMatch = matches.length === 1 && ranges.every(range =>
    range.startUtc >= matches[0].startUtc && range.endUtc <= matches[0].endUtc) ? matches[0] : undefined;
  const match = clock === undefined ? defaultMatch : matches.find(item => item.startUtc === clock);
  const start = match?.startUtc ?? Math.min(...ranges.map(range =>
    Math.min(range.startUtc, timestamp(range.clip.metadata?.gameSessionStartedAtUtc) ?? range.startUtc)));
  const end = match?.endUtc ?? Math.max(...ranges.map(range => range.endUtc));
  const timeline = mergeMatchRanges(ranges.flatMap(range => {
    const from = Math.max(start, range.startUtc);
    const to = Math.min(end, range.endUtc);
    if (to <= from) return [];
    return [{
      id: range.id, label: range.label, sourceClipId: range.clip.id,
      gameStart: (from - start) / 1000, gameEnd: (to - start) / 1000,
      videoStart: range.videoStart + (from - range.startUtc) / 1000,
      videoEnd: range.videoStart + (to - range.startUtc) / 1000,
      playbackStart: 0, playbackEnd: 0,
    }];
  }), (end - start) / 1000);
  if (!timeline) return null;

  const taggedEvents = new Map<string, TimelineEvent>();
  for (const clip of clips) {
    for (const event of clip.events) {
      const time = timestamp(event.timestampUtc);
      if (time == null) continue;
      const seconds = (time - start) / 1000;
      if (!segmentAt(timeline, seconds)) continue;
      const key = JSON.stringify([event.eventType, event.label, time]);
      if (!taggedEvents.has(key)) taggedEvents.set(key, { ...event, gameTimeSeconds: seconds, offsetSeconds: seconds });
    }
  }
  const events = [...taggedEvents.values()].sort((a, b) => a.offsetSeconds - b.offsetSeconds);
  return { timeline, events, matches, clock: match?.startUtc ?? 'session' as const };
}

export function sessionPlayback(timeline: MatchTimeline, from = 0, to = timeline.duration): MatchSegment | undefined {
  let duration = 0;
  const slices = timeline.segments.flatMap(segment => segment.slices.flatMap(slice => {
    const gameStart = Math.max(from, slice.gameStart);
    const gameEnd = Math.min(to, slice.gameEnd);
    if (gameEnd - gameStart < 0.001) return [];
    const videoStart = videoTimeAt(slice, gameStart);
    const videoEnd = videoTimeAt(slice, gameEnd);
    const playbackStart = duration;
    duration += videoEnd - videoStart;
    return [{ ...slice, gameStart, gameEnd, videoStart, videoEnd, playbackStart, playbackEnd: duration }];
  }));
  if (!slices.length) return undefined;
  return {
    id: `session:${from}:${to}`,
    gameStart: slices[0].gameStart,
    gameEnd: slices[slices.length - 1].gameEnd,
    labels: [],
    slices,
    duration,
  };
}
