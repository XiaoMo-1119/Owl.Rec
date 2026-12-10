import { useEffect, useState } from 'react';
import './tftEquipmentAtlas.css';
import { Layers3, Star } from 'lucide-react';
import { api, bridge } from '../api/bridge';
import { useI18n } from '../i18n';
import type { TftBoardUnit, TftFinalTrait } from '../types/models';
import { cachedTftBoardItemIcon, cachedTftBoardPortrait, cachedTftTraitIcon, exactBoardEquipment, readableTftId, tftBoardEquipmentSet, tftBoardUnitName } from './tftBoardAssetPaths';
import { tftTraitBadgeCount } from './tftReviewPresentation';
import type { TftContentReference } from './tftContentReference';
import { useTftContentReference } from './useTftContentReference';

export function TftPortrait({ name, source, small, championId }: {
  name: string; source?: string | null; small?: boolean; championId: string;
}) {
  const [upgradedSource, setUpgradedSource] = useState<string | null>(null);
  const [attempt, setAttempt] = useState<{ source: string; revision: number; loaded: boolean } | null>(null);
  const current = attempt?.source === source ? attempt : null;
  const loaded = current?.loaded === true;
  const revision = source && upgradedSource === source ? 1 : 0;
  useEffect(() => {
    if (!source || revision > 0) return;
    return bridge.on<{ championIds?: unknown }>('tft-augments:itemArtUpdated', event => {
      const ids = event?.championIds;
      if (Array.isArray(ids) && ids.length <= 64 && ids.every(id => typeof id === 'string' && /^[A-Za-z0-9_]{1,100}$/.test(id))
        && ids.includes(championId)) setUpgradedSource(source);
    });
  }, [source, championId, revision]);
  return <span aria-hidden="true" className={`grid shrink-0 place-items-center overflow-hidden rounded border border-[#7781A6]/45 bg-[#101624] font-semibold text-[#D7DFF1] ${small ? 'size-[var(--tft-portrait-size,19px)] text-[9px]' : 'size-10 text-sm'}`}>
    {source && !(current && current.revision === revision && !loaded)
      ? <img key={`${source}:${revision}`} src={revision ? `${source}&warm=${revision}` : source} alt=""
          draggable={false} loading="lazy" decoding="async" className="h-full w-full object-contain"
          onLoad={() => setAttempt({ source, revision, loaded: true })}
          onError={() => setAttempt({ source, revision, loaded: false })} />
      : small ? <svg className="size-3 opacity-70" viewBox="0 0 16 16" fill="currentColor">
        <circle cx="8" cy="5" r="2.5" /><path d="M2.5 14a5.5 5.5 0 0 1 11 0z" />
      </svg> : <span>{Array.from(name)[0]}</span>}
  </span>;
}

function traitTier(style: number) {
  if (style >= 4) return 'border-fuchsia-300/40 bg-fuchsia-300/10 text-fuchsia-100';
  if (style === 3) return 'border-amber-300/45 bg-amber-300/10 text-amber-100';
  if (style === 2) return 'border-slate-300/30 bg-slate-300/10 text-slate-100';
  if (style === 1) return 'border-[#B88662]/45 bg-[#B88662]/12 text-[#FFD1AF]';
  return 'border-white/[0.10] bg-white/[0.04] text-[#CDCECF]';
}

export function TftCompactTraitIcon({ trait, mediaServerBaseUrl }: {
  trait: TftFinalTrait; mediaServerBaseUrl: string;
}) {
  const [failedSource, setFailedSource] = useState<string | null>(null);
  const source = cachedTftTraitIcon(mediaServerBaseUrl, trait.iconFile);
  return <span aria-hidden="true" className={`grid size-full place-items-center rounded border ${traitTier(trait.activeStyle)}`}>
    {source && source !== failedSource
      ? <img src={source} alt="" draggable={false} loading="lazy" decoding="async"
          className="size-[60%] object-contain" onError={() => setFailedSource(source)} />
      : <Layers3 className="size-[60%] opacity-80" />}
  </span>;
}

export function TftObservedTraitBadge({ trait, mediaServerBaseUrl, hideCount = false }: {
  trait: TftFinalTrait; mediaServerBaseUrl: string; hideCount?: boolean;
}) {
  const [failedSource, setFailedSource] = useState<string | null>(null);
  const source = cachedTftTraitIcon(mediaServerBaseUrl, trait.iconFile);
  const count = hideCount ? null : tftTraitBadgeCount(trait);
  return <span data-owl-tip={count === null ? trait.name : `${trait.name} · ${count}`}
    className={`inline-flex min-w-0 max-w-full items-center gap-1 rounded border px-1.5 text-[11px] leading-[18px] ${traitTier(trait.activeStyle)}`}>
    {source && <span aria-hidden="true" className="size-3.5 shrink-0">
      {source !== failedSource && <img src={source} alt="" draggable={false} loading="lazy" decoding="async"
        className="h-full w-full object-contain" onError={() => setFailedSource(source)} />}
    </span>}
    {count !== null && <span className="shrink-0 font-mono-stats font-bold">{count}</span>}
    <span className="[overflow-wrap:anywhere]">{trait.name}</span>
  </span>;
}

export function TftCompactUnit({ unit, setNumber, mediaServerBaseUrl, measure, content }: {
  unit: TftBoardUnit; setNumber?: number | null; mediaServerBaseUrl: string; measure?: boolean;
  content?: TftContentReference | null;
}) {
  const { t, language } = useI18n();
  const row = content?.champions.get(unit.championId)?.[language];
  const name = row?.name ?? tftBoardUnitName(unit.championId, setNumber, language);
  const stars = t('library.tftFinalBoardStars', { n: unit.stars });
  const starCount = Number.isInteger(unit.stars) ? Math.max(0, Math.min(unit.stars, 4)) : 0;
  return <span data-owl-tip={[`${name} · ${stars}`, row?.description].filter(Boolean).join('\n')} data-testid="tft-library-champion"
    className="relative inline-flex shrink-0 pt-[5px]">
    <TftPortrait name={name} championId={unit.championId} source={measure ? null : cachedTftBoardPortrait(mediaServerBaseUrl, unit.championId, setNumber)} small />
    {starCount > 0 && <span aria-hidden="true" data-testid="tft-library-champion-stars"
      className="pointer-events-none absolute inset-x-0 top-0 flex h-2 items-center justify-center gap-px text-[#FFD47D] drop-shadow-[0_1px_1px_#060708]">
      {Array.from({ length: starCount }, (_, i) => <Star key={i} className="size-1.5 shrink-0 fill-current" />)}
    </span>}
  </span>;
}

type TftBoardProps = {
  units: readonly TftBoardUnit[];
  setNumber?: number | null;
  gamePatch?: string | null;
  mediaServerBaseUrl: string;
};

function ItemGlyph({ kind }: { kind: 'item' | 'unknown' | 'none' }) {
  return <svg aria-hidden="true" className="size-3" viewBox="0 0 16 16" fill="none"
    stroke="currentColor" strokeWidth="1.35" strokeLinecap="round" strokeLinejoin="round">
    {kind === 'item' && <path d="m8 2 5.5 3v6L8 14l-5.5-3V5L8 2Zm0 6.1 5.5-3.1M8 8.1 2.5 5M8 8.1V14" />}
    {kind === 'unknown' && <><circle cx="8" cy="8" r="5.8" /><path d="M6.5 6.1a1.5 1.5 0 1 1 2.7.9C8.6 7.7 8 7.8 8 8.9m0 1.8h.01" /></>}
    {kind === 'none' && <path d="M5 8h6" />}
  </svg>;
}

function TftItemIcon({ item, source, artRevision, equipment }: { item: string; source: string | null; artRevision: number; equipment: ReturnType<typeof exactBoardEquipment> }) {
  const [attempt, setAttempt] = useState<{ source: string; revision: number; loaded: boolean } | null>(null);
  const current = source === attempt?.source ? attempt : null;
  const revision = current?.loaded ? current.revision : artRevision;
  const name = equipment?.name ?? readableTftId(item);
  return <span role="img" aria-label={name} data-owl-tip={name}
    className="grid size-[18px] shrink-0 place-items-center overflow-hidden rounded-[3px] border border-[#7781A6]/45 bg-[#111725] text-[#B7C4DD]">
    {equipment ? <span aria-hidden="true" className="owl-tft-equipment-tile" style={{ backgroundPosition: equipment.position }} />
      : source && !(current && current.revision === revision && !current.loaded)
      ? <img key={`${source}:${revision}`} src={revision ? `${source}&warm=${revision}` : source} alt="" draggable={false} loading="lazy" decoding="async" className="size-full object-contain"
          onLoad={() => setAttempt({ source, revision, loaded: true })}
          onError={() => setAttempt({ source, revision, loaded: false })} />
      : <ItemGlyph kind="item" />}
  </span>;
}

function TftBoardItems({ items, setNumber, gamePatch, mediaServerBaseUrl, artRevision, readyItems }: {
  items: TftBoardUnit['itemIds']; setNumber?: number | null; gamePatch?: string | null; mediaServerBaseUrl: string; artRevision: number; readyItems: ReadonlySet<string>;
}) {
  const { t, language } = useI18n();
  if (!items?.length) {
    const state = t(items == null ? 'library.tftFinalBoardUnknownItems' : 'library.tftFinalBoardNoItems');
    return <span role="img" aria-label={state} data-owl-tip={state} className="grid h-[18px] place-items-center text-[#AAB5CB]">
      <ItemGlyph kind={items == null ? 'unknown' : 'none'} />
    </span>;
  }

  return <ul aria-label={t('library.tftFinalBoardItems')} className="flex min-h-[18px] w-full flex-wrap justify-center gap-0.5">
    {items.map((item, i) => <li key={`${item}:${i}`}>
      <TftItemIcon item={item} equipment={exactBoardEquipment(item, setNumber, gamePatch, language)}
        source={gamePatch == null || gamePatch === '19.1' ? cachedTftBoardItemIcon(mediaServerBaseUrl, item, setNumber) : null} artRevision={artRevision + (readyItems.has(item) ? 1 : 0)} />
    </li>)}
  </ul>;
}

export function TftBoardGrid({ units, setNumber, gamePatch, mediaServerBaseUrl, openedClipId }: TftBoardProps & { openedClipId?: string }) {
  const { t, language } = useI18n();
  const content = useTftContentReference(setNumber, gamePatch);
  const [artRevision, setArtRevision] = useState(0);
  const [readyItems, setReadyItems] = useState<ReadonlySet<string>>(() => new Set());
  const hasSet19Equipment = units.some(unit => unit.itemIds?.length && tftBoardEquipmentSet(unit.championId, setNumber) === 19);
  const hasSet19Portraits = units.some(unit => cachedTftBoardPortrait(mediaServerBaseUrl, unit.championId, setNumber));
  useEffect(() => {
    // One request for the opened saved board, no per-image requests to the network.
    if (openedClipId && (hasSet19Portraits || hasSet19Equipment)) {
      void api.requestTftBoardArt(openedClipId).catch(() => { /* optional cache; local fallback remains */ });
    }
  }, [openedClipId, hasSet19Portraits, hasSet19Equipment]);
  useEffect(() => {
    if (!hasSet19Equipment || !mediaServerBaseUrl) return;
    // Only the just-verified item retries; all other missing icons and all
    // loaded images stay untouched. Older hosts emit an empty batch notice.
    const boardItems = new Set(units.flatMap(unit => unit.itemIds ?? []));
    return bridge.on<{ championIds?: unknown; itemIds?: unknown }>('tft-augments:itemArtUpdated', event => {
      if (Array.isArray(event?.championIds)) return;
      const ids = event?.itemIds;
      if (ids === undefined) {
        setArtRevision(revision => revision + 1);
        return;
      }
      if (!Array.isArray(ids) || ids.length > 64 ||
        !ids.every(id => typeof id === 'string' && /^[A-Za-z0-9_-]{1,100}$/.test(id))) return;
      const ready = ids.filter(id => boardItems.has(id));
      if (ready.length > 0) setReadyItems(prev => ready.every(id => prev.has(id)) ? prev : new Set([...prev, ...ready]));
    });
  }, [hasSet19Equipment, mediaServerBaseUrl, units]);
  return <ul className="grid grid-cols-[repeat(auto-fill,minmax(min(5rem,100%),1fr))] gap-1.5" data-testid="tft-board-grid">
    {units.map((unit, index) => {
      const row = content?.champions.get(unit.championId)?.[language];
      const name = row?.name ?? tftBoardUnitName(unit.championId, setNumber, language);
      const stars = t('library.tftFinalBoardStars', { n: unit.stars });
      return <li key={`${unit.championId}:${index}`} className="flex min-w-0 flex-col items-center gap-1 rounded-md border border-white/[0.08] bg-white/[0.025] px-1.5 py-1.5 text-center">
        <span aria-label={stars} role="img" className="flex h-3 items-center gap-px text-[#FFD47D]" data-owl-tip={stars}>
          {Array.from({ length: Math.max(0, Math.min(unit.stars, 4)) }, (_, i) => <Star key={i} aria-hidden="true" className="size-2.5 fill-current" />)}
        </span>
        <TftPortrait name={name} championId={unit.championId} source={cachedTftBoardPortrait(mediaServerBaseUrl, unit.championId, setNumber)} />
        <span className="w-full break-words text-[11px] font-semibold leading-tight text-[#E8E8E8]" data-owl-tip={row?.description || name}>{name}</span>
        <TftBoardItems items={unit.itemIds} gamePatch={gamePatch} setNumber={tftBoardEquipmentSet(unit.championId, setNumber)}
          mediaServerBaseUrl={mediaServerBaseUrl} artRevision={artRevision} readyItems={readyItems} />
      </li>;
    })}
  </ul>;
}
