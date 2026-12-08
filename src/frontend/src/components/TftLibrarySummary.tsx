import { useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { Ellipsis, Star } from 'lucide-react';
import { useI18n } from '../i18n';
import type { TftBoardUnit, TftFinalTrait } from '../types/models';

type SummaryProps = {
  units: readonly TftBoardUnit[];
  traits: readonly TftFinalTrait[];
  setNumber?: number | null;
};

const margin = 8;
const gap = 6;

function readableGameId(id: string) {
  return id.replace(/^(?:DA_(?:\d+_)?|TFT\d*_)(?:Item_)?/i, '')
    .replace(/^Item_/, '').replace(/_/g, ' ').replace(/([a-z])([A-Z])/g, '$1 $2').trim() || id;
}

function displayChampionId(id: string, setNumber?: number | null) {
  const setSuffix = setNumber && setNumber > 0 ? String(setNumber) : null;
  const safeId = /^DA_/i.test(id) && setSuffix && id.endsWith(setSuffix)
    ? id.slice(0, -setSuffix.length) : id;
  return readableGameId(safeId);
}

function tierClass(style: number) {
  if (style >= 4) return 'border-fuchsia-300/40 bg-fuchsia-300/10 text-fuchsia-100';
  if (style === 3) return 'border-amber-300/45 bg-amber-300/10 text-amber-100';
  if (style === 2) return 'border-slate-300/30 bg-slate-300/10 text-slate-100';
  if (style === 1) return 'border-[#B88662]/45 bg-[#B88662]/12 text-[#FFD1AF]';
  return 'border-white/[0.10] bg-white/[0.04] text-[#CDCECF]';
}

function ChampionName({ unit, setNumber, compact }: { unit: TftBoardUnit; setNumber?: number | null; compact?: boolean }) {
  const { t } = useI18n();
  const name = displayChampionId(unit.championId, setNumber);
  return (
    <span className={'flex min-w-0 items-center ' + (compact ? 'gap-0.5 text-[10px]' : 'gap-1.5 text-xs')}>
      <span className={compact ? 'min-w-0 grow truncate' : 'min-w-0 font-semibold [overflow-wrap:anywhere]'} title={name}>{name}</span>
      <span aria-label={t('library.tftFinalBoardStars', { n: unit.stars })} className="ml-auto inline-flex shrink-0 items-center gap-px font-mono-stats text-[#FFD47D]">
        <span>{unit.stars}</span><Star aria-hidden="true" className="size-2.5 fill-current" />
      </span>
    </span>
  );
}

export function TftLibrarySummary({ units, traits, setNumber }: SummaryProps) {
  const { t } = useI18n();
  const [width, setWidth] = useState(0);
  const [peek, setPeek] = useState(false);
  const [pinned, setPinned] = useState(false);
  const [geometry, setGeometry] = useState<{ left: number; top: number } | null>(null);
  const wrapper = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const panel = useRef<HTMLElement>(null);
  const timer = useRef<number | undefined>(undefined);
  const anchorHover = useRef(false);
  const panelHover = useRef(false);
  const anchorFocus = useRef(false);
  const focusPanel = useRef(false);
  const id = useId();
  const titleId = id + '-title';
  const screenSummaryId = id + '-text';
  const total = units.length + traits.length;
  const visibleSlots = Math.max(0, Math.floor((width - 32) / 58));
  const hidden = Math.max(0, traits.length - visibleSlots) + Math.max(0, units.length - visibleSlots);
  const open = total > 0 && (pinned || peek);

  const clear = () => window.clearTimeout(timer.current);
  const hide = () => { clear(); setPeek(false); setPinned(false); };
  const closeSoon = () => {
    clear();
    timer.current = window.setTimeout(() => {
      if (!anchorHover.current && !panelHover.current && !anchorFocus.current) setPeek(false);
    }, 130);
  };
  const peekNow = () => { clear(); setPeek(true); };

  useLayoutEffect(() => {
    const element = wrapper.current;
    if (!element) return;
    const measure = () => setWidth(Math.floor(element.getBoundingClientRect().width));
    const watcher = new ResizeObserver(measure);
    measure();
    watcher.observe(element);
    return () => watcher.disconnect();
  }, []);

  useEffect(() => () => window.clearTimeout(timer.current), []);

  useLayoutEffect(() => {
    if (!open) { panelHover.current = false; setGeometry(null); return; }
    const place = () => {
      const anchor = button.current?.getBoundingClientRect();
      const box = panel.current?.getBoundingClientRect();
      if (!anchor || !box) return;
      const w = document.documentElement.clientWidth;
      const h = document.documentElement.clientHeight;
      if (anchor.bottom <= 0 || anchor.top >= h || anchor.right <= 0 || anchor.left >= w) {
        setPeek(false);
        setPinned(false);
        return;
      }
      const above = anchor.top - margin;
      const below = h - anchor.bottom - margin;
      const preferred = below >= box.height + gap || below >= above ? anchor.bottom + gap : anchor.top - gap - box.height;
      setGeometry({
        left: Math.max(margin, Math.min(anchor.right - box.width, w - margin - box.width)),
        top: Math.max(margin, Math.min(preferred, h - margin - box.height)),
      });
    };
    place();
    const observer = new ResizeObserver(place);
    if (panel.current) observer.observe(panel.current);
    const outside = (event: PointerEvent) => {
      const target = event.target;
      if (target instanceof Node && !wrapper.current?.contains(target) && !panel.current?.contains(target)) {
        setPeek(false);
        setPinned(false);
      }
    };
    const escape = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      event.preventDefault();
      event.stopPropagation();
      if (panel.current?.contains(document.activeElement)) button.current?.focus();
      setPeek(false);
      setPinned(false);
    };
    window.addEventListener('resize', place);
    window.addEventListener('scroll', place, true);
    window.addEventListener('pointerdown', outside, true);
    window.addEventListener('keydown', escape, true);
    return () => {
      observer.disconnect();
      window.removeEventListener('resize', place);
      window.removeEventListener('scroll', place, true);
      window.removeEventListener('pointerdown', outside, true);
      window.removeEventListener('keydown', escape, true);
    };
  }, [open]);

  useEffect(() => {
    if (!pinned || !geometry || !focusPanel.current) return;
    focusPanel.current = false;
    panel.current?.focus({ preventScroll: true });
  }, [pinned, geometry]);

  if (total === 0) {
    return (
      <div ref={wrapper} className="match-tft-summary-slot flex items-center justify-center truncate text-[10px] text-[#9B9C9E]"
        aria-label={t('library.tftSummaryEmpty')} data-testid="tft-library-summary">
        {width >= 120 ? t('library.tftSummaryEmpty') : '—'}
      </div>
    );
  }

  const title = t('library.tftSummaryTitle');
  const accessibleParts = [
    ...traits.map(trait => trait.name + ' (' + trait.count + ')'),
    ...units.map(unit => displayChampionId(unit.championId, setNumber) +
      ' (' + t('library.tftFinalBoardStars', { n: unit.stars }) +
      (unit.itemIds?.length ? '; ' + unit.itemIds.map(readableGameId).join(', ') : '') + ')'),
  ];

  return (
    <div ref={wrapper} className="match-tft-summary-slot flex h-[46px] items-center justify-end gap-1"
      data-testid="tft-library-summary">
      {visibleSlots > 0 && <div aria-hidden="true" className="min-w-0 grow space-y-1">
        {traits.length > 0 && <div className="flex min-w-0 gap-1">
          {traits.slice(0, visibleSlots).map(trait => (
            <span key={trait.apiName} title={trait.name} className={'flex min-w-0 max-w-[92px] flex-1 items-center gap-0.5 rounded border px-1 text-[10px] leading-[17px] ' + tierClass(trait.activeStyle)}>
              <span className="font-mono-stats font-bold">{trait.count}</span><span className="truncate">{trait.name}</span>
            </span>
          ))}
        </div>}
        {units.length > 0 && <div className="flex min-w-0 gap-1">
          {units.slice(0, visibleSlots).map((unit, index) => (
            <span key={unit.championId + ':' + index} className="min-w-0 max-w-[92px] flex-1 rounded border border-white/10 bg-white/[0.04] px-0.5 text-[#CDCECF] leading-[17px]">
              <ChampionName unit={unit} setNumber={setNumber} compact />
            </span>
          ))}
        </div>}
      </div>}
      <span id={screenSummaryId} className="sr-only">{accessibleParts.join('; ')}</span>
      <button ref={button} type="button"
        className="grid h-8 w-[27px] max-w-full shrink-0 cursor-pointer place-items-center rounded border border-white/15 bg-white/[0.06] px-0.5 text-[10px] font-semibold text-[#CDCECF] hover:bg-white/[0.12] focus-visible:outline focus-visible:outline-[#82DBF7]"
        aria-label={title}
        aria-expanded={open}
        aria-controls={open ? id : undefined}
        aria-describedby={screenSummaryId}
        onPointerEnter={event => {
          if (event.pointerType === 'touch') return;
          anchorHover.current = true;
          peekNow();
        }}
        onPointerLeave={() => { anchorHover.current = false; closeSoon(); }}
        onFocus={() => { anchorFocus.current = true; peekNow(); }}
        onBlur={() => { anchorFocus.current = false; closeSoon(); }}
        onClick={event => {
          event.stopPropagation();
          if (pinned) { hide(); return; }
          // Keyboard activation can move directly into the details for native
          // scrolling. A hover or pointer activation does not steal focus.
          focusPanel.current = event.detail === 0;
          setPinned(true);
        }}
      >
        {hidden > 0 ? '+' + hidden : <Ellipsis aria-hidden="true" className="size-3.5" />}
      </button>
      {open && createPortal(
        <section ref={panel} id={id} role="region" aria-labelledby={titleId} tabIndex={-1}
          style={geometry ?? { visibility: 'hidden' }}
          className="fixed z-[90] max-h-[min(25rem,60vh)] w-[min(23rem,calc(100vw-16px))] space-y-2.5 overflow-y-auto rounded-lg border border-[#7781A6]/50 bg-[#151C2B] p-3 text-xs text-[#E8E8E8] shadow-[0_6px_18px_rgba(0,0,0,0.35)] focus-visible:outline focus-visible:outline-[#82DBF7]"
          onClick={event => event.stopPropagation()}
          onPointerEnter={() => { panelHover.current = true; clear(); }}
          onPointerLeave={() => { panelHover.current = false; closeSoon(); }}
        >
          <h4 id={titleId} className="font-semibold text-white">{title}</h4>
          {traits.length > 0 && <div>
            <h5 className="mb-1 text-[11px] text-[#AFC0E6]">{t('tftTraits.title')}</h5>
            <ul className="flex flex-wrap gap-1">
              {traits.map(trait => <li key={trait.apiName}
                className={'min-w-0 rounded border px-1.5 py-0.5 [overflow-wrap:anywhere] ' + tierClass(trait.activeStyle)}>
                {trait.count} {trait.name}
              </li>)}
            </ul>
          </div>}
          {units.length > 0 && <div>
            <h5 className="mb-1 text-[11px] text-[#AFC0E6]">{t('library.tftFinalBoard')}</h5>
            <ul className="space-y-1">
              {units.map((unit, index) => (
                <li key={unit.championId + ':' + index} className="rounded border border-white/[0.08] px-1.5 py-1">
                  <ChampionName unit={unit} setNumber={setNumber} />
                  <span className="mt-0.5 block text-[10px] text-[#ACAFB4] [overflow-wrap:anywhere]">
                    {unit.itemIds == null ? t('library.tftFinalBoardUnknownItems')
                      : unit.itemIds.length ? unit.itemIds.map(readableGameId).join(' · ') : t('library.tftFinalBoardNoItems')}
                  </span>
                </li>
              ))}
            </ul>
          </div>}
        </section>,
        document.body,
      )}
    </div>
  );
}
