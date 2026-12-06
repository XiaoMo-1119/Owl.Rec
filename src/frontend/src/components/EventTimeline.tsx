import { useEffect, useMemo, useRef, useState } from 'react';
import { Check, Scissors } from 'lucide-react';
import { formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import type { HighlightChapter, TimelineEvent } from '../types/models';
import { formatEventLabel } from '../utils/eventLabels';
import { EventIcon, getEventVisual } from './EventIcon';

interface EventTimelineProps {
  duration: number;
  currentTime: number;
  trimStart: number;
  trimEnd: number;
  trimEnabled: boolean;
  events: TimelineEvent[];
  chapters?: HighlightChapter[];
  matchDurationSeconds?: number | null;
  onSeek: (videoTime: number) => void;
  onTrimChange: (startVideoSec: number, endVideoSec: number) => void;
  onToggleTrim: () => void;
  onSaveTrim?: () => void;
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
  duration,
  currentTime,
  trimStart,
  trimEnd,
  trimEnabled,
  events,
  chapters = [],
  matchDurationSeconds,
  onSeek,
  onTrimChange,
  onToggleTrim,
  onSaveTrim,
}: EventTimelineProps) {
  const { t, language } = useI18n();
  const trackRef = useRef<HTMLDivElement>(null);
  const [hoveredEvent, setHoveredEvent] = useState<TimelineEvent | null>(null);
  const [instantTooltip, setInstantTooltip] = useState(false);
  const [isScrubbing, setIsScrubbing] = useState(false);
  const closeTimerRef = useRef<number | null>(null);
  const scrubCleanupRef = useRef<(() => void) | null>(null);

  useEffect(() => {
    return () => {
      scrubCleanupRef.current?.();
      if (closeTimerRef.current) window.clearTimeout(closeTimerRef.current);
    };
  }, []);

  const safeVideoDuration = Math.max(1, duration);

  // Use Outplayed in-game time space when highlight chapters carry gameStartSeconds/gameEndSeconds
  const mappedChapters = useMemo(
    () =>
      chapters.filter(
        (c): c is HighlightChapter & { gameStartSeconds: number; gameEndSeconds: number } =>
          typeof c.gameStartSeconds === 'number' && typeof c.gameEndSeconds === 'number'
      ),
    [chapters]
  );

  const isInGameMapped = mappedChapters.length > 0;

  const timelineTotal = useMemo(() => {
    if (!isInGameMapped) {
      return Math.max(safeVideoDuration, matchDurationSeconds ?? 0);
    }
    const maxChapGameEnd = mappedChapters.reduce((m, c) => Math.max(m, c.gameEndSeconds), 0);
    const maxEvGame = events.reduce((m, e) => Math.max(m, e.gameTimeSeconds ?? 0), 0);
    return Math.max(matchDurationSeconds ?? 0, maxChapGameEnd, maxEvGame, safeVideoDuration, 30);
  }, [isInGameMapped, mappedChapters, events, matchDurationSeconds, safeVideoDuration]);

  const videoTimeToTimeline = (vSec: number): number => {
    if (!isInGameMapped) return Math.min(timelineTotal, Math.max(0, vSec));
    for (const ch of mappedChapters) {
      if (vSec >= ch.startSeconds - 0.05 && vSec <= ch.endSeconds + 0.05) {
        const spanV = Math.max(0.1, ch.endSeconds - ch.startSeconds);
        const ratio = Math.min(1, Math.max(0, (vSec - ch.startSeconds) / spanV));
        return ch.gameStartSeconds + ratio * (ch.gameEndSeconds - ch.gameStartSeconds);
      }
    }
    const last = mappedChapters[mappedChapters.length - 1];
    return vSec <= mappedChapters[0].startSeconds ? mappedChapters[0].gameStartSeconds : last.gameEndSeconds;
  };

  const timelineToVideoTime = (tSec: number): number => {
    if (!isInGameMapped) return Math.min(safeVideoDuration, Math.max(0, tSec));

    for (const ch of mappedChapters) {
      if (tSec >= ch.gameStartSeconds && tSec <= ch.gameEndSeconds) {
        const spanG = Math.max(0.1, ch.gameEndSeconds - ch.gameStartSeconds);
        const ratio = Math.min(1, Math.max(0, (tSec - ch.gameStartSeconds) / spanG));
        return ch.startSeconds + ratio * (ch.endSeconds - ch.startSeconds);
      }
    }

    // Snap to closest highlight block if clicked in unrecorded gap
    let bestVideo = mappedChapters[0].startSeconds;
    let bestDist = Infinity;
    for (const ch of mappedChapters) {
      const dStart = Math.abs(tSec - ch.gameStartSeconds);
      const dEnd = Math.abs(tSec - ch.gameEndSeconds);
      if (dStart < bestDist) {
        bestDist = dStart;
        bestVideo = ch.startSeconds;
      }
      if (dEnd < bestDist) {
        bestDist = dEnd;
        bestVideo = Math.max(ch.startSeconds, ch.endSeconds - 0.5);
      }
    }
    return bestVideo;
  };

  const clientXToTimeline = (clientX: number): number => {
    const el = trackRef.current;
    if (!el) return 0;
    const rect = el.getBoundingClientRect();
    const ratio = Math.min(1, Math.max(0, (clientX - rect.left) / rect.width));
    return ratio * timelineTotal;
  };

  const startDragHandle = (which: 'start' | 'end') => (e: React.MouseEvent) => {
    e.stopPropagation();
    const onMove = (ev: MouseEvent) => {
      const tPos = clientXToTimeline(ev.clientX);
      const vSec = timelineToVideoTime(tPos);
      if (which === 'start') {
        onTrimChange(Math.min(vSec, trimEnd - 0.5), trimEnd);
      } else {
        onTrimChange(trimStart, Math.max(vSec, trimStart + 0.5));
      }
    };
    const onUp = () => {
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  const startScrubPlayhead = (e: React.MouseEvent) => {
    if (e.button !== 0) return;
    e.preventDefault();
    e.stopPropagation();

    scrubCleanupRef.current?.();

    const seekAtClientX = (clientX: number) => {
      const tPos = clientXToTimeline(clientX);
      onSeek(timelineToVideoTime(tPos));
    };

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

  const currentTimelineSec = videoTimeToTimeline(currentTime);
  const curPct = Math.min(100, Math.max(0, (currentTimelineSec / timelineTotal) * 100));

  const trimStartTimeline = videoTimeToTimeline(trimStart);
  const trimEndTimeline = videoTimeToTimeline(trimEnd);
  const trimStartPct = Math.min(100, Math.max(0, (trimStartTimeline / timelineTotal) * 100));
  const trimEndPct = Math.min(100, Math.max(0, (trimEndTimeline / timelineTotal) * 100));

  const getEventTimelineSec = (ev: TimelineEvent): number => {
    if (isInGameMapped && typeof ev.gameTimeSeconds === 'number') {
      return Math.min(timelineTotal, Math.max(0, ev.gameTimeSeconds));
    }
    if (!isInGameMapped && typeof ev.gameTimeSeconds === 'number' && matchDurationSeconds) {
      return Math.min(timelineTotal, Math.max(0, ev.gameTimeSeconds));
    }
    return videoTimeToTimeline(ev.offsetSeconds);
  };

  const tooltipPlacementStyle = (() => {
    if (!hoveredEvent) return undefined;
    const pct = Math.min(98.5, Math.max(1.5, (getEventTimelineSec(hoveredEvent) / timelineTotal) * 100));
    if (pct < 30) return { left: '0px' };
    if (pct > 70) return { right: '0px' };
    return { left: `${pct}%`, transform: 'translateX(-50%)' };
  })();

  return (
    <div className="relative dpm-glass rounded-md px-3.5 py-2.5 space-y-1.5 select-none">
      <div className="pointer-events-none absolute inset-0 rounded-md neon-edge-bottom neon-edge-bottom--violet" />
      {/* Top Status Strip: Playback vs In-Game Time + On-Demand Trim Toggle */}
      <div className="flex flex-wrap items-center justify-between gap-2 text-xs">
        <div className="flex items-center gap-2.5 font-mono-stats">
          {isInGameMapped ? (
            <>
              <span className="text-[#FFD47D] font-bold">
                {t('clip.gameTime')} {formatDuration(currentTimelineSec)}
              </span>
              <span className="text-[#686B6E]">/</span>
              <span className="text-[#9B9C9E]">{t('clip.matchLabel')} {formatDuration(timelineTotal)}</span>
              <span className="px-1.5 py-0.5 rounded bg-white/[0.04] border border-white/[0.08] text-[10px] text-[#82DBF7]">
                {t('clip.highlightClip')} {formatDuration(currentTime)} / {formatDuration(safeVideoDuration)}
              </span>
            </>
          ) : (
            <>
              <span className="text-white font-semibold">{formatDuration(currentTime)}</span>
              <span className="text-[#686B6E]">/</span>
              <span className="text-[#9B9C9E]">{formatDuration(timelineTotal)}</span>
            </>
          )}
        </div>

        <div className="flex items-center gap-2 text-[11px] font-mono-stats text-[#9B9C9E]">
          <button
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
          </button>

          {trimEnabled && onSaveTrim && (
            <button
              type="button"
              onClick={onSaveTrim}
              className="btn-press inline-flex items-center gap-1.5 px-2.5 py-1 rounded border text-[11px] font-semibold bg-[#4AC97E]/20 hover:bg-[#4AC97E]/32 border-[#4AC97E]/65 text-[#6EE7B7] shadow-[0_0_14px_rgba(74,201,126,0.35)] cursor-pointer"
            >
              <Check className="w-3 h-3" />
              <span>{t('clip.saveTrimBtn')}</span>
            </button>
          )}

          {trimEnabled && (
            <>
              <span>
                {t('clip.trimRange')} {formatDuration(trimStart)} - {formatDuration(trimEnd)}
              </span>
              <span className="px-1.5 py-0.5 rounded bg-[#0D0F10] text-[#FFD47D] border border-white/[0.08]">
                {Math.max(0.5, trimEnd - trimStart).toFixed(1)}s
              </span>
            </>
          )}
        </div>
      </div>

      {/* Compact Main Timeline Track + Ruler */}
      <div className="pt-2">
        <div
          ref={trackRef}
          onMouseDown={startScrubPlayhead}
          className="relative h-[38px] rounded bg-[#0A0C0F] border border-white/[0.08] cursor-pointer overflow-visible"
        >
          {/* Recorded Highlight Blocks (brighter raised region inside dark match timeline) */}
          {isInGameMapped ? (
            mappedChapters.map((ch, idx) => {
              const leftPct = Math.min(99.5, Math.max(0, (ch.gameStartSeconds / timelineTotal) * 100));
              const widthPct = Math.max(
                1.2,
                Math.min(100 - leftPct, ((ch.gameEndSeconds - ch.gameStartSeconds) / timelineTotal) * 100)
              );
              return (
                <div
                  key={ch.id}
                  style={{ left: `${leftPct}%`, width: `${widthPct}%` }}
                  className="absolute top-1 bottom-0 bg-white/[0.11] hover:bg-white/[0.15] border-t border-x border-white/[0.16] rounded-t-[3px] transition-colors"
                  title={`#${idx + 1} ${formatEventLabel(ch.label, language)} (${formatDuration(ch.gameStartSeconds)} - ${formatDuration(ch.gameEndSeconds)})`}
                />
              );
            })
          ) : (
            <div className="absolute inset-0 top-1 bg-white/[0.06] border-t border-white/[0.1]" />
          )}

          {/* Active Trim Selection Window & Handles (shown only when Trim mode is active) */}
          {trimEnabled && onSaveTrim && (
            <button
              type="button"
              onClick={onSaveTrim}
              className="btn-press inline-flex items-center gap-1.5 px-2.5 py-1 rounded border text-[11px] font-semibold bg-[#4AC97E]/20 hover:bg-[#4AC97E]/32 border-[#4AC97E]/65 text-[#6EE7B7] shadow-[0_0_14px_rgba(74,201,126,0.35)] cursor-pointer"
            >
              <Check className="w-3 h-3" />
              <span>{t('clip.saveTrimBtn')}</span>
            </button>
          )}

          {trimEnabled && (
            <>
              <div
                style={{ left: `${trimStartPct}%`, width: `${Math.max(0, trimEndPct - trimStartPct)}%` }}
                className="absolute top-0 bottom-0 bg-[#A6B0F2]/14 border-y border-[#A6B0F2]/45 pointer-events-none"
              />
              <div
                onMouseDown={startDragHandle('start')}
                style={{ left: `${trimStartPct}%` }}
                className="absolute top-0 bottom-0 -translate-x-1/2 w-2 bg-[#FFD47D]/95 hover:bg-[#FFD47D] rounded-l cursor-ew-resize z-30"
                title={t('clip.dragTrimStart')}
              />
              <div
                onMouseDown={startDragHandle('end')}
                style={{ left: `${trimEndPct}%` }}
                className="absolute top-0 bottom-0 -translate-x-1/2 w-2 bg-[#FFD47D]/95 hover:bg-[#FFD47D] rounded-r cursor-ew-resize z-30"
                title={t('clip.dragTrimEnd')}
              />
            </>
          )}

          {/* Centered Event Icons inside Slim Track */}
          {events.map((ev) => {
            const evTimelineSec = getEventTimelineSec(ev);
            const leftPct = Math.min(98.5, Math.max(1.5, (evTimelineSec / timelineTotal) * 100));
            const visual = getEventVisual(ev.eventType, ev.label);
            return (
              <button
                key={ev.id}
                onMouseDown={(e) => e.stopPropagation()}
                onClick={(e) => {
                  e.stopPropagation();
                  onSeek(Math.max(0, ev.offsetSeconds - 3));
                }}
                onMouseEnter={() => handleMarkerEnter(ev)}
                onMouseLeave={handleMarkerLeave}
                style={{ left: `${leftPct}%`, color: visual.color }}
                className="btn-press group/ev absolute top-1/2 -translate-x-1/2 -translate-y-1/2 w-5 h-5 rounded flex items-center justify-center bg-[#131619]/90 hover:bg-[#1E232B] border border-white/[0.12] shadow cursor-pointer z-25"
              >
                <EventIcon eventType={ev.eventType} label={ev.label} size={12} />
              </button>
            );
          })}

          {/* Outplayed-style Edge-Clamped Callout Tooltip above Hovered Icon */}
          {hoveredEvent && tooltipPlacementStyle && (
            <div
              style={tooltipPlacementStyle}
              className={`dpm-glass-popover absolute bottom-full mb-1.5 px-2.5 py-1 rounded text-[11px] font-semibold text-white whitespace-nowrap pointer-events-none z-35 flex items-center gap-1.5 max-w-[280px] ${
                instantTooltip ? 'duration-0' : 'transition-opacity duration-100'
              }`}
            >
              <span style={{ color: getEventVisual(hoveredEvent.eventType, hoveredEvent.label).color }} className="shrink-0">
                <EventIcon eventType={hoveredEvent.eventType} label={hoveredEvent.label} size={12} />
              </span>
              <span className="truncate">{formatEventLabel(hoveredEvent.label, language)}</span>
              <span className="font-mono-stats text-[#82DBF7] shrink-0">
                {formatDuration(getEventTimelineSec(hoveredEvent))}
              </span>
            </div>
          )}

          {/* Crimson Playhead Needle (non-blocking) + Bottom Draggable Grab Tab */}
          <div
            style={{ left: `${curPct}%` }}
            className="absolute top-0 bottom-0 -translate-x-1/2 w-[2px] bg-[#E51E52] pointer-events-none z-15"
          >
            <div
              onMouseDown={startScrubPlayhead}
              className={`pointer-events-auto cursor-ew-resize w-3.5 h-3.5 -ml-[6px] rounded-t-[3px] bg-[#E51E52] absolute -bottom-2 z-35 shadow-[0_0_8px_rgba(229,30,82,0.85)] transition-transform duration-100 ${
                isScrubbing ? 'scale-125' : 'hover:scale-115'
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
      {chapters.length > 1 && (
        <div className="flex items-center gap-1.5 overflow-x-auto pt-1 border-t border-white/[0.06]">
          {chapters.map((ch, idx) => (
            <button
              key={ch.id}
              onClick={() => onSeek(ch.startSeconds)}
              className="btn-press shrink-0 px-2 py-0.5 rounded bg-[#0D0F10] hover:bg-white/[0.06] border border-white/[0.08] text-[10px] text-[#CDCECF] flex items-center gap-1.5 cursor-pointer"
            >
              <span className="font-mono-stats text-[#A6B0F2]">#{idx + 1}</span>
              <span className="truncate max-w-[140px]">{formatEventLabel(ch.label, language)}</span>
              <span className="font-mono-stats text-[#FFD47D]">
                {formatDuration(ch.gameStartSeconds ?? ch.startSeconds)}
              </span>
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
