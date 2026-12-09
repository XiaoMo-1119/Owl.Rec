import { useLayoutEffect, useRef, useState, type RefObject } from 'react';

const idleMs = 2400;

/** Auto-hide only for this player's Fullscreen API element (also used by the Windows host). */
export function useVideoFullscreenControls(
  playerRef: RefObject<HTMLDivElement | null>,
  controlsRef: RefObject<HTMLDivElement | null>,
  videoRef: RefObject<HTMLVideoElement | null>,
  keepVisible: boolean,
  source: string,
) {
  const [fullscreen, setFullscreen] = useState(false);
  const [idle, setIdle] = useState(false);
  const heldRef = useRef(keepVisible);
  const wakeRef = useRef<(() => void) | null>(null);
  const pointerKind = useRef<string>('mouse');
  const pointerFocus = useRef<Element | null>(null);

  useLayoutEffect(() => {
    const player = playerRef.current;
    if (!player) return;
    const markPointerFocus = (e: PointerEvent) => {
      // Capture the button press that actually entered fullscreen, before its event fires.
      pointerKind.current = e.pointerType;
      // Keep the focusable control, not an icon which may be replaced on entry.
      pointerFocus.current = e.target instanceof Element
        ? e.target.closest('button, input, select, textarea, [tabindex]') : null;
    };
    const markKeyboardFocus = () => { pointerFocus.current = null; };
    const syncFullscreen = () => {
      setFullscreen(document.fullscreenElement === player);
      setIdle(false);
    };
    syncFullscreen();
    document.addEventListener('fullscreenchange', syncFullscreen);
    player.addEventListener('pointerdown', markPointerFocus, true);
    player.addEventListener('keydown', markKeyboardFocus, true);
    return () => {
      document.removeEventListener('fullscreenchange', syncFullscreen);
      player.removeEventListener('pointerdown', markPointerFocus, true);
      player.removeEventListener('keydown', markKeyboardFocus, true);
    };
  }, [playerRef]);

  useLayoutEffect(() => {
    heldRef.current = keepVisible;
    wakeRef.current?.();
  }, [keepVisible, source]);

  useLayoutEffect(() => {
    const player = playerRef.current;
    const controls = controlsRef.current;
    const video = videoRef.current;
    if (!fullscreen || !player || !controls || !video) return;

    let timer: number | undefined;
    const pressed = new Set<number>();
    const clear = () => { window.clearTimeout(timer); timer = undefined; };
    const canHide = () => document.fullscreenElement === player && !heldRef.current &&
      !video.paused && !video.ended && !video.seeking && video.readyState >= HTMLMediaElement.HAVE_FUTURE_DATA && !pressed.size;
    const wake = () => {
      clear();
      setIdle(false);
      if (canHide()) timer = window.setTimeout(hide, idleMs);
    };
    const hide = () => {
      timer = undefined;
      if (!canHide() || (pointerKind.current !== 'touch' && controls.matches(':hover'))) return;
      const focus = document.activeElement;
      if (focus instanceof HTMLElement && controls.contains(focus)) {
        // A click leaves DOM focus on a button even after the mouse returns to the film.
        // Keyboard focus or an edit stays visible; never leave an invisible focused control.
        // Chromium can keep :focus-visible on a range we explicitly focused during
        // a pointer drag. Only release that exact pointer-origin focus, never keyboard focus.
        if (!pointerFocus.current || !focus.contains(pointerFocus.current) ||
            (focus.matches(':focus-visible') && !focus.matches('input[type="range"]'))) return;
        focus.blur();
        if (controls.contains(document.activeElement)) return;
        clear(); // focusout may have rearmed the timer synchronously.
      }
      setIdle(true);
    };

    const pointerWake = (e: PointerEvent) => {
      // A release outside the window may not dispatch pointerup to the player.
      if (e.type === 'pointermove' && e.buttons === 0) pressed.delete(e.pointerId);
      pointerKind.current = e.pointerType;
      wake();
    };
    const pointerDown = (e: PointerEvent) => { pressed.add(e.pointerId); pointerWake(e); };
    const pointerReleased = (e: PointerEvent) => { if (pressed.delete(e.pointerId)) pointerWake(e); };
    const keyWake = () => { pointerFocus.current = null; wake(); };
    const lostWindowFocus = () => { pressed.clear(); wake(); };
    const mediaEvents = ['play', 'playing', 'waiting', 'pause', 'seeking', 'seeked', 'ended', 'emptied', 'error'];
    const pointerEvents = ['pointerenter', 'pointerleave', 'pointermove'] as const;
    for (const event of pointerEvents) player.addEventListener(event, pointerWake);
    for (const event of mediaEvents) video.addEventListener(event, wake);
    player.addEventListener('pointerdown', pointerDown, true);
    controls.addEventListener('focusin', wake);
    controls.addEventListener('focusout', wake);
    document.addEventListener('pointerup', pointerReleased, true);
    document.addEventListener('pointercancel', pointerReleased, true);
    document.addEventListener('keydown', keyWake, true);
    window.addEventListener('blur', lostWindowFocus);
    window.addEventListener('focus', wake);
    wakeRef.current = wake;
    wake();
    return () => {
      clear();
      wakeRef.current = null;
      for (const event of pointerEvents) player.removeEventListener(event, pointerWake);
      for (const event of mediaEvents) video.removeEventListener(event, wake);
      player.removeEventListener('pointerdown', pointerDown, true);
      controls.removeEventListener('focusin', wake);
      controls.removeEventListener('focusout', wake);
      document.removeEventListener('pointerup', pointerReleased, true);
      document.removeEventListener('pointercancel', pointerReleased, true);
      document.removeEventListener('keydown', keyWake, true);
      window.removeEventListener('blur', lostWindowFocus);
      window.removeEventListener('focus', wake);
    };
  }, [fullscreen, playerRef, controlsRef, videoRef]);

  return { fullscreen, controlsHidden: fullscreen && idle && !keepVisible };
}
