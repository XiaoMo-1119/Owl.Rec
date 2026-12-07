import { useMemo, useRef, useState, type RefObject } from 'react';
import type { ClipRecord } from '../types/models';
import { buildGameSessionTimeline, sessionPlayback } from './gameSessions';
import { gameTimeAt, videoTimeAt, type MatchSegment } from './matchTimeline';

export function useGameSessionPlayback(
  clips: ClipRecord[] | undefined,
  videoRef: RefObject<HTMLVideoElement | null>,
  mediaServerBaseUrl: string,
  retryTick: number,
) {
  const pendingSeek = useRef<{ clipId: string; time: number; play: boolean } | null>(null);
  const loadedSource = useRef('');
  const [clock, setClock] = useState<'session' | number>();
  const [cursor, setCursor] = useState<{ id: string; slice: number }>();
  const [sourceTime, setSourceTime] = useState<number>();
  const [trim, setTrim] = useState<{ start: number; end: number }>();
  const session = useMemo(() => clips ? buildGameSessionTimeline(clips, clock) : null, [clips, clock]);
  const byId = useMemo(() => new Map(clips?.map(clip => [clip.id, clip])), [clips]);
  const all = useMemo(() => session && sessionPlayback(session.timeline), [session]);
  const trimmed = useMemo(() => trim && session ? sessionPlayback(session.timeline, trim.start, trim.end) : undefined, [session, trim]);
  const segment = cursor?.id === trimmed?.id && trimmed ? trimmed :
    session?.timeline.segments.find(item => item.id === cursor?.id) ?? all;
  const sliceIndex = cursor?.id === segment?.id && segment ? Math.min(cursor?.slice ?? 0, segment.slices.length - 1) : 0;
  const slice = segment?.slices[sliceIndex];
  const clip = slice?.sourceClipId ? byId.get(slice.sourceClipId) : undefined;
  const source = (item: ClipRecord) =>
    `${mediaServerBaseUrl}/media/${item.id}?v=${encodeURIComponent(item.filePath)}_${item.fileSizeBytes}_${retryTick}`;
  const position = slice ? Math.max(slice.videoStart, Math.min(slice.videoEnd, sourceTime ?? slice.videoStart)) : 0;
  const playerTime = slice ? slice.playbackStart + position - slice.videoStart : 0;
  const selection = trim ? trimmed : segment;

  const applySeek = (time: number, play: boolean) => {
    const video = videoRef.current;
    if (!video) return;
    video.currentTime = time;
    if (play) void video.play().catch(() => {});
    else video.pause();
  };

  const goTo = (target: MatchSegment, index: number, time: number, play: boolean) => {
    const next = target.slices[index];
    const nextClip = next.sourceClipId ? byId.get(next.sourceClipId) : undefined;
    if (!nextClip) return;
    setCursor({ id: target.id, slice: index });
    setSourceTime(time);
    const video = videoRef.current;
    if (video?.readyState && loadedSource.current === source(nextClip)) {
      pendingSeek.current = null;
      applySeek(time, play);
    } else {
      video?.pause();
      pendingSeek.current = { clipId: nextClip.id, time, play };
    }
  };

  const selectSegment = (target: MatchSegment, gameTime: number, play: boolean) => {
    const index = target.slices.findIndex(part => gameTime < part.gameEnd);
    const nextIndex = index < 0 ? target.slices.length - 1 : index;
    goTo(target, nextIndex, videoTimeAt(target.slices[nextIndex], gameTime), play);
  };

  const seek = (seconds: number) => {
    if (!segment) return;
    const index = segment.slices.findIndex(part => seconds < part.playbackEnd);
    const nextIndex = index < 0 ? segment.slices.length - 1 : index;
    const next = segment.slices[nextIndex];
    goTo(segment, nextIndex, Math.min(next.videoEnd, next.videoStart + Math.max(0, seconds - next.playbackStart)),
      !(videoRef.current?.paused ?? true));
  };

  const togglePlayback = () => {
    const video = videoRef.current;
    if (!video || !segment || !slice) return;
    if (!video.paused) video.pause();
    else if (playerTime >= segment.duration - 0.01) goTo(segment, 0, segment.slices[0].videoStart, true);
    else if (clip && loadedSource.current !== source(clip)) goTo(segment, sliceIndex, position, true);
    else void video.play().catch(() => {});
  };

  const updateTime = (time: number) => {
    const video = videoRef.current;
    if (!video || video.seeking || pendingSeek.current || !clip || loadedSource.current !== source(clip) ||
        !segment || !slice) return;

    if (time < slice.videoStart) {
      video.currentTime = slice.videoStart;
    } else if (time >= slice.videoEnd || video.ended) {
      const next = segment.slices[sliceIndex + 1];
      if (next && (!video.paused || video.ended)) {
        goTo(segment, sliceIndex + 1, next.videoStart, true);
      } else {
        video.pause();
        setSourceTime(slice.videoEnd);
        if (time > slice.videoEnd + 0.01) video.currentTime = slice.videoEnd;
      }
    } else {
      setSourceTime(time);
    }
  };

  const resetClock = (value: string) => {
    if (!clips) return;
    videoRef.current?.pause();
    pendingSeek.current = null;
    const mode = value === 'session' ? 'session' : Number(value);
    setClock(mode);
    setTrim(undefined);
    const next = buildGameSessionTimeline(clips, mode);
    const first = next && sessionPlayback(next.timeline);
    if (first) goTo(first, 0, first.slices[0].videoStart, false);
  };

  const toggleTrim = () => {
    if (!segment) return;
    if (trim) {
      if (segment === trimmed && all) goTo(all, 0, all.slices[0].videoStart, false);
      setTrim(undefined);
    } else {
      setTrim({ start: segment.gameStart, end: segment.gameEnd });
    }
  };

  const changeTrim = (start: number, end: number) => {
    if (segment === trimmed && all) goTo(all, 0, all.slices[0].videoStart, false);
    setTrim({ start, end });
  };

  if (!session || !segment || !clip || !slice) return undefined;

  return {
    clip,
    src: source(clip),
    events: session.events,
    timeline: session.timeline,
    clock: session.clock,
    matches: session.matches,
    duration: all?.duration ?? 0,
    playerDuration: segment.duration,
    playerTime,
    matchTime: gameTimeAt(slice, position),
    activeSegment: session.timeline.segments.find(item => item.id === slice.segmentId),
    selection,
    trim,
    onLoadedMetadata: () => {
      loadedSource.current = source(clip);
      const requested = pendingSeek.current?.clipId === clip.id ? pendingSeek.current : undefined;
      pendingSeek.current = null;
      applySeek(requested?.time ?? position, requested?.play ?? false);
    },
    updateTime,
    seek,
    togglePlayback,
    selectSegment,
    resetClock,
    toggleTrim,
    changeTrim,
    previewSelection: trimmed ? () => goTo(trimmed, 0, trimmed.slices[0].videoStart, true) : undefined,
    playAll: !trim && all && segment.id !== all.id ? () => goTo(all, 0, all.slices[0].videoStart, true) : undefined,
  };
}
