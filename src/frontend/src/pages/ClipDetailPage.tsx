import { Fragment, lazy, Suspense, useCallback, useEffect, useId, useLayoutEffect, useMemo, useRef, useState, type CSSProperties } from 'react';
import { createPortal } from 'react-dom';
import './tftReviewPlayback.css';
import {
  ArrowLeft,
  Check,
  ChevronDown,
  ChevronUp,
  Copy,
  Edit3,
  FolderOpen,
  PanelsTopLeft,
  Upload,
  Play,
  Scissors,
  Send,
  Star,
  Trash2,
} from 'lucide-react';
import { api, bridge, formatBytes, formatDuration } from '../api/bridge';
import { EventIcon, getEventVisual } from '../components/EventIcon';
import { EventTimeline } from '../components/EventTimeline';
import type { useSelectionExports } from '../utils/useSelectionExports';
import { FavoriteDeleteConfirmModal } from '../components/FavoriteDeleteConfirmModal';
import { GameIcon } from '../components/GameIcon';
import { VideoPlayer } from '../components/VideoPlayer';
import { useI18n } from '../i18n';
import type { ClipRecord } from '../types/models';
import { getCharacterDisplayName } from '../utils/characterPortraits';
import { formatClipDisplayTitle } from '../utils/clipDisplayTitle';
import { ClipPortrait } from '../components/ClipPortrait';
import { formatEventLabel, selectionNames, withoutDuplicateTftStages } from '../utils/eventLabels';
import { useGameSessionPlayback } from '../utils/useGameSessionPlayback';
import { buildHighlightReel, selectionRanges, buildMatchTimeline, gameTimeAt, mapTftReplayEvents, matchEventTime, segmentAt, videoTimeAt, type MatchSegment } from '../utils/matchTimeline';
import type { ReplayMarker } from '../components/tftAugmentReplayEvents';
import { focusTftTimeline } from '../utils/tftFocusTimeline';

const TftAugmentReviewPanel = lazy(() => import('../components/TftAugmentTools').then(m => ({ default: m.TftAugmentReviewPanel })));

const tftReviewNavClass = 'inline-flex min-h-7 items-center gap-1 rounded px-1.5 text-[11px] font-medium text-[#C7CEDC] hover:bg-white/[0.08] hover:text-white focus-visible:outline focus-visible:outline-[#82DBF7]';

interface ClipDetailPageProps {
  tftFeaturesAvailable: boolean;
  clip: ClipRecord;
  sessionClips?: ClipRecord[];
  selectionExports: ReturnType<typeof useSelectionExports>;
  recentExports: ClipRecord[];
  trashRetentionDays?: number;
  mediaServerBaseUrl: string;
  onBack: () => void;
  onOpenClip: (clip: ClipRecord) => void;
  onOpenClipInNewTab?: (clip: ClipRecord) => void;
  onClipUpdated: (clip: ClipRecord) => void;
  onDeleteClip: (target: ClipRecord) => Promise<void>;
  onDeleteClipsBatch: (clipIds: string[]) => Promise<void>;
  onSetFavoriteBatch: (clipIds: string[], isFavorite: boolean) => Promise<void>;
  onNotify: (msg: string) => void;
}

export function ClipDetailPage({
  clip,
  tftFeaturesAvailable,
  sessionClips,
  selectionExports,
  recentExports,
  trashRetentionDays = 7,
  mediaServerBaseUrl,
  onBack,
  onOpenClip,
  onOpenClipInNewTab,
  onClipUpdated,
  onDeleteClip,
  onDeleteClipsBatch,
  onSetFavoriteBatch,
  onNotify,
}: ClipDetailPageProps) {
  const { t, language } = useI18n();
  const videoRef = useRef<HTMLVideoElement>(null);
  const playbackToolsRef = useRef<HTMLDivElement>(null);
  const timelineToolsRef = useRef<HTMLDivElement>(null);
  const playbackDetailsRef = useRef<HTMLDivElement>(null);
  const reviewPaneRef = useRef<HTMLDivElement>(null);
  const paneIds = useId();
  const [sideView, setSideView] = useState<'review' | 'export'>('review');
  const sideTabs = useRef<Partial<Record<'review' | 'export', HTMLButtonElement | null>>>({});
  const sideLinks = useRef<Partial<Record<'review' | 'export', HTMLButtonElement | null>>>({});
  const sideOffsets = useRef({ review: 0, export: 0 });
  const [sideRevealed, setSideRevealed] = useState(false);
  const [sideJump, requestSideJump] = useState(0);
  const pendingSideJump = useRef<'review' | 'export' | null>(null);
  const [trimToolsHeight, setTrimToolsHeight] = useState(0);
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
  const [timelineReview, setTimelineReview] = useState<{ clipId: string; markers: ReplayMarker[] } | null>(null);
  const reportTimelineMarkers = useCallback((clipId: string, markers: ReplayMarker[] | null) => {
    setTimelineReview(current => markers ? { clipId, markers } : current?.clipId === clipId ? null : current);
  }, []);
  const playbackSliceRef = useRef(0);

  const displayTitle = formatClipDisplayTitle(clip, language, t('library.victory'), t('library.defeat'));
  const [editingTitle, setEditingTitle] = useState(false);
  const [titleDraft, setTitleDraft] = useState(displayTitle);

  const recentButton = useRef<HTMLButtonElement>(null);
  const recentMenu = useRef<HTMLDivElement>(null);
  const [inlineRecent, setInlineRecent] = useState(false);
  const [recentPosition, setRecentPosition] = useState<React.CSSProperties | null>(null);
  const [deleteTarget, setDeleteTarget] = useState<{ clip: ClipRecord; members?: ClipRecord[] } | null>(null);
  const [deletingId, setDeletingId] = useState<string>();
  const [retryTick, setRetryTick] = useState(0);
  const session = useGameSessionPlayback(sessionClips, videoRef, mediaServerBaseUrl, retryTick);
  const mediaClip = session?.clip ?? clip;
  const isTftPlayback = clip.gameId === 'tft';
  const tftReviewLayout = tftFeaturesAvailable && isTftPlayback && !session;
  useLayoutEffect(() => {
    setSideView('review');
    setSideRevealed(false);
    pendingSideJump.current = null;
    sideOffsets.current = { review: 0, export: 0 };
    setInlineRecent(false);
    setRecentPosition(null);
    if (!tftReviewLayout) return;
    // Preserve a review's scroll through progress/results updates, but don't
    // inherit a different media item's or the standard player's offsets.
    if (playbackToolsRef.current) playbackToolsRef.current.scrollTop = 0;
    if (timelineToolsRef.current) timelineToolsRef.current.scrollTop = 0;
    if (playbackDetailsRef.current) playbackDetailsRef.current.scrollTop = 0;
    if (reviewPaneRef.current) reviewPaneRef.current.scrollTop = 0;
  }, [clip.id, tftReviewLayout]);
  useLayoutEffect(() => {
    const pane = reviewPaneRef.current;
    if (!tftReviewLayout || !pane) return;
    pane.scrollTop = sideOffsets.current[sideView];
    if (pendingSideJump.current === sideView) {
      pendingSideJump.current = null;
      sideTabs.current[sideView]?.focus({ preventScroll: true });
    }
  }, [sideView, sideJump, tftReviewLayout]);
  const selectSideView = (next: 'review' | 'export', fromTimeline = false) => {
    const pane = reviewPaneRef.current;
    if (!pane) return;
    if (next !== sideView) {
      sideOffsets.current[sideView] = pane.scrollTop;
      setRecentPosition(null);
      setSideView(next);
    }
    if (fromTimeline) {
      sideOffsets.current[next] = 0;
      pendingSideJump.current = next;
      setSideRevealed(true);
      // Jump only after the real panel is selected and has its new bounds,
      // even when the requested tab was already selected.
      requestSideJump(n => n + 1);
    }
  };
  activeClipIdRef.current = mediaClip.id;
  const favorited = sessionClips ? sessionClips.every(item => item.isFavorite) : clip.isFavorite;

  const toggleRecent = () => {
    const rect = recentButton.current?.getBoundingClientRect();
    if (!rect || recentPosition) {
      setRecentPosition(null);
      return;
    }
    const below = window.innerHeight - rect.bottom;
    const above = below < 230 && rect.top > below;
    setRecentPosition({
      left: rect.left, width: rect.width,
      ...(above ? { bottom: window.innerHeight - rect.top + 6 } : { top: rect.bottom + 6 }),
      maxHeight: Math.min(300, (above ? rect.top : below) - 16),
    });
  };

  useEffect(() => {
    if (!recentPosition || deleteTarget) return;
    const closeOutside = (event: Event) => {
      if (event.target instanceof Node &&
          (recentButton.current?.contains(event.target) || recentMenu.current?.contains(event.target))) return;
      setRecentPosition(null);
    };
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        setRecentPosition(null);
        recentButton.current?.focus();
      }
    };
    window.addEventListener('pointerdown', closeOutside);
    window.addEventListener('scroll', closeOutside, true);
    window.addEventListener('resize', closeOutside);
    window.addEventListener('keydown', onKey);
    return () => {
      window.removeEventListener('pointerdown', closeOutside);
      window.removeEventListener('scroll', closeOutside, true);
      window.removeEventListener('resize', closeOutside);
      window.removeEventListener('keydown', onKey);
    };
  }, [recentPosition, deleteTarget]);

  const sourceChapters = useMemo(() => clip.clipType === 'TrimmedExport' && !clip.metadata?.hasRebasedChapters
    ? []
    : clip.metadata?.chapters ?? [], [clip.clipType, clip.metadata]);
  const matchTimeline = useMemo(() => buildMatchTimeline(clip, sourceChapters, duration), [clip, sourceChapters, duration]);
  const reel = useMemo(() => matchTimeline && sourceChapters.length > 0 &&
    sourceChapters.every((chapter) => chapter.gameStartSeconds != null && chapter.gameEndSeconds != null)
    ? buildHighlightReel(matchTimeline, clip.events) : undefined, [matchTimeline, sourceChapters, clip.events]);
  const chapters = reel?.chapters ?? sourceChapters;
  const singleMatchTimeline = !tftReviewLayout && !trimEnabled && !showVideoTimeline ? matchTimeline ?? undefined : undefined;
  const visibleMatchTimeline = session?.timeline ?? singleMatchTimeline;
  const matchSegment = singleMatchTimeline?.segments.find(({ id }) => id === selectedSegmentId) ?? singleMatchTimeline?.segments[0];
  const activeSegment = matchSegment ?? reel?.playback;
  const timelineMarkers = timelineReview?.clipId === clip.id ? timelineReview.markers : null;
  const replaySlices = reel?.playback.slices;
  const tftQueueMode = clip.metadata?.tftQueueMode;
  const recordedTimelineOffset = useCallback((offset: number) => offset >= 0 && offset < duration &&
    (!replaySlices || replaySlices.some(part => offset >= part.videoStart && offset < part.videoEnd)), [duration, replaySlices]);
  const tftReplayEvents = useMemo(() => {
    if (!tftReviewLayout || trimEnabled) return undefined;
    const reviewed = timelineMarkers?.filter(event => recordedTimelineOffset(event.offsetSeconds)) ?? [];
    const map = (events: ReplayMarker[]) => replaySlices ? mapTftReplayEvents(replaySlices, events) :
      events.filter(event => recordedTimelineOffset(event.offsetSeconds)).map(event => ({ event, sourceOffset: event.offsetSeconds }));
    const mapped = focusTftTimeline([...map(clip.events), ...map(reviewed)].map(({ event, sourceOffset }) => ({
      event: { ...event, sourceOffsetSeconds: sourceOffset }, sourceOffset,
    })), tftQueueMode);
    return {
      events: mapped.map(({ event }) => event),
      sourceOffsets: new Map(mapped.map(({ event, sourceOffset }) => [event.id, sourceOffset])),
    };
  }, [tftReviewLayout, trimEnabled, replaySlices, clip.events, timelineMarkers, recordedTimelineOffset, tftQueueMode]);
  const sourceTimelineEvents = session?.events ?? (visibleMatchTimeline ? clip.events : reel?.events ?? clip.events);
  const timelineEvents = useMemo(() => tftReplayEvents?.events ?? (clip.gameId === 'tft'
    ? (tftReviewLayout ? focusTftTimeline(sourceTimelineEvents.map(event => ({event})), tftQueueMode).map(({event}) => event)
      : withoutDuplicateTftStages<ReplayMarker>(sourceTimelineEvents)) : sourceTimelineEvents),
  [clip.gameId, sourceTimelineEvents, tftReplayEvents, tftReviewLayout, tftQueueMode]);
  const activeSlice = activeSegment?.slices[playbackSliceRef.current] ?? activeSegment?.slices[0];
  const playerDuration = session?.playerDuration ?? activeSegment?.duration ?? duration;
  const playerTime = session?.playerTime ?? (activeSlice
    ? activeSlice.playbackStart + Math.max(0, Math.min(currentTime, activeSlice.videoEnd) - activeSlice.videoStart)
    : currentTime);

  const selectedChapter = matchSegment
    ? chapters.find((chapter) => chapter.id === matchSegment.id)
    : chapters.find((chapter) => playerTime >= chapter.startSeconds && playerTime < chapter.endSeconds)
      ?? (playerTime >= playerDuration - 0.001 ? chapters.at(-1) : undefined);
  const rangeStart = trimEnabled ? trimStart : matchSegment ? 0 : selectedChapter?.startSeconds ?? 0;
  const rangeEnd = trimEnabled ? trimEnd : matchSegment ? playerDuration : selectedChapter?.endSeconds ?? playerDuration;
  const exportDuration = session ? session.selection?.duration ?? 0 : rangeEnd - rangeStart;
  const ranges = session
    ? session.selection ? selectionRanges(session.selection, 0, exportDuration) : []
    : selectionRanges(activeSegment, rangeStart, rangeEnd);
  const canExport = ranges.length > 0 && (Boolean(session) ||
    (!clip.fileMissing && (trimEnabled || Boolean(matchSegment) || !chapters.length || Boolean(selectedChapter))));
  const isTrimming = session ? Boolean(session.trim) : trimEnabled;
  const matchIndex = session?.matches.findIndex(match => match.startUtc === session.clock) ?? -1;

  useLayoutEffect(() => {
    if (!tftReviewLayout || !isTrimming || !timelineToolsRef.current) return;
    const editor = timelineToolsRef.current;
    // Measure the full editor, not its scrollport, so wrapping at native
    // zoom or in another language reserves enough space for the handles.
    const measure = () => setTrimToolsHeight(Math.ceil(editor.getBoundingClientRect().height));
    if (playbackToolsRef.current) playbackToolsRef.current.scrollTop = 0;
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(editor);
    return () => observer.disconnect();
  }, [clip.id, isTrimming, tftReviewLayout]);

  const seekTo = (seconds: number) => {
    const video = videoRef.current;
    if (!video) return;
    video.currentTime = Math.min(duration, Math.max(0, seconds));
    setCurrentTime(video.currentTime);
  };

  const seekPlayer = (seconds: number) => {
    if (session) {
      session.seek(seconds);
      return;
    }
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

  const canScrub = (video: HTMLVideoElement | null): video is HTMLVideoElement =>
    !!video && !mediaClip.fileMissing && !video.error && video.readyState >= HTMLMediaElement.HAVE_METADATA;
  // Kept slices are half-open: the end of the last one can border cut-out
  // footage. Preview its last playable moment rather than a frame past it.
  const lastPlayableTime = Math.max(0, playerDuration - 0.001);
  const seekReplayScrubber = (seconds: number) => {
    if (canScrub(videoRef.current)) seekPlayer(Math.min(seconds, lastPlayableTime));
  };
  const beginReplayScrub = () => {
    const video = videoRef.current;
    if (!canScrub(video)) return null;
    const source = video.currentSrc;
    const wasPlaying = !video.paused && !video.ended;
    if (wasPlaying) video.pause();
    return (resume: boolean) => {
      if (!resume || !wasPlaying || videoRef.current !== video || video.currentSrc !== source ||
          activeClipIdRef.current !== mediaClip.id || video.error) return;
      void video.play().catch(() => {});
    };
  };

  const selectSegment = (segment: MatchSegment, gameTime: number, play: boolean) => {
    if (session) {
      session.selectSegment(segment, gameTime, play);
      return;
    }
    const video = videoRef.current;
    if (!video || clip.fileMissing) return;
    const index = segment.slices.findIndex((slice) => gameTime < slice.gameEnd);
    playbackSliceRef.current = index < 0 ? segment.slices.length - 1 : index;
    const slice = segment.slices[playbackSliceRef.current];
    setSelectedSegmentId(segment.id);
    seekTo(videoTimeAt(slice, gameTime));
    if (play) void video.play().catch(() => {});
  };

  const seekToVideoOffset = (seconds: number) => {
    if (singleMatchTimeline) {
      for (const segment of singleMatchTimeline.segments) {
        const slice = segment.slices.find((part) => part.videoStart <= seconds && seconds < part.videoEnd);
        if (slice) {
          selectSegment(segment, gameTimeAt(slice, seconds), false);
          return;
        }
      }
    }
    if (activeSegment) {
      const slices = activeSegment.slices;
      const inside = slices.findIndex((slice) => slice.videoStart <= seconds && seconds < slice.videoEnd);
      const index = inside >= 0 || !tftReviewLayout ? inside
        : slices.findIndex((slice) => seconds === slice.videoEnd);
      if (index >= 0) playbackSliceRef.current = index;
      else if (tftReviewLayout) return; // A physical offset outside the reviewed reel cannot be played here.
    }
    seekTo(seconds);
  };

  const seekVideoOffsetRef = useRef(seekToVideoOffset);
  seekVideoOffsetRef.current = seekToVideoOffset;

  useEffect(() => {
    if (!tftFeaturesAvailable || clip.gameId !== 'tft') return;
    return bridge.on<{ clipId: string; offsetSeconds: number }>('tft-augments:seek', (event) => {
      if (event?.clipId === clip.id && typeof event.offsetSeconds === 'number') {
        seekVideoOffsetRef.current(event.offsetSeconds);
      }
    });
  }, [clip.id, clip.gameId, tftFeaturesAvailable]);

  const togglePlayback = () => {
    if (session) {
      session.togglePlayback();
      return;
    }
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
    retrySeqRef.current += 1;
    const dur = Math.max(0.1, clip.durationSeconds);
    setDuration(dur);
    setTrimEnabled(false);
    setTrimStart(0);
    setTrimEnd(dur);
  }, [clip.id, clip.durationSeconds]);

  useEffect(() => {
    if (!editingTitle) setTitleDraft(displayTitle);
  }, [clip.id, displayTitle, editingTitle]);


  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      const target = e.target as HTMLElement | null;
      if (e.defaultPrevented || e.ctrlKey || e.altKey || e.metaKey || target?.closest('input, textarea, select, [role="tablist"], [role="slider"]')) return;
      const vid = videoRef.current;
      if (!vid) return;

      if (e.code === 'Space') {
        if (target?.closest('button, a, select, summary')) return;
        e.preventDefault();
        togglePlayback();
      } else if (e.code === 'ArrowLeft') {
        e.preventDefault();
        seekPlayer(playerTime - 5);
      } else if (e.code === 'ArrowRight') {
        e.preventDefault();
        seekPlayer(playerTime + 5);
      } else if (isTrimming) {
        const minDuration = Math.min(0.5, session?.timeline.duration ?? playerDuration);
        const start = session?.trim?.start ?? trimStart;
        const end = session?.trim?.end ?? trimEnd;
        const position = session?.matchTime ?? playerTime;
        if (e.key.toLowerCase() === 'i') {
          const nextStart = Math.max(0, Math.min(position, end - minDuration));
          if (session) session.changeTrim(nextStart, end);
          else setTrimStart(nextStart);
        } else if (e.key.toLowerCase() === 'o') {
          const nextEnd = Math.min(session?.timeline.duration ?? playerDuration, Math.max(position, start + minDuration));
          if (session) session.changeTrim(start, nextEnd);
          else setTrimEnd(nextEnd);
        }
      }
    };

    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  });

  const enterVideoTimeline = () => {
    if (matchSegment && reel) {
      playbackSliceRef.current = reel.playback.slices.findIndex((slice) =>
        slice.segmentId === matchSegment.id && slice.videoStart === activeSlice?.videoStart);
      if (playbackSliceRef.current < 0) playbackSliceRef.current = 0;
    }
  };

  const returnToMatch = () => {
    if (!matchTimeline) return;
    const segment = matchTimeline.segments.find(({ id }) => id === selectedChapter?.id)
      ?? matchTimeline.segments.find(({ id }) => id === selectedSegmentId) ?? matchTimeline.segments[0];
    selectSegment(segment, segment.gameStart, false);
  };

  const handleToggleTrim = () => {
    videoRef.current?.pause();
    if (session) {
      session.toggleTrim();
      return;
    }
    if (trimEnabled) {
      if (!tftReviewLayout && !showVideoTimeline && matchTimeline) returnToMatch();
    } else {
      enterVideoTimeline();
      setTrimStart(selectedChapter?.startSeconds ?? 0);
      setTrimEnd(selectedChapter?.endSeconds ?? reel?.playback.duration ?? duration);
    }
    setTrimEnabled(!trimEnabled);
  };

  const selectChapter = (chapter: typeof chapters[number]) => {
    videoRef.current?.pause();
    setTrimEnabled(true);
    setTrimStart(chapter.startSeconds);
    setTrimEnd(chapter.endSeconds);
    seekPlayer(chapter.startSeconds);
  };

  const handleSaveTitle = async () => {
    setEditingTitle(false);
    if (!titleDraft.trim() || titleDraft.trim() === displayTitle) return;
    const updated = await api.renameClip(clip.id, titleDraft.trim());
    onClipUpdated(updated);
  };

  const handleToggleFavorite = async () => {
    if (sessionClips) {
      await onSetFavoriteBatch(sessionClips.map(item => item.id), !favorited);
      return;
    }
    const next = !clip.isFavorite;
    await api.toggleFavorite(clip.id, next);
    onClipUpdated({ ...clip, isFavorite: next });
  };

  const handleCopyFile = async (id: string) => {
    try {
      await api.copyToClipboard(id);
      onNotify(t('clip.copiedToast'));
    } catch {
      onNotify(t('clip.copyFailed'));
    }
  };

  const exportSelection = async (copy: boolean, limit?: number) => {
    if (!canExport) return;
    if (!session && copy && !limit && ranges.length === 1 && ranges[0].startSeconds === 0 &&
        Math.abs(ranges[0].endSeconds - duration) < 0.000001) {
      await handleCopyFile(clip.id);
      return;
    }
    const label = limit ? t('clip.discordExportTitle', { mb: limit }) :
      t(copy ? 'clip.copySelection' : 'clip.saveSelection');
    onNotify(t('clip.background'));
    try {
      await selectionExports.enqueue(label, ranges[0].sourceClipId ?? clip.id, ranges, copy, limit,
        copy ? undefined : selectionNames(session ? { ...clip, events: session.events } : clip, language));
      onNotify(copy ? t('clip.copiedToast') : t('clip.done'));
    } catch (error) {
      onNotify(t('clip.exportFailed', { err: error instanceof Error ? error.message : String(error) }));
    }
  };

  const performDelete = async ({ clip: target, members }: NonNullable<typeof deleteTarget>) => {
    if (deletingId) return;
    setDeletingId(target.id);
    try {
      if (members) await onDeleteClipsBatch(members.map(item => item.id));
      else await onDeleteClip(target);
      setDeleteTarget(null);
    } catch {
      onNotify(t('clip.deleteFailed'));
    } finally {
      setDeletingId(undefined);
    }
  };

  const handleDelete = (target: ClipRecord, members?: ClipRecord[]) => {
    const request = { clip: target, members };
    if (members ? members.some(item => item.isFavorite) : target.isFavorite) setDeleteTarget(request);
    else void performDelete(request);
  };

  const refreshClipStatus = async (bumpRetry: boolean) => {
    const requestedId = mediaClip.id;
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

  const characterName = getCharacterDisplayName(clip.gameId, clip.metadata?.characterName, language);
  const videoSrc = session?.src ??
    `${mediaServerBaseUrl}/media/${clip.id}?v=${encodeURIComponent(clip.filePath)}_${Math.round(clip.fileSizeBytes)}_${retryTick}`;

  const clipFacts = [
    { label: t('clip.game'), value: <><GameIcon gameId={clip.gameId} size={13} /><span className="truncate">{clip.gameName}</span></>,
      standardClass: 'text-white font-semibold text-right inline-flex items-center justify-end gap-1.5 truncate', compactClass: 'inline-flex items-center gap-1.5 text-white font-semibold' },
    { label: t('clip.fileSize'), value: formatBytes(sessionClips?.reduce((total, item) => total + item.fileSizeBytes, 0) ?? clip.fileSizeBytes),
      standardClass: 'text-[#82DBF7] text-right font-mono-stats', compactClass: 'text-[#82DBF7] font-mono-stats' },
    { label: t('clip.duration'), value: formatDuration(session?.duration ?? duration),
      standardClass: 'text-white text-right font-mono-stats', compactClass: 'text-white font-mono-stats' },
    ...(clip.metadata?.encoderUsed ? [{ label: t('clip.encoder'), value: clip.metadata.encoderUsed,
      standardClass: 'text-[#A6B0F2] text-right font-mono-stats', compactClass: 'text-[#A6B0F2] font-mono-stats' }] : []),
    ...(characterName ? [{ label: t(clip.gameId === 'riot_lor' ? 'clip.deckChampions' : clip.gameId === 'darktide' ? 'clip.characterClass' : 'clip.character'), value: characterName,
      standardClass: 'text-right text-white', compactClass: 'text-white' }] : []),
    ...(clip.gameId === 'lol' && clip.metadata?.championName ? [{ label: t('clip.championKda'),
      value: `${clip.metadata.championName} (${clip.metadata.kills ?? 0}/${clip.metadata.deaths ?? 0}/${clip.metadata.assists ?? 0})`,
      standardClass: 'text-white text-right font-mono-stats', compactClass: 'text-white font-mono-stats' }] : []),
  ];
  const hasHighlights = !visibleMatchTimeline && chapters.length > 1;
  const chapterControls = (ch: typeof chapters[number], index: number) => {
    const title = `#${index + 1} ${formatEventLabel(ch.label, language, clip.gameId)}`;
    return <>
      <button type="button" disabled={mediaClip.fileMissing}
        onClick={() => seekPlayer(ch.startSeconds)}
        className="min-w-0 flex-1 cursor-pointer rounded text-left focus-visible:outline focus-visible:outline-[#82DBF7] disabled:cursor-default disabled:opacity-50"
        data-owl-tip={title} aria-label={title}>
        <p className="text-xs font-semibold text-white truncate hover:text-[#A6B0F2]">{title}</p>
        <p className="text-[10px] font-mono-stats text-[#9B9C9E]">
          {formatDuration(ch.startSeconds)} - {formatDuration(ch.endSeconds)}
        </p>
      </button>
      <button type="button" disabled={mediaClip.fileMissing} onClick={() => selectChapter(ch)}
        className="btn-press shrink-0 px-2 py-1 rounded bg-[#A6B0F2]/15 hover:bg-[#A6B0F2]/25 border border-[#A6B0F2]/30 text-[10px] font-semibold text-[#A6B0F2] cursor-pointer focus-visible:outline focus-visible:outline-[#82DBF7] disabled:cursor-default disabled:opacity-50">
        {t('clip.selectSegment')}
      </button>
    </>;
  };

  const recentContents = () => <>
    {!recentExports.length && <p className="text-xs text-[#9B9C9E]">{t('clip.emptyRecent')}</p>}
    {recentExports.map((item) => {
      const itemTitle = formatClipDisplayTitle(item, language, t('library.victory'), t('library.defeat'));
      return (
      <div key={item.id} className="flex items-center rounded-md bg-white/[0.04] pr-1">
        <button type="button" onClick={() => {
          setRecentPosition(null);
          setInlineRecent(false);
          (onOpenClipInNewTab ?? onOpenClip)(item);
        }} data-owl-tip={itemTitle} aria-label={t('clip.openNamed', { title: itemTitle })}
          disabled={deletingId === item.id}
          className="flex flex-1 min-w-0 items-center gap-1.5 rounded-md px-2 py-1.5 hover:bg-white/[0.08] text-left cursor-pointer">
          <span className="flex-1 min-w-0">
            <span className="block truncate text-xs text-white">{itemTitle}</span>
            <span className="block truncate text-[10px] text-[#82DBF7]">
              {new Date(item.createdAtUtc).toLocaleTimeString(language)} · {formatDuration(item.durationSeconds)} · {formatBytes(item.fileSizeBytes)}
            </span>
          </span>
        </button>
        <button type="button" onClick={() => void handleCopyFile(item.id)} disabled={deletingId === item.id}
          data-owl-tip={t('clip.copyNamed', { title: itemTitle })} aria-label={t('clip.copyNamed', { title: itemTitle })}
          className="btn-press shrink-0 rounded-md p-2 text-[#A6B0F2] hover:bg-[#A6B0F2]/15 cursor-pointer disabled:opacity-40">
          <Copy size={14} />
        </button>
        <button type="button" onClick={() => handleDelete(item)} disabled={!!deletingId}
          data-owl-tip={t('clip.delete')} aria-label={t('clip.deleteNamed', { title: itemTitle })}
          className="btn-press shrink-0 rounded-md p-2 text-rose-300 hover:bg-rose-500/15 cursor-pointer disabled:opacity-40">
          <Trash2 size={14} />
        </button>
      </div>
      );
    })}
  </>;
  const recentOpen = tftReviewLayout ? inlineRecent : !!recentPosition;
  const shortcutFooter = (
    <div data-testid="clip-shortcut-footer" className="flex min-w-0 flex-wrap items-center justify-between gap-x-3 gap-y-2">
      <div data-testid="clip-shortcut-hints" className={['flex min-w-0 flex-wrap items-center gap-x-4 gap-y-1 text-[11px] text-[#9B9C9E]', tftReviewLayout ? 'px-2' : ''].join(' ')}>
        <span><kbd className="font-mono-stats text-white">Space</kbd> {t('clip.shortcutPlayPause')}</span>
        <span><kbd className="font-mono-stats text-white">← / →</kbd> ±5s</span>
        {isTrimming && <span><kbd className="font-mono-stats text-white">I / O</kbd> {t('clip.shortcutTrim')}</span>}
      </div>
      {isTrimming && (
        <div data-testid="trim-discord-actions" className="ml-auto flex max-w-full flex-wrap justify-end gap-2">
          {([10, 25] as const).map(mb => (
            <button key={mb} type="button" aria-label={t('clip.discordLimit', { mb })}
              onClick={() => void exportSelection(false, mb)} disabled={!canExport}
              className={[
                'btn-press inline-flex min-h-7 items-center gap-1.5 whitespace-nowrap rounded-md border px-2.5 py-1 text-[11px] font-bold text-[#101321] focus-visible:outline-2 focus-visible:outline-offset-2 disabled:cursor-not-allowed disabled:opacity-40',
                mb === 10 ? 'border-[#9BE7F7] bg-[#82DBF7] hover:bg-[#A3E8FA] focus-visible:outline-[#82DBF7]'
                  : 'border-[#C3AAFF] bg-[#B39AF8] hover:bg-[#C6B4FB] focus-visible:outline-[#B39AF8]',
              ].join(' ')}>
              <Send size={13} aria-hidden="true" />
              Discord {mb} MB
            </button>
          ))}
        </div>
      )}
    </div>
  );

  return (
    <div className={`h-full flex flex-col ${tftReviewLayout ? 'overflow-clip' : 'overflow-hidden'}`}>
      {/* Top Bar */}
      <div className={`shrink-0 border-b border-white/[0.09] bg-[#0B0E17]/58 backdrop-blur-xl flex items-center justify-between ${tftReviewLayout
        ? 'gap-2 px-3 py-1.5 sm:px-4 max-sm:flex-wrap' : 'gap-4 px-6 py-3'}`}>
        <div className="flex items-center gap-3 min-w-0">
          <button
            onClick={onBack}
            className="btn-press flex items-center gap-1.5 px-2.5 py-1.5 rounded-md bg-white/[0.05] hover:bg-white/[0.09] border border-white/[0.08] text-xs font-semibold text-[#E8E8E8] cursor-pointer"
          >
            <ArrowLeft className="w-3.5 h-3.5" />
            {t('clip.back')}
          </button>

          {(clip.gameId === 'lol' || clip.gameId === 'riot_valorant' || clip.gameId === 'apex_legends' || clip.gameId === 'darktide') && (
            <ClipPortrait clip={clip} className="w-8 h-8 shrink-0" gameIconSize={21} />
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
              data-owl-tip={t('clip.renameTitle')} aria-label={t('clip.renameTitle')}
            >
              <span className="truncate">{displayTitle}</span>
              <Edit3 className="w-3.5 h-3.5 text-[#686B6E] shrink-0" />
            </button>
          )}
        </div>

        <div className={`flex items-center gap-2 shrink-0 ${tftReviewLayout ? 'max-sm:flex-wrap max-sm:shrink' : ''}`}>
          <button
            onClick={handleToggleFavorite}
            className={`btn-press flex items-center gap-1.5 px-2.5 py-1.5 rounded-md border text-xs font-semibold cursor-pointer ${
              favorited
                ? 'bg-[#FFD47D]/15 border-[#FFD47D]/45 text-[#FFD47D]'
                : 'bg-white/[0.04] border-white/[0.08] text-[#E8E8E8] hover:bg-white/[0.08]'
            }`}
          >
            <Star className={`w-3.5 h-3.5 ${favorited ? 'fill-current' : ''}`} />
            {favorited ? t('clip.favorited') : t('clip.favorite')}
          </button>

          <button
            onClick={() => api.openInExplorer(mediaClip.id)}
            className="btn-press flex items-center gap-1.5 px-2.5 py-1.5 rounded-md bg-white/[0.04] hover:bg-white/[0.08] border border-white/[0.08] text-xs font-semibold text-[#E8E8E8] cursor-pointer"
          >
            <FolderOpen className="w-3.5 h-3.5" />
            {t('clip.openFolder')}
          </button>

          <button
            onClick={() => handleDelete(clip, sessionClips)}
            disabled={!!deletingId}
            className="btn-press flex items-center gap-1.5 px-2.5 py-1.5 rounded-md bg-[#F03A38]/12 hover:bg-[#F03A38]/20 border border-[#F03A38]/30 text-xs font-semibold text-[#F03A38] cursor-pointer"
          >
            <Trash2 className="w-3.5 h-3.5" />
            {t('clip.delete')}
          </button>
        </div>
      </div>

      {/* Main Split Content */}
      <div data-testid="clip-playback-layout" data-layout={tftReviewLayout ? 'tft-review' : 'standard'}
        style={isTftPlayback ? { containerType: 'size' } : undefined}
        className={tftReviewLayout ? '@container/clip-body flex-1 min-h-0 overflow-clip' :
          `flex-1 min-h-0 flex overflow-hidden ${isTftPlayback ? '@container/clip-body' : ''}`}>
        <div data-testid={tftReviewLayout ? 'tft-review-dock' : undefined}
          data-trimming={tftReviewLayout && isTrimming ? 'true' : undefined}
          data-side-revealed={tftReviewLayout && sideRevealed ? 'true' : undefined}
          style={tftReviewLayout && isTrimming && trimToolsHeight > 0
            ? { '--tft-trim-tools-size': `${trimToolsHeight}px` } as CSSProperties : undefined}
          className={tftReviewLayout
          ? 'tft-review-dock grid h-full min-h-0 overflow-clip'
          : 'contents'}>
        {/* Left Player + Timeline */}
        <div data-testid={tftReviewLayout ? 'tft-review-playback-pane' : undefined} className={tftReviewLayout
          ? 'tft-review-playback-pane min-h-0 min-w-0 overflow-clip'
          : `flex-1 min-w-0 p-5 flex flex-col gap-3.5 overflow-y-auto ${isTftPlayback ? 'tft-plain-playback-pane' : ''}`}>
          {/* Size the 16:9 player against the actual body, not the app's title/tool bars.
              Leave room for the event markers and keep enough headroom on tall screens. */}
           <div className={tftReviewLayout ? 'tft-review-playback-content mx-auto min-w-0' : 'contents'}
            >
          <div className={tftReviewLayout ? 'tft-review-media-slot' : 'contents'}>
          <VideoPlayer
             pinToPlaybackPane={isTftPlayback && !tftReviewLayout}
            reviewLayout={tftReviewLayout ? 'expanded' : undefined}
            src={videoSrc}
            microphoneSrc={(mediaClip.metadata?.audioTrackCount ?? 0) >= 2
              ? videoSrc.replace('/media/', '/microphone/') : undefined}
            videoRef={videoRef}
            duration={playerDuration}
            currentTime={playerTime}
            fileMissing={mediaClip.fileMissing}
            filePath={mediaClip.filePath}
            onLoadedMetadata={session?.onLoadedMetadata ?? ((d) => {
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
            })}
            onTimeUpdate={session?.updateTime ?? handlePlaybackTime}
            trackPlaybackBounds={Boolean(session || activeSegment)}
            onTogglePlayback={togglePlayback}
            onSeek={seekPlayer}
            onRetryLoad={() => void handleRetryLoad()}
            onMediaError={() => void handleMediaErrorVerify()}
            onRemoveMissing={() => handleDelete(mediaClip)}
          />
          </div>

           <div ref={playbackToolsRef} data-testid={tftReviewLayout ? 'tft-review-player-tools' : undefined}
             role={tftReviewLayout && isTrimming ? 'region' : undefined}
             tabIndex={tftReviewLayout && isTrimming ? 0 : undefined}
             aria-label={tftReviewLayout && isTrimming ? t('clip.trimBtn') : undefined}
             className={tftReviewLayout ? 'tft-review-player-tools min-h-0 overscroll-contain' : 'contents'}>
           <div ref={timelineToolsRef} className={tftReviewLayout ? 'tft-review-timeline-tools min-h-0 min-w-0' : 'contents'}>
           <div className={isTftPlayback && isTrimming ? 'isolate' : 'contents'}>
          <EventTimeline
            compact={tftReviewLayout}
            showChapterShortcuts={!tftReviewLayout}
            seekDisabled={mediaClip.fileMissing}
            compactActions={tftReviewLayout && (
              <nav aria-label={t('tftAugment.title')} className="flex flex-wrap items-center gap-1">
                <button type="button" ref={el => { sideLinks.current.export = el; }}
                  aria-controls={`${paneIds}-panel-export`} onClick={() => selectSideView('export', true)} className={tftReviewNavClass}>
                  {t('clip.tftMoreTools')}
                </button>
              </nav>
            )}
            gameId={clip.gameId}
            duration={playerDuration}
            currentTime={playerTime}
            trimStart={session ? session.trim?.start ?? 0 : trimStart}
            trimEnd={session ? session.trim?.end ?? session.timeline.duration : trimEnd}
            trimEnabled={isTrimming}
            events={timelineEvents}
            chapters={session ? undefined : chapters}
            matchTimeline={visibleMatchTimeline}
            hasMatchTimeline={!tftReviewLayout && !session && Boolean(matchTimeline)}
            matchTime={session?.matchTime ?? (activeSlice ? gameTimeAt(activeSlice, currentTime)
              : tftReviewLayout && matchTimeline?.sourceSlices.length === 1
                ? gameTimeAt(matchTimeline.sourceSlices[0], currentTime) : undefined)}
            activeSegment={session?.activeSegment ?? matchSegment}
            timelineLabel={session ? (matchIndex < 0 ? t('session.gameTime') : t('session.matchTime', { n: matchIndex + 1 })) : undefined}
            timelineControls={session && session.matches.length > 0 && (
              <select className="rounded border border-white/15 bg-[#151924] px-2 py-1 text-[#E8E8E8]"
                aria-label={t('clip.matchTimeline')}
                value={session.clock}
                onChange={event => session.resetClock(event.currentTarget.value)}>
                <option value="session">{t('session.gameTime')}</option>
                {session.matches.map((match, index) => (
                  <option key={match.startUtc} value={match.startUtc}>{t('session.matchTime', { n: index + 1 })}</option>
                ))}
              </select>
            )}
            onSelectSegment={selectSegment}
            onSwitchTimeline={() => {
              videoRef.current?.pause();
              if (showVideoTimeline) returnToMatch();
              else enterVideoTimeline();
              setShowVideoTimeline(!showVideoTimeline);
            }}
            onSelectChapter={selectChapter}
            onSeek={seekPlayer}
            compactScrub={tftReviewLayout ? {
              identity: `${mediaClip.id}:${retryTick}`, seek: seekReplayScrubber, begin: beginReplayScrub,
            } : undefined}
            onSelectCompactEvent={tftReviewLayout ? event => {
              if (mediaClip.fileMissing) return;
              if (!tftReplayEvents) seekPlayer(event.offsetSeconds);
              else {
                const offset = tftReplayEvents.sourceOffsets.get(event.id);
                if (offset != null) seekToVideoOffset(offset);
              }
            } : undefined}
            onTrimChange={session?.changeTrim ?? ((s, e) => {
              setTrimStart(s);
              setTrimEnd(e);
            })}
            onToggleTrim={handleToggleTrim}
            onSaveTrim={session || canExport ? () => void exportSelection(false) : undefined}
            saveTrimDisabled={!canExport}
          />
          </div>

          {!tftReviewLayout && shortcutFooter}
          </div>
          {tftReviewLayout && <div ref={playbackDetailsRef} data-testid="tft-review-playback-details"
            className="tft-review-playback-details min-h-0 min-w-0">
            <section aria-labelledby={`${paneIds}-info`} data-testid="tft-playback-clip-info" className="tft-playback-clip-info">
              <h4 id={`${paneIds}-info`}>{t('clip.infoSection')}</h4>
              <dl>
                {clipFacts.map(({ label, value, compactClass }) => <div key={label}>
                  <dt>{label}</dt>
                  <dd className={compactClass}>{value}</dd>
                </div>)}
              </dl>
            </section>
            {hasHighlights && <details key={clip.id} data-testid="tft-highlight-chapters" className="tft-playback-chapters">
              <summary>
                <ChevronDown size={14} aria-hidden="true" />
                <span>{t('clip.chapters')}</span>
                <span className="tft-highlight-count">{chapters.length}</span>
              </summary>
              <ol>
                {chapters.map((ch, index) => (
                  <li key={ch.id} data-testid="tft-highlight-chapter">
                    {chapterControls(ch, index)}
                  </li>
                ))}
              </ol>
            </details>}
            {isTrimming && shortcutFooter}
          </div>}
        </div>
        </div>
         </div>

        <div ref={reviewPaneRef} data-testid={tftReviewLayout ? 'tft-review-sidebar' : undefined} className={tftReviewLayout
           ? 'tft-review-sidebar min-h-0 min-w-0 overflow-x-hidden overflow-y-auto overscroll-contain'
          : 'contents'}>
        {tftReviewLayout && <>
          <div className="review-side-top">
          <div className="review-side-nav" role="tablist" aria-label={t('clip.sideTools')}>
            {(['review', 'export'] as const).map((view, index, views) => {
              const Icon = view === 'review' ? PanelsTopLeft : Upload;
              const selected = sideView === view;
              return <button key={view} type="button" role="tab" id={`${paneIds}-tab-${view}`}
                ref={el => { sideTabs.current[view] = el; }}
                aria-controls={`${paneIds}-panel-${view}`} aria-selected={selected} tabIndex={selected ? 0 : -1}
                onClick={() => selectSideView(view)} onKeyDown={event => {
                  let next: typeof view;
                  if (event.key === 'Home') next = 'review';
                  else if (event.key === 'End') next = 'export';
                  else if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') next = views[1 - index];
                  else return;
                  event.preventDefault();
                  selectSideView(next);
                  sideTabs.current[next]?.focus({ preventScroll: true });
                }}>
                <Icon size={15} aria-hidden="true" />{t(view === 'review' ? 'clip.reviewTab' : 'clip.tftMoreTools')}
                {view === 'export' && selectionExports.jobs.length > 0 && <span className="review-job-count">{selectionExports.jobs.length}</span>}
              </button>;
            })}
          </div>
          {sideRevealed && <button type="button" className="review-side-retract"
            aria-label={t('clip.tftRetractInspector')} data-owl-tip={t('clip.tftRetractInspector')}
            onClick={() => {
              setSideRevealed(false);
              (sideLinks.current[sideView] ?? sideTabs.current[sideView])?.focus({ preventScroll: true });
            }}>
            <ChevronUp size={15} aria-hidden="true" />
          </button>}
          </div>
          <section id={`${paneIds}-panel-review`} role="tabpanel" aria-labelledby={`${paneIds}-tab-review`}
            hidden={sideView !== 'review'} tabIndex={0} data-testid="tft-review-workspace" className="review-side-page min-w-0">
            <Suspense fallback={<p role="status" className="text-xs text-[#9B9C9E]">{t('clip.tftLoadingReview')}</p>}>
              <TftAugmentReviewPanel
                clipId={clip.id}
                mediaServerBaseUrl={mediaServerBaseUrl}
                canSeek={!clip.fileMissing}
                onSeek={seekToVideoOffset}
                recordedTimelineOffset={recordedTimelineOffset}
                onTimelineMarkers={reportTimelineMarkers}
                finalBoard={clip.metadata?.tftFinalBoard}
                shopInputs={clip.metadata?.tftShopActionHints}
                recordedEvents={clip.events}
                queueMode={tftQueueMode}
                spacious
              />
            </Suspense>
          </section>
        </>}

        {/* Only an installed TFT Helper uses the two-page dock. */}
        <aside tabIndex={tftReviewLayout ? 0 : undefined}
          id={tftReviewLayout ? `${paneIds}-panel-export` : undefined} role={tftReviewLayout ? 'tabpanel' : undefined}
          aria-labelledby={tftReviewLayout ? `${paneIds}-tab-export` : undefined}
          hidden={tftReviewLayout && sideView !== 'export'} data-testid="clip-inspector"
          className={tftReviewLayout
            ? 'review-side-page review-export-page min-w-0'
            : `w-[316px] shrink-0 border-l border-white/[0.09] bg-[#0B0E17]/58 backdrop-blur-xl p-4 overflow-y-auto space-y-5 ${isTftPlayback ? 'tft-plain-playback-inspector' : ''}`}>
          {/* Export */}
          <div className={tftReviewLayout ? 'review-side-card review-export-actions' : 'space-y-2'}>
            <div className="flex items-center justify-between text-xs font-semibold">
              <h4 className="text-[#CDCECF]">{t('clip.exportSection')}</h4>
              <span className="font-mono-stats text-[#82DBF7]">{formatDuration(exportDuration)}</span>
            </div>
            {session && (session.previewSelection || session.playAll) && (
              <button type="button" onClick={session.previewSelection ?? session.playAll}
                className="btn-press dpm-glass w-full flex items-center justify-center gap-2 py-2 rounded-md text-xs font-semibold hover:bg-white/[0.08]">
                <Play className="w-3.5 h-3.5" />
                {t(session.previewSelection ? 'session.previewSelection' : 'session.playAll')}
              </button>
            )}
            {tftReviewLayout ? <div className="review-file-actions">
              <button type="button" onClick={() => void exportSelection(false)} disabled={!canExport}
                className="btn-press dpm-gold-cta">
                <Upload size={15} aria-hidden="true" />{t('clip.saveSelection')}
              </button>
              <button type="button" onClick={() => void exportSelection(true)} disabled={!canExport}
                className="btn-press dpm-glass">
                <Copy size={15} aria-hidden="true" />{t('clip.copySelection')}
              </button>
            </div> : <button
              onClick={() => void exportSelection(true)}
              disabled={!canExport}
              className="btn-press dpm-gold-cta w-full flex items-center justify-center gap-2 py-2 px-3 rounded-md text-xs font-bold cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
            >
              <Copy className="w-3.5 h-3.5" />
              {t('clip.copySelection')}
            </button>}
            <div className={tftReviewLayout ? 'review-discord-row' : 'grid grid-cols-2 gap-1.5'}>
              {tftReviewLayout && <span className="review-discord-label"><Send size={14} aria-hidden="true" />Discord</span>}
              {[10, 25].map((mb) => (
                <button key={mb} onClick={() => void exportSelection(false, mb)} disabled={!canExport}
                  className="btn-press dpm-glass flex items-center justify-center gap-1 py-2 px-1 rounded-md hover:bg-white/[0.08] text-xs font-semibold text-white cursor-pointer disabled:opacity-40">
                  {!tftReviewLayout && <Send className="w-3.5 h-3.5 text-[#82DBF7] shrink-0" />}
                  {tftReviewLayout ? <><span aria-hidden="true">{mb} MB</span><span className="sr-only">{t('clip.discordLimit', { mb })}</span></> : t('clip.discordLimit', { mb })}
                </button>
              ))}
            </div>
            {!tftReviewLayout && <button disabled={!canExport} onClick={() => void exportSelection(false)}
              className="btn-press w-full flex items-center justify-center gap-2 py-2 rounded-md border border-emerald-400/40 bg-emerald-400/10 text-xs text-emerald-200 hover:bg-emerald-400/20 cursor-pointer disabled:opacity-40">
              <Scissors className="w-3.5 h-3.5" />
              {t('clip.saveSelection')}
            </button>}
            {selectionExports.jobs.map((job) => (
              <div key={job.id} className="flex gap-2 justify-between text-[11px] text-[#82DBF7]" role="status">
                <span className="truncate">{job.label}</span>
                <span className="shrink-0">{job.percent == null ? t('clip.queued') : job.percent + '%'}</span>
              </div>
            ))}
            <button ref={recentButton} onClick={tftReviewLayout ? () => setInlineRecent(v => !v) : toggleRecent} aria-expanded={recentOpen}
              aria-controls={recentOpen ? 'recent-exports' : undefined}
              className="flex items-center gap-2 w-full py-1 text-xs font-semibold text-[#CDCECF] hover:text-white cursor-pointer">
              <ChevronDown size={14} className={recentOpen ? 'rotate-180' : ''} />
              {t('clip.recent')}
              <span className="ml-auto text-[#A6B0F2]">{recentExports.length}</span>
            </button>
            {tftReviewLayout && inlineRecent && <div id="recent-exports" role="region" aria-label={t('clip.recent')} className="space-y-1">
              {recentContents()}
            </div>}
            {!tftReviewLayout && recentPosition && createPortal(
              <div id="recent-exports" ref={recentMenu} style={recentPosition}
                role="region" aria-label={t('clip.recent')}
                className="fixed z-[9000] space-y-1 overflow-y-auto overscroll-contain rounded-lg border border-white/15 bg-[#101420] p-1.5 shadow-2xl">
                {recentContents()}
              </div>,
              document.body
            )}
          </div>

          {/* Standard playback keeps metadata here and chapter navigation under the timeline. */}
          {!tftReviewLayout && <>
            <div className="border-t border-white/[0.08] pt-4 space-y-2">
              <h4 className="text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">{t('clip.infoSection')}</h4>
              <div className="dpm-glass rounded-md p-3 grid grid-cols-2 gap-y-1.5 text-xs">
                {clipFacts.map(({ label, value, standardClass }) => <Fragment key={label}>
                  <span className="text-[#9B9C9E]">{label}</span>
                  <span className={standardClass}>{value}</span>
                </Fragment>)}
              </div>
            </div>
          </>}

          {/* TFT has its own horizontal event lane; avoid a duplicate global list. */}
          {!tftReviewLayout && <div className="border-t border-white/[0.08] pt-4 space-y-2">
            <div className="flex items-center justify-between">
              <h4 className="text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">{t('clip.timelineEvents')}</h4>
              <span className="text-[11px] font-mono-stats text-[#9B9C9E]">{timelineEvents.length}</span>
            </div>

            {timelineEvents.length === 0 ? (
              <p className="text-xs text-[#686B6E] py-2">{t('clip.noEvents')}</p>
            ) : (
              <div className="space-y-1.5">
                {timelineEvents.map((ev) => {
                  const gameTime = visibleMatchTimeline ? matchEventTime(visibleMatchTimeline, ev) : undefined;
                  const segment = visibleMatchTimeline && gameTime != null ? segmentAt(visibleMatchTimeline, gameTime) : undefined;
                  if (visibleMatchTimeline && !segment) return null;
                  const visual = getEventVisual(ev.eventType, ev.label, clip.gameId);
                  return (
                    <button
                      key={ev.id}
                      onClick={() => {
                        if (segment && gameTime != null) selectSegment(segment, gameTime, false);
                        else seekPlayer(ev.offsetSeconds);
                      }}
                      className="btn-press dpm-glass w-full flex items-center justify-between gap-2 px-2.5 py-2 rounded-md hover:bg-white/[0.07] text-left cursor-pointer"
                    >
                      <span className={`inline-flex items-center gap-1.5 text-xs font-medium min-w-0 ${visual.textClass}`}>
                        <EventIcon eventType={ev.eventType} label={ev.label} size={13} gameId={clip.gameId} />
                        <span className="text-white truncate">{formatEventLabel(ev.label, language, clip.gameId)}</span>
                      </span>
                      <span className="text-[11px] font-mono-stats text-[#82DBF7]">
                        {formatDuration(gameTime ?? ev.offsetSeconds)}
                      </span>
                    </button>
                  );
                })}
              </div>
            )}
          </div>}
        </aside>
        </div>
        </div>
      </div>


      <FavoriteDeleteConfirmModal
        open={!!deleteTarget}
        busy={!!deletingId}
        title={t('library.favDeleteTitle')}
        message={deleteTarget?.members
          ? t(trashRetentionDays === 0 ? 'library.favDeleteBatchPerm' : 'library.favDeleteBatch', {
            total: deleteTarget.members.length,
            favCount: deleteTarget.members.filter(item => item.isFavorite).length,
          })
          : t(trashRetentionDays === 0 ? 'library.favDeleteSinglePerm' : 'library.favDeleteSingle', {
            title: deleteTarget?.clip
              ? formatClipDisplayTitle(deleteTarget.clip, language, t('library.victory'), t('library.defeat'))
              : '',
          })}
        confirmLabel={t('library.favDeleteConfirm')}
        cancelLabel={t('library.cancel')}
        onCancel={() => setDeleteTarget(null)}
        onConfirm={() => { if (deleteTarget) void performDelete(deleteTarget); }}
      />
    </div>
  );
}
