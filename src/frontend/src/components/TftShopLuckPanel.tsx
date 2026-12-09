import { useId, useState } from 'react';
import { useI18n, type TranslationKey } from '../i18n';
import type { TftShopLuck, TftShopLuckTarget } from '../types/models';

export function TftShopLuckPanel({ luck, compact = false }: { luck: TftShopLuck; compact?: boolean }) {
  const { t, language } = useI18n();
  const [championId, setChampionId] = useState('');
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
  const target = targets.find(x => x.championId === championId);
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
        <div className="flex max-w-full flex-wrap items-center gap-1.5">
          <label htmlFor={selectId} className="text-[11px] font-semibold text-[#D0D8EB]">{t('tftShopLuck.target')}</label>
          <select id={selectId} value={target?.championId ?? ''} onChange={event => {
            setChampionId(event.target.value);
            setRateText('');
          }}
            disabled={!targets.length}
            className="min-w-28 max-w-full rounded-md border border-white/[0.14] bg-[#151D2C] px-2 py-1.5 text-xs text-white [color-scheme:dark] focus-visible:outline focus-visible:outline-[#82DBF7] disabled:opacity-60">
            <option value="">{t(targets.length ? 'tftShopLuck.chooseTarget' : 'tftShopLuck.noTargets')}</option>
            {targets.map(option => <option key={option.championId} value={option.championId}>
              {t('tftShopLuck.targetOption', { name: targetName(option), cost: option.cost })}
            </option>)}
          </select>
        </div>
      </div>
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
    </section>
  );
}
