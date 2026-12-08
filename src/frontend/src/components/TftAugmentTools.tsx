import { useEffect, useState } from 'react';
import {
  AlertTriangle,
  ArrowRight,
  Cpu,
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
import type { TftAugmentChoice, TftAugmentReview, TftAugmentReviewProgress } from '../types/models';

const buttonClass = 'rounded-md border border-white/15 px-2.5 py-1.5 text-xs text-white hover:bg-white/10 disabled:opacity-45';

export function TftAugmentSettings({ enabled, onEnable }: {
  enabled: boolean;
  onEnable: (value: boolean) => Promise<void>;
}) {
  const { t } = useI18n();
  const [installed, setInstalled] = useState<boolean>();
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    let disposed = false;
    void api.getTftAugmentStatus().then((value) => {
      if (!disposed) setInstalled(value);
    }).catch(() => {
      if (!disposed) setFailed(true);
    });
    return () => { disposed = true; };
  }, []);

  const manage = async () => {
    setBusy(true);
    setFailed(false);
    try {
      const next = await (installed ? api.removeTftAugmentCatalog() : api.installTftAugmentCatalog());
      setInstalled(next);
      if (installed && !next) await onEnable(false);
    } catch {
      setFailed(true);
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className="space-y-2 border-t border-white/[0.08] pt-3">
      <h3 className="text-xs font-semibold text-white">{t('tftAugment.title')}</h3>
      <p className="text-[11px] text-[#9B9C9E]">{t('tftAugment.detail')}</p>
      <p className="text-[11px] text-[#9B9C9E]">{t('tftAugment.location')}</p>
      <div className="flex flex-wrap items-center gap-3">
        <button type="button" className={buttonClass} disabled={busy || (installed == null && !failed)} onClick={() => void manage()}>
          {t(busy ? 'tftAugment.working' : installed ? 'tftAugment.remove' : 'tftAugment.install')}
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

  const slotRerollOrders = new Map<number, number[]>();
  for (const step of rerolls) {
    const list = slotRerollOrders.get(step.slot) ?? [];
    list.push(step.order);
    slotRerollOrders.set(step.slot, list);
  }

  const pickedSlot = round.selected
    ? round.slots.find((slot) => {
        const finalChoice = slot.replacements.at(-1) ?? slot.initial;
        return finalChoice?.name === round.selected?.name;
      })?.slot ?? null
    : null;

  return { rerolls, slotRerollOrders, pickedSlot };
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
  const stageText = progress?.phase === 'RefiningSelection' && progress.stage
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

export function TftAugmentReviewPanel({ clipId, mediaServerBaseUrl, onSeek, canSeek }: {
  clipId: string;
  mediaServerBaseUrl: string;
  onSeek: (seconds: number) => void;
  canSeek: boolean;
}) {
  const { t } = useI18n();
  const {
    review,
    progress,
    confirmingReanalyze,
    setConfirmingReanalyze,
    reanalyzing,
    confirmReanalyze,
  } = useTftAugmentReviewData(clipId);

  if (!review) return null;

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

      {!isAnalyzing && review.rounds.length === 0 ? (
        <p className="text-[11px] text-[#9B9C9E]">{stateText}</p>
      ) : review.rounds.length > 0 ? (
        <div className="space-y-2">
          {review.rounds.map((round) => {
            const { rerolls, slotRerollOrders, pickedSlot } = buildRoundMetrics(round);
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
                      <span className="max-w-[96px] truncate text-[11px] font-medium text-[#F5D08A]">
                        {round.selected.name}
                      </span>
                    </div>
                  )}
                </summary>

                <div className="mt-2.5 space-y-2.5">
                  <div className="space-y-1">
                    <div className="text-[10px] font-semibold uppercase tracking-[0.06em] text-[#686B6E]">
                      {t('tftAugment.initialOffers')}
                    </div>
                    <ul className="space-y-1">
                      {round.slots.map((slot) => {
                        const orders = slotRerollOrders.get(slot.slot) ?? [];
                        const wasRerolled = orders.length > 0;
                        const isInitialPicked = !wasRerolled && pickedSlot === slot.slot;
                        return (
                          <li key={slot.slot} className="flex items-center justify-between gap-1.5 rounded bg-white/[0.025] px-1.5 py-1">
                            <div className="flex min-w-0 items-center gap-1.5">
                              <span className="inline-flex h-4 min-w-[18px] shrink-0 items-center justify-center rounded bg-white/[0.08] px-1 text-[10px] font-semibold text-[#CDCECF]">
                                {slotLabel(slot.slot)}
                              </span>
                              <AugmentIcon
                                choice={slot.initial}
                                mediaServerBaseUrl={mediaServerBaseUrl}
                                size={20}
                                highlight={isInitialPicked}
                              />
                              {choiceNameButton(
                                slot.initial,
                                wasRerolled
                                  ? 'text-[#9B9C9E] line-through enabled:hover:text-[#CDCECF]'
                                  : isInitialPicked
                                    ? 'font-medium text-[#F5D08A] enabled:hover:underline'
                                    : 'text-[#C5D0FF] enabled:hover:underline',
                              )}
                              {orders.map((order) => (
                                <span
                                  key={order}
                                  className="shrink-0 rounded bg-[#82DBF7]/15 px-1 py-0.2 font-mono-stats text-[10px] font-semibold text-[#82DBF7]"
                                >
                                  #{order}
                                </span>
                              ))}
                              {isInitialPicked && (
                                <span className="shrink-0 rounded bg-[#F5D08A]/15 px-1 py-0.2 text-[10px] font-semibold text-[#F5D08A]">
                                  {t('tftAugment.pickedTag')}
                                </span>
                              )}
                            </div>
                            {timeButton(slot.initial)}
                          </li>
                        );
                      })}
                    </ul>
                  </div>

                  {rerolls.length > 0 && (
                    <div className="space-y-1 border-t border-white/[0.06] pt-2">
                      <div className="text-[10px] font-semibold uppercase tracking-[0.06em] text-[#686B6E]">
                        {t('tftAugment.rerollOrder')}
                      </div>
                      <ol className="space-y-1.5">
                        {rerolls.map((step) => {
                          const isPickedTarget = step.isLastInSlot && round.selected?.name === step.to.name;
                          return (
                            <li
                              key={`${step.slot}-${step.order}-${step.to.offsetSeconds}`}
                              className="rounded border border-white/[0.06] bg-white/[0.02] px-1.5 py-1"
                            >
                              <div className="flex items-center justify-between gap-1.5">
                                <div className="flex items-center gap-1">
                                  <span className="rounded bg-[#A6B0F2]/20 px-1 py-0.2 font-mono-stats text-[10px] font-bold text-[#A6B0F2]">
                                    #{step.order}
                                  </span>
                                  <span className="inline-flex h-4 min-w-[18px] items-center justify-center rounded bg-white/[0.08] px-1 text-[10px] font-semibold text-[#CDCECF]">
                                    {slotLabel(step.slot)}
                                  </span>
                                </div>
                                {timeButton(step.to)}
                              </div>
                              <div className="mt-1 flex items-center gap-1 text-[11px]">
                                <AugmentIcon choice={step.from} mediaServerBaseUrl={mediaServerBaseUrl} size={18} />
                                {choiceNameButton(
                                  step.from,
                                  'max-w-[36%] text-[#9B9C9E] enabled:hover:text-[#CDCECF]',
                                )}
                                <ArrowRight className="h-3 w-3 shrink-0 text-[#686B6E]" />
                                <AugmentIcon
                                  choice={step.to}
                                  mediaServerBaseUrl={mediaServerBaseUrl}
                                  size={18}
                                  highlight={isPickedTarget}
                                />
                                <div className="flex min-w-0 flex-1 items-center gap-1">
                                  {choiceNameButton(
                                    step.to,
                                    isPickedTarget
                                      ? 'font-medium text-[#F5D08A] enabled:hover:underline'
                                      : 'text-[#C5D0FF] enabled:hover:underline',
                                  )}
                                  {isPickedTarget && <Star className="h-2.5 w-2.5 shrink-0 fill-[#F5D08A] text-[#F5D08A]" />}
                                </div>
                              </div>
                            </li>
                          );
                        })}
                      </ol>
                    </div>
                  )}

                  <div className="flex items-center justify-between gap-1.5 rounded border border-[#F5D08A]/20 bg-[#F5D08A]/[0.06] px-2 py-1.5">
                    <div className="flex min-w-0 items-center gap-1.5">
                      <span className="shrink-0 text-[10px] font-semibold text-[#F5D08A]/90">
                        {t('tftAugment.selected')}
                      </span>
                      {pickedSlot !== null && (
                        <span className="inline-flex h-4 min-w-[18px] shrink-0 items-center justify-center rounded bg-[#F5D08A]/18 px-1 text-[10px] font-semibold text-[#F5D08A]">
                          {slotLabel(pickedSlot)}
                        </span>
                      )}
                      <AugmentIcon choice={round.selected} mediaServerBaseUrl={mediaServerBaseUrl} size={22} highlight />
                      {choiceNameButton(round.selected, 'font-semibold text-[#F5D08A] enabled:hover:underline')}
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

        {!isAnalyzing && (!review || review.rounds.length === 0) ? (
          <div className="dpm-glass rounded-lg border border-white/[0.09] p-6 text-center text-xs text-[#9B9C9E]">
            {stateText}
          </div>
        ) : review && review.rounds.length > 0 ? (
          <div className="space-y-4">
            {review.rounds.map((round) => {
              const { rerolls, slotRerollOrders, pickedSlot } = buildRoundMetrics(round);
              const roundTitle = /^\d+-\d+$/.test(round.stage)
                ? `Stage ${round.stage}`
                : t('tftAugment.genericRound');

              return (
                <section
                  key={`${round.stage}-${round.offsetSeconds}`}
                  className="dpm-glass rounded-xl border border-white/[0.1] bg-white/[0.025] p-4 space-y-4"
                >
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

                  {/* Initial 3 offers with icons & full effects */}
                  <div className="space-y-2">
                    <div className="text-[11px] font-semibold uppercase tracking-[0.06em] text-[#686B6E]">
                      {t('tftAugment.initialOffers')}
                    </div>
                    <div className="grid grid-cols-1 md:grid-cols-3 gap-2.5">
                      {round.slots.map((slot) => {
                        const orders = slotRerollOrders.get(slot.slot) ?? [];
                        const wasRerolled = orders.length > 0;
                        const isInitialPicked = !wasRerolled && pickedSlot === slot.slot;
                        return (
                          <div
                            key={slot.slot}
                            className={`rounded-lg border p-3 space-y-2 ${
                              isInitialPicked
                                ? 'border-[#F5D08A]/40 bg-[#F5D08A]/[0.06]'
                                : 'border-white/[0.08] bg-white/[0.02]'
                            }`}
                          >
                            <div className="flex items-center justify-between gap-1.5">
                              <div className="flex items-center gap-1.5">
                                <span className="inline-flex h-5 min-w-[22px] items-center justify-center rounded bg-white/[0.09] px-1.5 text-[11px] font-semibold text-[#CDCECF]">
                                  {slotLabel(slot.slot)}
                                </span>
                                {orders.map((order) => (
                                  <span
                                    key={order}
                                    className="rounded bg-[#82DBF7]/18 px-1.5 py-0.5 font-mono-stats text-[10px] font-bold text-[#82DBF7]"
                                  >
                                    #{order}
                                  </span>
                                ))}
                                {isInitialPicked && (
                                  <span className="rounded bg-[#F5D08A]/20 px-1.5 py-0.5 text-[10px] font-semibold text-[#F5D08A]">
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

                            <div className="flex items-start gap-2.5">
                              <AugmentIcon
                                choice={slot.initial}
                                mediaServerBaseUrl={mediaServerBaseUrl}
                                size={44}
                                highlight={isInitialPicked}
                              />
                              <div className="min-w-0 flex-1 space-y-1">
                                <div
                                  className={`text-xs font-semibold ${
                                    wasRerolled
                                      ? 'text-[#9B9C9E] line-through'
                                      : isInitialPicked
                                        ? 'text-[#F5D08A]'
                                        : 'text-white'
                                  }`}
                                >
                                  {slot.initial?.name ?? t('tftAugment.unknown')}
                                </div>
                                <p className="text-[11px] leading-relaxed text-[#9B9C9E]">
                                  {slot.initial?.description || t('tftAugment.noDescription')}
                                </p>
                              </div>
                            </div>
                          </div>
                        );
                      })}
                    </div>
                  </div>

                  {/* Chronological Reroll Order */}
                  {rerolls.length > 0 && (
                    <div className="space-y-2 border-t border-white/[0.08] pt-3">
                      <div className="text-[11px] font-semibold uppercase tracking-[0.06em] text-[#686B6E]">
                        {t('tftAugment.rerollOrder')}
                      </div>
                      <ol className="space-y-2">
                        {rerolls.map((step) => {
                          const isPickedTarget = step.isLastInSlot && round.selected?.name === step.to.name;
                          return (
                            <li
                              key={`${step.slot}-${step.order}-${step.to.offsetSeconds}`}
                              className="rounded-lg border border-white/[0.08] bg-white/[0.025] p-2.5 space-y-1.5"
                            >
                              <div className="flex flex-wrap items-center justify-between gap-2">
                                <div className="flex flex-wrap items-center gap-2">
                                  <span className="rounded bg-[#A6B0F2]/20 px-1.5 py-0.5 font-mono-stats text-[11px] font-bold text-[#A6B0F2]">
                                    #{step.order}
                                  </span>
                                  <span className="inline-flex h-5 min-w-[22px] items-center justify-center rounded bg-white/[0.08] px-1.5 text-[11px] font-semibold text-[#CDCECF]">
                                    {slotLabel(step.slot)}
                                  </span>
                                  <div className="flex items-center gap-1.5 text-xs">
                                    <AugmentIcon choice={step.from} mediaServerBaseUrl={mediaServerBaseUrl} size={22} />
                                    <span className="text-[#9B9C9E]">{step.from?.name ?? t('tftAugment.unknown')}</span>
                                    <ArrowRight className="h-3.5 w-3.5 text-[#686B6E]" />
                                    <AugmentIcon
                                      choice={step.to}
                                      mediaServerBaseUrl={mediaServerBaseUrl}
                                      size={24}
                                      highlight={isPickedTarget}
                                    />
                                    <span className={isPickedTarget ? 'font-semibold text-[#F5D08A]' : 'font-semibold text-[#C5D0FF]'}>
                                      {step.to.name}
                                    </span>
                                    {isPickedTarget && <Star className="h-3.5 w-3.5 fill-[#F5D08A] text-[#F5D08A]" />}
                                  </div>
                                </div>
                                <button
                                  type="button"
                                  onClick={() => seekClip(step.to.offsetSeconds)}
                                  className="inline-flex items-center gap-1 rounded border border-white/10 px-2 py-0.5 font-mono-stats text-[11px] text-[#9B9C9E] hover:bg-white/[0.08] hover:text-white cursor-pointer"
                                >
                                  <Play className="h-2.5 w-2.5" />
                                  {formatDuration(step.to.offsetSeconds)}
                                </button>
                              </div>
                              {step.to.description && (
                                <p className="pl-12 text-[11px] leading-relaxed text-[#9B9C9E]">
                                  {step.to.description}
                                </p>
                              )}
                            </li>
                          );
                        })}
                      </ol>
                    </div>
                  )}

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
