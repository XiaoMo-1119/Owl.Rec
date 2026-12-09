import { useI18n } from '../i18n';
import type { TftFinalTrait } from '../types/models';
import type { TftReferenceEffects } from './tftOfficialTraitReference';

export function TftTraitEffectTable({ effects, trait, recordedSet }: {
  effects: TftReferenceEffects;
  trait: TftFinalTrait;
  recordedSet?: number | null;
}) {
  const { t } = useI18n();
  // Highlight an exact match of a directly read count, not a tier inferred from
  // a screenshot, a different patch, a quest, or a count between tiers.
  const observed = recordedSet === 19 && trait.source === 'left_bar' &&
    Number.isInteger(trait.count) && trait.count > 0 && trait.activeStyle > 0 ? trait.count : null;
  return <table data-testid="tft-trait-effects"
    className="mt-2 w-full table-fixed border-separate border-spacing-0 overflow-hidden rounded-md border border-white/10 text-left text-[11px] leading-snug tabular-nums">
    <caption className="sr-only">{t('tftTraits.effectReference')}</caption>
    <colgroup><col className="w-9" />{effects.columns.map(column => <col key={column} />)}</colgroup>
    <thead className="bg-white/[0.055] text-[#AFC0E6]">
      <tr>
        <th scope="col" className="px-1.5 py-1 text-center font-medium">{t('tftTraits.tierThreshold')}</th>
        {effects.columns.map(column => <th key={column} scope="col" className="px-1.5 py-1 font-medium">{column}</th>)}
      </tr>
    </thead>
    <tbody>
      {effects.rows.map(({ at, values }) => (
        <tr key={at} aria-current={at === observed ? true : undefined}
          className={at === observed ? 'bg-[#82DBF7]/12 text-[#EDFAFF]' : 'text-[#E2E8F0]'}>
          <th scope="row" className={`border-t border-white/[0.08] px-1.5 py-1 text-center font-semibold ${at === observed ? 'text-[#82DBF7]' : 'text-[#AFBCD2]'}`}>
            {at}{at === observed && <span className="sr-only"> {t('tftTraits.matchesObservedCount')}</span>}
          </th>
          {values.map((value, index) => <td key={index} className="border-t border-white/[0.08] px-1.5 py-1">{value}</td>)}
        </tr>
      ))}
    </tbody>
  </table>;
}
