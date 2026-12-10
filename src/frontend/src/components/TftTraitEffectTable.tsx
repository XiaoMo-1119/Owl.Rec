import { useI18n } from '../i18n';
import type { TftFinalTrait } from '../types/models';
import type { TftReferenceEffects } from './tftOfficialTraitReference';

export function TftTraitEffectTable({ effects, trait, recordedSet, contentCaption }: {
  effects: TftReferenceEffects;
  trait: TftFinalTrait;
  recordedSet?: number | null;
  contentCaption?: string;
}) {
  const { t } = useI18n();
  const knownCount = (Boolean(contentCaption) || recordedSet === 19) &&
    Number.isInteger(trait.count) && trait.count > 0 && trait.activeStyle > 0;
  const boardStars = knownCount && effects.basis === 'stars' && trait.source === 'final_board' &&
    trait.apiName.toLowerCase() === 'da_kda19';
  // Only a board-sourced total stars value identifies the highest reached K/DA tier.
  // Legacy sidebar counts are only highlighted on an exact unit-tier match.
  const observed = boardStars
    ? effects.rows.reduce<number | null>((tier, row) => row.at <= trait.count ? Math.max(tier ?? 0, row.at) : tier, null)
    : knownCount && effects.basis === 'units' && trait.source === 'left_bar' ? trait.count : null;
  return <div data-testid="tft-trait-effect-detail" className="mt-2 space-y-1.5">
    {effects.dec8 && <p data-testid="tft-trait-hotfix" className="text-[10px] text-[#B6C4E1]">{t('tftTraits.dec8Hotfix')}</p>}
    {effects.rows.length > 0 && <table data-testid="tft-trait-effects"
    className="w-full table-fixed border-separate border-spacing-0 overflow-hidden rounded-md border border-white/10 text-left text-[11px] leading-snug tabular-nums">
    <caption className="sr-only">{contentCaption ?? t('tftTraits.effectReference')}</caption>
    <colgroup><col className="w-9" />{effects.columns.map(column => <col key={column} />)}</colgroup>
    <thead className="bg-white/[0.055] text-[#AFC0E6]">
      <tr>
        <th scope="col" className="px-1.5 py-1 text-center font-medium">{t(effects.basis === 'stars' ? 'tftTraits.tierStars' : 'tftTraits.tierThreshold')}</th>
        {effects.columns.map(column => <th key={column} scope="col" className="px-1.5 py-1 font-medium">{column}</th>)}
      </tr>
    </thead>
    <tbody>
      {effects.rows.map(({ at, values }) => (
        <tr key={at} aria-current={at === observed ? true : undefined}
          className={at === observed ? 'bg-[#82DBF7]/12 text-[#EDFAFF]' : 'text-[#E2E8F0]'}>
          <th scope="row" className={`border-t border-white/[0.08] px-1.5 py-1 text-center font-semibold ${at === observed ? 'text-[#82DBF7]' : 'text-[#AFBCD2]'}`}>
            {at}{at === observed && <span className="sr-only"> {t(boardStars ? 'tftTraits.sourceFinalBoard' : 'tftTraits.matchesObservedCount')}</span>}
          </th>
          {values.map((value, index) => <td key={index} className="border-t border-white/[0.08] px-1.5 py-1">{value}</td>)}
        </tr>
      ))}
    </tbody>
    </table>}
    {effects.notes.length > 0 && <dl data-testid="tft-trait-effect-notes"
      className="divide-y divide-white/[0.08] rounded-md border border-white/10 bg-white/[0.022] px-2.5 text-[11px] leading-relaxed">
      {effects.notes.map(({ label, text }, index) => <div key={index} className="py-1.5">
        <dt className="font-semibold text-[#AFC0E6]">{label}</dt>
        <dd className="text-[#E2E8F0]">{text}</dd>
      </div>)}
    </dl>}
  </div>;
}
