import { useCallback, useEffect, useId, useLayoutEffect, useMemo, useRef, useState, type CSSProperties } from 'react';
import { createPortal } from 'react-dom';
import { Check, X, Equal, ListChecks, RefreshCw, RotateCcw, Sparkles, Star, Store } from 'lucide-react';
import { formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import { formatEventLabel } from '../utils/eventLabels';
import { EventIcon, getEventVisual } from './EventIcon';
import type { ReplayMarker } from './tftAugmentReplayEvents';
import { tftTimelineStage } from '../utils/tftFocusTimeline';
import { tftEventHitSize, tftEventRowHeight, type TftEventSlot } from './tftDirectEventLayout';
import './tftDirectEventRail.css';

export type PositionedTftReplayMarker = { event: ReplayMarker; time: number };
type TooltipAnchor = { id: string; button: HTMLButtonElement };
type Clock = { label: string; value: string };

function displayTime(seconds: number) {
  const hundredths = Math.round(seconds * 100);
  const tail = String(hundredths % 100).padStart(2, '0').replace(/0+$/, '');
  return `${formatDuration(Math.floor(hundredths / 100))}${tail ? `.${tail}` : ''}`;
}

function clockDescription(clocks: Clock[]) {
  return clocks.map(({ label, value }) => `${label} ${value}`).join(' · ');
}

function TftEventTooltip({ id, anchor, layoutPosition, name, clocks, onEnter, onLeave }: {
  id: string;
  anchor: TooltipAnchor;
  layoutPosition: number;
  name: string;
  clocks: Clock[];
  onEnter: () => void;
  onLeave: () => void;
}) {
  const bubble = useRef<HTMLDivElement>(null);
  const [position, setPosition] = useState<{ left: number; top: number } | null>(null);
  useLayoutEffect(() => {
    const target = anchor.button;
    const panel = bubble.current;
    if (!panel) return;
    const margin = 8;
    const gap = 4;
    const place = () => {
      if (!target.isConnected) return;
      const rect = target.getBoundingClientRect();
      const railRect = target.closest('.tft-shared-timeline')?.getBoundingClientRect();
      const { width, height } = panel.getBoundingClientRect();
      const viewportWidth = document.documentElement.clientWidth;
      const viewportHeight = document.documentElement.clientHeight;
      if (!railRect || rect.right <= Math.max(0, railRect.left) || rect.left >= Math.min(viewportWidth, railRect.right) ||
          rect.bottom <= 0 || rect.top >= viewportHeight) {
        setPosition(null);
        return;
      }
      // A tooltip can be read with the pointer, but it must not cover the
      // draggable surface immediately above its event.
      const scrubber = target.closest('.tft-shared-timeline')?.querySelector('.tft-compact-scrub');
      const topEdge = Math.min(rect.top, scrubber?.getBoundingClientRect().top ?? rect.top);
      const above = topEdge - margin;
      const below = viewportHeight - rect.bottom - margin;
      const preferredTop = above >= height + gap || above > below ? topEdge - height - gap : rect.bottom + gap;
      const next = {
        left: Math.max(margin, Math.min(rect.left + (rect.width - width) / 2, viewportWidth - width - margin)),
        top: Math.max(margin, Math.min(preferredTop, viewportHeight - height - margin)),
      };
      setPosition(previous => previous?.left === next.left && previous.top === next.top ? previous : next);
    };
    place();
    const observer = new ResizeObserver(place);
    observer.observe(panel);
    if (target.parentElement) observer.observe(target.parentElement);
    window.addEventListener('resize', place);
    window.addEventListener('scroll', place, true);
    return () => {
      observer.disconnect();
      window.removeEventListener('resize', place);
      window.removeEventListener('scroll', place, true);
    };
    // The shared axis can move a marker after review hydration or an outer resize,
    // without its own box size changing.
  }, [anchor, layoutPosition]);

  return createPortal(<div ref={bubble} id={id} role="tooltip" aria-label={clockDescription(clocks)}
    style={position ?? { visibility: 'hidden' }} className="tft-event-tooltip"
    onPointerEnter={onEnter} onPointerLeave={onLeave}>
    <div className="tft-event-tooltip__title">{name}</div>
    <div className="tft-event-tooltip__clocks">{clocks.map(({ label, value }) =>
      <span key={label}>{label} <span className="font-mono-stats">{value}</span></span>,
    )}</div>
  </div>, document.body);
}

export function TftDirectEventRail({ markers, slots, activeEventId, disabled, gameId, onSelect }: {
  markers: readonly PositionedTftReplayMarker[];
  slots: readonly TftEventSlot[];
  activeEventId?: string;
  disabled: boolean;
  gameId?: string;
  onSelect: (marker: PositionedTftReplayMarker) => void;
}) {
  const { t, language } = useI18n();
  const rail = useRef<HTMLDivElement>(null);
  const tooltipId = useId();
  const [anchor, setAnchor] = useState<TooltipAnchor | null>(null);
  const hovered = useRef<TooltipAnchor | null>(null);
  const focused = useRef<TooltipAnchor | null>(null);
  const inTooltip = useRef(false);
  const dismissed = useRef(false);
  const closeTimer = useRef<number | undefined>(undefined);
  const cancelClose = useCallback(() => window.clearTimeout(closeTimer.current), []);
  const show = (next: TooltipAnchor) => {
    cancelClose();
    dismissed.current = false;
    inTooltip.current = false;
    setAnchor(next);
  };
  const closeSoon = () => {
    cancelClose();
    closeTimer.current = window.setTimeout(() => {
      if (!inTooltip.current && !dismissed.current) setAnchor(focused.current ?? hovered.current);
    }, 120);
  };
  useEffect(() => cancelClose, [cancelClose]);
  useEffect(() => {
    if (!anchor) return;
    const escape = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      event.preventDefault();
      event.stopPropagation();
      cancelClose();
      dismissed.current = true;
      hovered.current = null;
      focused.current = null;
      inTooltip.current = false;
      setAnchor(null);
    };
    window.addEventListener('keydown', escape, true);
    return () => window.removeEventListener('keydown', escape, true);
  }, [anchor, cancelClose]);

  const items = useMemo(() => markers.map(marker => {
    const { event, time } = marker;
    const visual = getEventVisual(event.eventType, event.label, gameId);
    const { augment, shop, upgrade } = event;
    const stage = tftTimelineStage(event);
    const shopLabel = shop ? t(shop.kind === 'freeReroll' ? 'clip.eventFreeReroll' : 'clip.eventShopFrame') : '';
    const name = augment ? t(augment.kind === 'selected' ? 'clip.eventAugmentPicked' :
      augment.kind === 'replacement' ? 'clip.eventAugmentChanged' : augment.kind === 'phase' ? 'clip.eventAugmentPhase' : 'clip.eventAugmentOffered',
      { stage: augment.stage, name: augment.name ?? '' }) : shop ? `${shop.stage ? `${shop.stage} ` : ''}${shopLabel}` : upgrade
      ? t('clip.eventUnitUpgrade', { name: upgrade.name, n: upgrade.stars }) : formatEventLabel(event.label, language, gameId);
    const roundLabel = event.roundKind === 'pve' ? 'clip.tftRoundPve'
      : event.roundOutcome === 'win' ? 'clip.tftRoundWin' : event.roundOutcome === 'loss' ? 'clip.tftRoundLoss'
        : event.roundOutcome === 'draw' ? 'clip.tftRoundDraw' : null;
    const title = stage && roundLabel ? `${stage} · ${t(roundLabel)}` : name;
    const Icon = augment ? (augment.kind === 'selected' ? ListChecks : augment.kind === 'replacement' ? RefreshCw : Sparkles)
      : shop ? (shop.kind === 'freeReroll' ? RotateCcw : Store) : upgrade ? Star : null;
    const tone = augment ? 'border-violet-400/35 bg-violet-500/15 text-violet-200'
      : shop ? 'border-cyan-400/35 bg-cyan-500/15 text-cyan-200'
        : upgrade ? 'border-amber-400/35 bg-amber-500/15 text-amber-200' : `${visual.bgClass} ${visual.borderClass} ${visual.textClass}`;
    const clocks = [{ label: t('clip.eventVideoTime'), value: displayTime(time) }];
    if (event.gameTimeSeconds != null && Number.isFinite(event.gameTimeSeconds) && event.gameTimeSeconds >= 0)
      clocks.push({ label: t('clip.matchLabel'), value: displayTime(event.gameTimeSeconds) });
    if (event.sourceOffsetSeconds != null && Math.abs(event.sourceOffsetSeconds - time) >= 0.005)
      clocks.push({ label: t('clip.eventSourceTime'), value: displayTime(event.sourceOffsetSeconds) });
    return { marker, name: title, clocks, Icon, tone, stage, kind: stage ? 'stage' : augment?.kind ?? shop?.kind ?? (upgrade ? 'upgrade' : visual.kind) };
  }), [markers, gameId, language, t]);

  if (!markers.length) return null;
  const rows = slots.reduce((max, { row }) => Math.max(max, row + 1), 1);
  const activeIndex = !disabled && anchor ? items.findIndex(({ marker }) => marker.event.id === anchor.id) : -1;
  const active = items[activeIndex];
  return <div className="tft-event-rail" data-testid="tft-replay-event-lane" data-layout="positioned" data-rows={rows}
    style={{ '--tft-event-hit': `${tftEventHitSize}px`,
      '--tft-event-row-height': `${tftEventRowHeight}px`, '--tft-event-rows': rows } as CSSProperties}>
    <div ref={rail} role="group" aria-label={t('clip.timelineEvents')} className="tft-event-rail__buttons"
      onKeyDown={e => {
        if (disabled || !['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(e.key) ||
            !(e.target instanceof HTMLButtonElement)) return;
        const buttons = Array.from(rail.current?.querySelectorAll<HTMLButtonElement>('button[data-event-jump]') ?? []);
        const index = buttons.indexOf(e.target);
        if (index < 0) return;
        e.preventDefault();
        e.stopPropagation();
        const next = e.key === 'Home' ? 0 : e.key === 'End' ? buttons.length - 1 :
          Math.max(0, Math.min(buttons.length - 1, index + (e.key === 'ArrowLeft' ? -1 : 1)));
        const button = buttons[next];
        if (button?.dataset.eventJump) {
          button.focus();
          focused.current = { id: button.dataset.eventJump, button };
          show(focused.current);
        }
      }}>
      {items.map((item, index) => {
        const { marker, name, clocks, Icon, tone, kind, stage } = item;
        const { event } = marker;
        const open = active === item;
        return <button key={event.id} type="button" aria-label={t('clip.eventJump', { name })}
          aria-describedby={open ? tooltipId : undefined} aria-description={open ? undefined : clockDescription(clocks)}
          disabled={disabled} data-event-jump={event.id} data-event-kind={kind} data-round-outcome={event.roundOutcome}
          data-round-kind={event.roundKind}
          aria-current={activeEventId === event.id ? 'time' : undefined}
          data-near-playhead={activeEventId === event.id ? 'true' : undefined}
          style={{ left: slots[index].x, top: slots[index].row * tftEventRowHeight }}
          className="tft-event-rail__button" onClick={() => onSelect(marker)}
          onPointerEnter={e => {
            if (disabled || e.pointerType === 'touch') return;
            hovered.current = { id: event.id, button: e.currentTarget };
            if (!dismissed.current && !focused.current) show(hovered.current);
          }}
          onPointerMove={e => {
            if (disabled || e.pointerType === 'touch' || (!e.movementX && !e.movementY)) return;
            if (dismissed.current || anchor?.button !== e.currentTarget) {
              hovered.current = { id: event.id, button: e.currentTarget };
              show(hovered.current);
            }
          }}
          onPointerLeave={e => {
            if (hovered.current?.button !== e.currentTarget) return;
            hovered.current = null;
            closeSoon();
          }}
          onFocus={e => {
            if (!e.currentTarget.matches(':focus-visible')) return;
            focused.current = { id: event.id, button: e.currentTarget };
            show(focused.current);
          }}
          onBlur={e => {
            if (focused.current?.button !== e.currentTarget) return;
            focused.current = null;
            closeSoon();
          }}>
          <span aria-hidden="true" className={`tft-event-rail__icon ${tone}`}>
            {stage ? <><span className="font-mono-stats">{stage}</span>
              {event.roundKind === 'pve' ? <span className="tft-event-rail__round-mode">PvE</span>
                : event.roundOutcome === 'win' ? <Check size={8} /> : event.roundOutcome === 'loss' ? <X size={8} />
                  : event.roundOutcome === 'draw' ? <Equal size={8} /> : null}</> : Icon ? <Icon size={12} fill={event.upgrade?.stars === 3 ? 'currentColor' : 'none'} />
              : <EventIcon eventType={event.eventType} label={event.label} gameId={gameId} size={12} />}
          </span>
        </button>;
      })}
    </div>
    {anchor && active && <TftEventTooltip id={tooltipId} anchor={anchor} name={active.name} clocks={active.clocks}
      layoutPosition={slots[activeIndex].x + slots[activeIndex].row / 100}
      onEnter={() => { inTooltip.current = true; cancelClose(); }}
      onLeave={() => { inTooltip.current = false; closeSoon(); }} />}
  </div>;
}
