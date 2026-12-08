import { ChevronDown } from 'lucide-react';
import { useI18n } from '../i18n';
import type { TftFinalBoard } from '../types/models';

function readableGameId(id: string) {
  // Riot's native final-board report contains IDs, not localized display names.
  // Remove the known game prefix, but keep the reported identifier in the tooltip.
  return id.replace(/^(?:DA_(?:\d+_)?|TFT\d*_)(?:Item_)?/i, '')
    .replace(/_/g, ' ')
    .replace(/([a-z])([A-Z])/g, '$1 $2') || id;
}

export function TftFinalBoardStrip({ board }: { board: TftFinalBoard }) {
  const { t } = useI18n();
  if (!board.units.length) return null;

  return (
    <details className="group/tft-board rounded-b-md border border-t-0 border-white/[0.09] bg-[#0D0F10]/80">
      <summary aria-label={t('library.tftFinalBoard')} className="flex cursor-pointer list-none items-center gap-2 px-3 py-1.5 text-[11px] focus-visible:outline focus-visible:outline-[#A6B0F2] [&::-webkit-details-marker]:hidden">
        <span className="shrink-0 font-semibold text-[#CDCECF]">{t('library.tftFinalBoard')}</span>
        <span aria-hidden="true" className="min-w-0 flex-1 truncate text-[#A9ACB0]">
          {board.units.map(unit => readableGameId(unit.championId) + ' ' + unit.stars + '★').join(' · ')}
        </span>
        <ChevronDown size={13} aria-hidden="true" className="shrink-0 text-[#A9ACB0] group-open/tft-board:rotate-180" />
      </summary>
      <ul className="grid gap-x-3 gap-y-1.5 px-3 pb-2 text-[11px] sm:grid-cols-2 xl:grid-cols-3">
        {board.units.map((unit, index) => (
          <li key={unit.championId + ':' + index} className="min-w-0 rounded border border-white/[0.08] px-1.5 py-1">
            <span className="font-semibold text-[#E8E8E8]" title={unit.championId}>{readableGameId(unit.championId)}</span>
            <span className="ml-1.5 whitespace-nowrap text-[#FFD47D]" aria-label={t('library.tftFinalBoardStars', { n: unit.stars })}>{unit.stars}★</span>
            <div className="mt-0.5 flex flex-wrap gap-1 text-[#ACAFB4]" aria-label={t('library.tftFinalBoardItems')}>
              {unit.itemIds == null
                ? t('library.tftFinalBoardUnknownItems')
                : unit.itemIds.length === 0
                ? t('library.tftFinalBoardNoItems')
                : unit.itemIds.map((id, itemIndex) => (
                  <span key={id + ':' + itemIndex} className="break-all rounded bg-white/[0.06] px-1 py-px" title={id}>{readableGameId(id)}</span>
                ))}
            </div>
          </li>
        ))}
      </ul>
    </details>
  );
}
