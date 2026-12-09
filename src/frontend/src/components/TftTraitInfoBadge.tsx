import { useEffect, useId, useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { useI18n } from '../i18n';
import type { TftFinalTrait } from '../types/models';
import { tftTraitBadgeCount } from './tftReviewPresentation';

const gap = 6;
const margin = 8;

interface TftTraitInfoBadgeProps {
  trait: TftFinalTrait;
  className: string;
  children: ReactNode;
  open: boolean;
  onOpen: () => void;
  onClose: () => void;
  canSeek: boolean;
  onSeek: (seconds: number) => void;
}

export function TftTraitInfoBadge({ trait, className, children, open, onOpen, onClose, canSeek, onSeek }: TftTraitInfoBadgeProps) {
  const { t, language } = useI18n();
  const id = useId();
  const trigger = useRef<HTMLButtonElement>(null);
  const bubble = useRef<HTMLDivElement>(null);
  const hovered = useRef(false);
  const inBubble = useRef(false);
  const focused = useRef(false);
  const closeTimer = useRef<number | undefined>(undefined);
  const closeRef = useRef(onClose);
  closeRef.current = onClose;
  const [position, setPosition] = useState<{ top: number; left: number } | null>(null);

  const cancelTimer = () => {
    window.clearTimeout(closeTimer.current);
    closeTimer.current = undefined;
  };
  const closeSoon = () => {
    cancelTimer();
    // Allow the pointer to cross the small gap between badge and tooltip.
    closeTimer.current = window.setTimeout(() => {
      if (!hovered.current && !inBubble.current && !focused.current) closeRef.current();
    }, 110);
  };

  useEffect(() => () => window.clearTimeout(closeTimer.current), []);
  useLayoutEffect(() => {
    if (!open) {
      inBubble.current = false;
      setPosition(null);
      return;
    }

    const place = () => {
      const anchor = trigger.current?.getBoundingClientRect();
      const size = bubble.current?.getBoundingClientRect();
      if (!anchor || !size) return;
      const width = document.documentElement.clientWidth;
      const height = document.documentElement.clientHeight;
      if (anchor.bottom <= 0 || anchor.top >= height || anchor.right <= 0 || anchor.left >= width) {
        closeRef.current();
        setPosition(null);
        return;
      }
      const above = anchor.top - margin;
      const below = height - anchor.bottom - margin;
      const preferredTop = above >= size.height + gap || above > below
        ? anchor.top - gap - size.height
        : anchor.bottom + gap;
      setPosition({
        top: Math.max(margin, Math.min(preferredTop, height - margin - size.height)),
        left: Math.max(margin, Math.min(anchor.left + (anchor.width - size.width) / 2, width - margin - size.width)),
      });
    };

    const escape = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      event.preventDefault();
      event.stopPropagation();
      closeRef.current();
    };

    place();
    window.addEventListener('resize', place);
    // Match both the main scroll area and the standalone review window.
    window.addEventListener('scroll', place, true);
    window.addEventListener('keydown', escape, true);
    const observer = new ResizeObserver(place);
    if (bubble.current) observer.observe(bubble.current);
    return () => {
      observer.disconnect();
      window.removeEventListener('resize', place);
      window.removeEventListener('scroll', place, true);
      window.removeEventListener('keydown', escape, true);
    };
  }, [open]);

  const count = tftTraitBadgeCount(trait);
  const breakpoints = Array.from(new Set((trait.breakpoints ?? [])
    .filter(n => Number.isInteger(n) && n > 0))).sort((a, b) => a - b);
  const locale = trait.descriptionLocale?.replaceAll('_', '-').toLowerCase();
  const description = !locale || locale === language.toLowerCase() ? trait.description?.trim() : null;
  const source = [trait.descriptionSource, trait.descriptionVersion].map(value => value?.trim()).filter(Boolean).join(' · ');
  return (
    <>
      <button
        ref={trigger}
        type="button"
        aria-label={trait.name}
        aria-describedby={id}
        aria-disabled={!canSeek}
        onClick={() => { if (canSeek) onSeek(trait.offsetSeconds); }}
        onPointerEnter={event => {
          if (event.pointerType === 'touch') return;
          hovered.current = true;
          cancelTimer();
          onOpen();
        }}
        onPointerLeave={() => { hovered.current = false; closeSoon(); }}
        onFocus={() => {
          focused.current = true;
          cancelTimer();
          onOpen();
        }}
        onBlur={() => { focused.current = false; closeSoon(); }}
        className={className}
      >
        {children}
      </button>
      {createPortal(
        <div
          ref={bubble}
          id={id}
          role="tooltip"
          hidden={!open}
          style={position ?? { visibility: 'hidden' }}
          className="fixed z-[90] max-h-[min(20rem,60vh)] w-[min(19rem,calc(100vw-16px))] overflow-y-auto rounded-lg border border-[#7781A6]/50 bg-[#151C2B] p-3 text-[11px] leading-relaxed text-[#E8E8E8] shadow-[0_6px_18px_rgba(0,0,0,0.35)] [overflow-wrap:anywhere]"
          onPointerEnter={() => { inBubble.current = true; cancelTimer(); }}
          onPointerLeave={() => { inBubble.current = false; closeSoon(); }}
        >
          <p className="font-semibold text-white">{trait.name}</p>
          <p className="mt-1 whitespace-pre-line text-[#CDCECF]">{description || t('tftTraits.descriptionUnavailable')}</p>
          <ul className="mt-2 flex flex-wrap gap-x-3 gap-y-0.5 border-t border-white/10 pt-1.5 text-[#AFC0E6]">
            <li>{count === null ? t('tftTraits.uniqueTrait')
              : count === '?' ? t('tftTraits.countUnknown') : t('tftTraits.tooltipCount', { n: count })}</li>
            {count !== null && breakpoints.length > 0 && <li>{t('tftTraits.tooltipBreakpoints', { n: breakpoints.join(' / ') })}</li>}
            {count !== null && (trait.nextBreakpoint ?? 0) > 0 && <li>{t('tftTraits.tooltipNextBreakpoint', { n: trait.nextBreakpoint! })}</li>}
            {trait.source === 'deduced' && <li>{t('tftTraits.sourceDeduced')}</li>}
          </ul>
          {description && source && <p className="mt-1 text-[10px] text-[#A8AFBE]">{t('tftTraits.tooltipSource', { source })}</p>}
        </div>,
        document.body,
      )}
    </>
  );
}
