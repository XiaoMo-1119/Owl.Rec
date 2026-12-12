import { formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import { exactTftBoardUnitName } from './tftBoardAssetPaths';
import type { TftFinalBoard, TftRecordedShopInput, TftShopLuck, TftShopRound, TimelineEvent } from '../types/models';
import { isVerifiedTftUpgrade } from './tftAugmentReplayEvents';

import { countTftRecordedShopInputs } from './tftReviewPresentation';

export function TftRecordedUnlocks({ events, isRecordedOffset, onSeek }: {
  events?: readonly TimelineEvent[];
  isRecordedOffset?: (seconds: number) => boolean;
  onSeek?: (seconds: number) => void;
}) {
  const { t, language } = useI18n();
  const cues = new Map<string, { name: string; at: number }>();
  for (const event of events ?? []) {
    if (event.eventType !== 'TftUnlockCue' || !Number.isFinite(event.offsetSeconds) || event.offsetSeconds < 0 ||
      (isRecordedOffset && !isRecordedOffset(event.offsetSeconds))) continue;
    const name = exactTftBoardUnitName(event.label, 19, language);
    if (name && (!cues.has(event.label) || event.offsetSeconds < cues.get(event.label)!.at))
      cues.set(event.label, { name, at: event.offsetSeconds });
  }
  if (cues.size === 0) return null;
  return <section className="space-y-1.5 rounded-md border border-white/[0.08] bg-white/[0.03] px-2.5 py-2"
    data-testid="tft-recorded-unlocks">
    <h5 className="text-xs font-semibold text-[#D7DFF1]">{t('tftUnlock.title')}</h5>
    <ul className="flex flex-wrap gap-1.5">
      {[...cues.entries()].sort((a, b) => a[1].at - b[1].at).map(([id, { name, at }]) => {
        const label = t('tftUnlock.item', { name, time: formatDuration(at) });
        return <li key={id}>
          {onSeek ? <button type="button" className="rounded border border-[#82DBF7]/20 px-1.5 py-1 text-[11px] text-[#BAE6F6] hover:bg-white/[0.06] focus-visible:outline focus-visible:outline-[#82DBF7]"
            onClick={() => onSeek(at)}>{label}</button> : <span className="text-[11px] text-[#C2CBDF]">{label}</span>}
        </li>;
      })}
    </ul>
    <p className="text-[10px] text-[#9B9C9E]">{t('tftUnlock.scope')}</p>
  </section>;
}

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

export function TftShopEvidenceSummary({ rounds, luck, finalBoard, compact, analyzing = false }: {
  rounds: TftShopRound[];
  luck?: TftShopLuck | null;
  finalBoard?: TftFinalBoard | null;
  compact?: boolean;
  analyzing?: boolean;
}) {
  const { t } = useI18n();
  const coverage = luck?.priceCoverage;
  const paidGold = coverage?.confirmedPaidGold ?? 0;
  const estimate = rounds.reduce((sum, round) => sum + (round.rollGoldSpent ?? 0), 0);
  const complete = coverage && coverage.unknownPriceRerolls === 0 && coverage.unmatchedInputRerolls === 0 &&
    (coverage.confirmedPaidRerolls > 0 || coverage.confirmedFreeRerolls > 0);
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
    effort.push({ label: t(coverage ? 'tftShopProof.confirmed' : 'tftShopProof.savedObservations'), value: confirmed > 0 ? t('tftShop.rollsUnit', { count: confirmed }) : t(analyzing ? 'tftShopProof.pending' : 'tftShopProof.noMatch'), accent: 'text-[#82DBF7]' });
  }
  if (paidGold > 0 || complete || (analyzing && !estimate)) effort.push({
    label: t('tftShopProof.paidGold'),
    value: complete ? t('tftShop.goldUnit', { gold: paidGold })
      : paidGold > 0 ? t('tftShopProof.atLeast', { n: paidGold })
      : t(analyzing ? 'tftShopProof.pending' : 'tftShopProof.noPrice'),
    accent: 'text-amber-200',
  });
  if (!complete && estimate > paidGold) effort.push({
    label: t('tftShopProof.estimatedSpend'), value: t('tftShop.goldUnit', { gold: estimate }),
  });
  const xp = rounds.reduce((sum, round) => sum + (round.xpGoldSpent ?? 0), 0);
  if (xp > 0) effort.push({ label: t('tftShopProof.xpEstimate'), value: t('tftShop.goldUnit', { gold: xp }) });
  if (finalBoard?.units.length) effort.push({ label: t('tftShopProof.finalStars'), value: t('tftShopProof.stars', unitCounts(finalBoard.units)), accent: 'text-emerald-200' });
  if (hits.length) effort.push({
    label: t('tftShopProof.timedStars'),
    value: t('tftShopProof.stars', unitCounts(hits.map(hit => ({ stars: hit.starLevel })))),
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
