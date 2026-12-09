import { useState } from 'react';
import { Star } from 'lucide-react';
import { useI18n } from '../i18n';
import type { TftBoardUnit, TftFinalTrait } from '../types/models';
import { cachedTftBoardPortrait, cachedTftTraitIcon, readableTftId, tftBoardUnitName } from './tftBoardAssetPaths';

function TftPortrait({ name, source, small }: {
  name: string; source?: string | null; small?: boolean;
}) {
  const [failedSource, setFailedSource] = useState<string | null>(null);
  return <span aria-hidden="true" className={`grid shrink-0 place-items-center overflow-hidden rounded border border-[#7781A6]/45 bg-[#101624] font-semibold text-[#D7DFF1] ${small ? 'size-[19px] text-[9px]' : 'size-10 text-sm'}`}>
    {source && source !== failedSource
      ? <img src={source} alt="" draggable={false} loading="lazy" decoding="async" className="h-full w-full object-cover"
          onError={() => setFailedSource(source)} />
      : <span>{Array.from(name)[0]}</span>}
  </span>;
}

function traitTier(style: number) {
  if (style >= 4) return 'border-fuchsia-300/40 bg-fuchsia-300/10 text-fuchsia-100';
  if (style === 3) return 'border-amber-300/45 bg-amber-300/10 text-amber-100';
  if (style === 2) return 'border-slate-300/30 bg-slate-300/10 text-slate-100';
  if (style === 1) return 'border-[#B88662]/45 bg-[#B88662]/12 text-[#FFD1AF]';
  return 'border-white/[0.10] bg-white/[0.04] text-[#CDCECF]';
}

export function TftObservedTraitBadge({ trait, mediaServerBaseUrl, measure = false, compact = false }: {
  trait: TftFinalTrait; mediaServerBaseUrl: string; measure?: boolean; compact?: boolean;
}) {
  const [failedSource, setFailedSource] = useState<string | null>(null);
  const source = cachedTftTraitIcon(mediaServerBaseUrl, trait.iconFile);
  return <span title={`${trait.name} · ${trait.count}`} className={`inline-flex min-w-0 items-center gap-1 rounded border px-1.5 text-[11px] leading-[18px] ${traitTier(trait.activeStyle)} ${compact ? 'max-w-36 shrink-0' : 'max-w-full'}`}>
    {source && <span aria-hidden="true" className="size-3.5 shrink-0">
      {!measure && source !== failedSource && <img src={source} alt="" draggable={false} loading="lazy" decoding="async"
        className="h-full w-full object-contain" onError={() => setFailedSource(source)} />}
    </span>}
    <span className="font-mono-stats font-bold">{trait.count}</span>
    <span className={compact ? 'truncate' : '[overflow-wrap:anywhere]'}>{trait.name}</span>
  </span>;
}

export function TftCompactUnit({ unit, setNumber, mediaServerBaseUrl, measure }: {
  unit: TftBoardUnit; setNumber?: number | null; mediaServerBaseUrl: string; measure?: boolean;
}) {
  const { t } = useI18n();
  const name = tftBoardUnitName(unit.championId, setNumber);
  const stars = t('library.tftFinalBoardStars', { n: unit.stars });
  return <span title={`${name} · ${stars}`} className="inline-flex max-w-32 shrink-0 items-center gap-1 rounded border border-white/10 bg-white/[0.03] px-0.5 pr-1.5 text-[10px] leading-5 text-[#D7DFF1]">
    <TftPortrait name={name} source={measure ? null : cachedTftBoardPortrait(mediaServerBaseUrl, unit.championId, setNumber)} small />
    <span className="min-w-0 truncate">{name}</span>
    <span className="inline-flex shrink-0 items-center gap-px font-mono-stats text-[#FFD47D]" aria-label={stars}>
      <span>{unit.stars}</span><Star aria-hidden="true" className="size-2.5 fill-current" />
    </span>
  </span>;
}

type TftBoardProps = {
  units: readonly TftBoardUnit[];
  setNumber?: number | null;
  mediaServerBaseUrl: string;
};

export function TftBoardGrid({ units, setNumber, mediaServerBaseUrl }: TftBoardProps) {
  const { t } = useI18n();
  return <ul className="grid grid-cols-[repeat(auto-fill,minmax(min(5rem,100%),1fr))] gap-1.5" data-testid="tft-board-grid">
    {units.map((unit, index) => {
      const name = tftBoardUnitName(unit.championId, setNumber);
      const stars = t('library.tftFinalBoardStars', { n: unit.stars });
      return <li key={`${unit.championId}:${index}`} className="flex min-w-0 flex-col items-center gap-1 rounded-md border border-white/[0.08] bg-white/[0.025] px-1.5 py-1.5 text-center">
        <span aria-label={stars} role="img" className="flex h-3 items-center gap-px text-[#FFD47D]" title={stars}>
          {Array.from({ length: Math.max(0, Math.min(unit.stars, 4)) }, (_, i) => <Star key={i} aria-hidden="true" className="size-2.5 fill-current" />)}
        </span>
        <TftPortrait name={name} source={cachedTftBoardPortrait(mediaServerBaseUrl, unit.championId, setNumber)} />
        <span className="w-full break-words text-[11px] font-semibold leading-tight text-[#E8E8E8]" title={name}>{name}</span>
        {unit.itemIds?.length ? <ul className="w-full space-y-px" aria-label={t('library.tftFinalBoardItems')}>
          {unit.itemIds.map((item, i) => <li key={`${item}:${i}`} className="rounded-sm bg-white/[0.05] px-0.5 text-[10px] leading-tight text-[#C6CFDF] [overflow-wrap:anywhere]">{readableTftId(item)}</li>)}
        </ul> : <span className="w-full text-[10px] leading-tight text-[#AAB5CB] [overflow-wrap:anywhere]">
          {t(unit.itemIds == null ? 'library.tftFinalBoardUnknownItems' : 'library.tftFinalBoardNoItems')}
        </span>}
      </li>;
    })}
  </ul>;
}
