import { useEffect, useState } from 'react';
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

export function TftAugmentReviewPanel({ clipId, onSeek, canSeek }: {
  clipId: string;
  onSeek: (seconds: number) => void;
  canSeek: boolean;
}) {
  const { t } = useI18n();
  const [result, setResult] = useState<{ clipId: string; review: TftAugmentReview | null }>();
  useEffect(() => {
    let version = 0;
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

  const choiceLink = (choice: TftAugmentChoice | null) => choice ? (
    <button type="button" disabled={!canSeek} title={choice.description ?? undefined}
      onClick={() => onSeek(choice.offsetSeconds)} className="text-left text-[#C5D0FF] enabled:hover:underline">
      {choice.name} <span className="font-mono-stats text-[#9B9C9E]">{formatDuration(choice.offsetSeconds)}</span>
    </button>
  ) : <span className="text-[#9B9C9E]">{t('tftAugment.unknown')}</span>;

  const stateText = review.state === 'Queued' ? t('tftAugment.queued')
    : review.state === 'OcrUnavailable' ? t('tftAugment.ocrUnavailable')
    : review.state === 'Failed' ? t('tftAugment.failed')
    : t('tftAugment.noRounds');

  return (
    <section className="space-y-2 border-t border-white/[0.08] pt-4">
      <h4 className="text-xs font-semibold text-white">{t('tftAugment.title')}</h4>
      {review.rounds.length === 0 ? <p className="text-[11px] text-[#9B9C9E]">{stateText}</p>
        : review.rounds.map((round) => (
          <details key={round.stage} className="rounded-md border border-white/[0.09] bg-white/[0.03] px-2.5 py-2 text-xs">
            <summary className="cursor-pointer font-semibold text-white">Stage {round.stage}</summary>
            <ol className="my-2 space-y-1.5">
              {round.slots.map((slot) => (
                <li key={slot.slot} className="flex flex-wrap items-baseline gap-x-1.5">
                  <span className="font-mono-stats text-[#9B9C9E]">{slot.slot}.</span>
                  {choiceLink(slot.initial)}
                  {slot.replacements.map((choice) => (
                    <span className="inline-flex flex-wrap items-baseline gap-x-1.5" key={choice.offsetSeconds}>
                      <span aria-label={t('tftAugment.reroll')} title={t('tftAugment.reroll')} role="img">→</span>
                      {choiceLink(choice)}
                    </span>
                  ))}
                </li>
              ))}
            </ol>
            <div className="flex flex-wrap items-baseline gap-x-1.5 border-t border-white/[0.08] pt-1.5">
              <span className="text-[#9B9C9E]">{t('tftAugment.selected')}</span>
              {choiceLink(round.selected)}
            </div>
          </details>
        ))}
    </section>
  );
}
