import { useId, useMemo, useState } from 'react';
import { formatDuration } from '../api/bridge';
import { useI18n, type TranslationKey } from '../i18n';
import type { TftFinalBoard, TftShopEarlierOffer, TftShopLuck, TftShopLuckTarget, TftShopRound, TftShopTwoStarReroll } from '../types/models';
import { TftPortrait } from './TftBoardVisuals';
import { cachedTftBoardPortrait, exactTftBoardUnitName } from './tftBoardAssetPaths';
import {
  getTftPlayedRoster, summarizeTftRosterOffers, supportsTftTwoStarAnalysis, tftTwoStarOfferComparison, tftTwoStarWindow, toggleTftRosterFocus,
} from './tftShopTwoStar';
import { modelEqualTierShopSample, modelShopSample, parseShopSlotRate, validatedEarlierShopOffer, verifiedShopSampleSlots } from './tftShopSampleOdds';
import { highTierLuck, levelSampleModel, levelTableScope, observedTierCopies, recoverArchiveSampleLevels, referenceUnit, rosterOfferRange, sampleLevelHistogram, set19LevelOdds } from './tftShopLevelOdds';

function LevelOddsSummary({ rule, name, levels, scope, luck }: {
  rule: NonNullable<ReturnType<typeof referenceUnit>>; name: string;
  levels: readonly number[] | null; scope: 'matched' | 'reference'; luck: TftShopLuck;
}) {
  const { t, language } = useI18n();
  const model = levelSampleModel(levels, rule.tier);
  const actual = model && model.shops === luck.sampledRerolls ? observedTierCopies(luck, rule.tier) : null;
  const named = model && model.shops === luck.sampledRerolls && rule.ordinaryCount
    ? levelSampleModel(levels, rule.tier, rule.ordinaryCount) : null;
  const number = new Intl.NumberFormat(language, { maximumFractionDigits: 2 });
  const pct = new Intl.NumberFormat(language, { style: 'percent', maximumFractionDigits: 1 });
  return <div data-testid="tft-shop-level-odds" className="space-y-1 rounded-md border border-[#82DBF7]/20 bg-[#121A28] px-2.5 py-2 text-[11px] leading-relaxed text-[#C2CDDF]">
    <p className="text-xs font-semibold text-white">{t('tftShopLevel.title', { tier: rule.tier })}</p>
    {model && levels ? <>
      <p data-testid="tft-shop-level-mix">{levels.flatMap((n, i) => n ? [t('tftShopLevel.mix', {
        level: i+1, n, rate: pct.format(set19LevelOdds[i][rule.tier-1]/100),
      })] : []).join(' · ')}</p>
      <p data-testid="tft-shop-tier-expected" className="font-medium text-[#82DBF7]">{t('tftShopLevel.expected', {
        slots: model.shops*5, tier: rule.tier, n: number.format(model.expectedCopies),
      })}{actual != null && ' · '}{actual != null && t('tftShopLevel.observed', { n: actual })}</p>
      <p>{t('tftShopLevel.coverage', { used: model.shops, complete: luck.sampledRerolls, total: luck.confirmedRerolls })}</p>
      {named && <p data-testid="tft-shop-level-named">{t('tftShopLevel.named', { name, n: number.format(named.expectedCopies),
        chance: pct.format(named.atLeastOne) })}</p>}
    </> : <p>{t('tftShopLevel.noLevels')}</p>}
    {rule.ordinaryCount == null && <p data-testid="tft-shop-unlock-rule">{t('tftShopLevel.unlock', { name })}</p>}
    <p className="text-[#A8B6CB]">{t(scope === 'matched' ? 'tftShopLevel.matched' : 'tftShopLevel.reference')}</p>
    <details>
      <summary className="w-fit cursor-pointer rounded text-[#C2E9F5] focus-visible:outline focus-visible:outline-[#82DBF7]">{t('tftShopLevel.table')}</summary>
      <table className="mt-1 w-full table-fixed text-right tabular-nums">
        <thead><tr><th scope="col" className="text-left">{t('tftShopLevel.level')}</th>
          {[1,2,3,4,5].map(v => <th key={v} scope="col">{t('tftShopLevel.cost', { n:v })}</th>)}</tr></thead>
        <tbody>{set19LevelOdds.map((r,i) => <tr key={i} className={levels?.[i] ? 'bg-[#82DBF7]/10 text-white' : ''}>
          <th scope="row" className="text-left">Lv. {i+1}</th>{r.map((v,j) => <td key={j}>{pct.format(v/100)}</td>)}</tr>)}</tbody>
      </table>
    </details>
  </div>;
}

function TwoStarRerollSummary({ window, name, onSeek }: {
  window: TftShopTwoStarReroll;
  name: string;
  onSeek?: (seconds: number) => void;
}) {
  const { t, language } = useI18n();
  const comparison = tftTwoStarOfferComparison(window);
  const formatNumber = new Intl.NumberFormat(language, { maximumFractionDigits: 3 });
  const hitChance = modelEqualTierShopSample(comparison?.reference,
    verifiedShopSampleSlots(window.sampledRerolls, window.confirmedRerolls, window.sampledSlots))?.atLeastOne;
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
            {hitChance != null && (
              <p data-testid="tft-shop-luck-two-star-first-hit">
                {t('tftShopLuck.atLeastOne', { chance: new Intl.NumberFormat(language, {
                  style: 'percent', maximumFractionDigits: 1,
                }).format(hitChance) })}
              </p>
            )}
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

function EarlierShopOfferSummary({ offer, usingScenario, rate, levelModel, ordinaryCount, tableScope, onSeek }: {
  offer: TftShopEarlierOffer;
  usingScenario: boolean;
  rate: number | null;
  levelModel?: ReturnType<typeof levelSampleModel>;
  ordinaryCount?: number | null;
  tableScope?: ReturnType<typeof levelTableScope>;
  onSeek?: (seconds: number) => void;
}) {
  const { t, language } = useI18n();
  const priorSlots = offer.earlierCompleteRerolls * 5;
  const reference = offer.equalTierReference;
  const model = usingScenario ? rate === null ? null : modelShopSample(priorSlots, rate)
    : levelModel ?? (ordinaryCount === null ? null : modelEqualTierShopSample(reference, priorSlots));
  const time = formatDuration(offer.firstObservedAtSeconds);
  const scope: TranslationKey = offer.scope === 'stitched' ? 'tftShopEarlier.stitched'
    : offer.scope === 'segment' ? 'tftShopEarlier.segment' : 'tftShopEarlier.scope';
  return (
    <div data-testid="tft-shop-earlier-offer" className="space-y-1 rounded-md border border-[#82DBF7]/20 bg-[#121A28] px-2.5 py-2 text-[11px] leading-relaxed text-[#C2CDDF]" aria-live="polite">
      <div className="flex flex-wrap items-baseline justify-between gap-x-2">
        <p className="text-xs font-semibold text-white">{t('tftShopEarlier.title')}</p>
        {onSeek ? <button type="button" className="rounded text-[#C2E9F5] underline decoration-[#82DBF7]/45 underline-offset-2 hover:text-white focus-visible:outline focus-visible:outline-[#82DBF7]"
          aria-label={t('tftShopEarlier.seek', { time })} data-testid="tft-shop-earlier-seek" onClick={() => onSeek(offer.firstObservedAtSeconds)}>
          {t('tftShopEarlier.videoTime', { time })}
        </button> : <span>{t('tftShopEarlier.videoTime', { time })}</span>}
      </div>
      {model ? (
        <>
          <p className="text-xs font-bold text-[#82DBF7]" data-testid="tft-shop-earlier-probability">
            {t('tftShopEarlier.probability', { chance: new Intl.NumberFormat(language, { style: 'percent', maximumFractionDigits: 1 }).format(model.atLeastOne) })}
          </p>
          {usingScenario ? <p>{t('tftShopEarlier.manualAssumption', { slots: priorSlots })}</p>
            : levelModel && ordinaryCount ? <p>{t('tftShopLevel.ordinary', { n: ordinaryCount })}</p>
            : reference && <p>{t('tftShopLuck.equalTierAssumption', {
              slots: reference.sameTierSlots, n: reference.ordinaryChampionCount, version: reference.catalogVersion,
            })}</p>}
          {levelModel && !usingScenario && tableScope && <p>{t(tableScope === 'matched' ? 'tftShopLevel.matched' : 'tftShopLevel.reference')}</p>}
        </>
      ) : <p data-testid="tft-shop-earlier-no-estimate">{t(offer.earlierCompleteRerolls === 0 ? 'tftShopEarlier.noSamples' : 'tftShopEarlier.noModel')}</p>}
      <p data-testid="tft-shop-earlier-coverage">{t('tftShopEarlier.coverage', {
        sampled: offer.earlierCompleteRerolls, confirmed: offer.earlierConfirmedRerolls,
      })} {t('tftShopEarlier.unmatched', { n: offer.earlierUnmatchedInputs })}</p>
      <p>{t(scope)}</p>
    </div>
  );
}

export function TftShopLuckPanel({ luck, rounds, queueMode, compact = false, onSeek, mediaServerBaseUrl, finalBoard }: {
  luck: TftShopLuck;
  rounds: readonly TftShopRound[];
  queueMode?: string | null;
  compact?: boolean;
  onSeek?: (seconds: number) => void;
  mediaServerBaseUrl: string;
  finalBoard?: TftFinalBoard | null;
}) {
  const { t, language } = useI18n();
  const [championId, setChampionId] = useState('');
  const [rateText, setRateText] = useState('');
  const [showFocus, setShowFocus] = useState(false);
  const [focusChampionIds, setFocusChampionIds] = useState<readonly string[]>([]);
  const headingId = useId();
  const selectId = useId();
  const rateId = useId();
  const rateHintId = useId();
  const locale = language === 'en' ? 'en_US' : language.replace('-', '_');
  const targetName = (target: TftShopLuckTarget) => target.names?.[locale] || target.name;
  const collator = new Intl.Collator(language);
  const targets = [...luck.targets].sort((a, b) => a.cost - b.cost ||
    collator.compare(targetName(a), targetName(b)) || collator.compare(a.championId, b.championId));
  const hasTwoStarAnalysis = supportsTftTwoStarAnalysis(luck.twoStarAnalysisVersion);
  const played = finalBoard?.units?.length ? finalBoard.units.map(unit => unit.championId) : luck.playedChampionIds;
  const roster = hasTwoStarAnalysis ? getTftPlayedRoster(targets, played, finalBoard?.units).map(entry => {
    const confirmedName = entry.target ? targetName(entry.target) : exactTftBoardUnitName(entry.championId, finalBoard?.setNumber, language);
    return { ...entry, label: confirmedName || t('tftTwoStar.unidentifiedUnit', { id: entry.championId }) };
  }) : [];
  const chosenMember = roster.find(entry => entry.championId === championId);
  const target = roster.length ? chosenMember?.target : targets.find(option => option.championId === championId);
  const chosenName = chosenMember?.label ?? (target ? targetName(target) : null);
  const activeGroup = showFocus ? roster.filter(entry => focusChampionIds.includes(entry.championId)) : roster;
  const inFocus = !!chosenMember && focusChampionIds.includes(chosenMember.championId);
  const formatReference = new Intl.NumberFormat(language, { maximumFractionDigits: 3 });
  const twoStar = tftTwoStarWindow(target?.twoStarReroll);
  const pick = (id: string) => {
    if (id === championId) return;
    setChampionId(id);
    setRateText('');
  };
  const option = (item: TftShopLuckTarget) => <option key={item.championId} value={item.championId}>
    {t('tftShopLuck.targetOption', { name: targetName(item), cost: item.cost })}
  </option>;
  const baselineExpected = luck.baselineStatus === 'available' ? target?.expectedCopies : null;
  const sampledSlots = verifiedShopSampleSlots(luck.sampledRerolls, luck.confirmedRerolls, luck.sampledSlots);
  const rate = parseShopSlotRate(rateText);
  const observed = sampledSlots !== null && target?.offeredCopies != null && Number.isSafeInteger(target.offeredCopies)
    && target.offeredCopies >= 0 && target.offeredCopies <= sampledSlots ? target.offeredCopies : null;
  const scenarioAvailable = baselineExpected == null && observed !== null && luck.baselineStatus !== 'unsupportedRules';
  const usingScenario = scenarioAvailable && rateText.trim() !== '';
  const tableScope = levelTableScope(finalBoard, queueMode, luck);
  const rule = tableScope && target ? referenceUnit(target.championId, target.cost) : null;
  const archive = useMemo(() => tableScope && (luck.completeShopLevels == null || luck.targets.some(x =>
    x.earlierOffer && x.earlierOffer.completeShopLevels == null)) ? recoverArchiveSampleLevels(luck, rounds) : null,
    [tableScope, luck, rounds]);
  const levels = useMemo(() => tableScope ? sampleLevelHistogram(luck, archive) : null, [tableScope, luck, archive]);
  const match = useMemo(() => highTierLuck(luck, levels), [luck, levels]);
  const decimal = new Intl.NumberFormat(language, { maximumFractionDigits: 1 });
  const unitRows = activeGroup.map(entry => {
    const unit = entry.target;
    const ref = unit && referenceUnit(unit.championId, unit.cost);
    const actual = unit?.offeredCopies;
    const estimate = match
      ? (ref?.ordinaryCount ? levelSampleModel(levels, ref.tier, ref.ordinaryCount) : null)
      : modelEqualTierShopSample(unit?.equalTierReference, sampledSlots);
    return { ...entry, actual, estimate };
  });
  const comparable = unitRows.filter(row => row.estimate && row.actual != null &&
    Number.isSafeInteger(row.actual) && row.actual >= 0 && row.actual <= luck.sampledSlots);
  const team = match ? rosterOfferRange(comparable.map(row => row.target!), levels, luck.sampledRerolls) : null;
  const tierTeam = summarizeTftRosterOffers(comparable, luck.sampledSlots, luck.sampledRerolls);
  const comparison = match ? team : tierTeam;
  const levelCandidate = rule?.ordinaryCount ? levelSampleModel(levels, rule.tier, rule.ordinaryCount) : null;
  const levelModel = scenarioAvailable && !usingScenario && levelCandidate?.shops === luck.sampledRerolls ? levelCandidate : null;
  const equalTierReference = scenarioAvailable && !usingScenario && !levelModel && (!rule || rule.ordinaryCount) ? target?.equalTierReference : null;
  const equalTierModel = modelEqualTierShopSample(equalTierReference, sampledSlots);
  const equalTier = equalTierModel ? equalTierReference : null;
  const model = usingScenario && rate !== null && sampledSlots !== null ? modelShopSample(sampledSlots, rate) : levelModel ?? equalTierModel;
  const expected = baselineExpected ?? model?.expectedCopies;
  const hitChance = model ? new Intl.NumberFormat(language, { style: 'percent', maximumFractionDigits: 1 })
    .format(model.atLeastOne) : null;
  const earlierOffer = luck.earlierOfferStatus === 'analyzed'
    ? validatedEarlierShopOffer(target?.earlierOffer, luck.confirmedRerolls) : null;
  const prefixModel = earlierOffer && rule?.ordinaryCount ? levelSampleModel(
    sampleLevelHistogram(luck, archive, earlierOffer), rule.tier, rule.ordinaryCount) : null;
  const earlierUnavailable: TranslationKey = luck.earlierOfferStatus === 'analyzed' ? 'tftShopEarlier.noOffer'
    : luck.earlierOfferStatus === 'editedClip' ? 'tftShopEarlier.editedClip'
      : luck.earlierOfferStatus === 'unsupportedRules' ? 'tftShopLuck.unsupportedRules' : 'tftShopEarlier.oldCache';
  const baselineWhy: TranslationKey = luck.baselineStatus === 'unknownPatch' ? 'tftShopLuck.unknownPatch'
    : luck.baselineStatus === 'unsupportedRules' ? 'tftShopLuck.unsupportedRules'
    : luck.baselineStatus === 'noCompleteSamples' ? 'tftShopLuck.noSamples' : 'tftShopLuck.referenceUnavailable';
  const format = (n: number | null | undefined, maxDecimals = 0) => n != null && Number.isFinite(n) && n >= 0 ?
    t('tftShopLuck.copies', { n: new Intl.NumberFormat(language, { maximumFractionDigits: maxDecimals }).format(n) }) : '—';
  const metrics = [
    { key: 'rerolls', title: t('tftShopLuck.confirmed'), value: t('tftShop.rollsUnit', { count: luck.confirmedRerolls }) },
    { key: 'offers', title: t('tftShopLuck.offered'), value: format(observed) },
    { key: 'expected', title: t(usingScenario ? 'tftShopLuck.customExpected' : levelModel ? 'tftShopLevel.namedExpected' : equalTier ? 'tftShopLuck.equalTierExpected' : 'tftShopLuck.expected'),
      value: format(expected, 3) },
    { key: 'acquired', title: t('tftShopLuck.acquired'), value: format(target?.acquiredCopies) },
  ];
  const targetPicker = (
    <div className="flex max-w-full flex-wrap items-center gap-1.5">
      <label htmlFor={selectId} className="text-[11px] font-semibold text-[#D0D8EB]">
        {t('tftShopLuck.target')}
      </label>
      <select id={selectId} value={target?.championId ?? ''} onChange={event => pick(event.currentTarget.value)}
        disabled={!targets.length}
        className="min-w-28 max-w-full rounded-md border border-white/[0.14] bg-[#151D2C] px-2 py-1.5 text-xs text-white [color-scheme:dark] focus-visible:outline focus-visible:outline-[#82DBF7] disabled:opacity-60">
        <option value="">{t(targets.length ? 'tftShopLuck.chooseTarget' : 'tftShopLuck.noTargets')}</option>
        {targets.map(option)}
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
              aria-invalid={usingScenario && rate === null}
              onChange={event => setRateText(event.target.value)}
              className="w-[4.5rem] rounded border border-white/[0.14] bg-[#101624] px-1.5 py-1 text-xs text-white placeholder:text-[#AAB4CB] focus-visible:outline focus-visible:outline-[#82DBF7] aria-invalid:border-[#F4A4A4]" />
          </div>
          <p id={rateHintId} className="mt-1 text-[10px] leading-relaxed text-[#C2CDDF]">
            {t('tftShopLuck.scenarioAssumption', { slots: luck.sampledSlots })}
          </p>
        </div>
      )}
      <div aria-live="polite" className="min-w-0 space-y-1 text-[11px] leading-relaxed text-[#C2CDDF]">
        {hitChance !== null && <p className="font-medium text-[#82DBF7]" data-testid="tft-shop-luck-first-hit">
          {t('tftShopLuck.atLeastOne', { chance: hitChance })}
        </p>}
        <p>{t('tftShopLuck.coverage', {
          n: luck.sampledRerolls, total: luck.confirmedRerolls, slots: luck.sampledSlots,
        })}{luck.confirmedFreeRerolls != null && luck.confirmedFreeRerolls > 0 ? ` ${t('tftShopLuck.free', { n: luck.confirmedFreeRerolls })}` : ''}</p>
        {target && <p>{levelModel && rule?.ordinaryCount ? t('tftShopLevel.ordinary', { n: rule.ordinaryCount }) : equalTier ? t('tftShopLuck.equalTierAssumption', {
          slots: equalTier.sameTierSlots, n: equalTier.ordinaryChampionCount, version: equalTier.catalogVersion,
        }) : tableScope && rule && baselineExpected == null ? t(usingScenario
          ? (tableScope === 'matched' ? 'tftShopLevel.matched' : 'tftShopLevel.reference')
          : (rule.ordinaryCount == null ? 'tftShopLevel.noNamed' : 'tftShopLevel.noExact'))
          : t(baselineExpected == null ? baselineWhy : 'tftShopLuck.assumptions')}
          {baselineExpected != null && luck.baselinePatch ? ` ${t('tftShopLuck.patch', { patch: luck.baselinePatch })}` : ''}
          {` ${t(target.acquiredCopies == null ? 'tftShopLuck.acquiredUnknown' : 'tftShopLuck.acquiredScope')}`}</p>}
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
        {!hasTwoStarAnalysis && targetPicker}
      </div>
      <div data-testid="tft-match-luck" className="space-y-1 rounded-md border border-white/10 bg-[#101723] px-3 py-2.5 text-[11px] leading-relaxed text-[#C2CDDF]">
        <div className="flex flex-wrap items-baseline justify-between gap-1">
          <h6 className="font-semibold text-white">{t('tftLuck.match')}</h6>
          <strong className={(match?.verdict === 'lucky' || match?.verdict === 'hot') ? 'text-emerald-300' : (match?.verdict === 'unlucky' || match?.verdict === 'cold') ? 'text-amber-200' : 'text-[#B3DAFA]'}>
            {t(match ? `tftLuck.${match.verdict}` : 'tftLuck.limited')}
          </strong>
        </div>
        {match ? <>
          <p className="font-mono-stats text-xs text-white">{t('tftLuck.result', {
            actual: match.actual, expected: decimal.format(match.expected), low: match.low, high: match.high,
          })}</p>
          <p>{t('tftLuck.split', { four: match.four, five: match.five, n: luck.sampledRerolls, total: match.attempts })}</p>
          {match.verdict === 'limited' && <p>{t('tftLuck.minimum')}</p>}
          {match.lowCoverage && <p className="text-amber-200">{t('tftLuck.lowCoverage')}</p>}
          <p className="text-[#A4AEC1]">{t('tftLuck.method')}</p>
          {tableScope === 'reference' && <p className="text-amber-200">{t('tftLuck.reference')}</p>}
        </> : <p>{t(luck.sampledRerolls === 0 ? 'tftLuck.noDraws' : tableScope ? 'tftLuck.incomplete' : 'tftLuck.unsupported',
          { confirmed: luck.confirmedRerolls, complete: luck.sampledRerolls })}</p>}
      </div>
      {hasTwoStarAnalysis && (roster.length ? (
        <div role="group" aria-label={t('tftTwoStar.lineup')} data-testid="tft-shop-luck-roster" className="space-y-1.5">
          <div className="flex flex-wrap items-center justify-between gap-1.5">
            <p className="text-[11px] font-semibold text-[#D0D8EB]">{t('tftTwoStar.lineup')}</p>
            <button type="button" aria-pressed={showFocus} onClick={() => setShowFocus(current => !current)}
              className="min-h-7 rounded border border-white/[0.12] px-1.5 text-[11px] text-[#C2E9F5] hover:bg-white/[0.08]
                focus-visible:outline focus-visible:outline-[#82DBF7]">
              {t(showFocus ? 'tftTwoStar.showAll' : 'tftTwoStar.chooseFocus')}
            </button>
          </div>
          <div className="flex flex-wrap gap-1.5">
            {roster.map(entry => {
              const selected = championId === entry.championId;
              const setNumber = finalBoard?.setNumber;
              const portrait = cachedTftBoardPortrait(mediaServerBaseUrl, entry.championId, setNumber);
              const starring = entry.stars ? t('library.tftFinalBoardStars', { n: entry.stars }) : null;
              const label = [entry.label, starring, showFocus && focusChampionIds.includes(entry.championId) ? t('tftTwoStar.focusMember') : null]
                .filter(Boolean).join(' · ');
              return <button key={entry.championId} type="button" aria-pressed={selected} aria-label={label} data-owl-tip={label}
                data-champion-id={entry.championId} onClick={() => pick(entry.championId)}
                className={`inline-flex min-h-7 max-w-full items-center gap-1.5 rounded border py-0.5 pl-0.5 pr-1.5 text-[11px] font-medium
                  focus-visible:outline focus-visible:outline-[#82DBF7] ${selected
                    ? 'border-[#82DBF7]/55 bg-[#82DBF7]/[0.12] text-[#C2E9F5]'
                    : 'border-white/[0.12] bg-white/[0.04] text-[#D0D8EB] hover:bg-white/[0.08]'}`}>
                <TftPortrait name={entry.label} championId={entry.championId} source={portrait} small />
                <span className="min-w-0 [overflow-wrap:anywhere]">{entry.label}</span>
                {!!entry.stars && <span aria-hidden="true" className="shrink-0 font-mono-stats text-[10px] text-[#F5D08A]">{entry.stars}★</span>}
                {showFocus && focusChampionIds.includes(entry.championId) &&
                  <span aria-hidden="true" className="size-1.5 shrink-0 rounded-full bg-[#82DBF7]" />}
              </button>;
            })}
          </div>
          {unitRows.length > 0 && <details className="rounded-md border border-white/10 px-2 py-1.5 text-[11px] text-[#C2CDDF]">
            <summary className="cursor-pointer font-medium text-[#C2E9F5]">{t('tftLuck.byUnit')}</summary>
            <table className="mt-2 w-full text-right font-mono-stats">
              <thead><tr className="text-[#A4AEC1]">
                <th className="text-left">{t('tftShopProof.finalStars')}</th>
                <th>{t('tftShopLuck.offered')}</th>
                <th>{t('tftShopLuck.expected')}</th>
              </tr></thead>
              <tbody>{unitRows.map(entry => {
                return <tr key={entry.championId} className="border-t border-white/[0.07]">
                  <td className="py-1 text-left">{entry.label} <span className="text-amber-200">{entry.stars && `${entry.stars}★`}</span></td>
                  <td>{entry.actual ?? '—'}{entry.target?.additionalVisibleCopies ? <span className="ml-1 text-[#A4AEC1]">
                    {t('tftLuck.extra', { n: entry.target.additionalVisibleCopies })}</span> : null}</td>
                  <td>{entry.estimate ? formatReference.format(entry.estimate.expectedCopies) : '—'}</td>
                </tr>;
              })}</tbody>
            </table>
            <p className="mt-1 text-[#A4AEC1]">{t('tftLuck.unitNote')}</p>
          </details>}
          <div className="space-y-1 rounded-md border border-white/[0.10] bg-[#121A28] px-2 py-1.5 text-[11px] text-[#C2CDDF]"
            data-testid="tft-shop-luck-lineup-summary" aria-live="polite">
            <div className="flex flex-wrap items-center justify-between gap-1">
              <p className="font-semibold text-[#D0D8EB]">
                {showFocus ? t('tftTwoStar.focusCount', { n: activeGroup.length }) : t('tftTwoStar.lineupSummary')}
              </p>
              {showFocus && chosenMember && <button type="button"
                disabled={!inFocus && focusChampionIds.length >= 3}
                onClick={() => setFocusChampionIds(ids => toggleTftRosterFocus(ids, chosenMember.championId))}
                className="min-h-7 rounded border border-white/[0.12] px-1.5 text-[#C2E9F5] hover:bg-white/[0.08]
                  focus-visible:outline focus-visible:outline-[#82DBF7] disabled:opacity-45">
                {t(inFocus ? 'tftTwoStar.removeFocus' : 'tftTwoStar.addFocus')}
              </button>}
            </div>
            {showFocus && !activeGroup.length ? <p>{t('tftTwoStar.focusHint')}</p> : <>
              <p>{t('tftTwoStar.fullSample', { shops: luck.sampledRerolls, slots: luck.sampledSlots })}</p>
              {comparison?.expected != null && comparison.actual != null ? <p className="font-medium text-[#82DBF7]">
                {t(match ? 'tftLuck.levelTeam' : 'tftLuck.tierTeam', {
                  n: comparable.length, total: unitRows.length,
                  actual: comparison.actual, expected: decimal.format(comparison.expected),
                })}
              </p> : <p>{t('tftShopLevel.lineup')}</p>}
              {team && team.verdict !== 'limited' && <p>{t(`tftLuck.team.${team.verdict}`, {
                low: team.low, high: team.high,
              })}</p>}
            </>}
          </div>
          {!chosenMember && <p className="text-[11px] text-[#B9C5DB]">{t('tftTwoStar.chooseLineup')}</p>}
        </div>
      ) : (
        <div className="space-y-1.5" data-testid="tft-shop-luck-manual">
          <p className="text-[11px] leading-relaxed text-[#B9C5DB]">{t('tftTwoStar.manual')}</p>
          {targetPicker}
        </div>
      ))}
      {tableScope && rule && chosenName && <LevelOddsSummary rule={rule} name={chosenName} levels={levels} scope={tableScope} luck={luck} />}
      {!!target?.additionalVisibleCopies && <p className="text-[11px] text-[#C2CDDF]">
        {t('tftLuck.partial', { name: chosenName ?? target.name, n: target.additionalVisibleCopies })}
      </p>}
      {chosenName && (earlierOffer
        ? <EarlierShopOfferSummary offer={earlierOffer} usingScenario={usingScenario} rate={rate}
          levelModel={prefixModel && prefixModel.shops === earlierOffer.earlierCompleteRerolls ? prefixModel : null}
          ordinaryCount={rule?.ordinaryCount} tableScope={tableScope} onSeek={onSeek} />
        : <p data-testid="tft-shop-earlier-unavailable" className="text-[11px] leading-relaxed text-[#B9C5DB]">
          {t(earlierUnavailable)}
        </p>)}
      {chosenName && hasTwoStarAnalysis && (twoStar
        ? <TwoStarRerollSummary window={twoStar} name={chosenName} onSeek={onSeek} />
        : <p data-testid="tft-shop-luck-two-star-unverified" className="text-[11px] leading-relaxed text-[#C2CDDF]" role="status">
          {chosenMember?.stars ? t('tftLuck.finalStar', { name: chosenName, stars: chosenMember.stars }) : t('tftTwoStar.unverified', { name: chosenName })}
        </p>)}
      {hasTwoStarAnalysis ? (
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
