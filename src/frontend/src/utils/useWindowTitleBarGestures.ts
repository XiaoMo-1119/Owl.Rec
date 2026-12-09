import { useRef } from 'react';
import type { MouseEvent, PointerEvent } from 'react';
import { api } from '../api/bridge';

const dragThreshold = 4;
const noCaption = 'button, a, input, select, textarea, label, summary, [role="button"], [role="link"], [contenteditable], [data-no-drag]';

function isCaption(target: EventTarget | null) {
  return target instanceof Element && !target.closest(noCaption);
}

/** A native caption drag consumes the mouse-up, so don't start it on the first tap. */
export function useWindowTitleBarGestures() {
  const pressed = useRef<{ id: number; x: number; y: number } | null>(null);
  const taps = useRef(0);
  const cancel = () => { pressed.current = null; taps.current = 0; };

  return {
    onPointerDown(event: PointerEvent<HTMLElement>) {
      if (event.button !== 0 || !event.isPrimary || event.pointerType !== 'mouse' || !isCaption(event.target)) {
        cancel();
        return;
      }
      pressed.current = { id: event.pointerId, x: event.clientX, y: event.clientY };
    },
    onPointerMove(event: PointerEvent<HTMLElement>) {
      const start = pressed.current;
      if (!start || start.id !== event.pointerId) return;
      if (event.buttons !== 1) {
        cancel();
        return;
      }
      if (Math.max(Math.abs(event.clientX - start.x), Math.abs(event.clientY - start.y)) < dragThreshold) return;
      cancel();
      void api.startWindowDrag();
    },
    onPointerUp(event: PointerEvent<HTMLElement>) {
      if (pressed.current?.id !== event.pointerId) return;
      pressed.current = null;
      taps.current = event.button === 0 && isCaption(event.target) ? Math.min(taps.current + 1, 2) : 0;
    },
    onPointerLeave: cancel,
    onPointerCancel: cancel,
    onDoubleClick(event: MouseEvent<HTMLElement>) {
      const shouldToggle = taps.current === 2 && event.button === 0 && isCaption(event.target);
      cancel();
      if (shouldToggle) void api.maximizeWindow();
    },
  };
}
