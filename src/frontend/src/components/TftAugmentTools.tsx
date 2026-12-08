import { useEffect, useId, useState } from 'react';
import {
  AlertTriangle,
  ArrowDown,
  ArrowRight,
  ArrowUp,
  Check,
  ChevronRight,
  Clock,
  Coins,
  Cpu,
  Dices,
  Download,
  ExternalLink,
  Keyboard,
  Lock,
  Puzzle,
  Minus,
  Pause,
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
  ClipRecord,
  TftAugmentChoice,
  TftAugmentReview,
  TftAugmentReviewProgress,
  TftCompSource,
  TftCompProvider,
  TftCompProviderReview,
  TftFinalTrait,
  TftPluginInstallProgress,
  TftPluginStatus,
  TftReviewScope,
  TftShopCard,
  TftShopRound,
} from '../types/models';

const buttonClass = 'rounded-md border border-white/15 px-2.5 py-1.5 text-xs text-white hover:bg-white/10 disabled:opacity-45';

function normalizeCapturedTftKey(event: KeyboardEvent): string | null {
  const code = event.code;
  if (code.startsWith('Key') && code.length === 4) {
    return code.slice(3).toUpperCase();
  }
  if (code.startsWith('Digit') && code.length === 6) {
    return code.slice(5);
  }
  if (/^F([1-9]|1[0-2])$/.test(code)) {
    return code;
  }
  if (code === 'Space') return 'Space';
  if (code === 'Tab') return 'Tab';
  return null;
}

function TftHotkeyCaptureButton({
  label,
  value,
  disabled,
  onChange,
}: {
  label: string;
  value: string;
  disabled?: boolean;
  onChange: (nextKey: string) => void;
}) {
  const { t } = useI18n();
  const [capturing, setCapturing] = useState(false);

  useEffect(() => {
    if (!capturing || disabled) return;
    const onKeyDown = (event: KeyboardEvent) => {
      event.preventDefault();
      event.stopPropagation();
      if (event.key === 'Escape') {
        setCapturing(false);
        return;
      }
      if (event.key === 'Backspace' || event.key === 'Delete') {
        setCapturing(false);
        onChange('');
        return;
      }
      const captured = normalizeCapturedTftKey(event);
      if (captured) {
        setCapturing(false);
        onChange(captured);
      }
    };
    window.addEventListener('keydown', onKeyDown, true);
    return () => window.removeEventListener('keydown', onKeyDown, true);
  }, [capturing, disabled, onChange]);

  return (
    <div className="flex items-center justify-between gap-2 rounded-md border border-white/[0.08] bg-white/[0.03] px-2.5 py-1.5">
      <span className="text-[11px] text-[#CDCECF]">{label}</span>
      <button
        type="button"
        disabled={disabled}
        aria-label={label}
        onClick={() => setCapturing((v) => !v)}
        className={`min-w-[66px] rounded border px-2 py-0.5 font-mono-stats text-[11px] font-semibold transition-colors cursor-pointer disabled:opacity-45 ${
          capturing
            ? 'border-[#82DBF7] bg-[#82DBF7]/20 text-white animate-pulse'
            : 'border-white/15 bg-white/[0.06] text-[#F5D08A] hover:bg-white/[0.12]'
        }`}
      >
        {capturing ? t('tftAugment.hotkeyListening') : value ? value : t('tftAugment.hotkeyDisabled')}
      </button>
    </div>
  );
}

export function TftAugmentSettings({
  pluginStatus,
  onRefreshPluginStatus,
  enabled,
  compSource,
  onCompSource,
  rerollHotkey = 'D',
  buyXpHotkey = 'F',
  onEnable,
  onUpdateHotkeys,
}: {
  pluginStatus: TftPluginStatus;
  onRefreshPluginStatus: () => void;
  enabled: boolean;
  compSource: TftCompSource;
  onCompSource: (value: TftCompSource) => Promise<void>;
  rerollHotkey?: string;
  buyXpHotkey?: string;
  onEnable: (value: boolean) => Promise<void>;
  onUpdateHotkeys?: (rerollKey: string, buyXpKey: string) => Promise<void>;
}) {
  const { t } = useI18n();
  const sourceGroupId = useId();
  const installed = pluginStatus === 'ready';
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const [installProgress, setInstallProgress] = useState<TftPluginInstallProgress | null>(null);
  useEffect(() => {
    let disposed = false;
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
    if (busy || (pluginStatus !== 'ready' && pluginStatus !== 'missing')) return;
    const removing = installed;
    setBusy(true);
    setFailed(false);
    setInstallProgress(removing ? null : { phase: 'DownloadingModule', percent: 2, completedItems: 0, totalItems: 0 });
    try {
      const next = await (removing ? api.removeTftAugmentCatalog() : api.installTftAugmentCatalog());
      if (next === removing) setFailed(true);
    } catch {
      setFailed(true);
    } finally {
      setBusy(false);
      setInstallProgress(null);
      onRefreshPluginStatus();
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
    <div className="space-y-4">
      <section className="dpm-glass neon-edge-bottom neon-edge-bottom--indigo rounded-md p-5 space-y-3 text-xs">
        <div className="flex flex-wrap items-start justify-between gap-2">
          <div className="min-w-0 space-y-1">
            <h2 className="flex items-center gap-1.5 text-[11px] font-bold tracking-[0.08em] text-[#A6B0F2]">
              {installed ? <Puzzle aria-hidden="true" className="h-4 w-4" /> : <Lock aria-hidden="true" className="h-4 w-4" />}
              {t('settings.tft.plugin')}
            </h2>
            <p className="text-[11px] leading-relaxed text-[#CDCECF]" role="status">
              {t(pluginStatus === 'checking' ? 'settings.tft.checking' : pluginStatus === 'unknown' ? 'settings.tft.statusError' :
                installed ? 'settings.tft.installed' : 'settings.tft.installRequired')}
            </p>
          </div>
          {(installed || pluginStatus === 'missing') && (
            <button type="button" className={`btn-press ${buttonClass} cursor-pointer ${installed ? 'bg-white/[0.04] text-[#CDCECF]' : 'border-[#82DBF7]/35 bg-[#82DBF7]/[0.1] text-[#82DBF7]'}`}
              disabled={busy} onClick={() => void manage()}>
              {busy && installProgress && !installed
                ? `${t('tftAugment.installing')} ${Math.round(installProgress.percent)}%`
                : t(busy ? 'tftAugment.working' : installed ? 'settings.tft.remove' : 'settings.tft.install')}
            </button>
          )}
          {pluginStatus === 'unknown' && (
            <button type="button" className={`btn-press ${buttonClass} cursor-pointer`} onClick={onRefreshPluginStatus}>
              {t('settings.tft.retryStatus')}
            </button>
          )}
        </div>
        <p className="text-[11px] text-[#9B9C9E]">{t('tftAugment.location')}</p>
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
      {installed && (
        <fieldset disabled={busy} className="dpm-glass min-w-0 space-y-3 rounded-md border border-white/[0.08] px-5 py-4">
          <legend className="px-1 text-[11px] font-bold text-[#A6B0F2]">{t('tftAugment.title')}</legend>
          <p className="text-[11px] text-[#9B9C9E]">{t('tftAugment.detail')}</p>
          <label className="flex items-center gap-2 text-xs text-[#E8E8E8]">
            <input type="checkbox" checked={enabled} className="accent-[#A6B0F2]" onChange={(event) => {
              const checked = event.currentTarget.checked;
              void onEnable(checked);
            }} />
            {t('tftAugment.enable')}
          </label>
          <fieldset className="min-w-0 space-y-1.5 rounded-md border border-white/[0.08] bg-white/[0.02] px-2.5 pb-2.5">
            <legend className="px-1 text-[11px] font-semibold text-[#E8E8E8]">{t('tftComp.source')}</legend>
            <div className="grid grid-cols-1 gap-1 rounded-md border border-white/[0.08] bg-white/[0.03] p-0.5 sm:grid-cols-3">
              {(['both', 'tftacademy', 'chokomkp'] as const).map(source => (
                <label key={source} className="cursor-pointer text-center">
                  <input type="radio" className="peer sr-only" name={sourceGroupId} value={source}
                    checked={compSource === source} onChange={() => void onCompSource(source)} />
                  <span className="block rounded px-2 py-1.5 text-[11px] font-semibold text-[#CDCECF] transition-colors hover:bg-white/[0.06] peer-checked:bg-[#A6B0F2]/20 peer-checked:text-white peer-focus-visible:outline peer-focus-visible:outline-[#82DBF7]">
                    {source === 'both' ? t('tftComp.both') : compSourceName(source, t)}
                  </span>
                </label>
              ))}
            </div>
            <p className="text-[10px] leading-relaxed text-[#9B9C9E]">{t('tftComp.nextReview')}</p>
          </fieldset>
          {onUpdateHotkeys && (
            <div className="space-y-1.5 rounded-md border border-white/[0.08] bg-white/[0.02] p-2.5">
              <div className="flex items-center gap-1.5 text-[11px] font-semibold text-[#E8E8E8]">
                <Keyboard className="h-3.5 w-3.5 text-[#82DBF7]" />
                <span>{t('tftAugment.hotkeysTitle')}</span>
              </div>
              <div className="grid grid-cols-1 sm:grid-cols-2 gap-2">
                <TftHotkeyCaptureButton
                  label={t('tftAugment.hotkeyReroll')}
                  value={rerollHotkey}
                  disabled={busy}
                  onChange={(next) => void onUpdateHotkeys(next, buyXpHotkey)}
                />
                <TftHotkeyCaptureButton
                  label={t('tftAugment.hotkeyBuyXp')}
                  value={buyXpHotkey}
                  disabled={busy}
                  onChange={(next) => void onUpdateHotkeys(rerollHotkey, next)}
                />
              </div>
              <p className="text-[10px] leading-relaxed text-[#9B9C9E]">{t('tftAugment.hotkeyChatGuardHint')}</p>
            </div>
          )}
        </fieldset>
      )}
    </div>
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
      if (event.clipId === clipId || event.clipId === '*') load();
    });
    const offSettings = bridge.on('settings:updated', load);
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
      offSettings();
      offProgress();
    };
  }, [clipId]);

  const review = result?.clipId === clipId ? result.review : null;

  const confirmReanalyze = async (scope: TftReviewScope) => {
    if (reanalyzing) return;
    setReanalyzing(true);
    setConfirmingReanalyze(false);
    try {
      const queued = await api.reanalyzeTftAugmentReview(clipId, scope);
      if (queued) {
        const initialPhase = scope.includeTraits
          ? 'AnalyzingTraits'
          : scope.includeAugments
            ? 'Preparing'
            : 'AnalyzingShop';
        setProgress({ clipId, phase: initialPhase, percent: 2, completedRounds: 0, totalRounds: 0 });
        setResult((prev) => {
          const prevReview = prev?.clipId === clipId ? prev.review : null;
          const isFull = scope.includeAugments && scope.includeShop && scope.includeTraits;
          return {
            clipId,
            review: {
              state: 'Queued',
              rounds: isFull || scope.includeAugments ? [] : (prevReview?.rounds ?? []),
              shopRounds: isFull || scope.includeShop ? [] : (prevReview?.shopRounds ?? []),
              finalTraits: isFull || scope.includeTraits ? [] : (prevReview?.finalTraits ?? []),
              detectedComp: isFull || scope.includeTraits ? null : (prevReview?.detectedComp ?? null),
            },
          };
        });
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
  onConfirm: (scope: TftReviewScope) => void;
  onCancel: () => void;
}) {
  const { t } = useI18n();
  const [includeAugments, setIncludeAugments] = useState(true);
  const [includeShop, setIncludeShop] = useState(true);
  const [includeTraits, setIncludeTraits] = useState(true);
  const hasAny = includeAugments || includeShop || includeTraits;

  return (
    <div className="rounded-md border border-amber-400/35 bg-amber-400/[0.08] p-2.5 text-[11px] space-y-2.5">
      <div className="flex items-start gap-2">
        <AlertTriangle className="mt-0.5 h-3.5 w-3.5 shrink-0 text-amber-300" />
        <div className="min-w-0 space-y-0.5">
          <p className="font-semibold text-amber-200">{t('tftAugment.cpuWarnTitle')}</p>
          <p className="text-[#CDCECF]/90 leading-relaxed">{t('tftAugment.cpuWarnDetail')}</p>
        </div>
      </div>

      <div className="rounded border border-white/10 bg-black/20 p-2 space-y-1.5">
        <div className="text-[10px] font-semibold text-[#CDCECF]">{t('tftAugment.scopeLabel')}</div>
        <div className="flex flex-wrap gap-x-4 gap-y-1.5">
          <label className="inline-flex items-center gap-1.5 text-[11px] text-[#E8E8E8] cursor-pointer select-none">
            <input
              type="checkbox"
              checked={includeAugments}
              onChange={(e) => {
                const checked = e.currentTarget.checked;
                setIncludeAugments(checked);
              }}
              className="accent-[#A6B0F2]"
            />
            <span>{t('tftAugment.scopeAugments')}</span>
          </label>
          <label className="inline-flex items-center gap-1.5 text-[11px] text-[#E8E8E8] cursor-pointer select-none">
            <input
              type="checkbox"
              checked={includeShop}
              onChange={(e) => {
                const checked = e.currentTarget.checked;
                setIncludeShop(checked);
              }}
              className="accent-[#82DBF7]"
            />
            <span>{t('tftAugment.scopeShop')}</span>
          </label>
          <label className="inline-flex items-center gap-1.5 text-[11px] text-[#E8E8E8] cursor-pointer select-none">
            <input
              type="checkbox"
              checked={includeTraits}
              onChange={(e) => {
                const checked = e.currentTarget.checked;
                setIncludeTraits(checked);
              }}
              className="accent-[#F5D08A]"
            />
            <span>{t('tftAugment.scopeTraits')}</span>
            <span className="rounded bg-emerald-400/18 px-1 py-0.2 text-[9px] font-semibold text-emerald-200">
              {t('tftAugment.scopeTraitsFastHint')}
            </span>
          </label>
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
          disabled={busy || !hasAny}
          onClick={() => onConfirm({ includeAugments, includeShop, includeTraits })}
          className="rounded border border-amber-300/40 bg-amber-400/20 px-2 py-1 text-[10px] font-semibold text-amber-100 hover:bg-amber-400/30 cursor-pointer disabled:opacity-45"
        >
          {t('tftAugment.confirmReanalyze')}
        </button>
      </div>
    </div>
  );
}

function AnalysisProgressBar({
  progress,
  reviewState,
}: {
  progress: TftAugmentReviewProgress | null;
  reviewState?: TftAugmentReview['state'];
}) {
  const { t } = useI18n();

  if (reviewState === 'Paused' && !progress) {
    return (
      <div className="rounded-md border border-amber-400/30 bg-amber-400/[0.07] p-2.5 space-y-1.5">
        <div className="flex items-center justify-between gap-2 text-[11px]">
          <span className="inline-flex min-w-0 items-center gap-1.5 font-medium text-amber-200">
            <Pause className="h-3.5 w-3.5 shrink-0 text-amber-300" />
            <span className="truncate">{t('tftAugment.pausedTitle')}</span>
          </span>
          <span className="shrink-0 rounded border border-amber-400/35 bg-amber-400/15 px-1.5 py-0.5 text-[10px] font-semibold text-amber-200">
            {t('tftAugment.pausedBadge')}
          </span>
        </div>
        <p className="text-[10px] text-[#CDCECF]/80 leading-relaxed">{t('tftAugment.pausedHint')}</p>
      </div>
    );
  }

  if (!progress) {
    return (
      <div className="rounded-md border border-white/12 bg-white/[0.03] p-2.5 space-y-1.5">
        <div className="flex items-center gap-1.5 text-[11px]">
          <Clock className="h-3.5 w-3.5 shrink-0 text-[#82DBF7]/80" />
          <span className="truncate font-medium text-[#E8E8E8]">{t('tftAugment.queuedWaiting')}</span>
        </div>
        <div className="h-1.5 w-full overflow-hidden rounded-full bg-white/10">
          <div className="h-full w-1/3 rounded-full bg-gradient-to-r from-[#818CF8]/70 to-[#82DBF7]/70 animate-pulse" />
        </div>
        <p className="text-[10px] text-[#9B9C9E] leading-relaxed">{t('tftAugment.queuedHint')}</p>
      </div>
    );
  }

  const percent = Math.max(0, Math.min(100, progress.percent ?? 0));
  const stageText = progress.phase === 'AnalyzingTraits'
    ? t('tftAugment.analyzingTraits')
    : progress.phase === 'AnalyzingShop'
      ? t('tftAugment.analyzingShop')
      : progress.phase === 'RefiningSelection' && progress.stage
        ? t('tftAugment.refiningSelection', { stage: progress.stage })
        : progress.stage && progress.totalRounds > 0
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

function shopCostBorder(cost: number): string {
  switch (cost) {
    case 1: return 'border-[#8B95A5]/65 bg-gradient-to-b from-[#2B313D]/90 to-[#1C2029]/95';
    case 2: return 'border-[#23B26D]/75 bg-gradient-to-b from-[#133B2A]/90 to-[#0C241A]/95';
    case 3: return 'border-[#2D9BF0]/80 bg-gradient-to-b from-[#133457]/90 to-[#0B1F36]/95';
    case 4: return 'border-[#C444E8]/80 bg-gradient-to-b from-[#3E1752]/90 to-[#240D30]/95';
    case 5:
    case 6:
    case 7: return 'border-[#F5B942]/85 bg-gradient-to-b from-[#543D12]/90 to-[#2E2009]/95';
    default: return 'border-white/20 bg-white/[0.05]';
  }
}

function shopCostFooterBar(cost: number): string {
  switch (cost) {
    case 1: return 'bg-[#2C3340] border-t border-[#8B95A5]/45';
    case 2: return 'bg-[#12402C] border-t border-[#23B26D]/50';
    case 3: return 'bg-[#133960] border-t border-[#2D9BF0]/55';
    case 4: return 'bg-[#46185B] border-t border-[#C444E8]/55';
    case 5:
    case 6:
    case 7: return 'bg-[#5B4111] border-t border-[#F5B942]/60';
    default: return 'bg-black/45 border-t border-white/10';
  }
}

function shopCostText(cost: number): string {
  switch (cost) {
    case 1: return 'text-slate-200';
    case 2: return 'text-emerald-300';
    case 3: return 'text-sky-300';
    case 4: return 'text-fuchsia-300';
    case 5:
    case 6:
    case 7: return 'text-amber-200';
    default: return 'text-[#CDCECF]';
  }
}

function ChampionPortrait({
  name,
  imageFile,
  cost,
  mediaServerBaseUrl,
  size = 28,
}: {
  name: string;
  imageFile?: string | null;
  cost: number;
  mediaServerBaseUrl: string;
  size?: number;
}) {
  const [failedSrc, setFailedSrc] = useState<string | null>(null);
  const src =
    imageFile && mediaServerBaseUrl
      ? `${mediaServerBaseUrl}/tft-champion-icon/${encodeURIComponent(imageFile)}`
      : null;

  return (
    <span
      style={{ width: size, height: size }}
      className={`inline-flex shrink-0 items-center justify-center overflow-hidden rounded border ${shopCostBorder(cost)}`}
    >
      {src && failedSrc !== src ? (
        <img
          src={src}
          alt={name}
          decoding="async"
          onError={() => setFailedSrc(src)}
          className="h-full w-full object-cover"
        />
      ) : (
        <span className={`font-bold ${size >= 30 ? 'text-[11px]' : 'text-[9px]'} ${shopCostText(cost)}`}>
          {name.slice(0, 1)}
        </span>
      )}
    </span>
  );
}

function ChampionPortraitCard({
  card,
  mediaServerBaseUrl,
  compact,
}: {
  card: TftShopCard;
  mediaServerBaseUrl: string;
  compact?: boolean;
}) {
  const { t } = useI18n();
  const [failedSrc, setFailedSrc] = useState<string | null>(null);
  const src =
    card.imageFile && mediaServerBaseUrl
      ? `${mediaServerBaseUrl}/tft-champion-icon/${encodeURIComponent(card.imageFile)}`
      : null;

  if (compact) {
    return (
      <div
        className={`relative min-w-0 flex items-center gap-1.5 rounded-md border px-1.5 py-1 transition-colors ${shopCostBorder(card.cost)} ${
          card.purchased ? 'ring-1 ring-[#F5D08A]/85' : ''
        }`}
        title={card.purchased ? `${card.name} (${t('tftShop.boughtTag')})` : card.name}
      >
        <ChampionPortrait
          name={card.name}
          imageFile={card.imageFile}
          cost={card.cost}
          mediaServerBaseUrl={mediaServerBaseUrl}
          size={24}
        />
        <div className="min-w-0 flex-1">
          <div className="truncate font-semibold text-white text-[10px]">
            {card.name}
          </div>
          <div className="flex items-center gap-1">
            {card.cost > 0 && (
              <span className={`font-mono-stats text-[9px] font-semibold ${shopCostText(card.cost)}`}>
                {card.cost}g
              </span>
            )}
            {card.purchased && (
              <span className="inline-flex items-center gap-0.5 rounded bg-[#F5D08A]/25 px-1 text-[8px] font-bold text-[#F5D08A]">
                <Check className="h-2 w-2" />
                {t('tftShop.boughtTag')}
              </span>
            )}
          </div>
        </div>
      </div>
    );
  }

  // Native TFT-style vertical shop card (portrait on top, cost-colored frame, name + cost bar below)
  return (
    <div
      className={`group relative min-w-0 flex flex-col overflow-hidden rounded-lg border-2 transition-all ${shopCostBorder(card.cost)} ${
        card.purchased ? 'ring-2 ring-[#F5D08A]/90 shadow-[0_0_12px_rgba(245,208,138,0.22)]' : ''
      }`}
      title={card.purchased ? `${card.name} (${t('tftShop.boughtTag')})` : card.name}
    >
      <div className="relative h-[86px] w-full shrink-0 overflow-hidden bg-black/35 flex items-center justify-center">
        {src && failedSrc !== src ? (
          <img
            src={src}
            alt={card.name}
            decoding="async"
            onError={() => setFailedSrc(src)}
            className="block h-full w-full object-cover object-[50%_22%] transition-transform duration-200 group-hover:scale-105"
          />
        ) : (
          <div className="flex flex-col items-center justify-center gap-0.5">
            <span className={`text-2xl font-extrabold tracking-tight opacity-85 ${shopCostText(card.cost)}`}>
              {card.name.slice(0, 2)}
            </span>
          </div>
        )}

        {card.purchased && (
          <span className="absolute top-1.5 right-1.5 inline-flex items-center gap-0.5 rounded bg-[#0B0E17]/85 border border-[#F5D08A]/70 px-1.5 py-0.5 text-[9px] font-bold text-[#F5D08A] shadow">
            <Check className="h-2.5 w-2.5" />
            {t('tftShop.boughtTag')}
          </span>
        )}
      </div>

      <div className={`flex items-center justify-between gap-1.5 px-2 py-1.5 ${shopCostFooterBar(card.cost)}`}>
        <span className="truncate text-[11px] font-bold text-white drop-shadow-sm">
          {card.name}
        </span>
        {card.cost > 0 && (
          <span className={`inline-flex shrink-0 items-center gap-0.5 font-mono-stats text-[11px] font-bold ${shopCostText(card.cost)}`}>
            <Coins className="h-3 w-3 opacity-90" />
            {card.cost}
          </span>
        )}
      </div>
    </div>
  );
}

function ShopCardsRow({
  cards,
  keyPrefix,
  mediaServerBaseUrl,
  compact,
}: {
  cards: TftShopCard[];
  keyPrefix: string;
  mediaServerBaseUrl: string;
  compact?: boolean;
}) {
  const { t } = useI18n();
  if (cards.length === 0) {
    return <span className="text-[10px] text-[#686B6E]">{t('tftShop.noCards')}</span>;
  }

  if (compact) {
    return (
      <div className="grid grid-cols-2 gap-1.5">
        {cards.map((card, idx) => (
          <ChampionPortraitCard
            key={`${keyPrefix}-${card.slot}-${idx}-${card.name}`}
            card={card}
            mediaServerBaseUrl={mediaServerBaseUrl}
            compact
          />
        ))}
      </div>
    );
  }

  // Always lock to fixed 5-slot columns (slots 1..5) so missing/purchased slots never shift neighboring cards left after rerolling.
  const slots: Array<TftShopCard | null> = [null, null, null, null, null];
  const overflow: TftShopCard[] = [];
  for (const card of cards) {
    const idx = card.slot >= 1 && card.slot <= 5 ? card.slot - 1 : -1;
    if (idx >= 0 && slots[idx] === null) {
      slots[idx] = card;
    } else {
      overflow.push(card);
    }
  }
  for (const extra of overflow) {
    const emptyIdx = slots.indexOf(null);
    if (emptyIdx >= 0) slots[emptyIdx] = extra;
  }

  return (
    <div className="grid grid-cols-5 gap-2">
      {slots.map((card, slotIdx) =>
        card ? (
          <ChampionPortraitCard
            key={`${keyPrefix}-slot${slotIdx + 1}-${card.name}`}
            card={card}
            mediaServerBaseUrl={mediaServerBaseUrl}
          />
        ) : (
          <div
            key={`${keyPrefix}-empty${slotIdx + 1}`}
            className="min-w-0 min-h-[118px] rounded-lg border border-dashed border-white/[0.06] bg-white/[0.015]"
          />
        ),
      )}
    </div>
  );
}

function traitTierStyle(style: number): string {
  switch (style) {
    case 4:
    case 5:
      return 'border-fuchsia-300/60 bg-gradient-to-r from-fuchsia-500/20 via-cyan-400/20 to-amber-300/20 text-white';
    case 3:
      return 'border-amber-300/55 bg-amber-400/18 text-amber-100';
    case 2:
      return 'border-slate-300/45 bg-slate-300/14 text-slate-100';
    case 1:
      return 'border-orange-400/45 bg-orange-500/14 text-orange-200';
    default:
      return 'border-white/12 bg-white/[0.03] text-[#9B9C9E]';
  }
}

function TraitIcon({
  trait,
  mediaServerBaseUrl,
  size = 16,
}: {
  trait: TftFinalTrait;
  mediaServerBaseUrl: string;
  size?: number;
}) {
  const [failedSrc, setFailedSrc] = useState<string | null>(null);
  const src =
    trait.iconFile && mediaServerBaseUrl
      ? `${mediaServerBaseUrl}/tft-trait-icon/${encodeURIComponent(trait.iconFile)}`
      : null;

  if (!src || failedSrc === src) return null;
  return (
    <img
      src={src}
      alt={trait.name}
      style={{ width: size, height: size }}
      decoding="async"
      onError={() => setFailedSrc(src)}
      className="shrink-0 object-contain opacity-95"
    />
  );
}

function compTierBadgeStyle(tier?: string | null): string {
  switch (tier?.trim().toUpperCase()) {
    case 'S':
      return 'border-fuchsia-300/60 bg-gradient-to-r from-fuchsia-500/30 via-amber-400/25 to-cyan-400/25 text-amber-100';
    case 'A':
      return 'border-amber-300/55 bg-amber-400/22 text-amber-100';
    case 'B':
      return 'border-sky-300/50 bg-sky-400/18 text-sky-100';
    default:
      return 'border-white/20 bg-white/10 text-[#E8E8E8]';
  }
}

const compSourceName = (provider: TftCompProvider, t: ReturnType<typeof useI18n>['t']) =>
  provider === 'tftacademy' ? 'TFTAcademy' : t('tftComp.choko');

export function TftCompositionPanel({ clipId, review, busy }: { clipId: string; review: TftAugmentReview; busy: boolean }) {
  const { t } = useI18n();
  const [working, setWorking] = useState(false);
  const [feedback, setFeedback] = useState<'ready' | 'noEvidence' | 'busy' | 'error' | null>(null);
  const sources: TftCompProviderReview[] = review.compProviderReviews ?? [];
  const traitSummary = review.detectedComp?.source === 'traits' ? review.detectedComp : null;
  const reanalyze = async () => {
    setWorking(true);
    setFeedback(null);
    try { setFeedback(await api.reanalyzeTftComps(clipId)); }
    catch { setFeedback('error'); }
    finally { setWorking(false); }
  };
  if (busy && sources.length === 0) return null;
  return (
    <section className="space-y-2 rounded-lg border border-white/[0.09] bg-white/[0.025] p-2.5">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h5 className="text-[10px] font-bold tracking-[0.06em] text-[#CDCECF]">{t('tftComp.title')}</h5>
        <button type="button" disabled={busy || working || review.state !== 'Ready'} onClick={() => void reanalyze()}
          className="btn-press inline-flex items-center gap-1 rounded-md border border-[#82DBF7]/35 bg-[#82DBF7]/[0.09] px-2 py-1 text-[10px] font-medium text-[#82DBF7] hover:bg-[#82DBF7]/[0.18] disabled:opacity-45">
          <RefreshCw aria-hidden="true" className={"h-3 w-3" + (working ? " animate-spin" : "")} />
          {t(working ? 'tftComp.working' : 'tftComp.reanalyze')}
        </button>
      </div>
      {sources.length > 0 && (
        <div className={"grid gap-2" + (sources.length > 1 ? " md:grid-cols-2" : "")}>
          {sources.map(({ provider, status, match }) => (
            <div key={provider} className="min-w-0 space-y-1 rounded-md border border-white/[0.10] bg-white/[0.035] px-2.5 py-2">
              <div className="flex flex-wrap items-center justify-between gap-x-2 gap-y-1">
                <span className="font-semibold text-[11px] text-[#E8E8E8]">{compSourceName(provider, t)}</span>
                <span className="text-[10px] text-[#9B9C9E]">{t(`tftComp.${status}`)}</span>
              </div>
              {match ? (
                <div className="flex items-center gap-1.5">
                  {match.tier && <span className={"shrink-0 rounded border px-1.5 font-mono-stats text-[10px] font-extrabold " + compTierBadgeStyle(match.tier)}>{match.tier}</span>}
                  <span className="min-w-0 flex-1 truncate text-xs font-bold text-[#FFF3D1]" title={match.name}>{match.name}</span>
                  {match.url && (
                    <button type="button" onClick={() => void api.openReleasePage(match.url!)}
                      aria-label={`${t('tftComp.openGuide')}: ${compSourceName(provider, t)}`}
                      title={t('tftComp.openGuide')}
                      className="shrink-0 rounded border border-white/15 bg-white/[0.06] p-1 text-[#82DBF7] hover:bg-white/12">
                      <ExternalLink aria-hidden="true" className="h-3 w-3" />
                    </button>
                  )}
                </div>
              ) : status !== 'unavailable' && status !== 'notAnalyzed' && (
                <p className="text-[11px] text-[#CDCECF]">{t('tftComp.noMatch')}</p>
              )}
            </div>
          ))}
        </div>
      )}
      {traitSummary && !sources.some(s => s.match) && (
        <p className="text-[11px] text-[#CDCECF]">{t('tftComp.traitLabel')}：{traitSummary.name}</p>
      )}
      {feedback && <p role="status" className="text-[11px] text-[#CDCECF]">{t(`tftComp.${feedback}`)}</p>}
    </section>
  );
}

function FinalTraitsStrip({
  traits,
  mediaServerBaseUrl,
  onSeek,
  canSeek,
  compact = false,
  showEmpty = false,
  onQuickScan,
  scanning = false,
}: {
  traits: TftFinalTrait[];
  mediaServerBaseUrl: string;
  onSeek: (seconds: number) => void;
  canSeek: boolean;
  compact?: boolean;
  showEmpty?: boolean;
  onQuickScan?: () => void;
  scanning?: boolean;
}) {
  const { t } = useI18n();
  const hasTraits = Array.isArray(traits) && traits.length > 0;
  const measuredTraits = hasTraits ? traits.filter((trait) => trait.count > 0) : [];
  if (!hasTraits && !showEmpty) return null;

  return (
    <div className={`rounded-lg border border-white/[0.09] bg-white/[0.025] ${compact ? 'p-2 space-y-1.5' : 'p-3 space-y-2'}`}>
      <div className="flex items-center justify-between gap-2">
        <span className="text-[10px] font-bold uppercase tracking-[0.06em] text-[#CDCECF]">
          {t('tftTraits.title')}
        </span>
        <div className="flex items-center gap-1.5">
          {measuredTraits.length > 0 && (
            <span className="font-mono-stats text-[10px] text-[#9B9C9E]">
              {measuredTraits.filter((tr) => tr.activeStyle > 0).length} / {measuredTraits.length}
            </span>
          )}
          {(!hasTraits || measuredTraits.length < traits.length) && onQuickScan && (
            <button
              type="button"
              disabled={scanning}
              onClick={onQuickScan}
              className="inline-flex items-center gap-1 rounded border border-[#82DBF7]/35 bg-[#82DBF7]/12 px-1.5 py-0.5 text-[10px] font-medium text-[#82DBF7] hover:bg-[#82DBF7]/22 cursor-pointer disabled:opacity-45"
            >
              <RefreshCw className={`h-2.5 w-2.5 ${scanning ? 'animate-spin' : ''}`} />
              {t('tftTraits.scanNow')}
            </button>
          )}
        </div>
      </div>

      {hasTraits ? (
        <div className="flex flex-wrap gap-1.5">
          {traits.map((tr) => (
            <button
              key={`${tr.apiName}-${tr.name}`}
              type="button"
              disabled={!canSeek}
              onClick={() => onSeek(tr.offsetSeconds)}
              title={tr.count > 0
                ? `${tr.name} (${tr.count}${tr.nextBreakpoint ? `/${tr.nextBreakpoint}` : ''})`
                : `${tr.name} (${t('tftTraits.countUnknown')})`}
              className={`inline-flex items-center gap-1.5 rounded-md border font-medium transition-colors cursor-pointer disabled:cursor-default ${
                compact ? 'px-1.5 py-0.5 text-[10px]' : 'px-2 py-1 text-[11px]'
              } ${traitTierStyle(tr.activeStyle)}`}
            >
              <TraitIcon trait={tr} mediaServerBaseUrl={mediaServerBaseUrl} size={compact ? 13 : 16} />
              <span className="font-mono-stats font-bold" aria-label={tr.count > 0 ? undefined : t('tftTraits.countUnknown')}>
                {tr.count > 0 ? tr.count : '?'}
              </span>
              <span className="truncate max-w-[110px]">{tr.name}</span>
              {tr.source === 'deduced' && (
                <span className="rounded bg-white/10 px-1 text-[8px] opacity-80">
                  {t('tftTraits.sourceDeduced')}
                </span>
              )}
            </button>
          ))}
        </div>
      ) : (
        <p className="text-[10px] leading-relaxed text-[#9B9C9E]">{t('tftTraits.empty')}</p>
      )}
    </div>
  );
}

function formatLevelTransition(round: TftShopRound): { text: string; leveledUp: boolean } | null {
  const start = round.startLevel ?? round.level ?? null;
  const end = round.endLevel ?? round.level ?? null;
  if (start == null && end == null) return null;
  if (start != null && end != null && end > start) {
    return { text: `Lv.${start} → Lv.${end}`, leveledUp: true };
  }
  const lvl = end ?? start;
  return lvl != null ? { text: `Lv.${lvl}`, leveledUp: false } : null;
}

function TftShopReviewView({
  shopRounds,
  mediaServerBaseUrl,
  onSeek,
  canSeek,
  compact = false,
}: {
  shopRounds: TftShopRound[];
  mediaServerBaseUrl: string;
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
  const totalXpGold = shopRounds.reduce((sum, r) => sum + (r.xpGoldSpent ?? 0), 0);
  const totalStarHits = shopRounds.reduce((sum, r) => sum + r.starHits.length, 0);

  return (
    <div className={compact ? 'space-y-3' : 'space-y-5'}>
      {/* Summary Strip */}
      <div className={`grid ${compact ? 'grid-cols-2 gap-1.5' : 'grid-cols-2 md:grid-cols-5 gap-2.5'}`}>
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
          <div className="text-[10px] text-[#9B9C9E]">{t('tftShop.summaryXpGold')}</div>
          <div className="font-mono-stats text-xs font-bold text-[#A6B0F2]">
            {t('tftShop.goldUnit', { gold: totalXpGold })}
          </div>
        </div>
        <div className={`rounded-md border border-white/[0.08] bg-white/[0.03] px-2.5 py-1.5 ${compact ? 'col-span-2' : ''}`}>
          <div className="text-[10px] text-[#9B9C9E]">{t('tftShop.summaryStarHits')}</div>
          <div className="font-mono-stats text-xs font-bold text-emerald-200">{totalStarHits}</div>
        </div>
      </div>

      {/* Key Roll-Down Highlights */}
      {rollDownRounds.length > 0 && (
        <div className="space-y-2">
          <h5 className="text-[10px] font-bold uppercase tracking-[0.06em] text-[#F5D08A]/90">
            {t('tftShop.rollDownHighlights')}
          </h5>
          <div className="space-y-2">
            {rollDownRounds.map((round) => {
              const lvl = formatLevelTransition(round);
              const xpBuys = round.xpBuyCount ?? 0;
              const xpGold = round.xpGoldSpent ?? 0;
              return (
                <div
                  key={`rd-${round.stage}-${round.offsetSeconds}`}
                  className="rounded-lg border border-[#F5D08A]/35 bg-[#F5D08A]/[0.06] px-3 py-2.5 space-y-2 text-xs"
                >
                  <div className="flex flex-wrap items-center justify-between gap-1.5">
                    <div className="flex flex-wrap items-center gap-1.5">
                      <span className="font-bold text-white">
                        {/^\d+-\d+$/.test(round.stage) ? `Stage ${round.stage}` : round.stage}
                      </span>
                      {lvl && (
                        <span className={`inline-flex items-center gap-0.5 rounded px-1.5 py-0.5 font-mono-stats text-[10px] font-semibold ${
                          lvl.leveledUp
                            ? 'bg-[#A6B0F2]/22 text-[#C5D0FF]'
                            : 'bg-white/[0.08] text-[#CDCECF]'
                        }`}>
                          {lvl.leveledUp && <ArrowUp className="h-2.5 w-2.5" />}
                          {lvl.text}
                        </span>
                      )}
                      <span className="inline-flex items-center gap-1 rounded bg-[#82DBF7]/15 px-1.5 py-0.5 font-mono-stats text-[10px] font-semibold text-[#82DBF7]">
                        <Dices className="h-2.5 w-2.5" />
                        {t('tftShop.rollsUnit', { count: round.rollCount })} · {t('tftShop.goldUnit', { gold: round.rollGoldSpent })}
                      </span>
                      {xpBuys > 0 && (
                        <span className="inline-flex items-center gap-1 rounded bg-[#A6B0F2]/18 px-1.5 py-0.5 font-mono-stats text-[10px] font-semibold text-[#C5D0FF]">
                          <ArrowUp className="h-2.5 w-2.5" />
                          {t('tftShop.xpBuys', { count: xpBuys })} · {t('tftShop.goldUnit', { gold: xpGold })}
                        </span>
                      )}
                      {round.startGold != null && round.endGold != null && (
                        <span className="inline-flex items-center gap-0.5 font-mono-stats text-[10px] text-amber-200/90">
                          <Coins className="h-2.5 w-2.5" />
                          {round.startGold}g → {round.endGold}g
                        </span>
                      )}
                    </div>
                    <button
                      type="button"
                      disabled={!canSeek}
                      onClick={() => onSeek(round.offsetSeconds)}
                      className="inline-flex items-center gap-1 rounded border border-[#F5D08A]/35 bg-[#F5D08A]/12 px-2 py-0.5 font-mono-stats text-[10px] text-[#F5D08A] enabled:hover:bg-[#F5D08A]/22 cursor-pointer disabled:cursor-default"
                    >
                      <Play className="h-2.5 w-2.5" />
                      {formatDuration(round.offsetSeconds)}
                    </button>
                  </div>

                  {round.starHits.length > 0 && (
                    <div className="flex flex-wrap items-center gap-1.5">
                      {round.starHits.map((hit, idx) => (
                        <button
                          key={`rd-hit-${idx}-${hit.unitName}`}
                          type="button"
                          disabled={!canSeek}
                          onClick={() => onSeek(hit.offsetSeconds)}
                          className={`inline-flex items-center gap-1.5 rounded-md border px-1.5 py-0.5 text-[10px] font-semibold cursor-pointer disabled:cursor-default ${
                            hit.starLevel >= 3
                              ? 'border-amber-300/60 bg-amber-400/25 text-amber-100'
                              : 'border-[#F5D08A]/45 bg-[#F5D08A]/15 text-[#F5D08A]'
                          }`}
                        >
                          <ChampionPortrait
                            name={hit.unitName}
                            imageFile={hit.imageFile}
                            cost={hit.cost}
                            mediaServerBaseUrl={mediaServerBaseUrl}
                            size={18}
                          />
                          <span>
                            {hit.starLevel >= 3
                              ? t('tftShop.starHitThree', { unit: hit.unitName })
                              : t('tftShop.starHitTwo', { unit: hit.unitName })}
                          </span>
                        </button>
                      ))}
                    </div>
                  )}
                </div>
              );
            })}
          </div>
        </div>
      )}

      {/* All Rounds Accordion */}
      <div className="space-y-2">
        <h5 className="text-[10px] font-bold uppercase tracking-[0.06em] text-[#686B6E]">
          {t('tftShop.allRounds')}
        </h5>
        <div className="space-y-2.5">
          {shopRounds.map((round) => {
            const lvl = formatLevelTransition(round);
            const xpBuys = round.xpBuyCount ?? 0;
            const xpGold = round.xpGoldSpent ?? 0;
            const initialSnap = round.snapshots[0] ?? null;
            const rerollSnaps = round.snapshots.slice(1);

            return (
              <details
                key={`shop-${round.stage}-${round.offsetSeconds}`}
                open={!compact && (round.isRollDown || xpBuys > 0 || round.starHits.length > 0)}
                className={`dpm-glass rounded-lg border px-3 py-2.5 text-xs ${
                  round.isRollDown
                    ? 'border-[#F5D08A]/35 bg-[#F5D08A]/[0.035]'
                    : 'border-white/[0.09] bg-white/[0.025]'
                }`}
              >
                <summary className="flex cursor-pointer flex-wrap items-center justify-between gap-2 select-none">
                  <div className="flex flex-wrap items-center gap-1.5 min-w-0">
                    <span className="font-bold text-white">
                      {/^\d+-\d+$/.test(round.stage) ? `Stage ${round.stage}` : round.stage}
                    </span>
                    {lvl && (
                      <span className={`inline-flex items-center gap-0.5 rounded px-1.5 py-0.5 font-mono-stats text-[10px] ${
                        lvl.leveledUp
                          ? 'bg-[#A6B0F2]/20 font-semibold text-[#C5D0FF]'
                          : 'bg-white/[0.07] text-[#9B9C9E]'
                      }`}>
                        {lvl.leveledUp && <ArrowUp className="h-2.5 w-2.5" />}
                        {lvl.text}
                      </span>
                    )}
                    {round.isRollDown && (
                      <span className="rounded bg-[#F5D08A]/20 px-1.5 py-0.5 text-[9px] font-bold text-[#F5D08A]">
                        {t('tftShop.rollDownBadge')}
                      </span>
                    )}
                    {round.rollCount > 0 && (
                      <span className="rounded bg-[#82DBF7]/14 px-1.5 py-0.5 font-mono-stats text-[10px] text-[#82DBF7]">
                        {t('tftShop.rollsUnit', { count: round.rollCount })} · {t('tftShop.goldUnit', { gold: round.rollGoldSpent })}
                      </span>
                    )}
                    {xpBuys > 0 && (
                      <span className="rounded bg-[#A6B0F2]/16 px-1.5 py-0.5 font-mono-stats text-[10px] text-[#C5D0FF]">
                        {t('tftShop.xpBuys', { count: xpBuys })} · {t('tftShop.goldUnit', { gold: xpGold })}
                      </span>
                    )}
                    {round.starHits.map((hit, idx) => (
                      <span
                        key={`sum-hit-${idx}-${hit.unitName}`}
                        className="inline-flex items-center gap-1 rounded bg-emerald-400/15 px-1.5 py-0.5 text-[10px] font-semibold text-emerald-200"
                      >
                        <ChampionPortrait
                          name={hit.unitName}
                          imageFile={hit.imageFile}
                          cost={hit.cost}
                          mediaServerBaseUrl={mediaServerBaseUrl}
                          size={14}
                        />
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

                <div className="mt-3 space-y-3 border-t border-white/[0.08] pt-3">
                  {/* Section 1: Initial Round Shop (exact same container padding as rerolls so all 5 slots align vertically) */}
                  {initialSnap && (
                    <div className="rounded-md border border-white/[0.07] bg-white/[0.02] p-2 space-y-1.5">
                      <div className="flex items-center justify-between gap-2 text-[10px]">
                        <div className="flex items-center gap-2">
                          <span className="font-bold uppercase tracking-wider text-[#CDCECF]">
                            {t('tftShop.initialShopSection')}
                          </span>
                          {initialSnap.gold != null && (
                            <span className="inline-flex items-center gap-0.5 rounded bg-amber-400/12 px-1.5 py-0.2 font-mono-stats text-amber-200">
                              <Coins className="h-2.5 w-2.5" />
                              {initialSnap.gold}g
                            </span>
                          )}
                        </div>
                        <button
                          type="button"
                          disabled={!canSeek}
                          onClick={() => onSeek(initialSnap.offsetSeconds)}
                          className="inline-flex items-center gap-1 rounded border border-white/10 bg-white/[0.03] px-1.5 py-0.5 font-mono-stats text-[#9B9C9E] enabled:hover:text-white cursor-pointer disabled:cursor-default"
                        >
                          <Play className="h-2.5 w-2.5" />
                          {formatDuration(initialSnap.offsetSeconds)}
                        </button>
                      </div>
                      <ShopCardsRow
                        cards={initialSnap.cards}
                        keyPrefix={`init-${round.stage}`}
                        mediaServerBaseUrl={mediaServerBaseUrl}
                        compact={compact}
                      />
                    </div>
                  )}

                  {/* Section 2: Reroll History (clearly separated) */}
                  {rerollSnaps.length > 0 && (
                    <div className="space-y-2 border-t border-white/[0.07] pt-2.5">
                      <div className="text-[10px] font-bold uppercase tracking-wider text-[#82DBF7]/90">
                        {t('tftShop.rollSectionTitle', { count: rerollSnaps.length })}
                      </div>
                      <div className="space-y-2">
                        {rerollSnaps.map((snap, idx) => {
                          const prevSnap = round.snapshots[idx];
                          return (
                            <div
                              key={`snap-${round.stage}-${snap.rollIndex}-${snap.offsetSeconds}`}
                              className="rounded-md border border-white/[0.07] bg-white/[0.02] p-2 space-y-1.5"
                            >
                              <div className="flex items-center justify-between gap-2 text-[10px]">
                                <div className="flex items-center gap-1.5">
                                  <span className="rounded bg-[#82DBF7]/15 px-1.5 py-0.5 font-mono-stats font-bold text-[#82DBF7]">
                                    {t('tftShop.rollStep', { index: snap.rollIndex })}
                                  </span>
                                  {snap.isFreeRoll && (
                                    <span className="rounded bg-emerald-400/18 px-1.5 py-0.5 text-[9px] font-semibold text-emerald-200">
                                      {t('tftShop.freeRoll')}
                                    </span>
                                  )}
                                  {snap.gold != null && (
                                    <span className="font-mono-stats text-amber-200/90">
                                      {prevSnap?.gold != null && prevSnap.gold !== snap.gold
                                        ? `${prevSnap.gold}g → ${snap.gold}g`
                                        : `${snap.gold}g`}
                                    </span>
                                  )}
                                </div>
                                <button
                                  type="button"
                                  disabled={!canSeek}
                                  onClick={() => onSeek(snap.offsetSeconds)}
                                  className="inline-flex items-center gap-1 font-mono-stats text-[#9B9C9E] enabled:hover:text-white cursor-pointer disabled:cursor-default"
                                >
                                  <Play className="h-2.5 w-2.5" />
                                  {formatDuration(snap.offsetSeconds)}
                                </button>
                              </div>
                              <ShopCardsRow
                                cards={snap.cards}
                                keyPrefix={`roll-${round.stage}-${snap.rollIndex}-${idx}`}
                                mediaServerBaseUrl={mediaServerBaseUrl}
                                compact={compact}
                              />
                            </div>
                          );
                        })}
                      </div>
                    </div>
                  )}
                </div>
              </details>
            );
          })}
        </div>
      </div>
    </div>
  );
}

export function TftPluginInstallPromptModal({
  open,
  initialRerollHotkey = 'D',
  initialBuyXpHotkey = 'F',
  onClose,
  onDismissForever,
  onInstalledAndEnabled,
}: {
  open: boolean;
  initialRerollHotkey?: string;
  initialBuyXpHotkey?: string;
  onClose: () => void;
  onDismissForever: () => Promise<void>;
  onInstalledAndEnabled: (rerollHotkey: string, buyXpHotkey: string) => Promise<void>;
}) {
  const { t } = useI18n();
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const [progress, setProgress] = useState<TftPluginInstallProgress | null>(null);
  const [rerollKey, setRerollKey] = useState(initialRerollHotkey);
  const [buyXpKey, setBuyXpKey] = useState(initialBuyXpHotkey);

  useEffect(() => {
    if (open) {
      setRerollKey(initialRerollHotkey);
      setBuyXpKey(initialBuyXpHotkey);
    }
  }, [open, initialRerollHotkey, initialBuyXpHotkey]);

  useEffect(() => {
    if (!open) return;
    const off = bridge.on<TftPluginInstallProgress>('tft-augments:installProgress', (prog) => {
      if (prog) setProgress(prog);
    });
    return off;
  }, [open]);

  if (!open) return null;

  const handleInstall = async () => {
    setBusy(true);
    setFailed(false);
    setProgress({ phase: 'DownloadingModule', percent: 3, completedItems: 0, totalItems: 0 });
    try {
      const ok = await api.installTftAugmentCatalog();
      if (ok) {
        await onInstalledAndEnabled(rerollKey, buyXpKey);
        onClose();
      } else {
        setFailed(true);
      }
    } catch {
      setFailed(true);
    } finally {
      setBusy(false);
      setProgress(null);
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/65 backdrop-blur-sm p-4">
      <div className="w-full max-w-md rounded-xl border border-[#82DBF7]/30 bg-[#0D111C] p-5 shadow-2xl space-y-4 text-xs">
        <div className="flex items-start justify-between gap-3">
          <div className="flex items-center gap-2">
            <Sparkles className="h-4 w-4 text-[#82DBF7]" />
            <h3 className="text-sm font-bold text-white">{t('tftPrompt.title')}</h3>
          </div>
          {!busy && (
            <button
              type="button"
              onClick={onClose}
              className="rounded p-1 text-[#9B9C9E] hover:bg-white/10 hover:text-white cursor-pointer"
            >
              <X className="h-3.5 w-3.5" />
            </button>
          )}
        </div>

        <p className="text-xs leading-relaxed text-[#CDCECF]">{t('tftPrompt.body')}</p>

        <div className="space-y-2 rounded-lg border border-white/[0.08] bg-white/[0.03] p-3">
          <div className="flex items-center gap-1.5 text-[11px] font-semibold text-white">
            <Keyboard className="h-3.5 w-3.5 text-[#82DBF7]" />
            <span>{t('tftAugment.hotkeysTitle')}</span>
          </div>
          <div className="grid grid-cols-1 sm:grid-cols-2 gap-2">
            <TftHotkeyCaptureButton
              label={t('tftAugment.hotkeyReroll')}
              value={rerollKey}
              disabled={busy}
              onChange={setRerollKey}
            />
            <TftHotkeyCaptureButton
              label={t('tftAugment.hotkeyBuyXp')}
              value={buyXpKey}
              disabled={busy}
              onChange={setBuyXpKey}
            />
          </div>
          <p className="text-[10px] leading-relaxed text-[#9B9C9E]">{t('tftAugment.hotkeyChatGuardHint')}</p>
        </div>

        {busy && progress && (
          <div className="space-y-1.5 rounded-md border border-white/[0.08] bg-white/[0.03] px-3 py-2">
            <div className="flex items-center justify-between gap-2 text-[11px] text-[#CDCECF]">
              <span>{t('tftAugment.installing')}</span>
              <span className="font-mono-stats text-[#82DBF7]">{Math.round(progress.percent)}%</span>
            </div>
            <div className="h-1.5 w-full overflow-hidden rounded-full bg-white/[0.08]">
              <div
                className="h-full rounded-full bg-gradient-to-r from-[#82DBF7] to-[#A6B0F2] transition-all duration-200"
                style={{ width: `${Math.max(4, Math.min(100, progress.percent))}%` }}
              />
            </div>
          </div>
        )}

        {failed && <p className="text-[11px] text-[#FF727C]">{t('tftAugment.installError')}</p>}

        <div className="flex flex-wrap items-center justify-end gap-2 pt-1">
          <button
            type="button"
            disabled={busy}
            onClick={() => void onDismissForever().then(onClose)}
            className="rounded-md border border-white/10 px-2.5 py-1.5 text-[11px] text-[#9B9C9E] hover:bg-white/[0.06] hover:text-white cursor-pointer disabled:opacity-45"
          >
            {t('tftPrompt.dismiss')}
          </button>
          <button
            type="button"
            disabled={busy}
            onClick={onClose}
            className="rounded-md border border-white/15 px-3 py-1.5 text-[11px] text-[#E8E8E8] hover:bg-white/10 cursor-pointer disabled:opacity-45"
          >
            {t('tftPrompt.later')}
          </button>
          <button
            type="button"
            disabled={busy}
            onClick={() => void handleInstall()}
            className="inline-flex items-center gap-1.5 rounded-md border border-[#82DBF7]/45 bg-[#82DBF7]/20 px-3 py-1.5 text-[11px] font-semibold text-white hover:bg-[#82DBF7]/30 cursor-pointer disabled:opacity-45"
          >
            <Download className="h-3.5 w-3.5" />
            {busy ? t('tftAugment.installing') : t('tftPrompt.installNow')}
          </button>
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
  const [pluginInstalled, setPluginInstalled] = useState<boolean | null>(null);
  const [installingInline, setInstallingInline] = useState(false);
  const [inlineProgress, setInlineProgress] = useState<TftPluginInstallProgress | null>(null);
  const {
    review,
    progress,
    confirmingReanalyze,
    setConfirmingReanalyze,
    reanalyzing,
    confirmReanalyze,
  } = useTftAugmentReviewData(clipId);

  useEffect(() => {
    let disposed = false;
    void api.getTftAugmentStatus().then((ok) => {
      if (!disposed) setPluginInstalled(ok);
    }).catch(() => {});
    const offProg = bridge.on<TftPluginInstallProgress>('tft-augments:installProgress', (prog) => {
      if (!disposed && prog) setInlineProgress(prog);
    });
    return () => {
      disposed = true;
      offProg();
    };
  }, [clipId]);

  if (pluginInstalled === false && !review) {
    return (
      <section className="space-y-2 border-t border-white/[0.08] pt-4">
        <h4 className="text-[10px] font-bold uppercase tracking-[0.08em] text-[#82DBF7]">{t('tftAugment.title')}</h4>
        <div className="rounded-md border border-[#82DBF7]/25 bg-[#82DBF7]/[0.05] p-2.5 space-y-2 text-[11px]">
          <p className="text-[#CDCECF] leading-relaxed">{t('tftPrompt.inlineHint')}</p>
          {installingInline && inlineProgress && (
            <div className="space-y-1">
              <div className="flex justify-between text-[10px] text-[#82DBF7]">
                <span>{t('tftAugment.installing')}</span>
                <span className="font-mono-stats">{Math.round(inlineProgress.percent)}%</span>
              </div>
              <div className="h-1.5 w-full overflow-hidden rounded-full bg-white/10">
                <div
                  className="h-full rounded-full bg-gradient-to-r from-[#82DBF7] to-[#A6B0F2] transition-all duration-200"
                  style={{ width: `${Math.max(4, Math.min(100, inlineProgress.percent))}%` }}
                />
              </div>
            </div>
          )}
          <button
            type="button"
            disabled={installingInline}
            onClick={async () => {
              setInstallingInline(true);
              setInlineProgress({ phase: 'DownloadingModule', percent: 3, completedItems: 0, totalItems: 0 });
              try {
                const ok = await api.installTftAugmentCatalog();
                if (ok) {
                  setPluginInstalled(true);
                  const boot = await api.getBootstrap();
                  await api.saveSettings({
                    ...boot.settings,
                    tftAugmentReviewEnabled: true,
                    tftPluginPromptDismissed: true,
                  });
                  await api.reanalyzeTftAugmentReview(clipId);
                }
              } finally {
                setInstallingInline(false);
                setInlineProgress(null);
              }
            }}
            className="inline-flex items-center gap-1.5 rounded border border-[#82DBF7]/45 bg-[#82DBF7]/20 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-[#82DBF7]/30 cursor-pointer disabled:opacity-45"
          >
            <Download className="h-3 w-3" />
            {installingInline ? t('tftAugment.installing') : t('tftPrompt.installNow')}
          </button>
        </div>
      </section>
    );
  }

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

  const isAnalyzing = review.state === 'Queued' || review.state === 'Paused' || progress !== null;

  const stateText = review.state === 'Paused' ? t('tftAugment.pausedTitle')
    : review.state === 'Queued' ? t('tftAugment.queued')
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
          onConfirm={(scope) => void confirmReanalyze(scope)}
          onCancel={() => setConfirmingReanalyze(false)}
        />
      )}

      {isAnalyzing && <AnalysisProgressBar progress={progress} reviewState={review.state} />}

      <FinalTraitsStrip
        traits={review.finalTraits ?? []}
        mediaServerBaseUrl={mediaServerBaseUrl}
        onSeek={onSeek}
        canSeek={canSeek}
        compact
        showEmpty={!isAnalyzing}
        scanning={reanalyzing}
        onQuickScan={
          canSeek && !isAnalyzing
            ? () => void confirmReanalyze({ includeAugments: false, includeShop: false, includeTraits: true })
            : undefined
        }
      />

      <TftCompositionPanel key={clipId} clipId={clipId} review={review} busy={isAnalyzing || reanalyzing} />

      {(!isAnalyzing || review.rounds.length > 0 || shopRounds.length > 0) && (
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

      {activeTab === 'shop' && (!isAnalyzing || shopRounds.length > 0) ? (
        <TftShopReviewView
          shopRounds={shopRounds}
          mediaServerBaseUrl={mediaServerBaseUrl}
          onSeek={onSeek}
          canSeek={canSeek}
          compact
        />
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
    const offClipUpdated = bridge.on<ClipRecord>('clip:updated', (updated) => {
      if (!cancelled && updated?.id === clipId) {
        setClipTitle(updated.title ?? '');
      }
    });
    return () => {
      cancelled = true;
      offClipUpdated();
    };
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

  const isAnalyzing = review?.state === 'Queued' || review?.state === 'Paused' || progress !== null;
  const shopRounds = review?.shopRounds ?? [];
  const rollDownCount = shopRounds.filter((r) => r.isRollDown).length;

  const stateText = !review ? t('tftAugment.queued')
    : review.state === 'Paused' ? t('tftAugment.pausedTitle')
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
            onConfirm={(scope) => void confirmReanalyze(scope)}
            onCancel={() => setConfirmingReanalyze(false)}
          />
        )}

        {isAnalyzing && <AnalysisProgressBar progress={progress} reviewState={review?.state} />}

        {review && (
          <FinalTraitsStrip
            traits={review.finalTraits ?? []}
            mediaServerBaseUrl={mediaServerBaseUrl}
            onSeek={seekClip}
            canSeek
            showEmpty={!isAnalyzing}
            scanning={reanalyzing}
            onQuickScan={
              !isAnalyzing
                ? () => void confirmReanalyze({ includeAugments: false, includeShop: false, includeTraits: true })
                : undefined
            }
          />
        )}

        {review && <TftCompositionPanel key={clipId} clipId={clipId} review={review} busy={isAnalyzing || reanalyzing} />}

        {review && (!isAnalyzing || review.rounds.length > 0 || shopRounds.length > 0) && (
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

        {activeTab === 'shop' && (!isAnalyzing || shopRounds.length > 0) ? (
          <TftShopReviewView
            shopRounds={shopRounds}
            mediaServerBaseUrl={mediaServerBaseUrl}
            onSeek={seekClip}
            canSeek
          />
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

                  {/* 3-Column Single-Row Before -> After Board (matches in-game TFT 3-card layout) */}
                  <div className="grid grid-cols-3 gap-3">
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
