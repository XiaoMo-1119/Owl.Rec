import { useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { Ellipsis } from 'lucide-react';
import { api } from '../api/bridge';
import { useI18n } from '../i18n';
import type { TftBoardUnit, TftFinalTrait } from '../types/models';
import { TftBoardGrid, TftCompactUnit, TftObservedTraitBadge } from './TftBoardVisuals';
import { readableTftId, tftBoardUnitName } from './tftBoardAssetPaths';
import { tftTraitBadgeCount } from './tftReviewPresentation';

type SummaryProps = {
  boardClipId?: string;
  units: readonly TftBoardUnit[];
  traits: readonly TftFinalTrait[];
  traitClipId?: string;
  setNumber?: number | null;
  mediaServerBaseUrl: string;
};

const margin = 8;
const gap = 6;

function countFitting(row: HTMLElement | null, available: number) {
  if (!row) return 0;
  const gap = Number.parseFloat(getComputedStyle(row).columnGap) || 0;
  let width = 0;
  let count = 0;
  for (const chip of row.children) {
    width += chip.getBoundingClientRect().width + (count ? gap : 0);
    if (width > available) break;
    count++;
  }
  return count;
}

export function TftLibrarySummary({ units, traits, traitClipId, boardClipId, setNumber, mediaServerBaseUrl }: SummaryProps) {
  const { t, language } = useI18n();
  const [visible, setVisible] = useState({ traits: 0, units: 0, available: 0 });
  const [activeTraitId, setActiveTraitId] = useState<string | null>(null);
  const [traitDetails, setTraitDetails] = useState<{ clipId: string; language: string; rows: TftFinalTrait[] } | null>(null);
  const detailRequest = useRef<{ clipId: string; language: string; result: Promise<TftFinalTrait[] | null> } | null>(null);
  const [peek, setPeek] = useState(false);
  const [pinned, setPinned] = useState(false);
  const [geometry, setGeometry] = useState<{ left: number; top: number } | null>(null);
  const wrapper = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const panel = useRef<HTMLElement>(null);
  const traitMeasure = useRef<HTMLDivElement>(null);
  const unitMeasure = useRef<HTMLDivElement>(null);
  const timer = useRef<number | undefined>(undefined);
  const anchorHover = useRef(false);
  const panelHover = useRef(false);
  const anchorFocus = useRef(false);
  const focusPanel = useRef(false);
  const id = useId();
  const titleId = id + '-title';
  const screenSummaryId = id + '-text';
  const total = units.length + traits.length;
  const narrowTrait = traits.length > 0 && visible.traits === 0 && visible.available >= 24;
  const narrowUnit = units.length > 0 && visible.units === 0 && visible.available >= 26;
  const visibleTraits = narrowTrait ? 1 : visible.traits;
  const visibleUnits = narrowUnit ? 1 : visible.units;
  const hidden = Math.max(0, traits.length - visibleTraits) + Math.max(0, units.length - visibleUnits);
  const activeTrait = traits.find(trait => trait.apiName === activeTraitId);
  const matchingDetails = traitDetails?.clipId === traitClipId && traitDetails?.language === language ? traitDetails : null;
  const completeTrait = matchingDetails?.rows.find(row => row.apiName.toLowerCase() === activeTraitId?.toLowerCase());
  const descriptionLocale = completeTrait?.descriptionLocale?.replaceAll('_', '-').toLowerCase();
  const description = descriptionLocale === language.toLowerCase() ? completeTrait?.description?.trim() : null;
  const breakpoints = activeTrait && tftTraitBadgeCount(activeTrait) !== null
    ? (completeTrait?.breakpoints ?? []).filter(n => Number.isInteger(n) && n > 0) : [];
  const canFetchDescription = Boolean(traitClipId && activeTrait);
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
    const measure = () => {
      const available = Math.max(0, Math.floor(element.clientWidth - (button.current?.getBoundingClientRect().width ?? 0)
        - (Number.parseFloat(getComputedStyle(element).columnGap) || 0)));
      const next = { traits: countFitting(traitMeasure.current, available), units: countFitting(unitMeasure.current, available), available };
      setVisible(previous => previous.traits === next.traits && previous.units === next.units && previous.available === available ? previous : next);
    };
    const watcher = new ResizeObserver(measure);
    measure();
    watcher.observe(element);
    if (traitMeasure.current) watcher.observe(traitMeasure.current);
    if (unitMeasure.current) watcher.observe(unitMeasure.current);
    return () => watcher.disconnect();
  }, [traits, units, setNumber, mediaServerBaseUrl, language]);

  useEffect(() => () => window.clearTimeout(timer.current), []);

  useEffect(() => {
    if (!open || !traitClipId || !canFetchDescription || matchingDetails) return;
    let cancelled = false;
    const delay = window.setTimeout(() => {
      if (!detailRequest.current || detailRequest.current.clipId !== traitClipId || detailRequest.current.language !== language)
        detailRequest.current = { clipId: traitClipId, language, result: api.getTftLibraryTraitDetails(traitClipId).catch(() => null) };
      void detailRequest.current.result.then(rows => {
        if (!cancelled) setTraitDetails({ clipId: traitClipId, language, rows: Array.isArray(rows) ? rows : [] });
      });
    }, 120);
    return () => { cancelled = true; window.clearTimeout(delay); };
  }, [open, traitClipId, language, canFetchDescription, matchingDetails]);

  useLayoutEffect(() => {
    if (!open) { panelHover.current = false; setGeometry(null); setActiveTraitId(null); return; }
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

  if (total === 0) return null;

  const traitPills = (items: readonly TftFinalTrait[], measure = false, condensedMaxWidth?: number) => items.map(trait =>
    <TftObservedTraitBadge key={trait.apiName} trait={trait} compact mediaServerBaseUrl={mediaServerBaseUrl}
      measure={measure} condensedMaxWidth={condensedMaxWidth} />);
  const unitPills = (items: readonly TftBoardUnit[], measure = false, condensedMaxWidth?: number) => items.map((unit, index) =>
    <TftCompactUnit key={`${unit.championId}:${index}`} unit={unit} setNumber={setNumber} mediaServerBaseUrl={mediaServerBaseUrl}
      measure={measure} condensedMaxWidth={condensedMaxWidth} />);

  const title = t('library.tftSummaryTitle');
  const accessibleParts = [
    ...traits.map(trait => {
      const count = tftTraitBadgeCount(trait);
      return count === null ? trait.name : `${trait.name} (${count === '?' ? t('tftTraits.countUnknown') : count})`;
    }),
    ...units.map(unit => tftBoardUnitName(unit.championId, setNumber, language) +
      ' (' + t('library.tftFinalBoardStars', { n: unit.stars }) +
      (unit.itemIds?.length ? '; ' + unit.itemIds.map(readableTftId).join(', ') : '') + ')'),
  ];

  return (
    <div ref={wrapper} className="relative flex min-w-0 items-center gap-1.5"
      data-testid="tft-library-summary">
      {/* Measure natural chip widths, not a fixed count per breakpoint. */}
      <div aria-hidden="true" className="pointer-events-none invisible absolute h-0 w-0 overflow-hidden">
        <div ref={traitMeasure} className="flex w-max gap-1">{traitPills(traits, true)}</div>
        <div ref={unitMeasure} className="flex w-max gap-1">{unitPills(units, true)}</div>
      </div>
      <div aria-hidden="true" className="min-w-0 space-y-1 overflow-hidden">
        {visibleTraits > 0 && <div data-testid="tft-visible-traits" className="flex gap-1">
          {traitPills(traits.slice(0, visibleTraits), false, narrowTrait ? visible.available : undefined)}
        </div>}
        {visibleUnits > 0 && <div data-testid="tft-visible-units" className="flex gap-1">
          {unitPills(units.slice(0, visibleUnits), false, narrowUnit ? visible.available : undefined)}
        </div>}
      </div>
      <span id={screenSummaryId} className="sr-only">{accessibleParts.join('; ')}</span>
      <button ref={button} type="button"
        className="grid h-7 w-7 max-w-full shrink-0 cursor-pointer place-items-center rounded border border-white/15 bg-white/[0.06] px-0.5 text-[10px] font-semibold text-[#CDCECF] hover:bg-white/[0.12] focus-visible:outline focus-visible:outline-[#82DBF7]"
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
              {traits.map(trait => <li key={trait.apiName} className="min-w-0 max-w-full">
                <button type="button" className="rounded focus-visible:outline focus-visible:outline-[#82DBF7]"
                  aria-pressed={activeTraitId === trait.apiName} aria-controls={activeTraitId === trait.apiName ? id + '-trait' : undefined}
                  onPointerEnter={event => { if (event.pointerType !== 'touch') setActiveTraitId(trait.apiName); }}
                  onFocus={() => setActiveTraitId(trait.apiName)} onClick={() => setActiveTraitId(trait.apiName)}>
                  <TftObservedTraitBadge trait={trait} mediaServerBaseUrl={mediaServerBaseUrl} />
                </button>
              </li>)}
            </ul>
            {activeTrait && <div id={id + '-trait'} role="status" data-testid="tft-library-trait-description"
              className="mt-2 rounded border border-white/10 bg-white/[0.03] px-2 py-1.5 text-[11px] leading-relaxed [overflow-wrap:anywhere]">
              <p className="font-medium text-white">{activeTrait.name}</p>
              <p className="whitespace-pre-line text-[#C7D1E1]">{description || t(canFetchDescription && !matchingDetails
                ? 'tftTraits.loadingDescription' : 'tftTraits.descriptionUnavailable')}</p>
              {breakpoints.length > 0 && <p className="text-[#AFC0E6]">{t('tftTraits.tooltipBreakpoints', { n: breakpoints.join(' / ') })}</p>}
              {description && completeTrait?.descriptionSource && <p className="text-[10px] text-[#A8AFBE]">{t('tftTraits.tooltipSource', {
                source: [completeTrait.descriptionSource, completeTrait.descriptionVersion].filter(Boolean).join(' · '),
              })}</p>}
            </div>}
          </div>}
          {units.length > 0 && <div>
            <h5 className="mb-1 text-[11px] text-[#AFC0E6]">{t('library.tftFinalBoard')}</h5>
            <TftBoardGrid units={units} setNumber={setNumber} mediaServerBaseUrl={mediaServerBaseUrl}
              openedClipId={pinned ? boardClipId : undefined} />
          </div>}
        </section>,
        document.body,
      )}
    </div>
  );
}
