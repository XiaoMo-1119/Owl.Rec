import { useEffect, useState } from 'react';
import {
  AlertTriangle,
  ArrowDown,
  ArrowRight,
  Check,
  ChevronRight,
  Coins,
  Cpu,
  Dices,
  ExternalLink,
  Minus,
  Play,
  RefreshCw,
  Sparkles,
  Square,
  Star,
  X,
} from 'lucide-react';
import { api, bridge, formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import type {
  TftAugmentChoice,
  TftAugmentReview,
  TftAugmentReviewProgress,
  TftPluginInstallProgress,
  TftShopCard,
  TftShopRound,
} from '../types/models';

const buttonClass = 'rounded-md border border-white/15 px-2.5 py-1.5 text-xs text-white hover:bg-white/10 disabled:opacity-45';

export function TftAugmentSettings({ enabled, onEnable }: {
  enabled: boolean;
  onEnable: (value: boolean) => Promise<void>;
}) {
  const { t } = useI18n();
  const [installed, setInstalled] = useState<boolean>();
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const [installProgress, setInstallProgress] = useState<TftPluginInstallProgress | null>(null);
  useEffect(() => {
    let disposed = false;
    void api.getTftAugmentStatus().then((value) => {
      if (!disposed) setInstalled(value);
    }).catch(() => {
      if (!disposed) setFailed(true);
    });
    const offProg = bridge.on<TftPluginInstallProgress>('tft-augments:installProgress', (prog) => {
      if (!disposed && prog) {
        setInstallProgress(prog);
      }
    });
    return () => {
      disposed = true;
      offProg();
    };
  }, []);

  const manage = async () => {
    const removing = installed === true;
    setBusy(true);
    setFailed(false);
    setInstallProgress(removing ? null : { phase: 'DownloadingModule', percent: 2, completedItems: 0, totalItems: 0 });
    try {
      const next = await (removing ? api.removeTftAugmentCatalog() : api.installTftAugmentCatalog());
      setInstalled(next);
      if (removing && !next) await onEnable(false);
    } catch {
      setFailed(true);
    } finally {
      setBusy(false);
      setInstallProgress(null);
    }
  };

  const progressText = installProgress
    ? installProgress.phase === 'DownloadingModule'
      ? t('tftAugment.phaseModule')
      : installProgress.phase === 'VerifyingModule'
        ? t('tftAugment.phaseVerify')
        : installProgress.phase === 'DownloadingCatalog'
          ? t('tftAugment.phaseCatalog')
          : installProgress.phase === 'DownloadingIcons'
            ? t('tftAugment.phaseIcons')
                .replace('{done}', String(installProgress.completedItems))
                .replace('{total}', String(installProgress.totalItems))
            : t('tftAugment.phaseDone')
    : null;

  return (
    <section className="space-y-2 border-t border-white/[0.08] pt-3">
      <h3 className="text-xs font-semibold text-white">{t('tftAugment.title')}</h3>
      <p className="text-[11px] text-[#9B9C9E]">{t('tftAugment.detail')}</p>
      <p className="text-[11px] text-[#9B9C9E]">{t('tftAugment.location')}</p>
      <div className="flex flex-wrap items-center gap-3">
        <button type="button" className={buttonClass} disabled={busy || (installed == null && !failed)} onClick={() => void manage()}>
          {busy && installProgress && installed !== true
            ? `${t('tftAugment.installing')} ${Math.round(installProgress.percent)}%`
            : t(busy ? 'tftAugment.working' : installed ? 'tftAugment.remove' : 'tftAugment.install')}
        </button>
        <label className="flex items-center gap-2 text-xs text-[#E8E8E8]">
          <input type="checkbox" checked={installed === true && enabled} disabled={!installed || busy}
            className="accent-[#A6B0F2]" onChange={(event) => {
              const checked = event.currentTarget.checked;
              void onEnable(checked);
            }} />
          {t('tftAugment.enable')}
        </label>
      </div>
      {busy && installProgress && installed !== true && (
        <div className="space-y-1.5 rounded-md border border-white/[0.08] bg-white/[0.03] px-3 py-2">
          <div className="flex items-center justify-between gap-2 text-[11px] text-[#CDCECF]">
            <span>{progressText}</span>
            <span className="font-mono-stats text-[#A6B0F2]">{Math.round(installProgress.percent)}%</span>
          </div>
          <div className="h-1.5 w-full overflow-hidden rounded-full bg-white/[0.08]">
            <div
              className="h-full rounded-full bg-gradient-to-r from-[#82DBF7] to-[#A6B0F2] transition-all duration-200"
              style={{ width: `${Math.max(3, Math.min(100, installProgress.percent))}%` }}
            />
          </div>
        </div>
      )}
      {failed && <p role="alert" className="text-[11px] text-[#FF727C]">{t('tftAugment.installError')}</p>}
    </section>
  );
}

interface RerollStep {
  order: number;
  slot: number;
  from: TftAugmentChoice | null;
  to: TftAugmentChoice;
  isLastInSlot: boolean;
}

function buildRoundMetrics(round: TftAugmentReview['rounds'][number]) {
  const rawRerolls = round.slots.flatMap((slot) =>
    slot.replacements.map((choice, idx) => ({
      slot: slot.slot,
      from: idx === 0 ? slot.initial : slot.replacements[idx - 1],
      to: choice,
      isLastInSlot: idx === slot.replacements.length - 1,
    })),
  );
  rawRerolls.sort((a, b) => (a.to.offsetSeconds - b.to.offsetSeconds) || (a.slot - b.slot));
  const rerolls: RerollStep[] = rawRerolls.map((step, index) => ({
    order: index + 1,
    ...step,
  }));

  const stepBySlotAndIndex = new Map<string, RerollStep>();
  for (const step of rerolls) {
    const slot = round.slots.find((s) => s.slot === step.slot);
    if (!slot) continue;
    const idx = slot.replacements.findIndex(
      (rep) => rep === step.to || (rep.name === step.to.name && rep.offsetSeconds === step.to.offsetSeconds),
    );
    if (idx >= 0) {
      stepBySlotAndIndex.set(`${step.slot}:${idx}`, step);
    }
  }

  const pickedSlot = round.selected
    ? round.slots.find((slot) => {
        const finalChoice = slot.replacements.at(-1) ?? slot.initial;
        return finalChoice?.name === round.selected?.name;
      })?.slot ?? null
    : null;

  return { rerolls, stepBySlotAndIndex, pickedSlot };
}

function CategoryBadge({
  category,
  compact = false,
}: {
  category?: string | null;
  compact?: boolean;
}) {
  const { t } = useI18n();
  if (!category) return null;

  const style = category === 'economy'
    ? 'border-amber-400/35 bg-amber-400/12 text-amber-200'
    : category === 'item'
      ? 'border-sky-400/35 bg-sky-400/12 text-sky-200'
      : category === 'emblem'
        ? 'border-purple-400/35 bg-purple-400/15 text-purple-200'
        : 'border-rose-400/35 bg-rose-400/12 text-rose-200';

  const label = category === 'economy'
    ? t(compact ? 'tftAugment.catEconomyShort' : 'tftAugment.catEconomy')
    : category === 'item'
      ? t(compact ? 'tftAugment.catItemShort' : 'tftAugment.catItem')
      : category === 'emblem'
        ? t(compact ? 'tftAugment.catEmblemShort' : 'tftAugment.catEmblem')
        : t(compact ? 'tftAugment.catCombatShort' : 'tftAugment.catCombat');

  return (
    <span className={`inline-flex shrink-0 items-center rounded border px-1 py-0.2 font-medium ${compact ? 'text-[9px]' : 'text-[10px] px-1.5'} ${style}`}>
      {label}
    </span>
  );
}

function AugmentIcon({
  choice,
  mediaServerBaseUrl,
  size = 20,
  highlight = false,
}: {
  choice: TftAugmentChoice | null;
  mediaServerBaseUrl: string;
  size?: number;
  highlight?: boolean;
}) {
  const [failedSrc, setFailedSrc] = useState<string | null>(null);
  const src =
    choice?.imageFile && mediaServerBaseUrl
      ? `${mediaServerBaseUrl}/tft-augment-icon/${encodeURIComponent(choice.imageFile)}`
      : null;

  const borderClass = highlight
    ? 'border-[#F5D08A]/55 bg-[#F5D08A]/10'
    : 'border-white/15 bg-white/[0.04]';

  return (
    <span
      style={{ width: size, height: size }}
      className={`inline-flex shrink-0 items-center justify-center overflow-hidden rounded border ${borderClass}`}
    >
      {src && failedSrc !== src ? (
        <img
          src={src}
          alt={choice?.name ?? ''}
          loading="lazy"
          onError={() => setFailedSrc(src)}
          className="h-full w-full object-cover"
        />
      ) : (
        <Sparkles
          style={{ width: Math.max(11, Math.round(size * 0.55)), height: Math.max(11, Math.round(size * 0.55)) }}
          className={highlight ? 'text-[#F5D08A]' : 'text-[#82DBF7]/70'}
        />
      )}
    </span>
  );
}

function useTftAugmentReviewData(clipId: string) {
  const [result, setResult] = useState<{ clipId: string; review: TftAugmentReview | null }>();
  const [progress, setProgress] = useState<TftAugmentReviewProgress | null>(null);
  const [confirmingReanalyze, setConfirmingReanalyze] = useState(false);
  const [reanalyzing, setReanalyzing] = useState(false);

  useEffect(() => {
    let version = 0;
    let disposed = false;
    setConfirmingReanalyze(false);
    setReanalyzing(false);

    const load = () => {
      const request = ++version;
      void api.getTftAugmentReview(clipId).then((review) => {
        if (disposed || request !== version) return;
        setResult({ clipId, review });
        if (review && review.state !== 'Queued') {
          setProgress(null);
        }
      }).catch(() => {
        if (!disposed && request === version) {
          setResult({ clipId, review: { state: 'Failed', rounds: [] } });
          setProgress(null);
        }
      });
    };

    void api.getTftAugmentReviewProgress(clipId).then((current) => {
      if (!disposed) setProgress(current ?? null);
    }).catch(() => {});

    const offUpdated = bridge.on<{ clipId: string }>('tft-augments:updated', (event) => {
      if (event.clipId === clipId) load();
    });
    const offProgress = bridge.on<TftAugmentReviewProgress>('tft-augments:progress', (event) => {
      if (event.clipId !== clipId) return;
      if (event.phase === 'Done') {
        setProgress(null);
      } else {
        setProgress(event);
      }
    });

    load();
    return () => {
      disposed = true;
      version++;
      offUpdated();
      offProgress();
    };
  }, [clipId]);

  const review = result?.clipId === clipId ? result.review : null;

  const confirmReanalyze = async () => {
    if (reanalyzing) return;
    setReanalyzing(true);
    setConfirmingReanalyze(false);
    try {
      const queued = await api.reanalyzeTftAugmentReview(clipId);
      if (queued) {
        setProgress({ clipId, phase: 'Preparing', percent: 2, completedRounds: 0, totalRounds: 0 });
        setResult({ clipId, review: { state: 'Queued', rounds: [] } });
      }
    } finally {
      setReanalyzing(false);
    }
  };

  return {
    review,
    progress,
    confirmingReanalyze,
    setConfirmingReanalyze,
    reanalyzing,
    confirmReanalyze,
  };
}

function ReanalyzeWarningBox({
  busy,
  onConfirm,
  onCancel,
}: {
  busy: boolean;
  onConfirm: () => void;
  onCancel: () => void;
}) {
  const { t } = useI18n();
  return (
    <div className="rounded-md border border-amber-400/35 bg-amber-400/[0.08] p-2.5 text-[11px] space-y-2">
      <div className="flex items-start gap-2">
        <AlertTriangle className="mt-0.5 h-3.5 w-3.5 shrink-0 text-amber-300" />
        <div className="min-w-0 space-y-0.5">
          <p className="font-semibold text-amber-200">{t('tftAugment.cpuWarnTitle')}</p>
          <p className="text-[#CDCECF]/90 leading-relaxed">{t('tftAugment.cpuWarnDetail')}</p>
        </div>
      </div>
      <div className="flex items-center justify-end gap-1.5">
        <button
          type="button"
          onClick={onCancel}
          className="rounded border border-white/15 px-2 py-1 text-[10px] text-[#CDCECF] hover:bg-white/10 cursor-pointer"
        >
          {t('tftAugment.cancel')}
        </button>
        <button
          type="button"
          disabled={busy}
          onClick={onConfirm}
          className="rounded border border-amber-300/40 bg-amber-400/20 px-2 py-1 text-[10px] font-semibold text-amber-100 hover:bg-amber-400/30 cursor-pointer disabled:opacity-45"
        >
          {t('tftAugment.confirmReanalyze')}
        </button>
      </div>
    </div>
  );
}

function AnalysisProgressBar({ progress }: { progress: TftAugmentReviewProgress | null }) {
  const { t } = useI18n();
  const percent = Math.max(0, Math.min(100, progress?.percent ?? 0));
  const stageText = progress?.phase === 'AnalyzingShop'
    ? t('tftAugment.analyzingShop')
    : progress?.phase === 'RefiningSelection' && progress.stage
      ? t('tftAugment.refiningSelection', { stage: progress.stage })
      : progress?.stage && progress.totalRounds > 0
        ? t('tftAugment.analyzingStage', {
            stage: progress.stage,
            done: Math.min(progress.completedRounds + 1, progress.totalRounds),
            total: progress.totalRounds,
          })
        : t('tftAugment.analyzingGeneric');

  return (
    <div className="rounded-md border border-[#82DBF7]/25 bg-[#82DBF7]/[0.06] p-2.5 space-y-1.5">
      <div className="flex items-center justify-between gap-2 text-[11px]">
        <span className="truncate font-medium text-[#E8E8E8]">{stageText}</span>
        <span className="shrink-0 font-mono-stats font-semibold text-[#82DBF7]">{percent}%</span>
      </div>
      <div className="h-1.5 w-full overflow-hidden rounded-full bg-white/10">
        <div
          className="h-full rounded-full bg-gradient-to-r from-[#818CF8] to-[#82DBF7] transition-all duration-300"
          style={{ width: `${Math.max(5, percent)}%` }}
        />
      </div>
      <div className="flex items-center gap-1.5 text-[10px] text-[#9B9C9E]">
        <Cpu className="h-3 w-3 shrink-0 text-[#82DBF7]/80" />
        <span>{t('tftAugment.cpuRunningHint')}</span>
      </div>
    </div>
  );
}

function shopCostStyle(cost: number): string {
  switch (cost) {
    case 1: return 'border-slate-400/30 bg-slate-400/10 text-slate-200';
    case 2: return 'border-emerald-400/35 bg-emerald-400/12 text-emerald-200';
    case 3: return 'border-sky-400/35 bg-sky-400/12 text-sky-200';
    case 4: return 'border-purple-400/40 bg-purple-400/15 text-purple-200';
    case 5:
    case 6:
    case 7: return 'border-amber-400/45 bg-amber-400/15 text-amber-200';
    default: return 'border-white/15 bg-white/[0.05] text-[#E8E8E8]';
  }
}

function ShopCardChip({ card, compact }: { card: TftShopCard; compact?: boolean }) {
  const { t } = useI18n();
  return (
    <span
      className={`inline-flex items-center gap-1 rounded border font-medium ${
        compact ? 'px-1.5 py-0.5 text-[10px]' : 'px-2 py-0.5 text-[11px]'
      } ${shopCostStyle(card.cost)} ${card.purchased ? 'ring-1 ring-[#F5D08A]/60' : ''}`}
      title={card.purchased ? `${card.name} (${t('tftShop.boughtTag')})` : card.name}
    >
      {card.cost > 0 && (
        <span className="font-mono-stats text-[9px] opacity-80">{card.cost}g</span>
      )}
      <span className="truncate max-w-[96px]">{card.name}</span>
      {card.purchased && <Check className="h-2.5 w-2.5 shrink-0 text-[#F5D08A]" />}
    </span>
  );
}

function TftShopReviewView({
  shopRounds,
  onSeek,
  canSeek,
  compact = false,
}: {
  shopRounds: TftShopRound[];
  onSeek: (seconds: number) => void;
  canSeek: boolean;
  compact?: boolean;
}) {
  const { t } = useI18n();

  if (shopRounds.length === 0) {
    return (
      <div className={compact ? 'text-[11px] text-[#9B9C9E]' : 'dpm-glass rounded-lg border border-white/[0.09] p-6 text-center text-xs text-[#9B9C9E]'}>
        {t('tftShop.empty')}
      </div>
    );
  }

  const rollDownRounds = shopRounds.filter((r) => r.isRollDown);
  const totalRolls = shopRounds.reduce((sum, r) => sum + r.rollCount, 0);
  const totalRollGold = shopRounds.reduce((sum, r) => sum + r.rollGoldSpent, 0);
  const totalStarHits = shopRounds.reduce((sum, r) => sum + r.starHits.length, 0);

  return (
    <div className={compact ? 'space-y-2.5' : 'space-y-4'}>
      {/* Summary Strip */}
      <div className={`grid ${compact ? 'grid-cols-2 gap-1.5' : 'grid-cols-2 md:grid-cols-4 gap-2.5'}`}>
        <div className="rounded-md border border-white/[0.08] bg-white/[0.03] px-2.5 py-1.5">
          <div className="text-[10px] text-[#9B9C9E]">{t('tftShop.summaryRollDowns')}</div>
          <div className="font-mono-stats text-xs font-bold text-[#F5D08A]">{rollDownRounds.length}</div>
        </div>
        <div className="rounded-md border border-white/[0.08] bg-white/[0.03] px-2.5 py-1.5">
          <div className="text-[10px] text-[#9B9C9E]">{t('tftShop.summaryTotalRolls')}</div>
          <div className="font-mono-stats text-xs font-bold text-[#82DBF7]">
            {t('tftShop.rollsUnit', { count: totalRolls })}
          </div>
        </div>
        <div className="rounded-md border border-white/[0.08] bg-white/[0.03] px-2.5 py-1.5">
          <div className="text-[10px] text-[#9B9C9E]">{t('tftShop.summaryRollGold')}</div>
          <div className="font-mono-stats text-xs font-bold text-amber-200">
            {t('tftShop.goldUnit', { gold: totalRollGold })}
          </div>
        </div>
        <div className="rounded-md border border-white/[0.08] bg-white/[0.03] px-2.5 py-1.5">
          <div className="text-[10px] text-[#9B9C9E]">{t('tftShop.summaryStarHits')}</div>
          <div className="font-mono-stats text-xs font-bold text-emerald-200">{totalStarHits}</div>
        </div>
      </div>

      {/* Key Roll-Down Highlights */}
      {rollDownRounds.length > 0 && (
        <div className="space-y-1.5">
          <h5 className="text-[10px] font-bold uppercase tracking-[0.06em] text-[#F5D08A]/90">
            {t('tftShop.rollDownHighlights')}
          </h5>
          <div className="space-y-1.5">
            {rollDownRounds.map((round) => (
              <div
                key={`rd-${round.stage}-${round.offsetSeconds}`}
                className="rounded-lg border border-[#F5D08A]/35 bg-[#F5D08A]/[0.06] px-2.5 py-2 space-y-1.5 text-xs"
              >
                <div className="flex flex-wrap items-center justify-between gap-1.5">
                  <div className="flex flex-wrap items-center gap-1.5">
                    <span className="font-bold text-white">
                      {/^\d+-\d+$/.test(round.stage) ? `Stage ${round.stage}` : round.stage}
                    </span>
                    {round.level != null && (
                      <span className="rounded bg-white/[0.08] px-1.5 py-0.5 font-mono-stats text-[10px] text-[#CDCECF]">
                        Lv.{round.level}
                      </span>
                    )}
                    <span className="inline-flex items-center gap-1 rounded bg-[#82DBF7]/15 px-1.5 py-0.5 font-mono-stats text-[10px] font-semibold text-[#82DBF7]">
                      <Dices className="h-2.5 w-2.5" />
                      {t('tftShop.rollsUnit', { count: round.rollCount })}
                    </span>
                    <span className="inline-flex items-center gap-1 rounded bg-amber-400/15 px-1.5 py-0.5 font-mono-stats text-[10px] font-semibold text-amber-200">
                      <Coins className="h-2.5 w-2.5" />
                      {t('tftShop.rollSpent', { gold: round.rollGoldSpent })}
                    </span>
                    {round.startGold != null && round.endGold != null && (
                      <span className="font-mono-stats text-[10px] text-[#9B9C9E]">
                        {round.startGold}g → {round.endGold}g
                      </span>
                    )}
                  </div>
                  <button
                    type="button"
                    disabled={!canSeek}
                    onClick={() => onSeek(round.offsetSeconds)}
                    className="inline-flex items-center gap-1 rounded border border-[#F5D08A]/35 bg-[#F5D08A]/12 px-1.5 py-0.5 font-mono-stats text-[10px] text-[#F5D08A] enabled:hover:bg-[#F5D08A]/22 cursor-pointer disabled:cursor-default"
                  >
                    <Play className="h-2.5 w-2.5" />
                    {formatDuration(round.offsetSeconds)}
                  </button>
                </div>

                {round.starHits.length > 0 && (
                  <div className="flex flex-wrap items-center gap-1">
                    {round.starHits.map((hit, idx) => (
                      <button
                        key={`rd-hit-${idx}-${hit.unitName}`}
                        type="button"
                        disabled={!canSeek}
                        onClick={() => onSeek(hit.offsetSeconds)}
                        className={`inline-flex items-center gap-1 rounded border px-1.5 py-0.5 text-[10px] font-semibold cursor-pointer disabled:cursor-default ${
                          hit.starLevel >= 3
                            ? 'border-amber-300/60 bg-amber-400/25 text-amber-100'
                            : 'border-[#F5D08A]/40 bg-[#F5D08A]/15 text-[#F5D08A]'
                        }`}
                      >
                        {hit.starLevel >= 3
                          ? t('tftShop.starHitThree', { unit: hit.unitName })
                          : t('tftShop.starHitTwo', { unit: hit.unitName })}
                      </button>
                    ))}
                  </div>
                )}
              </div>
            ))}
          </div>
        </div>
      )}

      {/* All Rounds Accordion */}
      <div className="space-y-1.5">
        <h5 className="text-[10px] font-bold uppercase tracking-[0.06em] text-[#686B6E]">
          {t('tftShop.allRounds')}
        </h5>
        <div className="space-y-1.5">
          {shopRounds.map((round) => (
            <details
              key={`shop-${round.stage}-${round.offsetSeconds}`}
              open={!compact && round.isRollDown}
              className={`dpm-glass rounded-md border px-2.5 py-2 text-xs ${
                round.isRollDown
                  ? 'border-[#F5D08A]/30 bg-[#F5D08A]/[0.03]'
                  : 'border-white/[0.09] bg-white/[0.025]'
              }`}
            >
              <summary className="flex cursor-pointer flex-wrap items-center justify-between gap-1.5 select-none">
                <div className="flex flex-wrap items-center gap-1.5 min-w-0">
                  <span className="font-semibold text-white">
                    {/^\d+-\d+$/.test(round.stage) ? `Stage ${round.stage}` : round.stage}
                  </span>
                  {round.level != null && (
                    <span className="rounded bg-white/[0.07] px-1 py-0.5 font-mono-stats text-[9px] text-[#9B9C9E]">
                      Lv.{round.level}
                    </span>
                  )}
                  {round.isRollDown && (
                    <span className="rounded bg-[#F5D08A]/18 px-1.5 py-0.5 text-[9px] font-bold text-[#F5D08A]">
                      {t('tftShop.rollDownBadge')}
                    </span>
                  )}
                  {round.rollCount > 0 && (
                    <span className="rounded bg-[#82DBF7]/12 px-1.5 py-0.5 font-mono-stats text-[10px] text-[#82DBF7]">
                      {t('tftShop.rollsUnit', { count: round.rollCount })} · {t('tftShop.goldUnit', { gold: round.rollGoldSpent })}
                    </span>
                  )}
                  {round.starHits.map((hit, idx) => (
                    <span
                      key={`sum-hit-${idx}-${hit.unitName}`}
                      className="rounded bg-emerald-400/15 px-1.5 py-0.5 text-[10px] font-semibold text-emerald-200"
                    >
                      {hit.starLevel >= 3 ? `★★★ ${hit.unitName}` : `★★ ${hit.unitName}`}
                    </span>
                  ))}
                </div>
                <span className="font-mono-stats text-[10px] text-[#9B9C9E] shrink-0">
                  {round.startGold != null && round.endGold != null && round.startGold !== round.endGold
                    ? `${round.startGold}g → ${round.endGold}g`
                    : round.startGold != null
                      ? `${round.startGold}g`
                      : formatDuration(round.offsetSeconds)}
                </span>
              </summary>

              <div className="mt-2 space-y-1.5 border-t border-white/[0.06] pt-2">
                {round.snapshots.map((snap) => (
                  <div
                    key={`snap-${round.stage}-${snap.rollIndex}-${snap.offsetSeconds}`}
                    className="rounded border border-white/[0.06] bg-white/[0.02] px-2 py-1.5 space-y-1"
                  >
                    <div className="flex items-center justify-between gap-2 text-[10px]">
                      <div className="flex items-center gap-1.5">
                        <span className={snap.rollIndex === 0 ? 'font-semibold text-[#CDCECF]' : 'font-semibold text-[#82DBF7]'}>
                          {snap.rollIndex === 0 ? t('tftShop.initialShop') : t('tftShop.rollStep', { index: snap.rollIndex })}
                        </span>
                        {snap.isFreeRoll && (
                          <span className="rounded bg-emerald-400/15 px-1 py-0.2 text-[9px] text-emerald-200">
                            {t('tftShop.freeRoll')}
                          </span>
                        )}
                        {snap.gold != null && (
                          <span className="font-mono-stats text-amber-200/90">{snap.gold}g</span>
                        )}
                      </div>
                      <button
                        type="button"
                        disabled={!canSeek}
                        onClick={() => onSeek(snap.offsetSeconds)}
                        className="font-mono-stats text-[#9B9C9E] enabled:hover:text-white cursor-pointer disabled:cursor-default"
                      >
                        {formatDuration(snap.offsetSeconds)}
                      </button>
                    </div>
                    <div className="flex flex-wrap gap-1">
                      {snap.cards.length > 0 ? (
                        snap.cards.map((card) => (
                          <ShopCardChip key={`c-${snap.rollIndex}-${card.slot}-${card.name}`} card={card} compact={compact} />
                        ))
                      ) : (
                        <span className="text-[10px] text-[#686B6E]">{t('tftShop.noCards')}</span>
                      )}
                    </div>
                  </div>
                ))}
              </div>
            </details>
          ))}
        </div>
      </div>
    </div>
  );
}

export function TftAugmentReviewPanel({ clipId, mediaServerBaseUrl, onSeek, canSeek }: {
  clipId: string;
  mediaServerBaseUrl: string;
  onSeek: (seconds: number) => void;
  canSeek: boolean;
}) {
  const { t } = useI18n();
  const [activeTab, setActiveTab] = useState<'augments' | 'shop'>('augments');
  const {
    review,
    progress,
    confirmingReanalyze,
    setConfirmingReanalyze,
    reanalyzing,
    confirmReanalyze,
  } = useTftAugmentReviewData(clipId);

  if (!review) return null;

  const shopRounds = review.shopRounds ?? [];
  const rollDownCount = shopRounds.filter((r) => r.isRollDown).length;

  const slotLabel = (slot: number) => {
    if (slot === 1) return t('tftAugment.slotLeft');
    if (slot === 2) return t('tftAugment.slotCenter');
    if (slot === 3) return t('tftAugment.slotRight');
    return String(slot);
  };

  const choiceNameButton = (choice: TftAugmentChoice | null, className: string) => choice ? (
    <button
      type="button"
      disabled={!canSeek}
      title={choice.description ?? choice.name}
      onClick={() => onSeek(choice.offsetSeconds)}
      className={`text-left truncate cursor-pointer disabled:cursor-default ${className}`}
    >
      {choice.name}
    </button>
  ) : <span className="text-[#9B9C9E]">{t('tftAugment.unknown')}</span>;

  const timeButton = (choice: TftAugmentChoice | null) => choice ? (
    <button
      type="button"
      disabled={!canSeek}
      onClick={() => onSeek(choice.offsetSeconds)}
      className="shrink-0 font-mono-stats text-[10px] text-[#9B9C9E] enabled:hover:text-white cursor-pointer disabled:cursor-default"
    >
      {formatDuration(choice.offsetSeconds)}
    </button>
  ) : null;

  const isAnalyzing = review.state === 'Queued' || progress !== null;

  const stateText = review.state === 'Queued' ? t('tftAugment.queued')
    : review.state === 'OcrUnavailable' ? t('tftAugment.ocrUnavailable')
    : review.state === 'Failed' ? t('tftAugment.failed')
    : t('tftAugment.noRounds');

  return (
    <section className="space-y-2 border-t border-white/[0.08] pt-4">
      <div className="flex items-center justify-between gap-1.5">
        <h4 className="text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E] truncate">{t('tftAugment.title')}</h4>
        <div className="flex shrink-0 items-center gap-1">
          <button
            type="button"
            onClick={() => void api.openTftAugmentWindow(clipId)}
            title={t('tftAugment.openWindow')}
            className="inline-flex items-center gap-1 rounded border border-white/12 bg-white/[0.03] px-1.5 py-0.5 text-[10px] text-[#CDCECF] hover:bg-white/[0.09] hover:text-white cursor-pointer"
          >
            <ExternalLink className="h-2.5 w-2.5" />
            {t('tftAugment.openWindow')}
          </button>
          {!isAnalyzing && canSeek && (
            <button
              type="button"
              disabled={reanalyzing}
              onClick={() => setConfirmingReanalyze((v) => !v)}
              className="inline-flex items-center gap-1 rounded border border-white/12 bg-white/[0.03] px-1.5 py-0.5 text-[10px] text-[#CDCECF] hover:bg-white/[0.09] hover:text-white cursor-pointer disabled:opacity-45"
            >
              <RefreshCw className={`h-2.5 w-2.5 ${reanalyzing ? 'animate-spin' : ''}`} />
              {t('tftAugment.reanalyze')}
            </button>
          )}
        </div>
      </div>

      {confirmingReanalyze && (
        <ReanalyzeWarningBox
          busy={reanalyzing}
          onConfirm={() => void confirmReanalyze()}
          onCancel={() => setConfirmingReanalyze(false)}
        />
      )}

      {isAnalyzing && <AnalysisProgressBar progress={progress} />}

      {!isAnalyzing && (
        <div className="grid grid-cols-2 gap-1 rounded-md border border-white/[0.08] bg-white/[0.03] p-0.5 text-[10px]">
          <button
            type="button"
            onClick={() => setActiveTab('augments')}
            className={`rounded px-2 py-1 font-semibold transition-colors cursor-pointer ${
              activeTab === 'augments'
                ? 'bg-[#A6B0F2]/22 text-white'
                : 'text-[#9B9C9E] hover:text-white'
            }`}
          >
            {t('tftShop.tabAugments')} ({review.rounds.length})
          </button>
          <button
            type="button"
            onClick={() => setActiveTab('shop')}
            className={`rounded px-2 py-1 font-semibold transition-colors cursor-pointer ${
              activeTab === 'shop'
                ? 'bg-[#82DBF7]/20 text-white'
                : 'text-[#9B9C9E] hover:text-white'
            }`}
          >
            {t('tftShop.tabShop')}{rollDownCount > 0 ? ` (${rollDownCount})` : shopRounds.length > 0 ? ` (${shopRounds.length})` : ''}
          </button>
        </div>
      )}

      {!isAnalyzing && activeTab === 'shop' ? (
        <TftShopReviewView shopRounds={shopRounds} onSeek={onSeek} canSeek={canSeek} compact />
      ) : !isAnalyzing && review.rounds.length === 0 ? (
        <p className="text-[11px] text-[#9B9C9E]">{stateText}</p>
      ) : activeTab === 'augments' && review.rounds.length > 0 ? (
        <div className="space-y-2">
          {review.rounds.map((round) => {
            const { rerolls, stepBySlotAndIndex, pickedSlot } = buildRoundMetrics(round);
            const roundTitle = /^\d+-\d+$/.test(round.stage)
              ? `Stage ${round.stage}`
              : t('tftAugment.genericRound');

            return (
              <details
                key={`${round.stage}-${round.offsetSeconds}`}
                className="dpm-glass rounded-md border border-white/[0.09] bg-white/[0.03] px-2.5 py-2 text-xs"
              >
                <summary className="flex cursor-pointer items-center justify-between gap-2 select-none">
                  <div className="flex min-w-0 items-center gap-1.5">
                    <span className="font-semibold text-white">{roundTitle}</span>
                    {rerolls.length > 0 && (
                      <span className="rounded bg-[#82DBF7]/12 px-1.5 py-0.5 text-[10px] font-medium text-[#82DBF7]">
                        {t('tftAugment.rerollCount', { count: rerolls.length })}
                      </span>
                    )}
                  </div>
                  {round.selected && (
                    <div className="flex min-w-0 items-center gap-1.5">
                      <AugmentIcon choice={round.selected} mediaServerBaseUrl={mediaServerBaseUrl} size={18} highlight />
                      <span className="max-w-[92px] truncate text-[11px] font-medium text-[#F5D08A]">
                        {round.selected.name}
                      </span>
                    </div>
                  )}
                </summary>

                <div className="mt-2.5 space-y-2">
                  {/* Unified Before -> After slot cards */}
                  <ul className="space-y-1.5">
                    {round.slots.map((slot) => {
                      const hasReroll = slot.replacements.length > 0;
                      const isInitialPicked = !hasReroll && pickedSlot === slot.slot;
                      return (
                        <li
                          key={slot.slot}
                          className={`rounded border px-2 py-1.5 space-y-1 ${
                            pickedSlot === slot.slot
                              ? 'border-[#F5D08A]/35 bg-[#F5D08A]/[0.05]'
                              : 'border-white/[0.07] bg-white/[0.02]'
                          }`}
                        >
                          <div className="flex items-center justify-between gap-1.5">
                            <div className="flex min-w-0 items-center gap-1">
                              <span className="inline-flex h-4 min-w-[18px] shrink-0 items-center justify-center rounded bg-white/[0.08] px-1 text-[10px] font-semibold text-[#CDCECF]">
                                {slotLabel(slot.slot)}
                              </span>
                              {hasReroll && (
                                <span className="shrink-0 rounded bg-white/[0.06] px-1 text-[9px] text-[#9B9C9E]">
                                  {t('tftAugment.beforeReroll')}
                                </span>
                              )}
                              <AugmentIcon
                                choice={slot.initial}
                                mediaServerBaseUrl={mediaServerBaseUrl}
                                size={18}
                                highlight={isInitialPicked}
                              />
                              {choiceNameButton(
                                slot.initial,
                                hasReroll
                                  ? 'text-[#9B9C9E] line-through enabled:hover:text-[#CDCECF]'
                                  : isInitialPicked
                                    ? 'font-medium text-[#F5D08A] enabled:hover:underline'
                                    : 'text-[#C5D0FF] enabled:hover:underline',
                              )}
                              <CategoryBadge category={slot.initial?.category} compact />
                              {isInitialPicked && (
                                <span className="shrink-0 rounded bg-[#F5D08A]/18 px-1 text-[9px] font-semibold text-[#F5D08A]">
                                  {t('tftAugment.pickedTag')}
                                </span>
                              )}
                            </div>
                            {timeButton(slot.initial)}
                          </div>

                          {slot.replacements.map((choice, idx) => {
                            const step = stepBySlotAndIndex.get(`${slot.slot}:${idx}`);
                            const isLast = idx === slot.replacements.length - 1;
                            const isFinalPicked = isLast && pickedSlot === slot.slot;
                            return (
                              <div
                                key={`${slot.slot}-rep-${idx}-${choice.offsetSeconds}`}
                                className="flex items-center justify-between gap-1.5 border-t border-white/[0.05] pt-1 pl-1"
                              >
                                <div className="flex min-w-0 items-center gap-1">
                                  <span className="shrink-0 text-[#82DBF7]/80">↳</span>
                                  {step && (
                                    <span className="shrink-0 rounded bg-[#82DBF7]/15 px-1 font-mono-stats text-[9px] font-bold text-[#82DBF7]">
                                      #{step.order}
                                    </span>
                                  )}
                                  {isLast && (
                                    <span className="shrink-0 rounded bg-emerald-400/12 px-1 text-[9px] font-medium text-emerald-200">
                                      {t('tftAugment.afterReroll')}
                                    </span>
                                  )}
                                  <AugmentIcon
                                    choice={choice}
                                    mediaServerBaseUrl={mediaServerBaseUrl}
                                    size={18}
                                    highlight={isFinalPicked}
                                  />
                                  {choiceNameButton(
                                    choice,
                                    isFinalPicked
                                      ? 'font-medium text-[#F5D08A] enabled:hover:underline'
                                      : 'text-[#C5D0FF] enabled:hover:underline',
                                  )}
                                  <CategoryBadge category={choice.category} compact />
                                  {isFinalPicked && <Star className="h-2.5 w-2.5 shrink-0 fill-[#F5D08A] text-[#F5D08A]" />}
                                </div>
                                {timeButton(choice)}
                              </div>
                            );
                          })}
                        </li>
                      );
                    })}
                  </ul>

                  {/* Compact chronological reroll order strip */}
                  {rerolls.length > 0 && (
                    <div className="flex flex-wrap items-center gap-1 rounded bg-white/[0.02] px-2 py-1.5 text-[10px]">
                      <span className="font-semibold text-[#686B6E] mr-0.5">{t('tftAugment.rerollOrder')}</span>
                      {rerolls.map((step, i) => (
                        <span key={`seq-${step.order}-${step.slot}`} className="inline-flex items-center gap-1">
                          {i > 0 && <ChevronRight className="h-2.5 w-2.5 text-[#686B6E]" />}
                          <button
                            type="button"
                            disabled={!canSeek}
                            onClick={() => onSeek(step.to.offsetSeconds)}
                            className="inline-flex items-center gap-1 rounded bg-[#A6B0F2]/15 px-1.5 py-0.5 text-[#C5D0FF] hover:bg-[#A6B0F2]/25 cursor-pointer disabled:cursor-default"
                          >
                            <span className="font-mono-stats font-bold text-[#A6B0F2]">#{step.order}</span>
                            <span>{slotLabel(step.slot)}</span>
                            <span className="font-mono-stats text-[#9B9C9E]">{formatDuration(step.to.offsetSeconds)}</span>
                          </button>
                        </span>
                      ))}
                    </div>
                  )}

                  {/* Final pick footer */}
                  <div className="flex items-center justify-between gap-1.5 rounded border border-[#F5D08A]/25 bg-[#F5D08A]/[0.07] px-2 py-1.5">
                    <div className="flex min-w-0 items-center gap-1.5">
                      <span className="shrink-0 text-[10px] font-semibold text-[#F5D08A]/90">
                        {t('tftAugment.selected')}
                      </span>
                      {pickedSlot !== null && (
                        <span className="inline-flex h-4 min-w-[18px] shrink-0 items-center justify-center rounded bg-[#F5D08A]/18 px-1 text-[10px] font-semibold text-[#F5D08A]">
                          {slotLabel(pickedSlot)}
                        </span>
                      )}
                      <AugmentIcon choice={round.selected} mediaServerBaseUrl={mediaServerBaseUrl} size={20} highlight />
                      {choiceNameButton(round.selected, 'font-semibold text-[#F5D08A] enabled:hover:underline')}
                      <CategoryBadge category={round.selected?.category} compact />
                    </div>
                    {timeButton(round.selected)}
                  </div>
                </div>
              </details>
            );
          })}
        </div>
      ) : null}
    </section>
  );
}

export function TftAugmentReviewStandaloneView({
  initialClipId,
  mediaServerBaseUrl,
}: {
  initialClipId: string;
  mediaServerBaseUrl: string;
}) {
  const { t } = useI18n();
  const [clipId, setClipId] = useState(initialClipId);
  const [clipTitle, setClipTitle] = useState<string>('');
  const [activeTab, setActiveTab] = useState<'augments' | 'shop'>('augments');

  useEffect(() => {
    const offSelect = bridge.on<{ clipId: string }>('tft-augments:selectClip', (event) => {
      if (event?.clipId) setClipId(event.clipId);
    });
    return offSelect;
  }, []);

  useEffect(() => {
    let cancelled = false;
    void api.getClip(clipId).then((clip) => {
      if (!cancelled) setClipTitle(clip?.title ?? '');
    }).catch(() => {
      if (!cancelled) setClipTitle('');
    });
    return () => { cancelled = true; };
  }, [clipId]);

  const {
    review,
    progress,
    confirmingReanalyze,
    setConfirmingReanalyze,
    reanalyzing,
    confirmReanalyze,
  } = useTftAugmentReviewData(clipId);

  const slotLabel = (slot: number) => {
    if (slot === 1) return t('tftAugment.slotLeft');
    if (slot === 2) return t('tftAugment.slotCenter');
    if (slot === 3) return t('tftAugment.slotRight');
    return String(slot);
  };

  const seekClip = (seconds: number) => {
    void api.seekTftAugmentClip(clipId, seconds);
  };

  const isAnalyzing = review?.state === 'Queued' || progress !== null;
  const shopRounds = review?.shopRounds ?? [];
  const rollDownCount = shopRounds.filter((r) => r.isRollDown).length;

  const stateText = !review ? t('tftAugment.queued')
    : review.state === 'Queued' ? t('tftAugment.queued')
    : review.state === 'OcrUnavailable' ? t('tftAugment.ocrUnavailable')
    : review.state === 'Failed' ? t('tftAugment.failed')
    : t('tftAugment.noRounds');

  return (
    <div className="h-full flex flex-col dpm-ambient-bg text-[#E8E8E8] overflow-hidden select-none">
      {/* Custom Frameless Titlebar */}
      <header
        onMouseDown={() => void api.startWindowDrag()}
        className="h-11 shrink-0 border-b border-white/[0.09] bg-[#0B0E17]/80 backdrop-blur-md px-3.5 flex items-center justify-between gap-3"
      >
        <div className="flex min-w-0 items-center gap-2.5">
          <img src="./owlrec-logo.png" alt="Owl.Rec" className="h-5 w-5 rounded" />
          <span className="text-xs font-bold tracking-wide text-white shrink-0">{t('tftAugment.windowTitle')}</span>
          {clipTitle && (
            <span className="truncate text-xs text-[#9B9C9E]">· {clipTitle}</span>
          )}
        </div>

        <div
          onMouseDown={(e) => e.stopPropagation()}
          className="flex shrink-0 items-center gap-1.5"
        >
          {!isAnalyzing && (
            <button
              type="button"
              disabled={reanalyzing}
              onClick={() => setConfirmingReanalyze((v) => !v)}
              className="inline-flex items-center gap-1.5 rounded-md border border-white/15 bg-white/[0.04] px-2.5 py-1 text-[11px] font-medium text-[#E8E8E8] hover:bg-white/[0.1] cursor-pointer disabled:opacity-45"
            >
              <RefreshCw className={`h-3 w-3 ${reanalyzing ? 'animate-spin' : ''}`} />
              {t('tftAugment.reanalyze')}
            </button>
          )}
          <button
            type="button"
            onClick={() => void api.minimizeWindow()}
            aria-label="Minimize"
            className="rounded p-1.5 text-[#9B9C9E] hover:bg-white/10 hover:text-white cursor-pointer"
          >
            <Minus className="h-3.5 w-3.5" />
          </button>
          <button
            type="button"
            onClick={() => void api.maximizeWindow()}
            aria-label="Maximize"
            className="rounded p-1.5 text-[#9B9C9E] hover:bg-white/10 hover:text-white cursor-pointer"
          >
            <Square className="h-3 w-3" />
          </button>
          <button
            type="button"
            onClick={() => void api.closeWindow()}
            aria-label="Close"
            className="rounded p-1.5 text-[#9B9C9E] hover:bg-rose-500/25 hover:text-rose-200 cursor-pointer"
          >
            <X className="h-3.5 w-3.5" />
          </button>
        </div>
      </header>

      <main className="flex-1 min-h-0 overflow-y-auto p-5 space-y-4 select-text">
        {confirmingReanalyze && (
          <ReanalyzeWarningBox
            busy={reanalyzing}
            onConfirm={() => void confirmReanalyze()}
            onCancel={() => setConfirmingReanalyze(false)}
          />
        )}

        {isAnalyzing && <AnalysisProgressBar progress={progress} />}

        {!isAnalyzing && review && (
          <div className="inline-flex items-center gap-1 rounded-lg border border-white/[0.09] bg-white/[0.03] p-1 text-xs">
            <button
              type="button"
              onClick={() => setActiveTab('augments')}
              className={`rounded-md px-3 py-1.5 font-semibold transition-colors cursor-pointer ${
                activeTab === 'augments'
                  ? 'bg-[#A6B0F2]/25 text-white'
                  : 'text-[#9B9C9E] hover:text-white'
              }`}
            >
              {t('tftShop.tabAugments')} ({review.rounds.length})
            </button>
            <button
              type="button"
              onClick={() => setActiveTab('shop')}
              className={`rounded-md px-3 py-1.5 font-semibold transition-colors cursor-pointer ${
                activeTab === 'shop'
                  ? 'bg-[#82DBF7]/22 text-white'
                  : 'text-[#9B9C9E] hover:text-white'
              }`}
            >
              {t('tftShop.tabShop')}{rollDownCount > 0 ? ` (${rollDownCount})` : shopRounds.length > 0 ? ` (${shopRounds.length})` : ''}
            </button>
          </div>
        )}

        {!isAnalyzing && activeTab === 'shop' ? (
          <TftShopReviewView shopRounds={shopRounds} onSeek={seekClip} canSeek />
        ) : !isAnalyzing && (!review || review.rounds.length === 0) ? (
          <div className="dpm-glass rounded-lg border border-white/[0.09] p-6 text-center text-xs text-[#9B9C9E]">
            {stateText}
          </div>
        ) : activeTab === 'augments' && review && review.rounds.length > 0 ? (
          <div className="space-y-4">
            {review.rounds.map((round) => {
              const { rerolls, stepBySlotAndIndex, pickedSlot } = buildRoundMetrics(round);
              const roundTitle = /^\d+-\d+$/.test(round.stage)
                ? `Stage ${round.stage}`
                : t('tftAugment.genericRound');

              return (
                <section
                  key={`${round.stage}-${round.offsetSeconds}`}
                  className="dpm-glass rounded-xl border border-white/[0.1] bg-white/[0.025] p-4 space-y-3.5"
                >
                  {/* Stage Header */}
                  <div className="flex flex-wrap items-center justify-between gap-2 border-b border-white/[0.08] pb-2.5">
                    <div className="flex items-center gap-2">
                      <h2 className="text-sm font-bold text-white">{roundTitle}</h2>
                      {rerolls.length > 0 && (
                        <span className="rounded bg-[#82DBF7]/15 px-2 py-0.5 text-[11px] font-semibold text-[#82DBF7]">
                          {t('tftAugment.rerollCount', { count: rerolls.length })}
                        </span>
                      )}
                    </div>
                    <button
                      type="button"
                      onClick={() => seekClip(round.offsetSeconds)}
                      className="inline-flex items-center gap-1 rounded border border-white/12 bg-white/[0.04] px-2 py-1 font-mono-stats text-[11px] text-[#CDCECF] hover:bg-white/[0.1] hover:text-white cursor-pointer"
                    >
                      <Play className="h-3 w-3" />
                      {formatDuration(round.offsetSeconds)}
                    </button>
                  </div>

                  {/* Chronological Reroll Flow Strip */}
                  {rerolls.length > 0 && (
                    <div className="flex flex-wrap items-center gap-1.5 rounded-lg border border-white/[0.07] bg-white/[0.02] px-3 py-2 text-[11px]">
                      <span className="font-semibold text-[#686B6E] mr-1">{t('tftAugment.rerollOrder')}</span>
                      {rerolls.map((step, i) => (
                        <span key={`flow-${step.order}-${step.slot}`} className="inline-flex items-center gap-1.5">
                          {i > 0 && <ChevronRight className="h-3 w-3 text-[#686B6E]" />}
                          <button
                            type="button"
                            onClick={() => seekClip(step.to.offsetSeconds)}
                            className="inline-flex items-center gap-1.5 rounded-md border border-white/10 bg-white/[0.03] px-2 py-0.5 hover:bg-white/[0.08] cursor-pointer"
                          >
                            <span className="font-mono-stats font-bold text-[#A6B0F2]">#{step.order}</span>
                            <span className="rounded bg-white/[0.08] px-1 text-[10px] font-semibold text-[#CDCECF]">
                              {slotLabel(step.slot)}
                            </span>
                            <span className="text-[#9B9C9E]">{step.from?.name ?? t('tftAugment.unknown')}</span>
                            <ArrowRight className="h-3 w-3 text-[#686B6E]" />
                            <span className="font-medium text-[#C5D0FF]">{step.to.name}</span>
                            <span className="font-mono-stats text-[10px] text-[#9B9C9E]">
                              {formatDuration(step.to.offsetSeconds)}
                            </span>
                          </button>
                        </span>
                      ))}
                    </div>
                  )}

                  {/* 3-Column Before -> After Board */}
                  <div className="grid grid-cols-1 md:grid-cols-3 gap-3">
                    {round.slots.map((slot) => {
                      const hasReroll = slot.replacements.length > 0;
                      const isInitialPicked = !hasReroll && pickedSlot === slot.slot;
                      const isFinalSlot = pickedSlot === slot.slot;

                      return (
                        <div
                          key={slot.slot}
                          className={`rounded-lg border p-3 flex flex-col gap-2.5 ${
                            isFinalSlot
                              ? 'border-[#F5D08A]/45 bg-[#F5D08A]/[0.05]'
                              : 'border-white/[0.09] bg-white/[0.02]'
                          }`}
                        >
                          {/* Top card: Before Reroll (or Kept if never rerolled) */}
                          <div className="space-y-2">
                            <div className="flex items-center justify-between gap-1.5">
                              <div className="flex items-center gap-1.5">
                                <span className="inline-flex h-5 min-w-[22px] items-center justify-center rounded bg-white/[0.09] px-1.5 text-[11px] font-semibold text-[#CDCECF]">
                                  {slotLabel(slot.slot)}
                                </span>
                                <span
                                  className={`rounded px-1.5 py-0.5 text-[10px] font-semibold ${
                                    hasReroll
                                      ? 'bg-white/[0.06] text-[#9B9C9E]'
                                      : 'bg-white/[0.05] text-[#9B9C9E]/80'
                                  }`}
                                >
                                  {t(hasReroll ? 'tftAugment.beforeReroll' : 'tftAugment.notRerolled')}
                                </span>
                                {isInitialPicked && (
                                  <span className="inline-flex items-center gap-0.5 rounded bg-[#F5D08A]/20 px-1.5 py-0.5 text-[10px] font-semibold text-[#F5D08A]">
                                    <Star className="h-2.5 w-2.5 fill-[#F5D08A]" />
                                    {t('tftAugment.pickedTag')}
                                  </span>
                                )}
                              </div>
                              {slot.initial && (
                                <button
                                  type="button"
                                  onClick={() => seekClip(slot.initial!.offsetSeconds)}
                                  className="font-mono-stats text-[10px] text-[#9B9C9E] hover:text-white cursor-pointer"
                                >
                                  {formatDuration(slot.initial.offsetSeconds)}
                                </button>
                              )}
                            </div>

                            <div className={`flex items-start gap-2.5 ${hasReroll ? 'opacity-75' : ''}`}>
                              <AugmentIcon
                                choice={slot.initial}
                                mediaServerBaseUrl={mediaServerBaseUrl}
                                size={hasReroll ? 34 : 44}
                                highlight={isInitialPicked}
                              />
                              <div className="min-w-0 flex-1 space-y-1">
                                <div className="flex flex-wrap items-center gap-1.5">
                                  <span
                                    className={`text-xs font-semibold ${
                                      hasReroll
                                        ? 'text-[#9B9C9E] line-through'
                                        : isInitialPicked
                                          ? 'text-[#F5D08A]'
                                          : 'text-white'
                                    }`}
                                  >
                                    {slot.initial?.name ?? t('tftAugment.unknown')}
                                  </span>
                                  <CategoryBadge category={slot.initial?.category} compact={hasReroll} />
                                </div>
                                {!hasReroll && (
                                  <p className="text-[11px] leading-relaxed text-[#9B9C9E]">
                                    {slot.initial?.description || t('tftAugment.noDescription')}
                                  </p>
                                )}
                              </div>
                            </div>
                          </div>

                          {/* Replacements: After Reroll */}
                          {slot.replacements.map((choice, idx) => {
                            const step = stepBySlotAndIndex.get(`${slot.slot}:${idx}`);
                            const isLast = idx === slot.replacements.length - 1;
                            const isFinalPicked = isLast && isFinalSlot;

                            return (
                              <div key={`${slot.slot}-colrep-${idx}-${choice.offsetSeconds}`} className="space-y-2">
                                <button
                                  type="button"
                                  onClick={() => seekClip(choice.offsetSeconds)}
                                  className="w-full flex items-center justify-between gap-2 rounded bg-[#82DBF7]/[0.08] border border-[#82DBF7]/20 px-2 py-1 text-[10px] text-[#82DBF7] hover:bg-[#82DBF7]/15 cursor-pointer"
                                >
                                  <span className="inline-flex items-center gap-1 font-semibold">
                                    <ArrowDown className="h-3 w-3" />
                                    {step ? t('tftAugment.rerollStepLabel', { order: step.order }) : t('tftAugment.afterReroll')}
                                  </span>
                                  <span className="font-mono-stats">{formatDuration(choice.offsetSeconds)}</span>
                                </button>

                                <div className="flex items-start gap-2.5">
                                  <AugmentIcon
                                    choice={choice}
                                    mediaServerBaseUrl={mediaServerBaseUrl}
                                    size={44}
                                    highlight={isFinalPicked}
                                  />
                                  <div className="min-w-0 flex-1 space-y-1">
                                    <div className="flex flex-wrap items-center gap-1.5">
                                      {isLast && (
                                        <span className="rounded bg-emerald-400/15 px-1.5 py-0.5 text-[10px] font-semibold text-emerald-200">
                                          {t('tftAugment.afterReroll')}
                                        </span>
                                      )}
                                      <span className={`text-xs font-semibold ${isFinalPicked ? 'text-[#F5D08A]' : 'text-white'}`}>
                                        {choice.name}
                                      </span>
                                      <CategoryBadge category={choice.category} />
                                      {isFinalPicked && (
                                        <span className="inline-flex items-center gap-0.5 rounded bg-[#F5D08A]/20 px-1.5 py-0.5 text-[10px] font-semibold text-[#F5D08A]">
                                          <Star className="h-2.5 w-2.5 fill-[#F5D08A]" />
                                          {t('tftAugment.pickedTag')}
                                        </span>
                                      )}
                                    </div>
                                    <p className="text-[11px] leading-relaxed text-[#CDCECF]/85">
                                      {choice.description || t('tftAugment.noDescription')}
                                    </p>
                                  </div>
                                </div>
                              </div>
                            );
                          })}
                        </div>
                      );
                    })}
                  </div>

                  {/* Final Selection Spotlight */}
                  <div className="rounded-lg border border-[#F5D08A]/35 bg-[#F5D08A]/[0.07] p-3.5 flex flex-wrap items-start justify-between gap-3">
                    <div className="flex min-w-0 flex-1 items-start gap-3">
                      <AugmentIcon choice={round.selected} mediaServerBaseUrl={mediaServerBaseUrl} size={52} highlight />
                      <div className="min-w-0 flex-1 space-y-1">
                        <div className="flex flex-wrap items-center gap-2">
                          <span className="text-[11px] font-bold uppercase tracking-wider text-[#F5D08A]">
                            {t('tftAugment.selected')}
                          </span>
                          {pickedSlot !== null && (
                            <span className="inline-flex h-5 min-w-[22px] items-center justify-center rounded bg-[#F5D08A]/20 px-1.5 text-[11px] font-semibold text-[#F5D08A]">
                              {slotLabel(pickedSlot)}
                            </span>
                          )}
                          <span className="text-sm font-bold text-white">
                            {round.selected?.name ?? t('tftAugment.unknown')}
                          </span>
                          <CategoryBadge category={round.selected?.category} />
                        </div>
                        <p className="text-xs leading-relaxed text-[#E8E8E8]/90">
                          {round.selected?.description || t('tftAugment.noDescription')}
                        </p>
                      </div>
                    </div>
                    {round.selected && (
                      <button
                        type="button"
                        onClick={() => seekClip(round.selected!.offsetSeconds)}
                        className="inline-flex shrink-0 items-center gap-1.5 rounded-md border border-[#F5D08A]/40 bg-[#F5D08A]/15 px-2.5 py-1.5 text-xs font-semibold text-[#F5D08A] hover:bg-[#F5D08A]/25 cursor-pointer"
                      >
                        <Play className="h-3 w-3" />
                        {t('tftAugment.jumpToVideo')} ({formatDuration(round.selected.offsetSeconds)})
                      </button>
                    )}
                  </div>
                </section>
              );
            })}
          </div>
        ) : null}
      </main>
    </div>
  );
}
