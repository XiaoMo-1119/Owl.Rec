import { useEffect, useState } from 'react';
import { ArrowRight, RefreshCw, Star } from 'lucide-react';
import { api, bridge, formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import type { TftAugmentChoice, TftAugmentReview } from '../types/models';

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
      if (installed) await onEnable(false);
      setInstalled(await (installed ? api.removeTftAugmentCatalog() : api.installTftAugmentCatalog()));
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

export function TftAugmentReviewPanel({ clipId, onSeek, canSeek }: {
  clipId: string;
  onSeek: (seconds: number) => void;
  canSeek: boolean;
}) {
  const { t } = useI18n();
  const [result, setResult] = useState<{ clipId: string; review: TftAugmentReview | null }>();
  const [reanalyzing, setReanalyzing] = useState(false);

  useEffect(() => {
    let version = 0;
    setReanalyzing(false);
    const load = () => {
      const request = ++version;
      void api.getTftAugmentReview(clipId).then((review) => {
        if (request === version) setResult({ clipId, review });
      }).catch(() => {
        if (request === version) setResult({ clipId, review: { state: 'Failed', rounds: [] } });
      });
    };
    const unsubscribe = bridge.on<{ clipId: string }>('tft-augments:updated', (event) => {
      if (event.clipId === clipId) load();
    });
    load();
    return () => { version++; unsubscribe(); };
  }, [clipId]);

  const review = result?.clipId === clipId ? result.review : null;
  if (!review) return null;

  const slotLabel = (slot: number) => {
    if (slot === 1) return t('tftAugment.slotLeft');
    if (slot === 2) return t('tftAugment.slotCenter');
    if (slot === 3) return t('tftAugment.slotRight');
    return String(slot);
  };

  const handleReanalyze = async () => {
    if (reanalyzing) return;
    setReanalyzing(true);
    try {
      const queued = await api.reanalyzeTftAugmentReview(clipId);
      if (queued) {
        setResult({ clipId, review: { state: 'Queued', rounds: [] } });
      }
    } finally {
      setReanalyzing(false);
    }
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

  const stateText = review.state === 'Queued' ? t('tftAugment.queued')
    : review.state === 'OcrUnavailable' ? t('tftAugment.ocrUnavailable')
    : review.state === 'Failed' ? t('tftAugment.failed')
    : t('tftAugment.noRounds');

  return (
    <section className="space-y-2 border-t border-white/[0.08] pt-4">
      <div className="flex items-center justify-between gap-2">
        <h4 className="text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">{t('tftAugment.title')}</h4>
        {review.state !== 'Queued' && canSeek && (
          <button
            type="button"
            disabled={reanalyzing}
            onClick={() => void handleReanalyze()}
            className="inline-flex items-center gap-1 rounded border border-white/12 bg-white/[0.03] px-1.5 py-0.5 text-[10px] text-[#CDCECF] hover:bg-white/[0.09] hover:text-white cursor-pointer disabled:opacity-45"
          >
            <RefreshCw className={`h-2.5 w-2.5 ${reanalyzing ? 'animate-spin' : ''}`} />
            {t('tftAugment.reanalyze')}
          </button>
        )}
      </div>

      {review.rounds.length === 0 ? (
        <p className="text-[11px] text-[#9B9C9E]">{stateText}</p>
      ) : (
        <div className="space-y-2">
          {review.rounds.map((round) => {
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
                    <span className="max-w-[115px] truncate text-[11px] font-medium text-[#F5D08A]">
                      {round.selected.name}
                    </span>
                  )}
                </summary>

                <div className="mt-2.5 space-y-2.5">
                  {/* 1. Initial offers by spatial slot */}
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

                  {/* 2. Chronological reroll order */}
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
                                {choiceNameButton(
                                  step.from,
                                  'max-w-[44%] text-[#9B9C9E] enabled:hover:text-[#CDCECF]',
                                )}
                                <ArrowRight className="h-3 w-3 shrink-0 text-[#686B6E]" />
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

                  {/* 3. Final selection */}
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
                      {choiceNameButton(round.selected, 'font-semibold text-[#F5D08A] enabled:hover:underline')}
                    </div>
                    {timeButton(round.selected)}
                  </div>
                </div>
              </details>
            );
          })}
        </div>
      )}
    </section>
  );
}
