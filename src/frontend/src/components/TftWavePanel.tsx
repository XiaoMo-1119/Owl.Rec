import { useEffect, useMemo, useState } from 'react';
import { RefreshCw, Coins, Crosshair, Dices, Clock, Sparkles, Swords, ArrowDown, ArrowUp, Star, ArrowRight } from 'lucide-react';
import { TftPortrait } from './TftBoardVisuals';
import { cachedTftBoardPortrait } from './tftBoardAssetPaths';
import { api, formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import type { TftAugmentReview, TftFinalBoard, TftWaveGoal, TftShopLuckTarget, TimelineEvent } from '../types/models';
import { levelTableScope } from './tftShopLevelOdds';
import { supportsTftTwoStarAnalysis, tftTwoStarWindow } from './tftShopTwoStar';
import { isVerifiedTftUpgrade } from './tftAugmentReplayEvents';
import { chaseModel, highlights, shopWaves, targetOdds, passedOffers, reviewMoments, simulateBudget, type Wave } from './tftShopWaves';

const button = 'rounded border border-white/15 px-2 py-1 text-sky-200 hover:bg-white/10 disabled:opacity-50';
const input = 'rounded border border-white/15 bg-[#141825] p-1 text-white';
export function TftWavePanel({mediaServerBaseUrl, clipId, review, board, queue, seek, rescan, busy, events, recorded}: {
  mediaServerBaseUrl: string;
  events?: readonly TimelineEvent[]; recorded?: (offset: number) => boolean;
  clipId: string; review: TftAugmentReview; board?: TftFinalBoard | null; queue?: string | null;
  seek?: (time: number) => void; rescan: () => void; busy: boolean;
}) {
  const {t, language} = useI18n();
  const luck = review.shopLuck;
  const [saved, setSaved] = useState<Record<string,TftWaveGoal[]> | null>(null);
  const [draft, setDraft] = useState<TftWaveGoal[] | null>(null);
  const [selected, setSelected] = useState<number>();
  const [editingKey, setEditingKey] = useState<number>();
  const [search, setSearch] = useState('');
  const [pending, setPending] = useState(false);
  const [failed, setFailed] = useState(false);
  const [loadFailed, setLoadFailed] = useState(false);
  const [retry, setRetry] = useState(0);
  const scope = luck && levelTableScope(board, queue, luck);
  const {waves, match, activeGoal} = useMemo(() => {
    const model = luck && chaseModel(luck,board,review.shopRounds ?? []);
    const selectedGoals = new Map<number,TftWaveGoal[]>();
    const waves = shopWaves(luck?.draws ?? [], (samples, first) => {
      const key = Math.round(first.input*1000);
      const goals = saved?.[key]?.length ? saved[key] : model?.defaults(first.input) ?? [];
      for (const d of samples) selectedGoals.set(d.input,goals);
      return scope && model ? model.score(samples, () => goals) : null;
    }).map(w => ({...w, defaults:model?.defaults(w.first.input) ?? []}));
    const match = scope && model && luck ? model.score(luck.draws ?? [],
      d => selectedGoals.get(d.input) ?? model.defaults(d.input)) : null;
    return {waves, match, activeGoal:model?.active};
  }, [luck, board, review.shopRounds, scope, saved]);
  useEffect(() => {
    if (!waves.length) return;
    let active = true;
    api.waveGoals(clipId).then(data => {
      if (!data || typeof data !== 'object' || Array.isArray(data)) throw Error();
      if (active) {
        setSaved(data);
        setLoadFailed(false);
      }
    }).catch(() => { if (active) setLoadFailed(true); });
    return () => { active = false; };
  }, [clipId, waves.length, retry, luck]);
  useEffect(() => {
    if (editingKey != null && !waves.some(w => w.key === editingKey)) setDraft(null);
  }, [editingKey, waves]);
  const tags = highlights(waves);
  const wave = waves.find(w => w.key === (draft ? editingKey : selected)) ?? waves.find(w => tags.has(w.key)) ?? waves[0];
  const locale = language === 'en' ? 'en_US' : language.replace('-', '_');
  const name = (u: TftShopLuckTarget) => u.names?.[locale] || u.name;
  const catalog = new Map(luck?.targets.map(u => [u.championId,u]));
  const art = useMemo(() => {
    const images = new Map<string,string>();
    for (const round of review.shopRounds ?? []) {
      for (const snap of round.snapshots ?? []) for (const card of snap.cards) {
        if (card.imageFile && /^DA_[A-Za-z0-9_]+_Splash\.png$/i.test(card.imageFile))
          images.set(card.imageFile.replace(/_Splash\.png$/i,''),card.imageFile);
      }
    }
    return images;
  },[review.shopRounds]);
  const portrait = (unit: TftShopLuckTarget, label = name(unit)) => (
    <span className="wave-face" data-cost={unit.cost} title={label}>
      <TftPortrait name={name(unit)} championId={unit.championId} small
        source={mediaServerBaseUrl && art.has(unit.championId) && (board?.setNumber == null || board.setNumber === 19)
          ? mediaServerBaseUrl.replace(/\/$/,'')+'/tft-champion-icon/'+encodeURIComponent(art.get(unit.championId)!)
          : cachedTftBoardPortrait(mediaServerBaseUrl,unit.championId,board?.setNumber)} />
    </span>
  );
  const defaults = wave?.defaults ?? [];
  const custom = saved?.[wave?.key];
  const level = wave?.first.level;
  const goals = (editingKey === wave?.key ? draft : null) ?? (custom?.length ? custom : defaults);
  const stamp = (at: number) => <button className="text-sky-300 underline disabled:no-underline" disabled={!seek}
    onClick={() => seek?.(Math.max(0,at - 3))}>{formatDuration(at)}</button>;
  const run = async (action: () => Promise<boolean>) => {
    setFailed(false);
    setPending(true);
    try { if (!await action()) throw Error(); }
    catch { setFailed(true); }
    finally { setPending(false); }
  };
  const save = (items: TftWaveGoal[]) => run(async () => {
    if (!await api.saveWaveGoals(clipId, wave.key, items)) return false;
    setSaved(old => ({...old,[wave.key]:items}));
    setDraft(null);
    return true;
  });
  const rounds = review.shopRounds ?? [];
  const round = rounds.filter(r => r.stage === wave?.first.stage);
  const skips = wave ? passedOffers(wave,goals,catalog) : [];
  const moments = reviewMoments(review,waves,w =>
    w.key === wave?.key ? goals : saved?.[w.key]?.length ? saved[w.key] : waves.find(item => item.key === w.key)?.defaults ?? [],catalog,events,recorded);
  const estimates = rounds.flatMap(r => r.starHits ?? []).filter(h => h.source === 'shop' &&
    (h.starLevel === 2 || h.starLevel === 3) && Number.isFinite(h.offsetSeconds) && h.offsetSeconds >= 0 &&
    (!recorded || recorded(h.offsetSeconds))).sort((a,b)=>a.offsetSeconds-b.offsetSeconds);
  const timeline = moments.length ? <div className="wave-moments">
    <strong>{t('tftLuck.moments')}</strong>
    <div className="flex flex-wrap gap-1.5">
      {moments.map((m,i) => {
        const Icon = {loss:Swords,upgrade:Star,passed:ArrowRight,best:ArrowUp,worst:ArrowDown,costliest:Coins}[m.kind];
        const label = [m.stage,formatDuration(m.at),t(`tftLuck.${m.kind}`),m.secondary && t(`tftLuck.${m.secondary}`),m.detail].filter(Boolean).join(' · ');
        return <button key={i} data-kind={m.kind} title={label} aria-label={label}
          disabled={!seek || (!!draft && m.key != null && m.key !== editingKey)} onClick={() => {
            if (m.key != null && !draft) setSelected(m.key);
            seek?.(Math.max(0,m.at-3));
          }}>
          <Icon size={14} aria-hidden/><b>{m.stage}</b><time>{formatDuration(m.at)}</time>
          {m.kind !== 'loss' && <span>{t(`tftLuck.${m.kind}`)} {m.detail}</span>}
        </button>;
      })}
    </div>
    {moments.some(m=>m.kind==='loss') && <span className="inline-flex items-center gap-1 text-rose-300"><Swords size={13}/>{t('tftWave.lossShort')}</span>}
  </div> : null;
  if (!luck) return timeline;
  return <section data-testid="tft-waves" className="wave-review min-w-0 rounded-lg border border-sky-300/15 bg-sky-300/[.04] p-3 text-xs text-slate-300">
    <header className="flex flex-wrap items-center justify-between gap-2">
      <strong className="inline-flex items-center gap-2 text-sm text-white"><Dices className="text-sky-300" size={17}/>{t('tftLuck.waves')}</strong>
      <span className="inline-flex items-center gap-1.5" title={t('tftLuck.summary',{n:waves.length,samples:luck.sampledRerolls,total:luck.confirmedRerolls})}>
        <Sparkles size={14}/>{t('tftWave.read')} <b>{luck.sampledRerolls}/{luck.confirmedRerolls}</b>
      </span>
    </header>
    <div className="wave-result">
      <div><span>{t('tftLuck.match')}</span><strong className="text-sky-200">{t(`tftLuck.${match?.verdict ?? 'limited'}`)}</strong></div>
      {match && <>
        <div><span>{t('tftWave.actual')}</span><strong className="text-white">{match.actual}</strong></div>
        <div><span>{t('tftWave.expected')}</span><strong>{match.expected.toFixed(1)}</strong></div>
        <div><span>{t('tftWave.range')}</span><strong>{match.low}–{match.high}</strong></div>
      </>}
    </div>
    {match && <details>
      <summary className="cursor-pointer text-sky-200">{t('tftLuck.breakdown')}</summary>
      <ul className="mt-1 max-h-48 divide-y divide-white/10 overflow-auto">
        {match.breakdown.map(row => <li key={row.unit.championId + '/' + row.stars}
          className="flex flex-wrap justify-between gap-x-2 py-1">
          <span className="inline-flex items-center gap-2 text-white">{portrait(row.unit)}{name(row.unit)} {row.stars}★</span>
          <span className="font-mono-stats">{t('tftLuck.compare', {
            samples:row.shops, actual:row.actual, expected:row.expected.toFixed(2),
          })}</span>
        </li>)}
      </ul>
    </details>}

    {!match && !scope && <p>{t('tftLuck.unsupported')}</p>}
    {match && luck.sampledRerolls * 2 < luck.confirmedRerolls + (luck.priceCoverage?.unmatchedInputRerolls ?? 0) && <p className="text-amber-200">{t('tftLuck.lowCoverage')}</p>}

    {luck.draws == null && luck.earlierOfferStatus !== 'unsupportedRules' && luck.earlierOfferStatus !== 'editedClip'
      ? <div>{t('tftLuck.old')} <button disabled={busy || !seek} className={button} onClick={rescan}>{t('tftLuck.rescan')}</button></div>
      : !wave && <p>{t('tftLuck.noWave')}</p>}
    {timeline}
    {(failed || loadFailed) && <p role="alert" className="text-amber-200">
      {t('tftLuck.error')} {loadFailed && <button className={button} disabled={pending}
        onClick={() => setRetry(attempt => attempt + 1)}>{t('clip.retryLoad')}</button>}
    </p>}
    {wave && <>
      <div className="wave-tabs">
        <b className="inline-flex items-center gap-1"><RefreshCw size={15}/>{t('tftWave.rolls')}</b>
        {waves.map(w => <button key={w.key} disabled={pending || !!draft} aria-pressed={wave.key === w.key}
          title={[formatDuration(w.first.input),...(tags.get(w.key) ?? []).map(tag=>t(`tftLuck.${tag}`))].join(' · ')} onClick={() => setSelected(w.key)}>
          <b>{w.first.stage}</b> <span>×{w.group.length}</span>
        </button>)}
      </div>
      <div className="wave-body">
        <div className="flex flex-wrap items-center gap-2">
          <b>{wave.first.stage} · {level ? t('tftLuck.level',{n:level}) : t('tftLuck.unknown')}</b> {stamp(wave.first.input)} – {formatDuration(wave.end)}
          {(wave.unknown === 0 || wave.gold > 0) && <span className="inline-flex items-center gap-1 text-amber-200"><Coins size={14}/>{wave.unknown ? '≥' : ''}{wave.gold}g</span>}
        </div>
        <p>{t('tftLuck.price',{paid:wave.paid,free:wave.free,unknown:wave.unknown,samples:wave.samples.length,total:wave.group.length})}</p>
        {round.length === 1 && (round[0].xpGoldSpent ?? 0) > 0 && <p>{t('tftLuck.xp',{n:round[0].xpGoldSpent!})}</p>}
        {wave.score && <p>{t('tftLuck.compare',{samples:wave.score.shops,actual:wave.score.actual,expected:wave.score.expected.toFixed(2)})}{wave.score.verdict !== 'limited' && <> · {t(`tftLuck.${wave.score.verdict}`)}</>}</p>}
        <details open className="wave-draws">
          <summary className="cursor-pointer text-sky-200">{t('tftLuck.details')}</summary>
          <ol key={wave.key}>
            {wave.group.map(d => <li key={d.input}>
              {stamp(d.seen)}
              <span className="wave-price" data-price={d.price ?? 'missing'} title={d.price == null ? t('tftWave.noDebit') : undefined}>{d.price == null ? '—' : d.price === 0 ? t('tftLuck.freeRoll') : d.price+'g'}</span>
              {Array.from({length:5},(_,i) => {
                const id = d.slots[i];
                const unit = id && catalog.get(id);
                const recovered = d.recoveredSlots?.includes(i+1);
                const label = unit ? (recovered ? t('tftLuck.recovered',{name:name(unit)}) : name(unit)) : t('tftWave.missing');
                return <span key={i} className="wave-slot" title={label} aria-label={label} data-goal={goals.some(g=>g.championId===id)}>
                  {unit ? portrait(unit,label) : <span className="wave-face">—</span>}
                  <span>{unit ? name(unit) : '—'}</span>
                  {recovered && <Sparkles size={11} aria-hidden/>}
                </span>;
              })}
            </li>)}
          </ol>
        </details>
        <button className={button+' mt-1'} disabled={busy || pending || !!draft || !seek}
          onClick={() => { setSelected(wave.key); void run(() => api.refineWave(clipId,wave.first.input,wave.end)); }}>{t('tftLuck.refine')}</button>
      </div>
      {skips.length > 0 && <details className="rounded-md bg-black/15 p-2">
        <summary className="cursor-pointer text-amber-200">{t('tftLuck.passed')} · {skips.length}</summary>
          <p>{t('tftLuck.passedNote')}</p>
          <ul className="max-h-36 overflow-auto">{skips.map(item =>
            <li key={item.at+'-'+item.slot} className="border-t border-white/10 py-1">
              {stamp(item.at)} · {name(item.unit)} · {t('tftLuck.slot',{n:item.slot})} · {item.unit.cost}g · {item.gold == null
                ? t('tftLuck.unknownGold') : t('tftLuck.balance',{n:item.gold})}
            </li>)}</ul>
      </details>}
      {scope && <RollScenario key={wave.key} wave={wave} goals={goals} catalog={catalog} name={name}/>}
      <details onToggle={e => { if (!e.currentTarget.open && !pending) setDraft(null); }}>
      <summary className="wave-goals">
        <span><Crosshair size={15}/>{t('tftLuck.goals')}</span>
        {goals.map(g => {
          const unit = catalog.get(g.championId);
          return <span key={g.championId} title={unit ? name(unit) : g.championId}>
            {unit && portrait(unit)}<span>{unit ? name(unit) : g.championId} <b>{g.stars}★</b></span>
          </span>;
        })}
      </summary>
      <div className="mt-2 flex flex-wrap items-center justify-between gap-1">
        {custom?.length ? <span>{t('tftLuck.autoFirst')}</span> : null}
        {!draft && <button className={button} disabled={busy || pending || !saved || loadFailed}
          onClick={() => { setSelected(wave.key); setEditingKey(wave.key); setSearch(''); setDraft(goals); }}>{t('tftLuck.edit')}</button>}
      </div>
      {!custom?.length && !draft && <p>{t('tftLuck.auto')}</p>}
      {goals.map(goal => {
        const unit = catalog.get(goal.championId);
        const replace = (change: Partial<TftWaveGoal>) => setDraft(goals.map(g => g === goal ? {...g,...change} : g));
        const odds = unit && targetOdds(wave,unit,goal,!!scope,activeGoal);
        const visible = wave.group.flatMap(d => d.slots).filter(id => id === goal.championId).length;
        const first = luck.draws?.find(d => d.slots?.includes(goal.championId));
        const twoStar = supportsTftTwoStarAnalysis(luck.twoStarAnalysisVersion) && tftTwoStarWindow(unit?.twoStarReroll);
        const names = new Set([unit?.name,goal.championId,...Object.values(unit?.names ?? {})]);
        const hits = rounds.flatMap(r => r.starHits ?? []).filter(h => isVerifiedTftUpgrade(h) && names.has(h.unitName))
          .sort((a,b) => a.offsetSeconds - b.offsetSeconds);
        return <div key={goal.championId} className="space-y-1 border-t border-white/10 pt-2">
          <div className="flex flex-wrap items-center gap-2">
            <b className="text-white">{unit ? name(unit) : goal.championId}</b>
            {draft ? <>
              <label>{t('tftLuck.owned')} <select className={input} value={goal.owned} disabled={pending}
                onChange={e => replace({owned:Number(e.target.value)})}>
                {Array.from({length:goal.stars === 2 ? 3 : 9},(_,i) => <option key={i}>{i}</option>)}
              </select></label>
              <select className={input} aria-label={t('tftLuck.stars')} value={goal.stars} disabled={pending}
                onChange={e => {const stars = Number(e.target.value); replace({stars,owned:Math.min(goal.owned,stars === 2 ? 2 : 8)});}}>
                {[2,3].map(n => <option key={n} value={n}>{n}★</option>)}
              </select>
              <button className={button} disabled={pending} onClick={() => setDraft(goals.filter(g => g !== goal))}>{t('tftLuck.remove')}</button>
            </> : <span>{goal.owned} → {goal.stars}★</span>}
            {unit?.acquiredCopies ? <span>{t('tftLuck.bought',{n:unit.acquiredCopies})}</span> : null}
          </div>
          <p>{odds ? t('tftLuck.odds',{samples:odds.shops,n:odds.offers,expected:odds.expected.toFixed(2),need:odds.needed,
            p:new Intl.NumberFormat(language,{style:'percent',maximumSignificantDigits:3}).format(odds.chance)})
            : t('tftLuck.visible',{n:visible})}</p>
          {odds && odds.extra > 0 && <p className="text-amber-200">{t('tftLuck.outsideSample',{n:odds.extra})}</p>}
          <div className="flex flex-wrap gap-x-2">
            {first && <span>{t('tftLuck.first')} {stamp(first.seen)}</span>}
            {[2,3].map(stars => {
              const hit = hits.find(h => h.starLevel === stars) ?? (stars === 2 && twoStar ? {offsetSeconds:twoStar.firstObservedAtSeconds} : null);
              if (!hit) return null;
              const prior = luck.draws!.filter(d => d.seen + 1.01 <= hit.offsetSeconds);
              const n = prior.reduce((sum,d) => sum + (d.price ?? 0),0);
              return <span key={stars}>{stars}★ {stamp(hit.offsetSeconds)} · {prior.some(d => d.price != null)
                ? t('tftLuck.totalSpend',{n}) : t('tftLuck.spendUnknown')}</span>;
            })}
          </div>
        </div>;
      })}
      {draft && <fieldset disabled={pending} className="space-y-2">
        {draft.length < 5 && <>
          <input className={input+' w-full'} placeholder={t('tftLuck.add')} aria-label={t('tftLuck.add')}
            value={search} onChange={e => setSearch(e.target.value)}/>
          <div className="flex max-h-24 flex-wrap gap-1 overflow-auto">{luck.targets.filter(u =>
            !draft.some(g => g.championId === u.championId) &&
            [u.name,u.championId,...Object.values(u.names ?? {})].some(n => n?.toLowerCase().includes(search.trim().toLowerCase())))
            .map(u => <button className={button} key={u.championId} onClick={() => {
              setDraft([...draft,{championId:u.championId,stars:2,owned:0}]); setSearch('');
            }}>{name(u)} · {u.cost}</button>)}</div>
        </>}
        <div className="flex flex-wrap gap-2">
          <button className={button} disabled={!draft.length || busy || loadFailed} onClick={() => void save(draft)}>{t('tftLuck.save')}</button>
          <button className={button} disabled={busy || loadFailed} onClick={() => void save([])}>{t('tftLuck.reset')}</button>
          <button className={button} onClick={() => setDraft(null)}>{t('tftLuck.cancel')}</button>
        </div>
      </fieldset>}
      </details>
    </>}
    {estimates.length > 0 && <details className="wave-estimates">
      <summary>{t('tftWave.estimates')} · {estimates.length}</summary>
      <p className="my-1 text-slate-400">{t('tftShopProof.shopOnly')}</p>
      <div className="flex flex-wrap gap-1.5">
        {estimates.map((hit,i)=>{
          const unit = luck.targets.find(u => u.name === hit.unitName || u.championId === hit.unitName ||
            Object.values(u.names ?? {}).includes(hit.unitName));
          return <button key={i} className={button+' inline-flex items-center gap-1.5'} disabled={!seek}
            onClick={()=>seek?.(Math.max(0,hit.offsetSeconds-3))}>
            {unit && portrait(unit)}{unit ? name(unit) : hit.unitName} {hit.starLevel}★ · {formatDuration(hit.offsetSeconds)}
          </button>;
        })}
      </div>
    </details>}
    <details className="wave-notes">
      <summary><Clock size={14}/>{t('tftWave.explain')}</summary>
      <p>{t('tftLuck.chaseScope',{n:match?.shops ?? 0})}</p>
      {match?.verdict === 'limited' && <p>{t('tftLuck.minimum')}</p>}
      {scope === 'reference' && <p>{t('tftLuck.reference')}</p>}
      <p>{t('tftLuck.criteria')}</p>
      <p>{t('tftLuck.note')} {t('tftLuck.grade')} {t('tftLuck.rankHint')}</p>
    </details>
  </section>;
}


function RollScenario({wave, goals, catalog, name}: {
  wave: Wave; goals: TftWaveGoal[]; catalog: Map<string,TftShopLuckTarget>; name: (u:TftShopLuckTarget) => string;
}) {
  const {t,language} = useI18n();
  const options = goals.filter(g => catalog.has(g.championId));
  const [chosen,setChosen] = useState('');
  const [funds,setFunds] = useState(String(wave.first.gold ?? 50));
  const gold = funds === '' ? 0 : Number(funds);
  const [level,setLevel] = useState(wave.first.level ?? 8);
  const [cap,setCap] = useState(20);
  const goal = options.find(g => g.championId === chosen) ?? options[0];
  const target = goal && catalog.get(goal.championId);
  if (!target) return null;
  const simulate = (limit:number) => simulateBudget(target,goal,true,level,gold,limit);
  const current = simulate(cap);
  const ranges = [...new Set([0,10,20,40,cap,gold].map(simulate).filter(x => x != null).map(x => x.rolls))].sort((a,b) => a-b);
  const percent = new Intl.NumberFormat(language,{style:'percent',maximumSignificantDigits:3});
  return <details className="rounded-md border border-sky-300/20 bg-black/15 p-2">
    <summary className="cursor-pointer font-semibold text-sky-200">{t('tftLuck.scenario')}</summary>
    <div className="mt-2 space-y-2">
      <div className="flex flex-wrap gap-2">
        <select className={input+' max-w-full'} value={goal.championId} aria-label={t('tftLuck.scenarioTarget')}
          onChange={e => setChosen(e.target.value)}>
          {options.map(g => <option key={g.championId} value={g.championId}>{name(catalog.get(g.championId)!)} · {g.owned} → {g.stars}★</option>)}
        </select>
        <select className={input} value={level} aria-label={t('tftLuck.levelPick')} onChange={e => setLevel(Number(e.target.value))}>
          {Array.from({length:11},(_,i) => <option key={i} value={i+1}>{t('tftLuck.level',{n:i+1})}</option>)}
        </select>
      </div>
      <p className="text-slate-400">{t(wave.first.gold == null ? 'tftLuck.assumed' : 'tftLuck.atReveal')}</p>
      <label className="flex items-center justify-between gap-2">{t('tftLuck.funds')}
        <input className={input+' w-20'} type="number" min={0} max={999} value={funds}
          onChange={e => setFunds(e.target.value === '' ? '' : String(Math.min(999,Math.max(0,Math.floor(Number(e.target.value))))))}
          onBlur={() => { if (!funds) setFunds('0'); }}/>
      </label>
      <label className="block">{t('tftLuck.cap')} · {Math.min(cap,gold)}g
        <input className="block w-full accent-sky-300" type="range" min={0} max={gold} value={Math.min(cap,gold)}
          onChange={e => setCap(Number(e.target.value))}/>
      </label>
      {current ? <>
        <p>{t('tftLuck.reserve',{n:current.needed,g:current.reserve})}</p>
        {current.remaining === null ? <p className="text-amber-200">{t('tftLuck.short')}</p> :
          <table className="w-full table-fixed text-center text-[11px] tabular-nums">
            <thead><tr>
              <th>{t('tftLuck.whatCost')}</th><th>{t('tftLuck.rolls')}</th>
              <th>{t('tftLuck.chance')}</th><th>{t('tftLuck.left')}</th>
            </tr></thead>
            <tbody>{ranges.map(n => {
              const row = simulate(n*2)!;
              return <tr key={n} className={n === current.rolls ? 'bg-sky-300/15 font-bold text-sky-200' : 'border-t border-white/10'}>
                <td>{2*n}g</td><td>{n}</td><td>{percent.format(row.chance)}</td><td>{row.remaining}g</td>
              </tr>;
            })}</tbody>
          </table>}
      </> : <p>{t('tftLuck.noModel')}</p>}
      <p className="text-slate-400">{t('tftLuck.scenarioNote')}</p>
    </div>
  </details>;
}
