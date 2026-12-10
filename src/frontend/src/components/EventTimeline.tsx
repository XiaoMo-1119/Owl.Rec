import { useCallback, useEffect, useId, useMemo, useRef, useState } from 'react';
import { Check, ChevronDown, Scissors } from 'lucide-react';
import { formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import type { HighlightChapter } from '../types/models';
import { formatEventLabel } from '../utils/eventLabels';
import { matchEventTime, segmentAt, type MatchSegment, type MatchTimeline } from '../utils/matchTimeline';
import type { ReplayMarker } from './tftAugmentReplayEvents';
import { EventIcon, getEventVisual } from './EventIcon';
import { layoutLeagueMultikills, leagueMultikillCount, leagueMultikillName } from '../utils/leagueMultikill';
import { TftDirectEventRail } from './TftDirectEventRail';
import { activeTftEventIndex, layoutTftEvents } from './tftDirectEventLayout';
import { TftReplayScrubber, type TftReplayScrubControl } from './TftReplayScrubber';

interface EventTimelineProps {
  compact?: boolean;
  showChapterShortcuts?: boolean;
  seekDisabled?: boolean;
  compactActions?: React.ReactNode;
  gameId?: string;
  duration: number;
  currentTime: number;
  trimStart: number;
  trimEnd: number;
  trimEnabled: boolean;
  events: ReplayMarker[];
  chapters?: HighlightChapter[];
  matchTimeline?: MatchTimeline;
  hasMatchTimeline?: boolean;
  matchTime?: number;
  activeSegment?: MatchSegment;
  timelineLabel?: string;
  timelineControls?: React.ReactNode;
  onSwitchTimeline?: () => void;
  onSelectChapter: (chapter: HighlightChapter) => void;
  onSelectSegment: (segment: MatchSegment, gameTime: number, play: boolean) => void;
  onSeek: (videoTime: number) => void;
  onSelectCompactEvent?: (event: ReplayMarker) => void;
  compactScrub?: TftReplayScrubControl;
  onTrimChange: (startVideoSec: number, endVideoSec: number) => void;
  onToggleTrim?: () => void;
  onSaveTrim?: () => void;
  saveTrimDisabled?: boolean;
}

function formatRulerTick(seconds: number): string {
  const s = Math.round(seconds);
  if (s === 0) return '0m';
  if (s % 60 === 0) return `${s / 60}m`;
  const mins = Math.floor(s / 60);
  const rem = s % 60;
  return `${String(mins).padStart(2, '0')}:${String(rem).padStart(2, '0')}`;
}

export function EventTimeline({
  compact = false,
  showChapterShortcuts = true,
  seekDisabled = false,
  compactActions,
  gameId,
  duration,
  currentTime,
  trimStart,
  trimEnd,
  trimEnabled,
  events,
  chapters = [],
  matchTimeline,
  hasMatchTimeline,
  matchTime,
  activeSegment,
  timelineLabel,
  timelineControls,
  onSwitchTimeline,
  onSelectChapter,
  onSelectSegment,
  onSeek,
  onSelectCompactEvent,
  compactScrub,
  onTrimChange,
  onToggleTrim,
  onSaveTrim,
  saveTrimDisabled = false,
}: EventTimelineProps) {
  const { t, language } = useI18n();
  const trackRef = useRef<HTMLDivElement>(null);
  const [trackWidth, setTrackWidth] = useState(0);
  const [selectedCompactEvent, setSelectedCompactEvent] = useState<{ identity?: string; id: string } | null>(null);
  const [hoveredEvent, setHoveredEvent] = useState<ReplayMarker | null>(null);
  const [instantTooltip, setInstantTooltip] = useState(false);
  const [isScrubbing, setIsScrubbing] = useState(false);
  const [detailsOpen, setDetailsOpen] = useState(false);
  const detailsId = useId();
  const closeTimerRef = useRef<number | null>(null);
  const scrubCleanupRef = useRef<(() => void) | null>(null);
  const trimDragCleanupRef = useRef<(() => void) | null>(null);

  useEffect(() => {
    return () => {
      scrubCleanupRef.current?.();
      trimDragCleanupRef.current?.();
      if (closeTimerRef.current) window.clearTimeout(closeTimerRef.current);
    };
  }, [compact, trimEnabled]);

  useEffect(() => {
    const track = trackRef.current;
    if (!track) return;
    const observer = new ResizeObserver(([entry]) => setTrackWidth(entry.contentRect.width));
    observer.observe(track);
    return () => observer.disconnect();
  }, [compact, trimEnabled]);

  const timelineTotal = matchTimeline?.duration ?? Math.max(0.1, duration);
  const hasMultikillLane = gameId === 'lol' && events.some(event => event.eventType === 'Multikill');
  const toPercent = (seconds: number) => Math.min(100, Math.max(0, (seconds / timelineTotal) * 100));
  const eventPosition = useCallback((event: ReplayMarker) =>
    matchTimeline ? matchEventTime(matchTimeline, event) : event.offsetSeconds, [matchTimeline]);
  const markers = useMemo(() => {
    const positioned = events.flatMap(event => {
      const time = eventPosition(event);
      return time == null ? [] : [{ event, time }];
    });
    if (!hasMultikillLane || trackWidth <= 0) return positioned;

    const minSpacingSeconds = 16 * timelineTotal / trackWidth;
    const multikills = positioned.filter(({ event }) => event.eventType === 'Multikill');
    const groups: typeof positioned = [];
    for (const marker of multikills.sort((a, b) => a.time - b.time)) {
      const previous = groups.at(-1);
      if (!previous || marker.time - previous.time >= minSpacingSeconds) groups.push(marker);
      else if (leagueMultikillCount(marker.event.label) >= leagueMultikillCount(previous.event.label))
        groups[groups.length - 1] = marker;
    }
    return [...positioned.filter(({ event }) => event.eventType !== 'Multikill'), ...groups];
  }, [events, eventPosition, hasMultikillLane, timelineTotal, trackWidth]);

  const leagueLane = useMemo(() => layoutLeagueMultikills(
    hasMultikillLane && trackWidth > 0 ? markers.flatMap(({ event, time }) => event.eventType === 'Multikill'
      ? [{ id: event.id, x: trackWidth * Math.max(0, Math.min(1, time / timelineTotal)), label: leagueMultikillName(event.label, language) }]
      : []) : [],
    trackWidth,
  ), [hasMultikillLane, language, markers, timelineTotal, trackWidth]);

  const compactMarkers = useMemo(() => compact && !trimEnabled
    ? markers.filter(({ time }) => Number.isFinite(time) && time >= 0 && time <= timelineTotal)
      .sort((a, b) => a.time - b.time)
    : [], [compact, trimEnabled, markers, timelineTotal]);
  const compactSlots = useMemo(() => layoutTftEvents(compactMarkers.map(({ time }) => time), trackWidth, timelineTotal),
    [compactMarkers, trackWidth, timelineTotal]);
  const seekTimeline = (seconds: number) => {
    if (!matchTimeline) {
      onSeek(seconds);
      return;
    }
    const segment = segmentAt(matchTimeline, seconds);
    if (segment) onSelectSegment(segment, seconds, false);
  };

  const clientXToTimelineTime = (clientX: number): number => {
    const el = trackRef.current;
    if (!el) return 0;
    const rect = el.getBoundingClientRect();
    const ratio = Math.min(1, Math.max(0, (clientX - rect.left - el.clientLeft) / Math.max(1, el.clientWidth)));
    return ratio * timelineTotal;
  };

  const startDragHandle = (which: 'start' | 'end') => (e: React.MouseEvent) => {
    e.stopPropagation();
    if (e.button !== 0) return;
    e.preventDefault();
    trimDragCleanupRef.current?.();
    const handleRect = e.currentTarget.getBoundingClientRect();
    const grabOffset = e.clientX - (handleRect.left + handleRect.width / 2);
    const minLength = Math.min(0.5, timelineTotal);
    const moveHandle = (clientX: number) => {
      const vSec = clientXToTimelineTime(clientX - grabOffset);
      if (which === 'start') {
        onTrimChange(Math.max(0, Math.min(vSec, trimEnd - minLength)), trimEnd);
      } else {
        onTrimChange(trimStart, Math.min(timelineTotal, Math.max(vSec, trimStart + minLength)));
      }
    };
    const onMove = (ev: MouseEvent) => {
      if ((ev.buttons & 1) === 0) cleanup();
      else moveHandle(ev.clientX);
    };
    const cleanup = () => {
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
      window.removeEventListener('blur', cleanup);
      trimDragCleanupRef.current = null;
    };
    const onUp = (ev: MouseEvent) => {
      moveHandle(ev.clientX);
      cleanup();
    };
    trimDragCleanupRef.current = cleanup;
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
    window.addEventListener('blur', cleanup);
  };

  const startScrubPlayhead = (e: React.MouseEvent) => {
    if (e.button !== 0) return;
    e.preventDefault();
    e.stopPropagation();

    scrubCleanupRef.current?.();

    const seekAtClientX = (clientX: number) => seekTimeline(clientXToTimelineTime(clientX));

    seekAtClientX(e.clientX);
    setIsScrubbing(true);

    const prevCursor = document.body.style.cursor;
    const prevSelect = document.body.style.userSelect;
    document.body.style.cursor = 'ew-resize';
    document.body.style.userSelect = 'none';

    let rafId: number | null = null;
    let latestX = e.clientX;

    const onMove = (ev: MouseEvent) => {
      if ((ev.buttons & 1) === 0) {
        cleanup();
        return;
      }
      latestX = ev.clientX;
      if (rafId === null) {
        rafId = window.requestAnimationFrame(() => {
          rafId = null;
          seekAtClientX(latestX);
        });
      }
    };

    const cleanup = () => {
      if (rafId !== null) {
        window.cancelAnimationFrame(rafId);
        rafId = null;
      }
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
      window.removeEventListener('blur', cleanup);
      document.body.style.cursor = prevCursor;
      document.body.style.userSelect = prevSelect;
      setIsScrubbing(false);
      scrubCleanupRef.current = null;
    };

    const onUp = (ev: MouseEvent) => {
      seekAtClientX(ev.clientX);
      cleanup();
    };

    scrubCleanupRef.current = cleanup;
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
    window.addEventListener('blur', cleanup);
  };

  const handleMarkerEnter = (ev: ReplayMarker) => {
    if (closeTimerRef.current) {
      window.clearTimeout(closeTimerRef.current);
      closeTimerRef.current = null;
    }
    if (hoveredEvent) setInstantTooltip(true);
    setHoveredEvent(ev);
  };

  const handleMarkerLeave = () => {
    closeTimerRef.current = window.setTimeout(() => {
      setHoveredEvent(null);
      setInstantTooltip(false);
    }, 90);
  };

  const { majorStep, minorStep } = useMemo(() => {
    if (timelineTotal <= 150) return { majorStep: 10, minorStep: 2 };
    if (timelineTotal <= 420) return { majorStep: 30, minorStep: 10 };
    if (timelineTotal <= 1200) return { majorStep: 120, minorStep: 30 };
    if (timelineTotal <= 2700) return { majorStep: 180, minorStep: 60 };
    return { majorStep: 300, minorStep: 60 };
  }, [timelineTotal]);

  const ticks = useMemo(() => {
    const result: { sec: number; isMajor: boolean }[] = [];
    for (let s = 0; s <= timelineTotal; s += minorStep) {
      const isMajor = s % majorStep === 0;
      result.push({ sec: s, isMajor });
    }
    return result;
  }, [timelineTotal, majorStep, minorStep]);

  const trimStartPct = toPercent(trimStart);
  const trimEndPct = toPercent(trimEnd);

  const tooltipPlacementStyle = (() => {
    if (!hoveredEvent) return undefined;
    const time = eventPosition(hoveredEvent);
    if (time == null) return undefined;
    const pct = toPercent(time);
    if (pct < 30) return { left: '0px' };
    if (pct > 70) return { right: '0px' };
    return { left: `${pct}%`, transform: 'translateX(-50%)' };
  })();

  if (compact && !trimEnabled) {
    const hasSegments = showChapterShortcuts && chapters.length > 1;
    const control = 'inline-flex min-h-7 shrink-0 items-center gap-1 rounded px-1.5 text-[11px] text-[#CBD3E2] hover:bg-white/[0.08] hover:text-white focus-visible:outline focus-visible:outline-[#82DBF7] cursor-pointer';
    const preferredIndex = selectedCompactEvent && selectedCompactEvent.identity === compactScrub?.identity
      ? compactMarkers.findIndex(({ event }) => event.id === selectedCompactEvent.id) : -1;
    const eventIndex = seekDisabled ? -1 : activeTftEventIndex(compactMarkers.map(({ time }) => time), currentTime, preferredIndex);
    const activeEventId = compactMarkers[eventIndex]?.event.id;
    const selectEvent = ({ event, time }: typeof markers[number]) => {
      if (seekDisabled) return;
      setSelectedCompactEvent({ identity: compactScrub?.identity, id: event.id });
      if (onSelectCompactEvent) onSelectCompactEvent(event);
      else seekTimeline(time);
    };
    const eventRail = <TftDirectEventRail markers={compactMarkers} slots={compactSlots} activeEventId={activeEventId}
      gameId={gameId} disabled={seekDisabled} onSelect={selectEvent} />;
    return (
      <section aria-label={t('clip.timelineEvents')} data-testid="tft-replay-timeline"
        className="relative rounded-lg bg-[#0E1420] py-0.5">
        {/* Match the player's horizontal inset: frame and overlay borders + inset + padding. */}
        <div ref={trackRef} className="mx-[calc(2px+0.375rem+0.5rem)]">
          {compactScrub ? <TftReplayScrubber key={compactScrub.identity} control={compactScrub}
            markers={compactMarkers} duration={timelineTotal} currentTime={currentTime} activeEventId={activeEventId} disabled={seekDisabled}>
            {eventRail}
          </TftReplayScrubber> : eventRail}
        </div>
        <div className="flex flex-wrap items-center gap-x-2 gap-y-0.5 px-2.5 sm:px-3">
          <div className="mr-auto flex flex-wrap items-baseline gap-x-2 gap-y-0.5 text-[11px] text-[#AAB6CA]">
            {matchTime != null && Number.isFinite(matchTime) && <span className="whitespace-nowrap text-[10px] text-[#9FAEC6]">
              {t('clip.matchLabel')} <span className="font-mono-stats">{formatDuration(matchTime)}</span>
            </span>}
          </div>
          <div className="flex items-center gap-0.5">
            {onToggleTrim && <button type="button" onClick={onToggleTrim} className={control}>
              <Scissors aria-hidden="true" className="size-3.5" />{t('clip.trimBtn')}
            </button>}
            {hasSegments && <button type="button" className={control} aria-expanded={detailsOpen} aria-controls={detailsId}
              onClick={() => setDetailsOpen(value => !value)}>
              {t('clip.recordedSegment')}
              <ChevronDown aria-hidden="true" className={`size-3 ${detailsOpen ? 'rotate-180' : ''}`} />
            </button>}
          </div>
          {compactActions}
        </div>
        {hasSegments && <div id={detailsId} hidden={!detailsOpen}>
          <div className="flex gap-1.5 overflow-x-auto border-t border-white/[0.09] px-2.5 py-1.5 sm:px-3">
            {chapters.map((chapter, index) => (
              <button key={chapter.id} type="button" disabled={seekDisabled} onClick={() => onSeek(chapter.startSeconds)}
                className={`${control} border border-white/10`}>
                <span className="shrink-0 font-mono-stats text-[#A6B0F2]">#{index + 1}</span>
                {formatEventLabel(chapter.label, language, gameId)}
                <span className="shrink-0 font-mono-stats text-[#FFE2A4]">{formatDuration(chapter.startSeconds)}</span>
              </button>
            ))}
          </div>
        </div>}
      </section>
    );
  }


  return (
    <div className="relative video-control-surface rounded-md px-3.5 py-2.5 space-y-1.5 select-none">
      <div className="pointer-events-none absolute inset-0 rounded-md neon-edge-bottom neon-edge-bottom--violet" />
      {/* Top Status Strip: Playback vs In-Game Time + On-Demand Trim Toggle */}
      <div className="flex flex-wrap items-center gap-2 text-xs">
        <div className="flex flex-wrap items-center gap-x-2.5 gap-y-1 font-mono-stats">
          <span className="text-white font-semibold">
            {matchTimeline && <span className="mr-2 text-[#FFD47D]">{timelineLabel ?? t('clip.matchLabel')}</span>}
            {formatDuration(matchTimeline ? matchTime ?? 0 : currentTime)} / {formatDuration(timelineTotal)}
          </span>
        </div>

        <div className={`ml-auto flex flex-wrap items-center justify-end gap-2 text-[11px] font-mono-stats text-[#9B9C9E] ${compact ? 'min-w-0 max-w-full' : ''}`}>
          {trimEnabled && (
            <span className="whitespace-nowrap">
              {t('clip.trimRange')} {formatDuration(trimStart)} - {formatDuration(trimEnd)}
              <span className="ml-2 px-1.5 py-0.5 rounded bg-[#0D0F10] text-[#FFD47D] border border-white/[0.08]">
                {(trimEnd - trimStart).toFixed(1)}s
              </span>
            </span>
          )}
          <div className={`flex items-center gap-2 ${compact ? 'max-w-full flex-wrap justify-end' : 'whitespace-nowrap'}`}>
            {compactActions}
            {timelineControls}
            {hasMatchTimeline && !trimEnabled && (
              <button
                type="button"
                onClick={onSwitchTimeline}
                className="btn-press rounded border border-white/[0.1] bg-white/[0.05] px-2.5 py-1 font-semibold text-[#E8E8E8] hover:bg-white/[0.09] cursor-pointer"
              >
                {t(matchTimeline ? 'clip.videoTimeline' : 'clip.matchTimeline')}
              </button>
            )}
            {onToggleTrim && <button
              type="button"
              onClick={onToggleTrim}
              className={`btn-press inline-flex items-center gap-1.5 whitespace-nowrap px-2.5 py-1 rounded border text-[11px] font-semibold cursor-pointer ${
                trimEnabled
                  ? 'bg-[#FFD47D]/18 border-[#FFD47D]/55 text-[#FFD47D]'
                  : 'bg-white/[0.05] hover:bg-white/[0.09] border-white/[0.1] text-[#E8E8E8]'
              }`}
            >
              <Scissors className="w-3 h-3" />
              <span>{trimEnabled ? t('clip.trimExitBtn') : t('clip.trimBtn')}</span>
            </button>}

            {trimEnabled && onSaveTrim && (
              <button
                type="button"
                onClick={onSaveTrim}
                disabled={saveTrimDisabled}
                className="btn-press inline-flex items-center gap-1.5 whitespace-nowrap px-2.5 py-1 rounded border text-[11px] font-semibold bg-[#4AC97E]/20 hover:bg-[#4AC97E]/32 border-[#4AC97E]/65 text-[#6EE7B7] shadow-[0_0_14px_rgba(74,201,126,0.35)] cursor-pointer disabled:opacity-40"
              >
                <Check className="w-3 h-3" />
                <span>{t('clip.saveTrimBtn')}</span>
              </button>
            )}
          </div>
        </div>
      </div>

      {/* Compact Main Timeline Track + Ruler */}
      <div className="pt-2">
        <div
          ref={trackRef}
          onMouseDown={compact ? undefined : startScrubPlayhead}
          style={leagueLane.extraHeight ? { height: 38 + leagueLane.extraHeight } : undefined}
          className={`relative h-[38px] rounded bg-[#0A0C0F] border border-white/[0.08] overflow-visible ${matchTimeline || compact ? '' : 'cursor-pointer'}`}
        >
          {/* Highlight chapters on the video timeline */}
          {matchTimeline ? matchTimeline.segments.map((segment) => {
            const label = segment.labels.map((value) => formatEventLabel(value, language, gameId)).join(' · ') || t('clip.recordedSegment');
            return (
              <button
                type="button"
                key={segment.id}
                onMouseDown={(e) => e.stopPropagation()}
                onClick={() => onSelectSegment(segment, segment.gameStart, true)}
                aria-pressed={activeSegment?.id === segment.id}
                data-owl-tip={`${label} (${formatDuration(segment.gameStart)} - ${formatDuration(segment.gameEnd)})`} aria-label={`${label} (${formatDuration(segment.gameStart)} - ${formatDuration(segment.gameEnd)})`}
                style={{ left: `${toPercent(segment.gameStart)}%`, width: `${toPercent(segment.gameEnd) - toPercent(segment.gameStart)}%` }}
                className={`absolute top-1 bottom-0 cursor-pointer rounded-t-[3px] border-t border-x ${activeSegment?.id === segment.id
                  ? 'border-[#A6B0F2]/70 bg-[#A6B0F2]/24 hover:bg-[#A6B0F2]/35'
                  : 'border-white/[0.20] bg-white/[0.12] hover:bg-white/[0.22]'}`}
              />
            );
          }) : chapters.length > 0 ? (
            chapters.map((ch, idx) => {
              const leftPct = toPercent(ch.startSeconds);
              const widthPct = Math.max(0, toPercent(ch.endSeconds) - leftPct);
              return (
                <div
                  key={ch.id}
                  style={{ left: `${leftPct}%`, width: `${widthPct}%` }}
                  className="absolute top-1 bottom-0 bg-white/[0.11] hover:bg-white/[0.15] border-t border-x border-white/[0.16] rounded-t-[3px] transition-colors"
                  data-owl-tip={`#${idx + 1} ${formatEventLabel(ch.label, language, gameId)} (${formatDuration(ch.startSeconds)} - ${formatDuration(ch.endSeconds)})`}
                />
              );
            })
          ) : (
            <div className="absolute inset-0 top-1 bg-white/[0.06] border-t border-white/[0.1]" />
          )}

          {/* Active Trim Selection Window & Handles (shown only when Trim mode is active) */}
          {trimEnabled && (
            <>
              <div
                style={{ left: `${trimStartPct}%`, width: `${Math.max(0, trimEndPct - trimStartPct)}%` }}
                className="absolute top-0 bottom-0 bg-[#A6B0F2]/14 border-y border-[#A6B0F2]/45 pointer-events-none"
              />
              <div
                onMouseDown={startDragHandle('start')}
                style={{ left: `${trimStartPct}%` }}
                className="absolute top-0 bottom-0 -ml-1 w-2 bg-[#FFD47D]/95 hover:bg-[#FFD47D] rounded-l cursor-ew-resize z-30"
                data-owl-tip={t('clip.dragTrimStart')}
              />
              <div
                onMouseDown={startDragHandle('end')}
                style={{ left: `${trimEndPct}%` }}
                className="absolute top-0 bottom-0 -ml-1 w-2 bg-[#FFD47D]/95 hover:bg-[#FFD47D] rounded-r cursor-ew-resize z-30"
                data-owl-tip={t('clip.dragTrimEnd')}
              />
            </>
          )}

          {markers.map(({ event: ev, time }) => {
            const leftPct = toPercent(time);
            const visual = getEventVisual(ev.eventType, ev.label, gameId);
            const leagueBadge = hasMultikillLane && ev.eventType === 'Multikill' ? leagueMultikillName(ev.label, language) : null;
            const placed = leagueLane.placements.get(ev.id);
            const markerPosition = leagueBadge
              ? 'h-[14px] whitespace-nowrap border border-[#FFD47D]/55 bg-[#17140E] px-[3px] text-[9px] font-bold leading-none'
              : hasMultikillLane ? '-ml-2 -mt-2 w-4 h-4' : 'top-1/2 -ml-2.5 -mt-2.5 w-5 h-5';
            return (
              <button
                key={ev.id}
                type="button"
                data-testid={leagueBadge ? 'league-timeline-multikill' : undefined}
                aria-label={leagueBadge ?? formatEventLabel(ev.label, language, gameId)}
                disabled={compact && seekDisabled}
                onMouseDown={(e) => e.stopPropagation()}
                onClick={(e) => {
                  e.stopPropagation();
                  seekTimeline(time);
                }}
                onMouseEnter={() => handleMarkerEnter(ev)}
                onMouseLeave={handleMarkerLeave}
                style={{
                  color: visual.color,
                  left: placed ? placed.left : String(leftPct) + '%',
                  width: placed?.width,
                  visibility: leagueBadge && !placed ? 'hidden' : undefined,
                  top: leagueBadge ? 1 + (placed?.row ?? 0) * 15 : hasMultikillLane ? 27 + leagueLane.extraHeight : undefined,
                }}
                className={['absolute rounded flex items-center justify-center cursor-pointer z-25', markerPosition,
                  gameId === 'lol' ? 'hover:z-30 focus-visible:z-30' : 'btn-press bg-[#131619]/90 hover:bg-[#1E232B] border border-white/[0.12] shadow'].join(' ')}
              >
                {leagueBadge ?? <EventIcon eventType={ev.eventType} label={ev.label} size={12} gameId={gameId} />}
              </button>
            );
          })}

          {/* Outplayed-style Edge-Clamped Callout Tooltip above Hovered Icon */}
          {hoveredEvent && tooltipPlacementStyle && (
            <div
              style={tooltipPlacementStyle}
              role="tooltip" className={`video-control-surface owl-hover-surface absolute bottom-full mb-1.5 px-2.5 py-1 rounded text-[11px] font-semibold text-white whitespace-nowrap pointer-events-none z-35 flex items-center gap-1.5 max-w-[280px] ${
                instantTooltip ? 'duration-0' : 'transition-opacity duration-100'
              }`}
            >
              <span style={{ color: getEventVisual(hoveredEvent.eventType, hoveredEvent.label, gameId).color }} className="shrink-0">
                <EventIcon eventType={hoveredEvent.eventType} label={hoveredEvent.label} size={12} gameId={gameId} />
              </span>
              <span className="truncate">{formatEventLabel(hoveredEvent.label, language, gameId)}</span>
              <span className="font-mono-stats text-[#82DBF7] shrink-0">
                {formatDuration(eventPosition(hoveredEvent) ?? hoveredEvent.offsetSeconds)}
              </span>
            </div>
          )}

          {/* TFT's trim editor keeps its handles without adding a second playback rail. */}
          {!compact && <div
            style={{ left: `${toPercent(matchTimeline ? matchTime ?? 0 : currentTime)}%` }}
            className="absolute top-0 bottom-0 -ml-px w-[2px] bg-[#E51E52] pointer-events-none z-15"
          >
            <div
              onMouseDown={startScrubPlayhead}
              className={`pointer-events-auto cursor-ew-resize w-3.5 h-3.5 -ml-[6px] rounded-t-[3px] absolute -bottom-2 z-35 shadow-[0_0_8px_rgba(229,30,82,0.85)] transition-colors duration-100 ${
                isScrubbing ? 'bg-[#FB6589]' : 'bg-[#E51E52] hover:bg-[#F84C76]'
              }`}
            />
          </div>}
        </div>

        {/* Compact Time Ruler Ticks & Labels */}
        <div className="relative h-5 mt-0.5 border-t border-white/[0.12]">
          {ticks.map(({ sec, isMajor }) => {
            const leftPct = (sec / timelineTotal) * 100;
            if (leftPct > 98.5 && sec !== 0) return null;
            return (
              <div
                key={sec}
                style={{ left: `${leftPct}%` }}
                className="absolute top-0 -translate-x-1/2 flex flex-col items-center pointer-events-none"
              >
                <div className={`w-[1px] ${isMajor ? 'h-1.5 bg-white/40' : 'h-1 bg-white/15'}`} />
                {isMajor && (
                  <span className="mt-px text-[9.5px] font-mono-stats text-[#9B9C9E] whitespace-nowrap leading-none">
                    {formatRulerTick(sec)}
                  </span>
                )}
              </div>
            );
          })}
        </div>
      </div>

      {/* Chapter Quick Chips */}
      {matchTimeline ? (
        <div className="flex items-center gap-1.5 overflow-x-auto pt-1 border-t border-white/[0.06]">
          {matchTimeline.segments.map((segment, idx) => (
            <button
              type="button"
              key={segment.id}
              onClick={() => onSelectSegment(segment, segment.gameStart, true)}
              aria-pressed={activeSegment?.id === segment.id}
              className={`btn-press flex shrink-0 items-center gap-1.5 rounded border px-2 py-0.5 text-[10px] cursor-pointer ${activeSegment?.id === segment.id
                ? 'border-[#A6B0F2]/50 bg-[#A6B0F2]/20 text-white'
                : 'border-white/[0.08] bg-[#0D0F10] text-[#CDCECF] hover:bg-white/[0.06]'}`}
            >
              <span className="font-mono-stats text-[#A6B0F2]">#{idx + 1}</span>
              <span className="max-w-[180px] truncate">
                {segment.labels.map((label) => formatEventLabel(label, language, gameId)).join(' · ') || t('clip.recordedSegment')}
              </span>
              <span className="font-mono-stats text-[#FFD47D]">{formatDuration(segment.gameStart)}</span>
            </button>
          ))}
        </div>
      ) : showChapterShortcuts && chapters.length > 1 && (
        <div className="flex items-center gap-1.5 overflow-x-auto pt-1 border-t border-white/[0.06]">
          {chapters.map((ch, idx) => (
            <button
              key={ch.id}
              onClick={() => trimEnabled ? onSelectChapter(ch) : onSeek(ch.startSeconds)}
              className="btn-press shrink-0 px-2 py-0.5 rounded bg-[#0D0F10] hover:bg-white/[0.06] border border-white/[0.08] text-[10px] text-[#CDCECF] flex items-center gap-1.5 cursor-pointer"
            >
              <span className="font-mono-stats text-[#A6B0F2]">#{idx + 1}</span>
              <span className="truncate max-w-[140px]">{formatEventLabel(ch.label, language, gameId)}</span>
              <span className="font-mono-stats text-[#FFD47D]">
                {formatDuration(ch.startSeconds)}
              </span>
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
