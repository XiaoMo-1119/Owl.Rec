import { useCallback, useEffect, useRef, type CSSProperties, type PointerEvent } from 'react';
import { formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import type { PositionedTftReplayMarker } from './TftDirectEventRail';
import './tftDirectEventRail.css';

export type TftReplayScrubControl = {
  identity: string;
  begin: () => ((resume: boolean) => void) | null;
  seek: (videoTime: number) => void;
};

type Gesture = {
  id: number;
  target: HTMLDivElement;
  touchStart?: { x: number; y: number };
  finish?: (resume: boolean) => void;
  frame?: number;
  lastTime?: number;
  nextTime?: number;
};

const touchSlop = 6;

export function TftReplayScrubber({ markers, duration, currentTime, activeEventId, disabled, control }: {
  markers: readonly PositionedTftReplayMarker[];
  duration: number;
  currentTime: number;
  activeEventId?: string;
  disabled: boolean;
  control: TftReplayScrubControl;
}) {
  const { t } = useI18n();
  const drag = useRef<Gesture | null>(null);
  const seek = useRef(control.seek);
  seek.current = control.seek;
  const total = Number.isFinite(duration) && duration > 0 ? duration : 0;
  const inactive = disabled || total === 0;
  const time = Math.min(total, Math.max(0, Number.isFinite(currentTime) ? currentTime : 0));
  const percent = (seconds: number) => `${total > 0 ? Math.min(100, Math.max(0, seconds / total * 100)) : 0}%`;

  const end = useCallback((resume: boolean) => {
    const gesture = drag.current;
    if (!gesture) return;
    drag.current = null;
    if (gesture.frame != null) cancelAnimationFrame(gesture.frame);
    if (gesture.target.hasPointerCapture(gesture.id)) gesture.target.releasePointerCapture(gesture.id);
    gesture.finish?.(resume);
  }, []);
  useEffect(() => {
    const blur = () => end(false);
    window.addEventListener('blur', blur);
    return () => {
      window.removeEventListener('blur', blur);
      end(false);
    };
  }, [end]);
  useEffect(() => { if (inactive) end(false); }, [inactive, end]);

  const activate = (gesture: Gesture) => {
    if (gesture.finish) return true;
    const finish = control.begin();
    if (!finish) { end(false); return false; }
    gesture.finish = finish;
    gesture.target.focus({ preventScroll: true });
    return true;
  };
  const timeAt = (gesture: Gesture, x: number) => {
    const { left, width } = gesture.target.getBoundingClientRect();
    return total * Math.min(1, Math.max(0, (x - left) / Math.max(1, width)));
  };
  const apply = (gesture: Gesture, time: number) => {
    if (time === gesture.lastTime) return;
    gesture.lastTime = time;
    seek.current(time);
  };
  const belongsTo = (event: PointerEvent<HTMLDivElement>) =>
    drag.current?.id === event.pointerId ? drag.current : null;
  const touchIntent = (gesture: Gesture, event: PointerEvent<HTMLDivElement>) => {
    const { x, y } = gesture.touchStart!;
    const dx = Math.abs(event.clientX - x), dy = Math.abs(event.clientY - y);
    return Math.max(dx, dy) < touchSlop ? 'tap' : dy > dx ? 'scroll' : 'scrub';
  };
  const clock = (seconds: number) => formatDuration(Math.round(seconds * 100) / 100);

  return <div className="tft-compact-scrub" data-testid="tft-replay-scrubber"
    role="slider" tabIndex={inactive ? -1 : 0} aria-disabled={inactive || undefined}
    aria-label={t('clip.videoTimeline')} aria-valuemin={0} aria-valuemax={total} aria-valuenow={time}
    aria-valuetext={`${clock(time)} / ${clock(total)}`}
    style={{ '--tft-scrub-progress': percent(time) } as CSSProperties}
    onPointerDown={event => {
      if (inactive || drag.current || !event.isPrimary || event.button !== 0) return;
      event.preventDefault();
      const gesture: Gesture = { id: event.pointerId, target: event.currentTarget };
      drag.current = gesture;
      event.currentTarget.setPointerCapture(event.pointerId);
      if (event.pointerType === 'touch') {
        // A vertical touch gesture remains native page scroll; only a tap or
        // clearly horizontal drag is allowed to start a seek.
        gesture.touchStart = { x: event.clientX, y: event.clientY };
      } else if (activate(gesture)) apply(gesture, timeAt(gesture, event.clientX));
    }}
    onPointerMove={event => {
      const gesture = belongsTo(event);
      if (!gesture) return;
      if (event.pointerType === 'mouse' && (event.buttons & 1) === 0) { end(true); return; }
      if (!gesture.finish && gesture.touchStart) {
        const intent = touchIntent(gesture, event);
        if (intent === 'tap') return;
        if (intent === 'scroll') { end(false); return; }
        if (!activate(gesture)) return;
      }
      gesture.nextTime = timeAt(gesture, event.clientX);
      if (gesture.frame == null) gesture.frame = requestAnimationFrame(() => {
        gesture.frame = undefined;
        if (drag.current === gesture && gesture.nextTime != null) apply(gesture, gesture.nextTime);
      });
    }}
    onPointerUp={event => {
      const gesture = belongsTo(event);
      if (!gesture) return;
      if (!gesture.finish && gesture.touchStart && touchIntent(gesture, event) === 'scroll') { end(false); return; }
      if (activate(gesture)) apply(gesture, timeAt(gesture, event.clientX));
      end(true);
    }}
    onPointerCancel={event => { if (belongsTo(event)) end(true); }}
    onLostPointerCapture={event => { if (belongsTo(event)) end(true); }}
    onKeyDown={event => {
      if (inactive || drag.current || event.ctrlKey || event.altKey || event.metaKey) return;
      const step = event.shiftKey ? 5 : 1;
      const next = event.key === 'ArrowRight' || event.key === 'ArrowUp' ? time + step
        : event.key === 'ArrowLeft' || event.key === 'ArrowDown' ? time - step
        : event.key === 'PageUp' ? time + total / 10 : event.key === 'PageDown' ? time - total / 10
        : event.key === 'Home' ? 0 : event.key === 'End' ? total : null;
      if (next === null) return;
      event.preventDefault();
      event.stopPropagation();
      seek.current(Math.min(total, Math.max(0, next)));
    }}>
    <div aria-hidden="true" className="tft-compact-scrub__track">
      {markers.map(({ event, time }) => <i key={event.id} data-active-event-tick={event.id === activeEventId ? 'true' : undefined}
        style={{ left: percent(time) }} />)}
    </div>
    <span aria-hidden="true" className="tft-compact-scrub__playhead" />
  </div>;
}
