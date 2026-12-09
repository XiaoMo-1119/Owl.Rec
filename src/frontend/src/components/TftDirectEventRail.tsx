import { useCallback, useEffect, useId, useLayoutEffect, useMemo, useRef, useState, type CSSProperties } from 'react';
import { createPortal } from 'react-dom';
import { ListChecks, RefreshCw, RotateCcw, Sparkles, Star, Store } from 'lucide-react';
import { formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import { formatEventLabel } from '../utils/eventLabels';
import { EventIcon, getEventVisual } from './EventIcon';
import type { ReplayMarker } from './tftAugmentReplayEvents';
import { packTftEventCenters, tftEventGap, tftEventHitSize } from './tftDirectEventLayout';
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
      const railRect = target.parentElement?.getBoundingClientRect();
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
      const scrubber = target.closest('.tft-event-rail')?.parentElement?.querySelector('.tft-compact-scrub');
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
    // Packing can move a marker after review hydration or an outer resize,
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

export function TftDirectEventRail({ markers, width, duration, activeEventId, disabled, gameId, onSelect }: {
  markers: readonly PositionedTftReplayMarker[];
  width: number;
  duration: number;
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
  const closeTimer = useRef<number | undefined>(undefined);
  const cancelClose = useCallback(() => window.clearTimeout(closeTimer.current), []);
  const show = (next: TooltipAnchor) => {
    cancelClose();
    inTooltip.current = false;
    setAnchor(next);
  };
  const closeSoon = () => {
    cancelClose();
    closeTimer.current = window.setTimeout(() => {
      if (!inTooltip.current) setAnchor(hovered.current ?? focused.current);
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
      hovered.current = null;
      focused.current = null;
      inTooltip.current = false;
      setAnchor(null);
    };
    window.addEventListener('keydown', escape, true);
    return () => window.removeEventListener('keydown', escape, true);
  }, [anchor, cancelClose]);

  const centers = useMemo(() => packTftEventCenters(markers.map(({ time }) => time), width, duration), [markers, width, duration]);
  const scrollLayout = centers === null;
  useEffect(() => {
    const buttons = rail.current;
    if (!scrollLayout || !buttons) return;
    const onWheel = (event: WheelEvent) => {
      // Keep native horizontal/diagonal trackpad scrolling and modified
      // gestures (including Ctrl/pinch zoom and Shift+wheel) untouched.
      if (!event.cancelable || event.defaultPrevented || event.ctrlKey || event.metaKey ||
          event.shiftKey || event.altKey) return;
      const mode = event.deltaMode;
      if (event.deltaX !== 0 || !Number.isFinite(event.deltaY) || event.deltaY === 0) return;
      const max = buttons.scrollWidth - buttons.clientWidth;
      if (max <= 0) return;
      const step = mode === WheelEvent.DOM_DELTA_LINE ? 16 : mode === WheelEvent.DOM_DELTA_PAGE ? buttons.clientWidth : 1;
      const left = buttons.scrollLeft;
      const next = Math.max(0, Math.min(max, left + event.deltaY * step));
      if (next === left) return;
      buttons.scrollLeft = next;
      if (buttons.scrollLeft !== left) event.preventDefault();
    };
    // React's delegated wheel listener is passive. Only the overflowing
    // icon group needs a cancellable listener, and only a moved rail consumes it.
    buttons.addEventListener('wheel', onWheel, { passive: false });
    return () => buttons.removeEventListener('wheel', onWheel);
  }, [scrollLayout]);
  const items = useMemo(() => markers.map(marker => {
    const { event, time } = marker;
    const visual = getEventVisual(event.eventType, event.label, gameId);
    const { augment, shop, upgrade } = event;
    const shopLabel = shop ? t(shop.kind === 'freeReroll' ? 'clip.eventFreeReroll' : 'clip.eventShopFrame') : '';
    const name = augment ? t(augment.kind === 'selected' ? 'clip.eventAugmentPicked' :
      augment.kind === 'replacement' ? 'clip.eventAugmentChanged' : 'clip.eventAugmentOffered',
      { stage: augment.stage, name: augment.name ?? '' }) : shop ? `${shop.stage ? `${shop.stage} ` : ''}${shopLabel}` : upgrade
      ? t('clip.eventUnitUpgrade', { name: upgrade.name, n: upgrade.stars }) : formatEventLabel(event.label, language, gameId);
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
    return { marker, name, clocks, Icon, tone, kind: augment?.kind ?? shop?.kind ?? (upgrade ? 'upgrade' : visual.kind) };
  }), [markers, gameId, language, t]);

  if (!markers.length) return null;
  const activeIndex = !disabled && anchor ? items.findIndex(({ marker }) => marker.event.id === anchor.id) : -1;
  const active = items[activeIndex];
  return <div className="tft-event-rail" data-testid="tft-replay-event-lane" data-layout={scrollLayout ? 'scroll' : 'positioned'}
    style={{ '--tft-event-hit': `${tftEventHitSize}px`, '--tft-event-gap': `${tftEventGap}px` } as CSSProperties}>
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
        buttons[next]?.focus();
      }}>
      {items.map((item, index) => {
        const { marker, name, clocks, Icon, tone, kind } = item;
        const { event } = marker;
        const open = active === item;
        return <button key={event.id} type="button" aria-label={t('clip.eventJump', { name })}
          aria-describedby={open ? tooltipId : undefined} aria-description={open ? undefined : clockDescription(clocks)}
          disabled={disabled} data-event-jump={event.id} data-event-kind={kind}
          aria-current={activeEventId === event.id ? 'time' : undefined}
          data-near-playhead={activeEventId === event.id ? 'true' : undefined}
          style={centers ? { left: centers[index] } : undefined}
          className="tft-event-rail__button" onClick={() => onSelect(marker)}
          onPointerEnter={e => {
            if (disabled || e.pointerType === 'touch') return;
            hovered.current = { id: event.id, button: e.currentTarget };
            show(hovered.current);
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
            {Icon ? <Icon size={12} fill={event.upgrade?.stars === 3 ? 'currentColor' : 'none'} />
              : <EventIcon eventType={event.eventType} label={event.label} gameId={gameId} size={12} />}
          </span>
        </button>;
      })}
    </div>
    {anchor && active && <TftEventTooltip id={tooltipId} anchor={anchor} name={active.name} clocks={active.clocks}
      layoutPosition={centers?.[activeIndex] ?? activeIndex * (tftEventHitSize + tftEventGap)}
      onEnter={() => { inTooltip.current = true; cancelClose(); }}
      onLeave={() => { inTooltip.current = false; closeSoon(); }} />}
  </div>;
}
