import { useCallback, useEffect, useId, useMemo, useRef, useState } from 'react';
import { Check, ChevronDown, List, Scissors } from 'lucide-react';
import { formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import type { HighlightChapter, TimelineEvent } from '../types/models';
import { formatEventLabel } from '../utils/eventLabels';
import { matchEventTime, segmentAt, type MatchSegment, type MatchTimeline } from '../utils/matchTimeline';
import { EventIcon, getEventVisual, leagueMultikillCount } from './EventIcon';

interface EventTimelineProps {
  compact?: boolean;
  compactActions?: React.ReactNode;
  gameId?: string;
  duration: number;
  currentTime: number;
  trimStart: number;
  trimEnd: number;
  trimEnabled: boolean;
  events: TimelineEvent[];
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
  onTrimChange,
  onToggleTrim,
  onSaveTrim,
  saveTrimDisabled = false,
}: EventTimelineProps) {
  const { t, language } = useI18n();
  const trackRef = useRef<HTMLDivElement>(null);
  const [trackWidth, setTrackWidth] = useState(0);
  const [hoveredEvent, setHoveredEvent] = useState<TimelineEvent | null>(null);
  const [instantTooltip, setInstantTooltip] = useState(false);
  const [isScrubbing, setIsScrubbing] = useState(false);
  const [detailsOpen, setDetailsOpen] = useState(false);
  const [focusEventId, setFocusEventId] = useState<string | null>(null);
  const detailsId = useId();
  const eventButtonsRef = useRef(new Map<string, HTMLButtonElement>());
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
    if (detailsOpen && focusEventId !== null) {
      eventButtonsRef.current.get(focusEventId)?.focus();
      setFocusEventId(null);
    }
  }, [detailsOpen, focusEventId]);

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
  const eventPosition = useCallback((event: TimelineEvent) =>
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

  const compactMarkers = useMemo(() => compact && !trimEnabled
    ? [...markers].sort((a, b) => a.time - b.time) : [], [compact, trimEnabled, markers]);
  // Group only overlapping compact hit targets. The collapsed lane anchors a
  // group at its first real time; the list still exposes every original seek.
  const compactMarkerGroups = useMemo(() => {
    const groups: (typeof markers)[] = [];
    const spacing = 26 * timelineTotal / Math.max(1, trackWidth);
    for (const marker of compactMarkers) {
      const previous = groups.at(-1);
      if (previous && marker.time - previous[0].time < spacing) previous.push(marker);
      else groups.push([marker]);
    }
    return groups;
  }, [compactMarkers, timelineTotal, trackWidth]);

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

  const handleMarkerEnter = (ev: TimelineEvent) => {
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
    const clock = Math.min(timelineTotal, Math.max(0, matchTimeline ? matchTime ?? 0 : currentTime));
    const hasDetails = Boolean(matchTimeline?.segments.length || chapters.length > 1 || markers.length);
    const control = 'inline-flex min-h-7 shrink-0 items-center gap-1 rounded px-1.5 text-[11px] text-[#CBD3E2] hover:bg-white/[0.08] hover:text-white focus-visible:outline focus-visible:outline-[#82DBF7] cursor-pointer';
    return (
      <section aria-label={t('clip.matchTimeline')} data-testid="tft-replay-timeline"
        className="rounded-md border border-white/[0.10] bg-[#0C111B] px-2 py-1 sm:px-2.5">
        <div className="flex flex-wrap items-center gap-x-2 gap-y-0.5">
          <div className="mr-auto flex items-center gap-1.5 whitespace-nowrap text-[10px] text-[#AAB6CA]">
            {matchTimeline && <span>{timelineLabel ?? t('clip.matchLabel')}</span>}
            <span className="font-mono-stats"><strong className="font-semibold text-[#EDF3FE]">{formatDuration(clock)}</strong> / {formatDuration(timelineTotal)}</span>
          </div>
          <div className="flex items-center gap-0.5">
            {hasMatchTimeline && <button type="button" onClick={onSwitchTimeline} className={control}>
              {t(matchTimeline ? 'clip.videoTimeline' : 'clip.matchTimeline')}
            </button>}
            {onToggleTrim && <button type="button" onClick={onToggleTrim} className={control}>
              <Scissors aria-hidden="true" className="size-3.5" />{t('clip.trimBtn')}
            </button>}
          </div>
          {compactActions}
        </div>
        <div className="grid grid-cols-[minmax(0,1fr)_auto] items-center gap-x-2">
          <div ref={trackRef} data-testid="tft-replay-progress-lane"
            className="relative col-start-1 row-start-1 mx-1.5 h-6 rounded focus-within:outline focus-within:outline-[#82DBF7]/80">
            <div aria-hidden="true" className="pointer-events-none absolute inset-x-0 top-1/2 h-1.5 -translate-y-1/2 rounded-full bg-white/10">
              {matchTimeline && matchTimeline.segments.map(segment => (
                <span key={segment.id}
                  className={`absolute inset-y-0 rounded-full ${activeSegment?.id === segment.id ? 'bg-[#A6B0F2]/65' : 'bg-white/28'}`}
                  style={{ left: `${toPercent(segment.gameStart)}%`, width: `${toPercent(segment.gameEnd) - toPercent(segment.gameStart)}%` }} />
              ))}
              {!matchTimeline && <span className="absolute inset-y-0 left-0 rounded-full bg-[#A6B0F2]/70" style={{ width: `${toPercent(clock)}%` }} />}
              <span className="absolute top-1/2 size-2.5 -translate-x-1/2 -translate-y-1/2 rounded-full bg-[#E0E8FF]"
                style={{ left: `${toPercent(clock)}%` }} />
            </div>
            <input type="range" min={0} max={timelineTotal} step="any" value={clock}
              aria-label={t(matchTimeline ? 'clip.matchTimeline' : 'clip.videoTimeline')}
              aria-valuetext={formatDuration(clock)}
              onKeyDown={event => {
                const step = event.shiftKey ? 10 : 5;
                const direction = event.key === 'ArrowLeft' || event.key === 'ArrowDown' ? -1
                  : event.key === 'ArrowRight' || event.key === 'ArrowUp' ? 1 : 0;
                if (direction === 0) return;
                event.preventDefault();
                event.stopPropagation();
                seekTimeline(Math.min(timelineTotal, Math.max(0, clock + direction * step)));
              }}
              onChange={event => seekTimeline(event.currentTarget.valueAsNumber)}
              className="absolute inset-0 z-10 h-full w-full cursor-pointer opacity-0"
              data-testid="tft-replay-seek" />
          </div>
          {hasDetails && <>
            <div data-testid="tft-replay-event-lane"
              className="relative col-start-1 row-start-2 mx-1.5 h-7">
              {compactMarkerGroups.length > 0 && <div aria-hidden="true"
                className="pointer-events-none absolute inset-x-0 top-1/2 border-t border-dashed border-[#82DBF7]/25" />}
              {compactMarkerGroups.map(group => {
                const [{ event, time }] = group;
                const grouped = group.length > 1;
                const label = grouped
                  ? `${t('clip.timelineEvents')} (${group.length}) · ${formatDuration(time)}–${formatDuration(group[group.length - 1].time)}`
                  : `${formatEventLabel(event.label, language, gameId)} · ${formatDuration(time)}`;
                return <button type="button" key={event.id} aria-label={label} title={label}
                  aria-expanded={grouped ? detailsOpen : undefined} aria-controls={grouped ? detailsId : undefined}
                  onClick={() => {
                    if (!grouped) seekTimeline(time);
                    else {
                      setDetailsOpen(true);
                      setFocusEventId(event.id);
                    }
                  }}
                  style={{ left: `${toPercent(time)}%` }}
                  className="group absolute inset-y-0 grid w-6 -translate-x-1/2 cursor-pointer place-items-center rounded focus-visible:z-10 focus-visible:outline focus-visible:outline-[#82DBF7]">
                  {grouped
                    ? <span aria-hidden="true" className="min-w-5 rounded-full border border-[#82DBF7]/35 bg-[#172837] px-0.5 text-[9px] leading-4 text-[#CEF0FC] font-mono-stats group-hover:border-[#82DBF7]">{group.length}</span>
                    : <span aria-hidden="true" className="h-2 w-1 rounded-full bg-[#AEDCEC] ring-1 ring-[#0C111B] group-hover:bg-white" />}
                </button>;
              })}
            </div>
            <button type="button" className={`${control} col-start-2 row-start-2 justify-self-end`} aria-expanded={detailsOpen} aria-controls={detailsId}
              onClick={() => setDetailsOpen(value => !value)}>
              <List aria-hidden="true" className="size-3.5" />
              {t('clip.timelineEvents')}
              <ChevronDown aria-hidden="true" className={`size-3 ${detailsOpen ? 'rotate-180' : ''}`} />
            </button>
          </>}
        </div>
        {hasDetails && <div id={detailsId} hidden={!detailsOpen} className="mt-1 border-t border-white/[0.09]">
          {(matchTimeline?.segments.length || chapters.length > 1) ? <div className="flex max-h-24 flex-wrap gap-1 overflow-y-auto py-1.5">
            {matchTimeline?.segments.map((segment, index) => (
              <button key={segment.id} type="button" aria-pressed={activeSegment?.id === segment.id}
                onClick={() => onSelectSegment(segment, segment.gameStart, true)}
                className={`${control} max-w-full border border-white/10 aria-pressed:bg-[#A6B0F2]/16`}>
                <span className="shrink-0 font-mono-stats text-[#A6B0F2]">#{index + 1}</span>
                <span className="min-w-0 truncate">{segment.labels.map(label => formatEventLabel(label, language, gameId)).join(' · ') || t('clip.recordedSegment')}</span>
                <span className="shrink-0 font-mono-stats text-[#FFE2A4]">{formatDuration(segment.gameStart)}</span>
              </button>
            ))}
            {!matchTimeline && chapters.length > 1 && chapters.map((chapter, index) => (
              <button key={chapter.id} type="button" onClick={() => onSeek(chapter.startSeconds)} className={`${control} max-w-full border border-white/10`}>
                <span className="shrink-0 font-mono-stats text-[#A6B0F2]">#{index + 1}</span>
                <span className="min-w-0 truncate">{formatEventLabel(chapter.label, language, gameId)}</span>
                <span className="shrink-0 font-mono-stats text-[#FFE2A4]">{formatDuration(chapter.startSeconds)}</span>
              </button>
            ))}
          </div> : null}
          {markers.length > 0 && <ul aria-label={t('clip.timelineEvents')} data-testid="tft-replay-event-details"
            className="max-h-40 overflow-y-auto border-t border-white/[0.07] py-0.5">
            {compactMarkers.map(({ event, time }) => (
              <li key={event.id} className="border-b border-white/[0.06] last:border-b-0">
                <button type="button" onClick={() => seekTimeline(time)}
                  className={`${control} w-full justify-between gap-3 text-start focus-visible:-outline-offset-1`}
                  ref={button => {
                    if (button) eventButtonsRef.current.set(event.id, button);
                    else eventButtonsRef.current.delete(event.id);
                  }}>
                  <span className="min-w-0 py-1 wrap-anywhere">{formatEventLabel(event.label, language, gameId)}</span>
                  <span className="shrink-0 font-mono-stats text-[#AEDCEC]">{formatDuration(time)}</span>
                </button>
              </li>
            ))}
          </ul>}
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

        <div className="ml-auto flex flex-wrap items-center justify-end gap-2 text-[11px] font-mono-stats text-[#9B9C9E]">
          {trimEnabled && (
            <span className="whitespace-nowrap">
              {t('clip.trimRange')} {formatDuration(trimStart)} - {formatDuration(trimEnd)}
              <span className="ml-2 px-1.5 py-0.5 rounded bg-[#0D0F10] text-[#FFD47D] border border-white/[0.08]">
                {(trimEnd - trimStart).toFixed(1)}s
              </span>
            </span>
          )}
          <div className="flex items-center gap-2 whitespace-nowrap">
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
              className={`btn-press inline-flex items-center gap-1.5 px-2.5 py-1 rounded border text-[11px] font-semibold cursor-pointer ${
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
                className="btn-press inline-flex items-center gap-1.5 px-2.5 py-1 rounded border text-[11px] font-semibold bg-[#4AC97E]/20 hover:bg-[#4AC97E]/32 border-[#4AC97E]/65 text-[#6EE7B7] shadow-[0_0_14px_rgba(74,201,126,0.35)] cursor-pointer disabled:opacity-40"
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
          onMouseDown={startScrubPlayhead}
          className={`relative h-[38px] rounded bg-[#0A0C0F] border border-white/[0.08] overflow-visible ${matchTimeline ? '' : 'cursor-pointer'}`}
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
                title={`${label} (${formatDuration(segment.gameStart)} - ${formatDuration(segment.gameEnd)})`}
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
                  title={`#${idx + 1} ${formatEventLabel(ch.label, language, gameId)} (${formatDuration(ch.startSeconds)} - ${formatDuration(ch.endSeconds)})`}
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
                title={t('clip.dragTrimStart')}
              />
              <div
                onMouseDown={startDragHandle('end')}
                style={{ left: `${trimEndPct}%` }}
                className="absolute top-0 bottom-0 -ml-1 w-2 bg-[#FFD47D]/95 hover:bg-[#FFD47D] rounded-r cursor-ew-resize z-30"
                title={t('clip.dragTrimEnd')}
              />
            </>
          )}

          {markers.map(({ event: ev, time }) => {
            const leftPct = toPercent(time);
            const visual = getEventVisual(ev.eventType, ev.label, gameId);
            const markerPosition = hasMultikillLane
              ? `${ev.eventType === 'Multikill' ? 'top-[8px]' : 'top-[27px]'} -ml-2 -mt-2 w-4 h-4`
              : 'top-1/2 -ml-2.5 -mt-2.5 w-5 h-5';
            return (
              <button
                key={ev.id}
                type="button"
                aria-label={formatEventLabel(ev.label, language, gameId)}
                onMouseDown={(e) => e.stopPropagation()}
                onClick={(e) => {
                  e.stopPropagation();
                  seekTimeline(time);
                }}
                onMouseEnter={() => handleMarkerEnter(ev)}
                onMouseLeave={handleMarkerLeave}
                style={{ left: `${leftPct}%`, color: visual.color }}
                className={`absolute ${markerPosition} rounded flex items-center justify-center cursor-pointer z-25 ${
                  gameId === 'lol' ? 'hover:z-30' : 'btn-press bg-[#131619]/90 hover:bg-[#1E232B] border border-white/[0.12] shadow'
                }`}
              >
                <EventIcon eventType={ev.eventType} label={ev.label} size={12} gameId={gameId} />
              </button>
            );
          })}

          {/* Outplayed-style Edge-Clamped Callout Tooltip above Hovered Icon */}
          {hoveredEvent && tooltipPlacementStyle && (
            <div
              style={tooltipPlacementStyle}
              className={`video-control-surface absolute bottom-full mb-1.5 px-2.5 py-1 rounded text-[11px] font-semibold text-white whitespace-nowrap pointer-events-none z-35 flex items-center gap-1.5 max-w-[280px] ${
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

          {/* Crimson Playhead Needle (non-blocking) + Bottom Draggable Grab Tab */}
          <div
            style={{ left: `${toPercent(matchTimeline ? matchTime ?? 0 : currentTime)}%` }}
            className="absolute top-0 bottom-0 -ml-px w-[2px] bg-[#E51E52] pointer-events-none z-15"
          >
            <div
              onMouseDown={startScrubPlayhead}
              className={`pointer-events-auto cursor-ew-resize w-3.5 h-3.5 -ml-[6px] rounded-t-[3px] absolute -bottom-2 z-35 shadow-[0_0_8px_rgba(229,30,82,0.85)] transition-colors duration-100 ${
                isScrubbing ? 'bg-[#FB6589]' : 'bg-[#E51E52] hover:bg-[#F84C76]'
              }`}
            />
          </div>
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
      ) : chapters.length > 1 && (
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
