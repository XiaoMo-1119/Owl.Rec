import { useEffect, useId, useRef, useState } from 'react';
import { createPortal } from 'react-dom';

// Native title tooltips draw an unstyleable system frame in WebView2. Use one overlay for
// card controls; other components retain their own interactive/rich tooltips and focus rings.
export function LibraryCardTips() {
  const id = useId();
  const anchor = useRef<HTMLSpanElement>(null);
  const [tip, setTip] = useState<{ text: string; x: number; y: number; above: boolean } | null>(null);
  useEffect(() => {
    const root = anchor.current?.closest('.library-page');
    if (!root) return;
    let timer: number | undefined, target: HTMLElement | null = null, described = false;
    function hide() {
      clearTimeout(timer);
      if (target && described) {
        const rest = (target.getAttribute('aria-describedby') || '').split(/\s+/).filter(k => k && k !== id);
        if (rest.length) target.setAttribute('aria-describedby', rest.join(' ')); else target.removeAttribute('aria-describedby');
      }
      target = null; described = false; setTip(null);
    }
    function show(e: Event) {
      const el = e.target instanceof Element ? e.target.closest<HTMLElement>('[data-library-tip]') : null;
      if (el === target) return;
      hide();
      if (!el || !root!.contains(el)) return;
      const text = el.dataset.libraryTip?.trim();
      if (!text || (el.dataset.tipClipped === 'true' && el.scrollWidth <= el.clientWidth + 1)) return;
      target = el;
      timer = window.setTimeout(() => {
        if (!el.isConnected) return;
        const r = el.getBoundingClientRect(), above = r.bottom + 110 > window.innerHeight && r.top > 80;
        setTip({ text, x: Math.max(8, Math.min(r.left, window.innerWidth - Math.min(300, window.innerWidth - 16) - 8)),
          y: above ? r.top - 5 : r.bottom + 5, above });
        el.setAttribute('aria-describedby', [el.getAttribute('aria-describedby'), id].filter(Boolean).join(' '));
        described = true;
      }, e.type === 'focusin' ? 100 : 350);
    }
    function out(e: Event) {
      const next = (e as FocusEvent | PointerEvent).relatedTarget;
      if (!target || !(next instanceof Node) || !target.contains(next)) hide();
    }
    function key(e: KeyboardEvent) { if (e.key === 'Escape') hide(); }
    root.addEventListener('pointerover', show); root.addEventListener('pointerout', out);
    root.addEventListener('focusin', show); root.addEventListener('focusout', out);
    root.addEventListener('scroll', hide, true); window.addEventListener('resize', hide);
    window.addEventListener('keydown', key);
    return () => {
      hide(); root.removeEventListener('pointerover', show); root.removeEventListener('pointerout', out);
      root.removeEventListener('focusin', show); root.removeEventListener('focusout', out);
      root.removeEventListener('scroll', hide, true); window.removeEventListener('resize', hide);
      window.removeEventListener('keydown', key);
    };
  }, [id]);
  return <><span ref={anchor} hidden />{tip && createPortal(
    <div id={id} role="tooltip" className="pointer-events-none fixed z-[160] max-h-[40vh] overflow-hidden whitespace-pre-line break-words rounded-md bg-[#1B2130] px-2 py-1 text-xs text-[#EDF1FC] shadow-lg"
      style={{ maxWidth: 'min(300px, calc(100vw - 16px))', left: tip.x, top: tip.y, transform: tip.above ? 'translateY(-100%)' : undefined }}>
      {tip.text}
    </div>, document.body)}</>;
}
