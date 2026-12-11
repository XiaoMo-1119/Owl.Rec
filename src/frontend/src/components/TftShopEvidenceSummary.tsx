import { useI18n } from '../i18n';
import type { TftFinalBoard, TftRecordedShopInput, TftShopLuck, TftShopRound } from '../types/models';
import { isVerifiedTftUpgrade } from './tftAugmentReplayEvents';

import { countTftRecordedShopInputs } from './tftReviewPresentation';

export function TftRecordedShopActions({ inputs }: { inputs?: TftRecordedShopInput[] | null }) {
  const { t } = useI18n();
  const counts = countTftRecordedShopInputs(inputs);
  const rows = [
    { action: 'reroll', label: 'tftShopProof.rerollInputs' },
    { action: 'buy_xp', label: 'tftShopProof.xpInputs' },
  ] as const;
  const visible = rows.map(row => ({ ...row, keys: counts[row.action].key, clicks: counts[row.action].click }))
    .filter(row => row.keys + row.clicks > 0);
  if (visible.length === 0) return null;
  return (
    <section className="space-y-1.5" data-testid="tft-recorded-shop-actions">
      <dl className="grid grid-cols-2 gap-1.5">
        {visible.map(row => (
          <div key={row.action} className="rounded-md border border-white/[0.08] bg-white/[0.03] px-2.5 py-1.5">
            <dt className="text-[10px] text-[#9B9C9E]">{t(row.label)}</dt>
            <dd className="font-mono-stats text-xs font-bold text-[#D7DFF1]">
              {t('tftShopProof.inputBreakdown', { keys: row.keys, clicks: row.clicks })}
            </dd>
          </div>
        ))}
      </dl>
      <p className="text-[10px] text-[#9B9C9E]">{t('tftShopProof.inputScope')}</p>
    </section>
  );
}

export function TftShopEvidenceSummary({ rounds, luck, finalBoard, compact }: {
  rounds: TftShopRound[];
  luck?: TftShopLuck | null;
  finalBoard?: TftFinalBoard | null;
  compact?: boolean;
}) {
  const { t } = useI18n();
  const coverage = luck?.priceCoverage;
  const paidGold = coverage?.confirmedPaidGold ?? 0;
  const unitCounts = (units: readonly { stars: number }[]) => ({
    two: units.filter(unit => unit.stars === 2).length,
    three: units.filter(unit => unit.stars === 3).length,
  });
  const hits = rounds.flatMap(round => round.starHits.filter(isVerifiedTftUpgrade));
  const effort: { label: string; value: string; accent?: string }[] = [];
  if (rounds.length > 0) {
    effort.push({ label: t('tftShopProof.detected'), value: t('tftShop.rollsUnit', { count: rounds.reduce((sum, round) => sum + round.rollCount, 0) }) });
  }
  if (luck) {
    const confirmed = coverage ? coverage.confirmedPaidRerolls + coverage.confirmedFreeRerolls + coverage.unknownPriceRerolls : luck.confirmedRerolls;
    effort.push({ label: t(coverage ? 'tftShopProof.confirmed' : 'tftShopProof.savedObservations'), value: confirmed > 0 ? t('tftShop.rollsUnit', { count: confirmed }) : t('tftShopProof.unverified'), accent: 'text-[#82DBF7]' });
  }
  if (rounds.length || luck) effort.push({
    label: t('tftShopProof.paidGold'),
    value: paidGold > 0 ? t('tftShopProof.atLeast', { n: paidGold }) : t('tftShopProof.unverified'),
    accent: 'text-amber-200',
  });
  const xp = rounds.reduce((sum, round) => sum + (round.xpGoldSpent ?? 0), 0);
  if (xp > 0) effort.push({ label: t('tftShopProof.xpEstimate'), value: t('tftShop.goldUnit', { gold: xp }) });
  if (finalBoard?.units.length) effort.push({ label: t('tftShopProof.finalStars'), value: t('tftShopProof.stars', unitCounts(finalBoard.units)), accent: 'text-emerald-200' });
  if (rounds.length || luck || finalBoard?.units.length) effort.push({
    label: t('tftShopProof.timedStars'),
    value: hits.length ? t('tftShopProof.stars', unitCounts(hits.map(hit => ({ stars: hit.starLevel })))) : t('tftShopProof.unverified'),
    accent: 'text-emerald-200',
  });
  if (effort.length === 0) return null;

  return (
    <div data-testid="tft-shop-evidence-summary" className="space-y-1.5">
      <dl className={`grid grid-cols-2 gap-1.5 ${compact ? '' : 'sm:grid-cols-3 lg:grid-cols-6'}`}>
        {effort.map(({ label, value, accent }) => (
          <div key={label} className="rounded-md border border-white/[0.08] bg-white/[0.03] px-2.5 py-1.5">
            <dt className="text-[10px] text-[#9B9C9E]">{label}</dt>
            <dd className={`font-mono-stats text-xs font-bold ${accent ?? 'text-[#CBD3E7]'}`}>{value}</dd>
          </div>
        ))}
      </dl>
      {coverage && <p className="text-[10px] text-[#C2CBDF]">
        {t('tftShopProof.priceCounts', { paid: coverage.confirmedPaidRerolls, free: coverage.confirmedFreeRerolls, unknown: coverage.unknownPriceRerolls })}
        {coverage.unmatchedInputRerolls > 0 && <> · {t('tftShopProof.unmatched', { n: coverage.unmatchedInputRerolls })}</>}
      </p>}
      {(rounds.length > 0 || luck) && <p className="text-[10px] text-[#9B9C9E]">{t('tftShopProof.scope')}</p>}
    </div>
  );
}
