import { useMemo, useRef, useState } from 'react';
import { formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import type { HighlightChapter, TimelineEvent } from '../types/models';
import { EventIcon, getEventVisual } from './EventIcon';

interface EventTimelineProps {
  duration: number;
  currentTime: number;
  trimStart: number;
  trimEnd: number;
  events: TimelineEvent[];
  chapters?: HighlightChapter[];
  matchDurationSeconds?: number | null;
  onSeek: (videoTime: number) => void;
  onTrimChange: (startVideoSec: number, endVideoSec: number) => void;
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
  events,
  chapters = [],
  matchDurationSeconds,
  onSeek,
  onTrimChange,
}: EventTimelineProps) {
  const { t } = useI18n();
  const trackRef = useRef<HTMLDivElement>(null);
  const [hoveredEvent, setHoveredEvent] = useState<TimelineEvent | null>(null);
  const [instantTooltip, setInstantTooltip] = useState(false);
  const closeTimerRef = useRef<number | null>(null);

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

  return (
    <div className="dpm-glass neon-edge-bottom neon-edge-bottom--violet rounded-md p-3.5 space-y-2 select-none">
      {/* Top Status Strip: Playback vs In-Game Time */}
      <div className="flex flex-wrap items-center justify-between gap-2 text-xs">
        <div className="flex items-center gap-3 font-mono-stats">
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
          <span>
            {t('clip.trimRange')} {formatDuration(trimStart)} - {formatDuration(trimEnd)}
          </span>
          <span className="px-1.5 py-0.5 rounded bg-[#0D0F10] text-[#FFD47D] border border-white/[0.08]">
            {Math.max(0.5, trimEnd - trimStart).toFixed(1)}s
          </span>
        </div>
      </div>

      {/* Outplayed-Style Main Timeline Track + Ruler */}
      <div className="pt-4">
        <div
          ref={trackRef}
          onClick={(e) => {
            const tSec = clientXToTimeline(e.clientX);
            onSeek(timelineToVideoTime(tSec));
          }}
          className="relative h-[58px] rounded bg-[#0A0C0F] border border-white/[0.08] cursor-pointer overflow-visible"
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
                  className="absolute top-1.5 bottom-0 bg-white/[0.11] hover:bg-white/[0.15] border-t border-x border-white/[0.16] rounded-t-[3px] transition-colors"
                  title={`精華 #${idx + 1}：${ch.label} (${formatDuration(ch.gameStartSeconds)} - ${formatDuration(ch.gameEndSeconds)})`}
                />
              );
            })
          ) : (
            <div className="absolute inset-0 top-1.5 bg-white/[0.06] border-t border-white/[0.1]" />
          )}

          {/* Active Trim Selection Window */}
          <div
            style={{ left: `${trimStartPct}%`, width: `${Math.max(0, trimEndPct - trimStartPct)}%` }}
            className="absolute top-0 bottom-0 bg-[#A6B0F2]/12 border-y border-[#A6B0F2]/40 pointer-events-none"
          />

          {/* Trim Handles */}
          <div
            onMouseDown={startDragHandle('start')}
            style={{ left: `${trimStartPct}%` }}
            className="absolute top-0 bottom-0 -translate-x-1/2 w-2 bg-[#FFD47D]/90 hover:bg-[#FFD47D] rounded-l cursor-ew-resize z-20"
            title={t('clip.dragTrimStart')}
          />
          <div
            onMouseDown={startDragHandle('end')}
            style={{ left: `${trimEndPct}%` }}
            className="absolute top-0 bottom-0 -translate-x-1/2 w-2 bg-[#FFD47D]/90 hover:bg-[#FFD47D] rounded-r cursor-ew-resize z-20"
            title={t('clip.dragTrimEnd')}
          />

          {/* Centered Event Icons inside Track */}
          {events.map((ev) => {
            const evTimelineSec = getEventTimelineSec(ev);
            const leftPct = Math.min(98.5, Math.max(1.5, (evTimelineSec / timelineTotal) * 100));
            const visual = getEventVisual(ev.eventType, ev.label);
            return (
              <button
                key={ev.id}
                onClick={(e) => {
                  e.stopPropagation();
                  onSeek(Math.max(0, ev.offsetSeconds - 3));
                }}
                onMouseEnter={() => handleMarkerEnter(ev)}
                onMouseLeave={handleMarkerLeave}
                style={{ left: `${leftPct}%`, color: visual.color }}
                className="btn-press group/ev absolute top-1/2 -translate-x-1/2 -translate-y-1/2 w-6 h-6 rounded flex items-center justify-center bg-[#131619]/90 hover:bg-[#1E232B] border border-white/[0.12] shadow-md cursor-pointer z-20"
              >
                <EventIcon eventType={ev.eventType} label={ev.label} size={14} />
              </button>
            );
          })}

          {/* Outplayed-style Callout Tooltip above Hovered Icon */}
          {hoveredEvent && (
            <div
              style={{
                left: `${Math.min(90, Math.max(10, (getEventTimelineSec(hoveredEvent) / timelineTotal) * 100))}%`,
              }}
              className={`dpm-glass-popover absolute -top-9 -translate-x-1/2 px-2.5 py-1 rounded text-[11px] font-semibold text-white whitespace-nowrap pointer-events-none z-30 flex items-center gap-1.5 ${
                instantTooltip ? 'duration-0' : 'transition-opacity duration-100'
              }`}
            >
              <span style={{ color: getEventVisual(hoveredEvent.eventType, hoveredEvent.label).color }}>
                <EventIcon eventType={hoveredEvent.eventType} label={hoveredEvent.label} size={12} />
              </span>
              <span>{hoveredEvent.label}</span>
              <span className="font-mono-stats text-[#82DBF7]">
                {formatDuration(getEventTimelineSec(hoveredEvent))}
              </span>
            </div>
          )}

          {/* Crimson Playhead Needle + Bottom Marker (matching screenshot) */}
          <div
            style={{ left: `${curPct}%` }}
            className="absolute top-0 bottom-0 -translate-x-1/2 w-[2px] bg-[#E51E52] pointer-events-none z-30"
          >
            <div className="w-2.5 h-3 -ml-[4px] bg-[#E51E52] rounded-t-[2px] absolute -bottom-1.5 shadow-[0_0_8px_rgba(229,30,82,0.8)]" />
          </div>
        </div>

        {/* Time Ruler Ticks & Labels */}
        <div className="relative h-6 mt-0.5 border-t border-white/[0.12]">
          {ticks.map(({ sec, isMajor }) => {
            const leftPct = (sec / timelineTotal) * 100;
            if (leftPct > 98.5 && sec !== 0) return null;
            return (
              <div
                key={sec}
                style={{ left: `${leftPct}%` }}
                className="absolute top-0 -translate-x-1/2 flex flex-col items-center pointer-events-none"
              >
                <div className={`w-[1px] ${isMajor ? 'h-2 bg-white/40' : 'h-1 bg-white/15'}`} />
                {isMajor && (
                  <span className="mt-0.5 text-[10px] font-mono-stats text-[#9B9C9E] whitespace-nowrap">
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
              <span className="truncate max-w-[140px]">{ch.label}</span>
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
