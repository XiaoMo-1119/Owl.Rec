import { useEffect, useMemo, useRef, useState } from 'react';
import { ArrowLeft, ChevronRight, Film } from 'lucide-react';
import { formatBytes, formatDuration } from '../api/bridge';
import { EventTimeline } from '../components/EventTimeline';
import { GameIcon } from '../components/GameIcon';
import { VideoPlayer } from '../components/VideoPlayer';
import { useI18n } from '../i18n';
import type { ClipRecord } from '../types/models';
import { getClipTypeLabel } from '../utils/clipTypeLabel';
import { buildGameSessionTimeline } from '../utils/gameSessions';
import { gameTimeAt, videoTimeAt, type MatchSegment } from '../utils/matchTimeline';

interface GameSessionPageProps {
  clips: ClipRecord[];
  mediaServerBaseUrl: string;
  onBack: () => void;
  onOpenClip: (clip: ClipRecord) => void;
}

export function GameSessionPage({ clips, mediaServerBaseUrl, onBack, onOpenClip }: GameSessionPageProps) {
  const { t } = useI18n();
  const videoRef = useRef<HTMLVideoElement>(null);
  const pendingSeek = useRef<{ clipId: string; time: number; play: boolean } | null>(null);
  const loadedSource = useRef('');
  const [clock, setClock] = useState<'session' | number>();
  const [cursor, setCursor] = useState<{ id: string; slice: number }>();
  const [sourceTime, setSourceTime] = useState<number>();
  const session = useMemo(() => buildGameSessionTimeline(clips, clock), [clips, clock]);
  const byId = useMemo(() => new Map(clips.map(clip => [clip.id, clip])), [clips]);
  const segment = session?.timeline.segments.find(item => item.id === cursor?.id) ?? session?.timeline.segments[0];
  const sliceIndex = cursor?.id === segment?.id && segment ? Math.min(cursor?.slice ?? 0, segment.slices.length - 1) : 0;
  const slice = segment?.slices[sliceIndex];
  const clip = slice?.sourceClipId ? byId.get(slice.sourceClipId) : undefined;
  const source = (item: ClipRecord) =>
    `${mediaServerBaseUrl}/media/${item.id}?v=${encodeURIComponent(item.filePath)}_${item.fileSizeBytes}`;
  const position = slice ? Math.max(slice.videoStart, Math.min(slice.videoEnd, sourceTime ?? slice.videoStart)) : 0;
  const playerTime = slice ? slice.playbackStart + position - slice.videoStart : 0;
  const matchIndex = session?.matches.findIndex(item => item.startUtc === session.clock) ?? -1;
  const clockLabel = matchIndex < 0 ? t('session.gameTime') : t('session.matchTime', { n: matchIndex + 1 });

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
    videoRef.current?.pause();
    pendingSeek.current = null;
    const mode = value === 'session' ? 'session' : Number(value);
    setClock(mode);
    const next = buildGameSessionTimeline(clips, mode);
    const first = next?.timeline.segments[0];
    if (first) goTo(first, 0, first.slices[0].videoStart, false);
  };

  useEffect(() => {
    const handleKey = (event: KeyboardEvent) => {
      if (!segment || event.ctrlKey || event.altKey || event.metaKey || event.shiftKey ||
          (event.target instanceof Element && event.target.closest('button, a, input, textarea, select'))) return;
      if (event.code === 'Space') togglePlayback();
      else if (event.code === 'ArrowLeft') seek(playerTime - 5);
      else if (event.code === 'ArrowRight') seek(playerTime + 5);
      else return;
      event.preventDefault();
    };
    window.addEventListener('keydown', handleKey);
    return () => window.removeEventListener('keydown', handleKey);
  });

  return (
    <div className="flex h-full min-h-0 flex-col">
      <header className="flex shrink-0 items-center gap-3 border-b border-white/[0.08] px-6 py-3">
        <button type="button" className="btn-press rounded-md p-2 hover:bg-white/10" onClick={onBack} title={t('clip.back')}>
          <ArrowLeft className="h-4 w-4" />
        </button>
        {clips[0] && <GameIcon gameId={clips[0].gameId} size={26} />}
        <div className="min-w-0">
          <h2 className="truncate text-base font-bold text-white">{clips[0]?.gameName}</h2>
          <p className="mt-0.5 text-xs text-[#9B9C9E]">{t('session.recordings', { n: clips.length })}</p>
        </div>
      </header>
      <div className="min-h-0 flex-1 overflow-y-auto px-6 py-4">
        <div className="mx-auto grid max-w-[1500px] gap-4 xl:grid-cols-[minmax(0,1fr)_280px]">
          <section className="min-w-0 space-y-3">
            {session && segment && clip && slice ? (
              <>
                <VideoPlayer
                  src={source(clip)}
                  videoRef={videoRef}
                  duration={segment.duration}
                  currentTime={playerTime}
                  trackPlaybackBounds
                  onLoadedMetadata={() => {
                    loadedSource.current = source(clip);
                    const requested = pendingSeek.current?.clipId === clip.id ? pendingSeek.current : undefined;
                    pendingSeek.current = null;
                    applySeek(requested?.time ?? position, requested?.play ?? false);
                  }}
                  onTimeUpdate={updateTime}
                  onTogglePlayback={togglePlayback}
                  onSeek={seek}
                />
                <EventTimeline
                  duration={segment.duration}
                  currentTime={playerTime}
                  trimStart={0}
                  trimEnd={segment.duration}
                  trimEnabled={false}
                  events={session.events}
                  matchTimeline={session.timeline}
                  matchTime={gameTimeAt(slice, position)}
                  activeSegment={segment}
                  timelineLabel={clockLabel}
                  timelineControls={session.matches.length > 0 && (
                    <select
                      className="rounded border border-white/15 bg-[#151924] px-2 py-1 text-[#E8E8E8]"
                      aria-label={t('clip.matchTimeline')}
                      value={session.clock}
                      onChange={event => resetClock(event.currentTarget.value)}
                    >
                      <option value="session">{t('session.gameTime')}</option>
                      {session.matches.map((match, index) => (
                        <option key={match.startUtc} value={match.startUtc}>{t('session.matchTime', { n: index + 1 })}</option>
                      ))}
                    </select>
                  )}
                  onSelectChapter={() => {}}
                  onSelectSegment={selectSegment}
                  onSeek={seek}
                  onTrimChange={() => {}}
                />
              </>
            ) : (
              <div className="dpm-glass rounded-md p-8 text-center text-sm text-[#9B9C9E]">{t('session.noPlayableVideo')}</div>
            )}
          </section>
          <aside className="min-w-0">
            <h3 className="mb-2 text-xs font-semibold text-[#CDCECF]">{t('session.sourceFiles')}</h3>
            <div className="space-y-1.5">
              {clips.map(item => (
                <button
                  type="button"
                  key={item.id}
                  title={t('session.openSource')}
                  onClick={() => onOpenClip(item)}
                  className={`dpm-glass btn-press flex w-full items-center gap-2 rounded-md px-2.5 py-2 text-left hover:bg-white/10 ${item.id === clip?.id ? 'border-[#A6B0F2]/50' : ''}`}
                >
                  <Film className="h-4 w-4 shrink-0 text-[#A6B0F2]" />
                  <span className="min-w-0 flex-1">
                    <span className="block truncate text-xs font-semibold text-white">{item.title}</span>
                    <span className="mt-0.5 block truncate text-[11px] text-[#9B9C9E]">
                      {getClipTypeLabel(item, t)} · {formatDuration(item.durationSeconds)} · {formatBytes(item.fileSizeBytes)}
                    </span>
                  </span>
                  <ChevronRight className="h-4 w-4 shrink-0 text-[#9B9C9E]" />
                </button>
              ))}
            </div>
          </aside>
        </div>
      </div>
    </div>
  );
}
