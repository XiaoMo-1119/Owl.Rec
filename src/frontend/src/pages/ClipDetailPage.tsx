import { useEffect, useMemo, useRef, useState } from 'react';
import {
  ArrowLeft,
  Check,
  Copy,
  Edit3,
  FolderOpen,
  Scissors,
  Send,
  Star,
  Trash2,
} from 'lucide-react';
import { api, bridge, formatBytes, formatDuration } from '../api/bridge';
import { EventIcon, getEventVisual } from '../components/EventIcon';
import { EventTimeline } from '../components/EventTimeline';
import { ExportModal } from '../components/ExportModal';
import { FavoriteDeleteConfirmModal } from '../components/FavoriteDeleteConfirmModal';
import { GameIcon } from '../components/GameIcon';
import { VideoPlayer } from '../components/VideoPlayer';
import { useI18n } from '../i18n';
import type { ClipRecord } from '../types/models';
import { useChampionIconUrl } from '../utils/championIcons';
import { formatEventLabel } from '../utils/eventLabels';
import { buildMatchTimeline, gameTimeAt, matchEventTime, segmentAt, videoTimeAt, type MatchSegment } from '../utils/matchTimeline';

interface ClipDetailPageProps {
  clip: ClipRecord;
  trashRetentionDays?: number;
  mediaServerBaseUrl: string;
  onBack: () => void;
  onClipUpdated: (clip: ClipRecord) => void;
  onClipDeleted: (clipId: string) => void;
  onNotify: (msg: string) => void;
}

export function ClipDetailPage({
  clip,
  trashRetentionDays = 7,
  mediaServerBaseUrl,
  onBack,
  onClipUpdated,
  onClipDeleted,
  onNotify,
}: ClipDetailPageProps) {
  const { t, language } = useI18n();
  const videoRef = useRef<HTMLVideoElement>(null);
  const mountedRef = useRef(true);
  const activeClipIdRef = useRef(clip.id);
  const retrySeqRef = useRef(0);
  const [duration, setDuration] = useState(Math.max(0.1, clip.durationSeconds));
  const [currentTime, setCurrentTime] = useState(0);
  const [trimEnabled, setTrimEnabled] = useState(false);
  const [trimStart, setTrimStart] = useState(0);
  const [trimEnd, setTrimEnd] = useState(Math.max(0.1, clip.durationSeconds));
  const [showVideoTimeline, setShowVideoTimeline] = useState(false);
  const [selectedSegmentId, setSelectedSegmentId] = useState<string>();
  const playbackSliceRef = useRef(0);

  const [editingTitle, setEditingTitle] = useState(false);
  const [titleDraft, setTitleDraft] = useState(clip.title);

  const [exportOpen, setExportOpen] = useState(false);
  const [exportTitle, setExportTitle] = useState('');
  const [exportProgress, setExportProgress] = useState(0);
  const [exportedClip, setExportedClip] = useState<ClipRecord | null>(null);
  const [exportError, setExportError] = useState<string | null>(null);
  const [confirmFavDeleteOpen, setConfirmFavDeleteOpen] = useState(false);
  const [retryTick, setRetryTick] = useState(0);

  const chapters = useMemo(() => clip.clipType === 'TrimmedExport' && !clip.metadata?.hasRebasedChapters
    ? []
    : clip.metadata?.chapters ?? [], [clip.clipType, clip.metadata]);
  const matchTimeline = useMemo(() => buildMatchTimeline(clip, chapters, duration), [clip, chapters, duration]);
  const visibleMatchTimeline = !trimEnabled && !showVideoTimeline ? matchTimeline ?? undefined : undefined;
  const activeSegment = visibleMatchTimeline?.segments.find(({ id }) => id === selectedSegmentId) ?? visibleMatchTimeline?.segments[0];
  const activeSlice = activeSegment?.slices[playbackSliceRef.current] ?? activeSegment?.slices[0];
  const playerDuration = activeSegment?.duration ?? duration;
  const playerTime = activeSlice
    ? activeSlice.playbackStart + Math.max(0, Math.min(currentTime, activeSlice.videoEnd) - activeSlice.videoStart)
    : currentTime;

  const seekTo = (seconds: number) => {
    const video = videoRef.current;
    if (!video) return;
    video.currentTime = Math.min(duration, Math.max(0, seconds));
    setCurrentTime(video.currentTime);
  };

  const seekPlayer = (seconds: number) => {
    if (!activeSegment) {
      seekTo(seconds);
      return;
    }
    const time = Math.max(0, Math.min(seconds, activeSegment.duration));
    const index = activeSegment.slices.findIndex((slice) => time < slice.playbackEnd);
    playbackSliceRef.current = index < 0 ? activeSegment.slices.length - 1 : index;
    const slice = activeSegment.slices[playbackSliceRef.current];
    seekTo(Math.min(slice.videoEnd, slice.videoStart + time - slice.playbackStart));
  };

  const selectSegment = (segment: MatchSegment, gameTime: number, play: boolean) => {
    const video = videoRef.current;
    if (!video || clip.fileMissing) return;
    const index = segment.slices.findIndex((slice) => gameTime < slice.gameEnd);
    playbackSliceRef.current = index < 0 ? segment.slices.length - 1 : index;
    const slice = segment.slices[playbackSliceRef.current];
    setSelectedSegmentId(segment.id);
    seekTo(videoTimeAt(slice, gameTime));
    if (play) void video.play().catch(() => {});
  };

  const togglePlayback = () => {
    const video = videoRef.current;
    if (!video) return;
    if (!video.paused) {
      video.pause();
      return;
    }
    if (activeSegment && playerTime >= playerDuration - 0.001) seekPlayer(0);
    void video.play().catch(() => {});
  };

  const handlePlaybackTime = (seconds: number) => {
    const video = videoRef.current;
    if (!video || !activeSegment) {
      setCurrentTime(seconds);
      return;
    }
    if (video.seeking) return;
    if (playbackSliceRef.current >= activeSegment.slices.length) playbackSliceRef.current = 0;
    const slice = activeSegment.slices[playbackSliceRef.current];
    if (seconds < slice.videoStart) {
      seekTo(slice.videoStart);
    } else if (seconds >= slice.videoEnd || video.ended) {
      const nextSlice = activeSegment.slices[playbackSliceRef.current + 1];
      if (nextSlice && (!video.paused || video.ended)) {
        const resume = video.ended;
        playbackSliceRef.current += 1;
        seekTo(nextSlice.videoStart);
        if (resume) void video.play().catch(() => {});
      } else {
        if (!nextSlice) video.pause();
        if (seconds > slice.videoEnd) seekTo(slice.videoEnd);
        else setCurrentTime(slice.videoEnd);
      }
    } else {
      setCurrentTime(seconds);
    }
  };

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  useEffect(() => {
    activeClipIdRef.current = clip.id;
    retrySeqRef.current += 1;
    const dur = Math.max(0.1, clip.durationSeconds);
    setDuration(dur);
    setTrimEnabled(false);
    setTrimStart(0);
    setTrimEnd(dur);
  }, [clip.id, clip.durationSeconds]);

  useEffect(() => setTitleDraft(clip.title), [clip.id, clip.title]);

  useEffect(() => {
    return bridge.on<{ percent: number }>('export:progress', (p) => {
      setExportProgress(p.percent);
    });
  }, []);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      const target = e.target as HTMLElement | null;
      if (target?.tagName === 'INPUT' || target?.tagName === 'TEXTAREA') return;
      const vid = videoRef.current;
      if (!vid) return;

      if (e.code === 'Space') {
        if (target?.closest('button, a, select')) return;
        e.preventDefault();
        togglePlayback();
      } else if (e.code === 'ArrowLeft') {
        e.preventDefault();
        seekPlayer(playerTime - 5);
      } else if (e.code === 'ArrowRight') {
        e.preventDefault();
        seekPlayer(playerTime + 5);
      } else if (trimEnabled && e.key.toLowerCase() === 'i') {
        setTrimStart(Math.max(0, Math.min(vid.currentTime, trimEnd - Math.min(0.5, duration))));
      } else if (trimEnabled && e.key.toLowerCase() === 'o') {
        setTrimEnd(Math.min(duration, Math.max(vid.currentTime, trimStart + Math.min(0.5, duration))));
      }
    };

    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  });

  const handleToggleTrim = () => {
    videoRef.current?.pause();
    if (trimEnabled) {
      setTrimStart(0);
      setTrimEnd(duration);
      if (!showVideoTimeline && matchTimeline) {
        const segment = matchTimeline.segments.find(({ id }) => id === selectedSegmentId) ?? matchTimeline.segments[0];
        selectSegment(segment, segment.gameStart, false);
      }
    }
    setTrimEnabled(!trimEnabled);
  };

  const handleSaveTitle = async () => {
    setEditingTitle(false);
    if (!titleDraft.trim() || titleDraft.trim() === clip.title) return;
    const updated = await api.renameClip(clip.id, titleDraft.trim());
    onClipUpdated(updated);
  };

  const handleToggleFavorite = async () => {
    const next = !clip.isFavorite;
    await api.toggleFavorite(clip.id, next);
    onClipUpdated({ ...clip, isFavorite: next });
  };

  const handleCopyFile = async (targetClipId: string) => {
    await api.copyToClipboard(targetClipId);
    onNotify(t('clip.copiedToast'));
  };

  const handleTrim = async (lossless: boolean) => {
    setExportOpen(true);
    setExportTitle(lossless ? t('clip.trimLosslessTitle') : t('clip.trimReencodeTitle'));
    setExportProgress(0);
    setExportedClip(null);
    setExportError(null);

    try {
      const res = await api.trimClip(clip.id, trimStart, trimEnd, lossless);
      setExportedClip(res);
      setExportProgress(100);
    } catch (err) {
      setExportError(err instanceof Error ? err.message : String(err));
    }
  };

  const handleDiscordExport = async (targetMb: number) => {
    setExportOpen(true);
    setExportTitle(t('clip.discordExportTitle', { mb: targetMb }));
    setExportProgress(0);
    setExportedClip(null);
    setExportError(null);

    try {
      const res = await api.exportDiscord(clip.id, trimStart, trimEnd, targetMb);
      setExportedClip(res);
      setExportProgress(100);
    } catch (err) {
      setExportError(err instanceof Error ? err.message : String(err));
    }
  };

  const performDelete = async () => {
    setConfirmFavDeleteOpen(false);
    await api.deleteClip(clip.id);
    onClipDeleted(clip.id);
  };

  const handleDelete = () => {
    if (clip.isFavorite) {
      setConfirmFavDeleteOpen(true);
      return;
    }
    void performDelete();
  };

  const refreshClipStatus = async (bumpRetry: boolean) => {
    const requestedId = clip.id;
    const reqSeq = ++retrySeqRef.current;
    try {
      const fresh = await api.getClip(requestedId);
      if (!mountedRef.current || activeClipIdRef.current !== requestedId || retrySeqRef.current !== reqSeq) {
        return;
      }
      if (fresh) {
        onClipUpdated(fresh);
      }
      if (bumpRetry) {
        setRetryTick((n) => n + 1);
      }
    } catch {
      if (bumpRetry && mountedRef.current && activeClipIdRef.current === requestedId && retrySeqRef.current === reqSeq) {
        setRetryTick((n) => n + 1);
      }
    }
  };

  const handleRetryLoad = () => refreshClipStatus(true);
  const handleMediaErrorVerify = () => refreshClipStatus(false);

  const champIconUrl = useChampionIconUrl(clip.metadata?.championId, clip.metadata?.championName);
  const videoSrc = `${mediaServerBaseUrl}/media/${clip.id}?v=${encodeURIComponent(clip.filePath)}_${Math.round(clip.fileSizeBytes)}_${retryTick}`;

  return (
    <div className="h-full flex flex-col overflow-hidden">
      {/* Top Bar */}
      <div className="shrink-0 px-6 py-3 border-b border-white/[0.09] bg-[#0B0E17]/58 backdrop-blur-xl flex items-center justify-between gap-4">
        <div className="flex items-center gap-3 min-w-0">
          <button
            onClick={onBack}
            className="btn-press flex items-center gap-1.5 px-2.5 py-1.5 rounded-md bg-white/[0.05] hover:bg-white/[0.09] border border-white/[0.08] text-xs font-semibold text-[#E8E8E8] cursor-pointer"
          >
            <ArrowLeft className="w-3.5 h-3.5" />
            {t('clip.back')}
          </button>

          {clip.gameId === 'lol' && champIconUrl && (
            <img
              src={champIconUrl}
              alt={clip.metadata?.championName ?? 'Champion'}
              className="w-8 h-8 rounded border border-[#C89B3C]/80 object-cover shrink-0 bg-[#0D0F10]"
            />
          )}

          {editingTitle ? (
            <div className="flex items-center gap-1.5">
              <input
                value={titleDraft}
                onChange={(e) => setTitleDraft(e.target.value)}
                onKeyDown={(e) => e.key === 'Enter' && handleSaveTitle()}
                autoFocus
                className="px-2.5 py-1 rounded-md bg-[#131619] border border-[#A6B0F2]/50 text-sm text-white focus:outline-none w-80"
              />
              <button
                onClick={handleSaveTitle}
                className="btn-press dpm-gold-cta p-1.5 rounded cursor-pointer"
              >
                <Check className="w-3.5 h-3.5" />
              </button>
            </div>
          ) : (
            <button
              onClick={() => setEditingTitle(true)}
              className="flex items-center gap-2 text-sm font-bold text-white hover:text-[#A6B0F2] truncate cursor-pointer"
              title={t('clip.renameTitle')}
            >
              <span className="truncate">{clip.title}</span>
              <Edit3 className="w-3.5 h-3.5 text-[#686B6E] shrink-0" />
            </button>
          )}
        </div>

        <div className="flex items-center gap-2 shrink-0">
          <button
            onClick={handleToggleFavorite}
            className={`btn-press flex items-center gap-1.5 px-2.5 py-1.5 rounded-md border text-xs font-semibold cursor-pointer ${
              clip.isFavorite
                ? 'bg-[#FFD47D]/15 border-[#FFD47D]/45 text-[#FFD47D]'
                : 'bg-white/[0.04] border-white/[0.08] text-[#E8E8E8] hover:bg-white/[0.08]'
            }`}
          >
            <Star className={`w-3.5 h-3.5 ${clip.isFavorite ? 'fill-current' : ''}`} />
            {clip.isFavorite ? t('clip.favorited') : t('clip.favorite')}
          </button>

          <button
            onClick={() => api.openInExplorer(clip.id)}
            className="btn-press flex items-center gap-1.5 px-2.5 py-1.5 rounded-md bg-white/[0.04] hover:bg-white/[0.08] border border-white/[0.08] text-xs font-semibold text-[#E8E8E8] cursor-pointer"
          >
            <FolderOpen className="w-3.5 h-3.5" />
            {t('clip.openFolder')}
          </button>

          <button
            onClick={handleDelete}
            className="btn-press flex items-center gap-1.5 px-2.5 py-1.5 rounded-md bg-[#F03A38]/12 hover:bg-[#F03A38]/20 border border-[#F03A38]/30 text-xs font-semibold text-[#F03A38] cursor-pointer"
          >
            <Trash2 className="w-3.5 h-3.5" />
            {t('clip.delete')}
          </button>
        </div>
      </div>

      {/* Main Split Content */}
      <div className="flex-1 min-h-0 flex overflow-hidden">
        {/* Left Player + Timeline */}
        <div className="flex-1 min-w-0 p-5 flex flex-col gap-3.5 overflow-y-auto">
          <VideoPlayer
            src={videoSrc}
            videoRef={videoRef}
            duration={playerDuration}
            currentTime={playerTime}
            fileMissing={clip.fileMissing}
            filePath={clip.filePath}
            onLoadedMetadata={(d) => {
              setDuration(d);
              if (activeSlice && videoRef.current) {
                videoRef.current.currentTime = Math.min(activeSlice.videoStart, d);
                setCurrentTime(videoRef.current.currentTime);
              } else {
                setCurrentTime(videoRef.current?.currentTime ?? 0);
              }
              if (trimEnabled) {
                setTrimStart((start) => Math.min(start, Math.max(0, d - Math.min(d, 0.5))));
                setTrimEnd((end) => Math.min(end, d));
              } else {
                setTrimEnd(d);
              }
            }}
            onTimeUpdate={handlePlaybackTime}
            trackPlaybackBounds={Boolean(activeSegment)}
            onTogglePlayback={togglePlayback}
            onSeek={seekPlayer}
            onRetryLoad={() => void handleRetryLoad()}
            onMediaError={() => void handleMediaErrorVerify()}
            onRemoveMissing={handleDelete}
          />

          <EventTimeline
            duration={duration}
            currentTime={currentTime}
            trimStart={trimStart}
            trimEnd={trimEnd}
            trimEnabled={trimEnabled}
            events={clip.events}
            chapters={chapters}
            matchTimeline={visibleMatchTimeline}
            hasMatchTimeline={Boolean(matchTimeline)}
            matchTime={activeSlice ? gameTimeAt(activeSlice, currentTime) : undefined}
            activeSegment={activeSegment}
            onSelectSegment={selectSegment}
            onSwitchTimeline={() => {
              videoRef.current?.pause();
              if (showVideoTimeline && matchTimeline) {
                const segment = matchTimeline.segments.find(({ id }) => id === selectedSegmentId) ?? matchTimeline.segments[0];
                selectSegment(segment, segment.gameStart, false);
              }
              setShowVideoTimeline(!showVideoTimeline);
            }}
            onSeek={seekTo}
            onTrimChange={(s, e) => {
              setTrimStart(s);
              setTrimEnd(e);
            }}
            onToggleTrim={handleToggleTrim}
            onSaveTrim={clip.fileMissing ? undefined : () => void handleTrim(true)}
          />

          <div className="flex items-center gap-4 text-[11px] text-[#9B9C9E]">
            <span><kbd className="font-mono-stats text-white">Space</kbd> {t('clip.shortcutPlayPause')}</span>
            <span><kbd className="font-mono-stats text-white">← / →</kbd> ±5s</span>
            {trimEnabled && (
              <span><kbd className="font-mono-stats text-white">I / O</kbd> {t('clip.shortcutTrim')}</span>
            )}
          </div>
        </div>

        {/* Right Inspector & Export Panel */}
        <aside className="w-[316px] shrink-0 border-l border-white/[0.09] bg-[#0B0E17]/58 backdrop-blur-xl p-4 overflow-y-auto space-y-5">
          {/* Export */}
          <div className="space-y-2">
            <h4 className="text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">{t('clip.exportSection')}</h4>
            <button
              onClick={() => handleCopyFile(clip.id)}
              disabled={Boolean(clip.fileMissing)}
              className="btn-press dpm-gold-cta w-full flex items-center justify-center gap-2 py-2 px-3 rounded-md text-xs font-bold cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
            >
              <Copy className="w-3.5 h-3.5" />
              {t('clip.copyDiscord')}
            </button>

            <div className="grid grid-cols-2 gap-1.5">
              <button
                onClick={() => handleDiscordExport(10)}
                disabled={Boolean(clip.fileMissing)}
                className="btn-press dpm-glass flex items-center justify-center gap-1.5 py-2 px-2 rounded-md hover:bg-white/[0.08] text-xs font-semibold text-white cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
              >
                <Send className="w-3.5 h-3.5 text-[#82DBF7]" />
                {t('clip.discordLimit', { mb: 10 })}
              </button>
              <button
                onClick={() => handleDiscordExport(25)}
                disabled={Boolean(clip.fileMissing)}
                className="btn-press dpm-glass flex items-center justify-center gap-1.5 py-2 px-2 rounded-md hover:bg-white/[0.08] text-xs font-semibold text-white cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
              >
                <Send className="w-3.5 h-3.5 text-[#A6B0F2]" />
                {t('clip.discordLimit', { mb: 25 })}
              </button>
            </div>

            <button
              disabled={Boolean(clip.fileMissing)}
              onClick={() => {
                if (!trimEnabled) {
                  handleToggleTrim();
                  onNotify(t('clip.enableTrimHint'));
                  return;
                }
                void handleTrim(true);
              }}
              className={`btn-press w-full flex items-center justify-center gap-1.5 py-2 px-3 rounded-md text-xs font-bold cursor-pointer border transition-all disabled:opacity-40 disabled:cursor-not-allowed ${
                trimEnabled
                  ? 'bg-gradient-to-r from-[#4AC97E]/30 via-[#38BDF8]/24 to-[#4AC97E]/30 hover:from-[#4AC97E]/42 hover:to-[#4AC97E]/42 border-[#4AC97E]/80 text-white shadow-[0_0_20px_rgba(74,201,126,0.48),inset_0_1px_0_rgba(255,255,255,0.2)]'
                  : 'bg-gradient-to-r from-[#4AC97E]/18 via-[#38BDF8]/14 to-[#4AC97E]/18 hover:from-[#4AC97E]/28 hover:to-[#4AC97E]/28 border-[#4AC97E]/55 text-[#A7F3D0] hover:text-white shadow-[0_0_16px_rgba(74,201,126,0.28)]'
              }`}
            >
              <Scissors className="w-3.5 h-3.5 text-[#6EE7B7]" />
              {trimEnabled ? t('clip.losslessTrim') : t('clip.trimBtn')}
            </button>
          </div>

          {/* Match / Technical Metadata */}
          <div className="border-t border-white/[0.08] pt-4 space-y-2">
            <h4 className="text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">{t('clip.infoSection')}</h4>
            <div className="dpm-glass rounded-md p-3 grid grid-cols-2 gap-y-1.5 text-xs">
              <span className="text-[#9B9C9E]">{t('clip.game')}</span>
              <span className="text-white font-semibold text-right inline-flex items-center justify-end gap-1.5 truncate">
                <GameIcon gameId={clip.gameId} size={13} />
                <span className="truncate">{clip.gameName}</span>
              </span>
              <span className="text-[#9B9C9E]">{t('clip.fileSize')}</span>
              <span className="text-[#82DBF7] text-right font-mono-stats">{formatBytes(clip.fileSizeBytes)}</span>
              <span className="text-[#9B9C9E]">{t('clip.duration')}</span>
              <span className="text-white text-right font-mono-stats">{formatDuration(duration)}</span>
              {clip.metadata?.encoderUsed && (
                <>
                  <span className="text-[#9B9C9E]">{t('clip.encoder')}</span>
                  <span className="text-[#A6B0F2] text-right font-mono-stats">{clip.metadata.encoderUsed}</span>
                </>
              )}
              {clip.metadata?.championName && (
                <>
                  <span className="text-[#9B9C9E]">{t('clip.championKda')}</span>
                  <span className="text-white text-right font-mono-stats">
                    {clip.metadata.championName} ({clip.metadata.kills ?? 0}/{clip.metadata.deaths ?? 0}/
                    {clip.metadata.assists ?? 0})
                  </span>
                </>
              )}
            </div>
          </div>

          {/* Stitched Match Highlight Chapters */}
          {!visibleMatchTimeline && chapters.length > 1 && (
            <div className="border-t border-white/[0.08] pt-4 space-y-2">
              <div className="flex items-center justify-between">
                <h4 className="text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">{t('clip.chapters')}</h4>
                <span className="text-[11px] font-mono-stats text-[#A6B0F2]">{chapters.length}</span>
              </div>
              <div className="space-y-1.5">
                {chapters.map((ch, idx) => (
                  <div
                    key={ch.id}
                    className="dpm-glass flex items-center justify-between gap-2 px-2.5 py-2 rounded-md"
                  >
                    <button
                      onClick={() => seekTo(ch.startSeconds)}
                      className="text-left min-w-0 flex-1 cursor-pointer"
                    >
                      <p className="text-xs font-semibold text-white truncate hover:text-[#A6B0F2]">
                        #{idx + 1} {formatEventLabel(ch.label, language)}
                      </p>
                      <p className="text-[10px] font-mono-stats text-[#9B9C9E]">
                        {formatDuration(ch.startSeconds)} - {formatDuration(ch.endSeconds)}
                      </p>
                    </button>
                    <button
                      onClick={() => {
                        videoRef.current?.pause();
                        const end = Math.min(duration, ch.endSeconds);
                        const start = Math.max(0, Math.min(ch.startSeconds, end - Math.min(0.5, duration)));
                        setTrimEnabled(true);
                        setTrimStart(start);
                        setTrimEnd(end);
                        seekTo(start);
                      }}
                      className="btn-press shrink-0 px-2 py-1 rounded bg-[#A6B0F2]/15 hover:bg-[#A6B0F2]/25 border border-[#A6B0F2]/30 text-[10px] font-semibold text-[#A6B0F2] cursor-pointer"
                    >
                      {t('clip.selectSegment')}
                    </button>
                  </div>
                ))}
              </div>
            </div>
          )}

          {/* Events Jump List */}
          <div className="border-t border-white/[0.08] pt-4 space-y-2">
            <div className="flex items-center justify-between">
              <h4 className="text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">{t('clip.timelineEvents')}</h4>
              <span className="text-[11px] font-mono-stats text-[#9B9C9E]">{clip.events.length}</span>
            </div>

            {clip.events.length === 0 ? (
              <p className="text-xs text-[#686B6E] py-2">{t('clip.noEvents')}</p>
            ) : (
              <div className="space-y-1.5">
                {clip.events.map((ev) => {
                  const gameTime = visibleMatchTimeline ? matchEventTime(visibleMatchTimeline, ev) : undefined;
                  const segment = visibleMatchTimeline && gameTime != null ? segmentAt(visibleMatchTimeline, gameTime) : undefined;
                  if (visibleMatchTimeline && !segment) return null;
                  const visual = getEventVisual(ev.eventType, ev.label);
                  return (
                    <button
                      key={ev.id}
                      onClick={() => {
                        if (segment && gameTime != null) selectSegment(segment, gameTime, false);
                        else seekTo(ev.offsetSeconds);
                      }}
                      className="btn-press dpm-glass w-full flex items-center justify-between gap-2 px-2.5 py-2 rounded-md hover:bg-white/[0.07] text-left cursor-pointer"
                    >
                      <span className={`inline-flex items-center gap-1.5 text-xs font-medium min-w-0 ${visual.textClass}`}>
                        <EventIcon eventType={ev.eventType} label={ev.label} size={13} />
                        <span className="text-white truncate">{formatEventLabel(ev.label, language)}</span>
                      </span>
                      <span className="text-[11px] font-mono-stats text-[#82DBF7]">
                        {formatDuration(gameTime ?? ev.offsetSeconds)}
                      </span>
                    </button>
                  );
                })}
              </div>
            )}
          </div>
        </aside>
      </div>

      <ExportModal
        open={exportOpen}
        title={exportTitle}
        progress={exportProgress}
        exportedClip={exportedClip}
        error={exportError}
        onCopyExported={(id) => handleCopyFile(id)}
        onClose={() => setExportOpen(false)}
      />

      <FavoriteDeleteConfirmModal
        open={confirmFavDeleteOpen}
        title={t('library.favDeleteTitle')}
        message={t(trashRetentionDays === 0 ? 'library.favDeleteSinglePerm' : 'library.favDeleteSingle', {
          title: clip.title,
        })}
        confirmLabel={t('library.favDeleteConfirm')}
        cancelLabel={t('library.cancel')}
        onCancel={() => setConfirmFavDeleteOpen(false)}
        onConfirm={() => void performDelete()}
      />
    </div>
  );
}
