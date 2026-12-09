import { useEffect, useId, useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { useI18n } from '../i18n';
import type { TftFinalTrait } from '../types/models';
import { tftTraitBadgeCount } from './tftReviewPresentation';
import { getTftTraitReference, tftReferenceBasis } from './tftOfficialTraitReference';
import { TftTraitEffectTable } from './TftTraitEffectTable';
import { findContentTrait, type TftContentReference } from './tftContentReference';

const gap = 6;
const margin = 8;

type TftTraitInfoBadgeProps = {
  trait: TftFinalTrait;
  recordedSet?: number | null;
  content?: TftContentReference | null;
  className: string;
  children: ReactNode;
  open: boolean;
  onOpen: () => void;
  onClose: () => void;
} & (
  | { intent?: 'seek'; canSeek: boolean; onSeek: (seconds: number) => void }
  | { intent: 'inspect'; canSeek?: never; onSeek?: never }
);

export function TftTraitInfoBadge({ trait, recordedSet, content, className, children, open, onOpen, onClose, intent, canSeek, onSeek }: TftTraitInfoBadgeProps) {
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
  const inspect = intent === 'inspect';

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
    const outside = (event: PointerEvent) => {
      const target = event.target;
      if (target instanceof Node && !trigger.current?.contains(target) && !bubble.current?.contains(target)) {
        cancelTimer();
        closeRef.current();
      }
    };

    place();
    window.addEventListener('resize', place);
    // Match both the main scroll area and the standalone review window.
    window.addEventListener('scroll', place, true);
    window.addEventListener('keydown', escape, true);
    if (inspect) window.addEventListener('pointerdown', outside, true);
    const observer = new ResizeObserver(place);
    if (bubble.current) observer.observe(bubble.current);
    return () => {
      observer.disconnect();
      window.removeEventListener('resize', place);
      window.removeEventListener('scroll', place, true);
      window.removeEventListener('keydown', escape, true);
      if (inspect) window.removeEventListener('pointerdown', outside, true);
    };
  }, [open, inspect]);

  const count = tftTraitBadgeCount(trait);
  const packed = findContentTrait(content, trait.apiName, language);
  const source = packed && content ? t('tftTraits.dataReference', { set: content.setNumber, patch: content.gamePatch, rev: content.revision }) : undefined;
  const basis = inspect ? (packed ? packed.effects?.basis : tftReferenceBasis(trait.apiName, recordedSet)) : undefined;
  const countLabel = basis === 'related' ? t('tftTraits.relatedEffect')
    : count === null || basis === 'unique' ? t('tftTraits.uniqueTrait')
    : basis === 'stars' ? t('tftTraits.starThreshold')
    : count === '?' ? t('tftTraits.countUnknown') : t('tftTraits.tooltipCount', { n: count });
  // Library lists may contain many visible traits. Only mount the currently
  // inspected tooltip; the playback variant keeps its existing full semantics.
  const reference = !inspect || open ? packed ?? getTftTraitReference(trait.apiName, language, recordedSet) : null;
  const breakpoints = reference?.breakpoints ?? [];
  const effects = inspect || packed ? reference?.effects : null;
  const description = packed ? (packed.effects?.intro || packed.description)
    : effects?.intro ?? reference?.description ?? t('tftTraits.descriptionUnavailable');
  return (
    <>
      <button
        ref={trigger}
        type="button"
        aria-label={inspect ? `${trait.name} · ${countLabel}` : trait.name}
        aria-describedby={!inspect || open ? id : undefined}
        aria-disabled={inspect ? undefined : !canSeek}
        onClick={event => {
          if (inspect) {
            event.stopPropagation();
            onOpen();
          } else if (canSeek) onSeek?.(trait.offsetSeconds);
        }}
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
        onKeyDown={event => {
          const target = bubble.current;
          if (!inspect || !open || !target || target.scrollHeight <= target.clientHeight) return;
          // Keep focus on the inspected icon (Tab still moves to the next
          // icon); allow reading a long, clamped tooltip without a mouse.
          const amount = event.key === 'ArrowUp' ? -32 : event.key === 'ArrowDown' ? 32
            : event.key === 'PageUp' ? -target.clientHeight : event.key === 'PageDown' ? target.clientHeight : 0;
          if (amount) {
            event.preventDefault();
            target.scrollTop += amount;
          } else if (event.key === 'Home' || event.key === 'End') {
            event.preventDefault();
            target.scrollTop = event.key === 'Home' ? 0 : target.scrollHeight;
          }
        }}
        className={className}
      >
        {children}
      </button>
      {(!inspect || open) && createPortal(
        <div
          ref={bubble}
          id={id}
          role="tooltip"
          hidden={!open}
          style={position ?? { visibility: 'hidden' }}
          className={`fixed z-[90] max-h-[min(20rem,60vh)] overflow-y-auto rounded-lg border border-[#7781A6]/50 bg-[#151C2B] text-[#E8E8E8] shadow-[0_6px_18px_rgba(0,0,0,0.35)] [overflow-wrap:anywhere] ${inspect
            ? 'w-[min(19.5rem,calc(100vw-16px))] px-2.5 py-2 text-xs leading-relaxed'
            : 'w-[min(19rem,calc(100vw-16px))] p-3 text-[11px] leading-relaxed'}`}
          onClick={inspect ? event => event.stopPropagation() : undefined}
          onPointerEnter={() => { inBubble.current = true; cancelTimer(); }}
          onPointerLeave={() => { inBubble.current = false; closeSoon(); }}
        >
          <div className={inspect ? 'flex flex-wrap items-baseline justify-between gap-x-2 gap-y-0.5' : undefined}>
            <p className={inspect ? 'text-[13px] font-semibold text-white' : 'font-semibold text-white'}>{trait.name}</p>
            {inspect && <span className="rounded bg-white/[0.065] px-1.5 text-[10px] font-medium text-[#C2CFEB]">{countLabel}</span>}
          </div>
          {description && <p className="mt-1 whitespace-pre-line text-[#CDCECF]">{description}</p>}
          {effects && <TftTraitEffectTable effects={effects} trait={trait} recordedSet={recordedSet} contentCaption={source} />}
          <ul className={inspect
            ? 'mt-1 flex flex-wrap gap-x-3 gap-y-0.5 text-[11px] text-[#AFC0E6] empty:hidden'
            : 'mt-2 flex flex-wrap gap-x-3 gap-y-0.5 border-t border-white/10 pt-1.5 text-[#AFC0E6]'}>
            {!inspect && <li>{countLabel}</li>}
            {!effects && count !== null && breakpoints.length > 0 && <li>{t(source ? 'tftTraits.dataThresholds' : 'tftTraits.referenceBreakpoints', { n: breakpoints.join(' / ') })}</li>}
            {count !== null && basis === undefined && (trait.nextBreakpoint ?? 0) > 0 &&
              <li>{t('tftTraits.tooltipNextBreakpoint', { n: trait.nextBreakpoint! })}</li>}
            {trait.source === 'deduced' && <li>{t('tftTraits.sourceDeduced')}</li>}
          </ul>
          {reference && <p className="mt-1 text-[10px] text-[#A8AFBE]">{source ?? t(effects ? 'tftTraits.effectReference'
            : inspect && breakpoints.length > 1 ? 'tftTraits.effectNumbersNotVerified' : 'tftTraits.referenceSource')}</p>}
        </div>,
        document.body,
      )}
    </>
  );
}
