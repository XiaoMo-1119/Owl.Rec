import { useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';

type Tip = { anchor: HTMLElement; text: string; portal: Element };

export function OwlHoverTips() {
  const id = useId();
  const bubble = useRef<HTMLDivElement>(null);
  const [tip, setTip] = useState<Tip | null>(null);

  useLayoutEffect(() => {
    if (!tip || !bubble.current) return;
    const { width, height } = bubble.current.getBoundingClientRect();
    const rect = tip.anchor.getBoundingClientRect();
    const gap = 6;
    const margin = 8;
    const left = Math.max(margin, Math.min(rect.left, window.innerWidth - width - margin));
    const below = rect.bottom + gap;
    const above = rect.top - height - gap;
    const top = Math.max(margin, Math.min(below + height <= window.innerHeight - margin ? below : above,
      window.innerHeight - height - margin));
    Object.assign(bubble.current.style, { left: `${left}px`, top: `${top}px`, visibility: 'visible' });
  }, [tip]);

  useEffect(() => {
    let timer: number | undefined;
    let target: HTMLElement | null = null;
    const hide = () => {
      window.clearTimeout(timer);
      target = null;
      setTip(null);
    };
    const pointerOver = (event: PointerEvent) => {
      if (event.pointerType === 'touch') return;
      const anchor = event.target instanceof Element ? event.target.closest<HTMLElement>('[data-owl-tip], [data-library-tip]') : null;
      if (target === anchor) return;
      hide();
      // The library card overlay still handles its own clipped labels and detailed summaries.
      const text = anchor?.dataset.owlTip?.trim();
      if (!anchor || !text) return;
      target = anchor;
      timer = window.setTimeout(() => {
        if (!anchor.isConnected || target !== anchor) return;
        const portal = anchor.closest('dialog:modal') ?? document.fullscreenElement ?? document.body;
        setTip({ anchor, text: anchor.dataset.owlTip?.trim() || text, portal });
      }, 350);
    };
    const pointerOut = (event: PointerEvent) => {
      if (target && (!(event.relatedTarget instanceof Node) || !target.contains(event.relatedTarget))) hide();
    };
    const onKey = (event: KeyboardEvent) => { if (event.key === 'Escape') hide(); };
    document.addEventListener('pointerover', pointerOver, true);
    document.addEventListener('pointerout', pointerOut, true);
    document.addEventListener('pointerdown', hide, true);
    document.addEventListener('scroll', hide, true);
    document.addEventListener('fullscreenchange', hide);
    window.addEventListener('resize', hide);
    window.addEventListener('blur', hide);
    window.addEventListener('keydown', onKey);
    return () => {
      window.clearTimeout(timer);
      document.removeEventListener('pointerover', pointerOver, true);
      document.removeEventListener('pointerout', pointerOut, true);
      document.removeEventListener('pointerdown', hide, true);
      document.removeEventListener('scroll', hide, true);
      document.removeEventListener('fullscreenchange', hide);
      window.removeEventListener('resize', hide);
      window.removeEventListener('blur', hide);
      window.removeEventListener('keydown', onKey);
    };
  }, []);

  return tip && createPortal(
    <div ref={bubble} id={id} role="tooltip" data-owl-hover-tip className="owl-hover-surface pointer-events-none fixed z-[20000] w-max max-w-[min(300px,calc(100vw-16px))] max-h-[40vh] overflow-hidden whitespace-pre-line break-words rounded-md px-2 py-1 text-xs text-[#EDF1FC] shadow-lg"
      style={{ visibility: 'hidden' }}>{tip.text}</div>,
    tip.portal,
  );
}
