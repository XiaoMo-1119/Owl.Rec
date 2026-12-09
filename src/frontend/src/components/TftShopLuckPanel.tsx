import { useId, useState } from 'react';
import { formatDuration } from '../api/bridge';
import { useI18n, type TranslationKey } from '../i18n';
import type { TftShopLuck, TftShopLuckTarget, TftShopTwoStarReroll } from '../types/models';
import {
  chooseTftShopRoleTarget, otherTftShopRole, splitTftShopTargets, supportsTftTwoStarRoles, tftTwoStarOfferComparison, tftTwoStarWindow,
  type TftShopRole, type TftShopRoleTargets,
} from './tftShopTwoStar';

const roles: readonly TftShopRole[] = ['carry', 'tank'];

function TwoStarRerollSummary({ window, name, onSeek }: {
  window: TftShopTwoStarReroll;
  name: string;
  onSeek?: (seconds: number) => void;
}) {
  const { t, language } = useI18n();
  const comparison = tftTwoStarOfferComparison(window);
  const formatNumber = new Intl.NumberFormat(language, { maximumFractionDigits: 3 });
  const hasOffers = window.offeredCopies != null && Number.isSafeInteger(window.offeredCopies)
    && window.offeredCopies >= 0 && window.offeredCopies <= window.sampledSlots && window.sampledSlots > 0;
  const interval = {
    start: formatDuration(window.startOffsetSeconds),
    end: formatDuration(window.firstObservedAtSeconds),
  };
  return (
    <div data-testid="tft-shop-luck-two-star" className="space-y-1.5 rounded-md border border-white/[0.10] bg-[#121A28] px-2.5 py-2" aria-live="polite">
      <div className="flex flex-wrap items-baseline justify-between gap-x-3 gap-y-1">
        <p className="min-w-0 text-xs font-semibold text-white">{t('tftTwoStar.title', { name })}</p>
        <p data-testid="tft-shop-luck-two-star-gold" className="text-xs font-bold text-[#F5D08A]">
          {window.confirmedPaidGold > 0
            ? t('tftTwoStar.minimumGold', { gold: formatNumber.format(window.confirmedPaidGold) })
            : t('tftTwoStar.noPaidVerified')}
        </p>
      </div>
      <div className="flex flex-wrap items-center gap-1 text-[11px] text-[#B9C5DB]">
        {onSeek ? (
          <button type="button" className="rounded text-[#C2E9F5] underline decoration-[#82DBF7]/45 underline-offset-2
            hover:text-white focus-visible:outline focus-visible:outline-[#82DBF7]"
            aria-label={t('tftTwoStar.seek', { time: interval.end })}
            onClick={() => onSeek(window.firstObservedAtSeconds)}>
            {t('tftTwoStar.interval', interval)}
          </button>
        ) : <span>{t('tftTwoStar.interval', interval)}</span>}
        {window.stage && /^\d{1,2}-\d{1,2}$/.test(window.stage) ? ` · ${t('tftTwoStar.stage', { stage: window.stage })}` : ''}
      </div>
      <p className="flex flex-wrap gap-x-3 gap-y-0.5 text-[11px] leading-relaxed text-[#D0D8EB]">
        <span>{t('tftTwoStar.paid', { n: window.confirmedPaidRerolls })}</span>
        <span>{t('tftTwoStar.free', { n: window.confirmedFreeRerolls })}</span>
        <span>{t('tftTwoStar.unknown', { n: window.unknownPriceRerolls })}</span>
        {window.unmatchedInputRerolls > 0 && <span>{t('tftTwoStar.unmatched', { n: window.unmatchedInputRerolls })}</span>}
      </p>
      <div className="space-y-0.5 border-t border-white/[0.08] pt-1.5 text-[11px] leading-relaxed text-[#C2CDDF]">
        <p>{t('tftShopLuck.coverage', { n: window.sampledRerolls, total: window.confirmedRerolls, slots: window.sampledSlots })}</p>
        {comparison ? (
          <>
            <p data-testid="tft-shop-luck-two-star-reference" className="font-medium text-[#82DBF7]">
              {t('tftTwoStar.reference', { actual: formatNumber.format(comparison.actual), expected: formatNumber.format(comparison.reference.expectedCopies) })}
              {' · '}{t(comparison.delta > 0 ? 'tftTwoStar.above' : comparison.delta < 0 ? 'tftTwoStar.below' : 'tftTwoStar.same',
                { n: formatNumber.format(Math.abs(comparison.delta)) })}
            </p>
            <p>{t('tftShopLuck.equalTierAssumption', {
              slots: comparison.reference.sameTierSlots, n: comparison.reference.ordinaryChampionCount, version: comparison.reference.catalogVersion,
            })}</p>
          </>
        ) : <p data-testid="tft-shop-luck-two-star-no-reference">
          {hasOffers ? `${t('tftTwoStar.offered', { actual: formatNumber.format(window.offeredCopies!) })} ` : ''}
          {t('tftTwoStar.noReference')}
        </p>}
        <p>{t('tftTwoStar.scope')}</p>
      </div>
    </div>
  );
}

export function TftShopLuckPanel({ luck, compact = false, onSeek }: {
  luck: TftShopLuck;
  compact?: boolean;
  onSeek?: (seconds: number) => void;
}) {
  const { t, language } = useI18n();
  const [championId, setChampionId] = useState('');
  const [role, setRole] = useState<TftShopRole>('carry');
  const [roleTargets, setRoleTargets] = useState<TftShopRoleTargets>({ carry: '', tank: '' });
  const [rateText, setRateText] = useState('');
  const headingId = useId();
  const selectId = useId();
  const rateId = useId();
  const rateHintId = useId();
  const locale = language === 'en' ? 'en_US' : language.replace('-', '_');
  const targetName = (target: TftShopLuckTarget) => target.names?.[locale] || target.name;
  const collator = new Intl.Collator(language);
  const targets = [...luck.targets].sort((a, b) => a.cost - b.cost ||
    collator.compare(targetName(a), targetName(b)) || collator.compare(a.championId, b.championId));
  const roleMode = supportsTftTwoStarRoles(luck.twoStarAnalysisVersion);
  const currentChampionId = roleMode ? roleTargets[role] : championId;
  const target = targets.find(x => x.championId === currentChampionId);
  const { played, others } = splitTftShopTargets(targets, luck.playedChampionIds);
  const twoStar = tftTwoStarWindow(target?.twoStarReroll);
  const option = (item: TftShopLuckTarget) => <option key={item.championId} value={item.championId}
    disabled={roleMode && roleTargets[otherTftShopRole(role)] === item.championId}>
    {t('tftShopLuck.targetOption', { name: targetName(item), cost: item.cost })}
  </option>;
  const baselineExpected = luck.baselineStatus === 'available' ? target?.expectedCopies : null;
  const normalizedRate = rateText.trim().replace(',', '.');
  const rate = /^(?:\d{1,3}(?:\.\d{0,3})?|\.\d{1,3})$/.test(normalizedRate) ? Number(normalizedRate) : NaN;
  const rateValid = Number.isFinite(rate) && rate >= 0 && rate <= 100;
  const scenarioAvailable = baselineExpected == null && target?.offeredCopies != null &&
    Number.isInteger(luck.sampledSlots) && luck.sampledSlots > 0;
  const usingScenario = scenarioAvailable && rateText.trim() !== '';
  const equalTier = scenarioAvailable && !usingScenario ? target?.equalTierReference : null;
  const expected = usingScenario ? rateValid ? luck.sampledSlots * rate / 100 : null
    : baselineExpected ?? equalTier?.expectedCopies;
  const baselineWhy: TranslationKey = luck.baselineStatus === 'unknownPatch' ? 'tftShopLuck.unknownPatch'
    : luck.baselineStatus === 'unsupportedRules' ? 'tftShopLuck.unsupportedRules'
    : luck.baselineStatus === 'noCompleteSamples' ? 'tftShopLuck.noSamples' : 'tftShopLuck.referenceUnavailable';
  const format = (n: number | null | undefined, maxDecimals = 0) => n != null && Number.isFinite(n) && n >= 0 ?
    t('tftShopLuck.copies', { n: new Intl.NumberFormat(language, { maximumFractionDigits: maxDecimals }).format(n) }) : '—';
  const metrics = [
    { key: 'rerolls', title: t('tftShopLuck.confirmed'), value: t('tftShop.rollsUnit', { count: luck.confirmedRerolls }) },
    { key: 'offers', title: t('tftShopLuck.offered'), value: format(target?.offeredCopies) },
    { key: 'expected', title: t(usingScenario ? 'tftShopLuck.customExpected' : equalTier ? 'tftShopLuck.equalTierExpected' : 'tftShopLuck.expected'),
      value: format(expected, 3) },
    { key: 'acquired', title: t('tftShopLuck.acquired'), value: format(target?.acquiredCopies) },
  ];
  const targetPicker = (
    <div className="flex max-w-full flex-wrap items-center gap-1.5">
      <label htmlFor={selectId} className="text-[11px] font-semibold text-[#D0D8EB]">
        {t(roleMode ? `tftTwoStar.target.${role}` : 'tftShopLuck.target')}
      </label>
      <select id={selectId} value={target?.championId ?? ''} onChange={event => {
        const id = event.currentTarget.value;
        if (roleMode) setRoleTargets(previous => chooseTftShopRoleTarget(previous, role, id));
        else setChampionId(id);
        setRateText('');
      }}
        disabled={!targets.length}
        className="min-w-28 max-w-full rounded-md border border-white/[0.14] bg-[#151D2C] px-2 py-1.5 text-xs text-white [color-scheme:dark] focus-visible:outline focus-visible:outline-[#82DBF7] disabled:opacity-60">
        <option value="">{t(targets.length ? 'tftShopLuck.chooseTarget' : 'tftShopLuck.noTargets')}</option>
        {played.length > 0 ? <>
          <optgroup label={t('tftTwoStar.played')}>{played.map(option)}</optgroup>
          {others.length > 0 && <optgroup label={t('tftTwoStar.other')}>{others.map(option)}</optgroup>}
        </> : targets.map(option)}
      </select>
    </div>
  );

  const clipSamples = (
    <>
      <dl className="grid grid-cols-2 gap-1.5 sm:grid-cols-4" aria-live="polite">
        {metrics.map(metric => <div key={metric.key}
          className="min-w-0 rounded-md border border-white/[0.08] bg-[#121A28] px-2 py-1.5">
          <dt className="text-[10px] leading-tight text-[#B9C5DB]">{metric.title}</dt>
          <dd data-testid={`tft-shop-luck-${metric.key}`} className="mt-0.5 font-mono-stats text-sm font-bold text-white">
            {metric.value}
          </dd>
        </div>)}
      </dl>
      {scenarioAvailable && (
        <div className="rounded-md border border-white/[0.09] bg-[#131B29] px-2.5 py-2">
          <div className="flex flex-wrap items-center gap-x-2.5 gap-y-1.5">
            <label htmlFor={rateId} className="text-[11px] font-semibold text-[#D0D8EB]">{t('tftShopLuck.rate')}</label>
            <input id={rateId} type="text" inputMode="decimal" value={rateText} placeholder="0–100" maxLength={7}
              aria-describedby={rateHintId}
              aria-invalid={rateText !== '' && !rateValid}
              onChange={event => setRateText(event.target.value)}
              className="w-[4.5rem] rounded border border-white/[0.14] bg-[#101624] px-1.5 py-1 text-xs text-white placeholder:text-[#AAB4CB] focus-visible:outline focus-visible:outline-[#82DBF7] aria-invalid:border-[#F4A4A4]" />
          </div>
          <p id={rateHintId} className="mt-1 text-[10px] leading-relaxed text-[#C2CDDF]">
            {t('tftShopLuck.scenarioAssumption', { slots: luck.sampledSlots })}
          </p>
        </div>
      )}
      <div aria-live="polite" className="min-w-0 space-y-1 text-[11px] leading-relaxed text-[#C2CDDF]">
        <p>{t('tftShopLuck.coverage', {
          n: luck.sampledRerolls, total: luck.confirmedRerolls, slots: luck.sampledSlots,
        })}{luck.confirmedFreeRerolls != null && luck.confirmedFreeRerolls > 0 ? ` ${t('tftShopLuck.free', { n: luck.confirmedFreeRerolls })}` : ''}</p>
        {target && <p>{equalTier ? t('tftShopLuck.equalTierAssumption', {
          slots: equalTier.sameTierSlots, n: equalTier.ordinaryChampionCount, version: equalTier.catalogVersion,
        }) : t(baselineExpected == null ? baselineWhy : 'tftShopLuck.assumptions')}
          {baselineExpected != null && luck.baselinePatch ? ` ${t('tftShopLuck.patch', { patch: luck.baselinePatch })}` : ''}
          {target.acquiredCopies == null ? ` ${t('tftShopLuck.acquiredUnknown')}` : ''}</p>}
      </div>
    </>
  );

  return (
    <section aria-labelledby={headingId} data-testid="tft-shop-luck"
      className={`space-y-2.5 rounded-lg border border-[#82DBF7]/20 bg-[#82DBF7]/[0.04] ${compact ? 'p-2.5' : 'p-3'}`}>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex flex-wrap items-center gap-1.5">
          <h5 id={headingId} className="text-xs font-semibold text-white">{t('tftShopLuck.title')}</h5>
          <span className="rounded border border-white/[0.12] bg-white/[0.04] px-1.5 py-0.5 text-[10px] font-medium text-[#B9C5DB]">
            {t('tftShopLuck.scope')}
          </span>
        </div>
        {(!roleMode || !targets.length) && targetPicker}
      </div>
      {roleMode && targets.length > 0 && (
        <div className="space-y-1.5">
          <div className="flex flex-wrap items-center justify-between gap-1.5">
            <div role="group" aria-label={t('tftTwoStar.roles')} className="flex flex-wrap gap-1.5">
              {roles.map(key => {
                const choice = targets.find(item => item.championId === roleTargets[key]);
                return <button key={key} type="button" aria-pressed={role === key} data-testid={`tft-luck-role-${key}`}
                  onClick={() => { if (key !== role) { setRole(key); setRateText(''); } }}
                  className={`flex min-h-7 min-w-0 items-center gap-1.5 rounded border px-2 py-1 text-[11px]
                    focus-visible:outline focus-visible:outline-[#82DBF7] ${role === key
                      ? 'border-[#82DBF7]/45 bg-[#82DBF7]/[0.10] text-[#82DBF7]'
                      : 'border-white/[0.12] bg-white/[0.04] text-[#D0D8EB] hover:bg-white/[0.08]'}`}>
                  <span className="font-semibold">{t(`tftTwoStar.role.${key}`)}</span>
                  {choice && <span className="truncate text-[#C2CDDF]">{targetName(choice)}</span>}
                </button>;
              })}
            </div>
            {targetPicker}
          </div>
          {roleTargets.carry && roleTargets.tank && <p className="text-[11px] leading-relaxed text-[#C2CDDF]">
            {t('tftTwoStar.overlap')}
          </p>}
        </div>
      )}
      {target && roleMode && (twoStar
        ? <TwoStarRerollSummary window={twoStar} name={targetName(target)} onSeek={onSeek} />
        : <p data-testid="tft-shop-luck-two-star-unverified" className="text-[11px] leading-relaxed text-[#C2CDDF]" role="status">
          {t('tftTwoStar.unverified', { name: targetName(target) })}
        </p>)}
      {roleMode ? (
        <details className="space-y-2.5">
          <summary className="cursor-pointer rounded-md border border-white/[0.10] bg-white/[0.04] px-2.5 py-1.5 text-[11px]
            font-semibold text-[#D0D8EB] hover:text-white focus-visible:outline focus-visible:outline-[#82DBF7]">
            {t('tftTwoStar.clipSamples')}
          </summary>
          {clipSamples}
        </details>
      ) : clipSamples}
    </section>
  );
}
