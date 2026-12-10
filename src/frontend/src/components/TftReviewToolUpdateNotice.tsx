import { useCallback, useEffect, useRef, useState } from 'react';
import { ArrowRight, Check, Download, RotateCw, X } from 'lucide-react';
import { bridge } from '../api/bridge';
import { useI18n } from '../i18n';
import type { TftPluginStatus, TftReviewToolUpdateStatus } from '../types/models';
import { isTftReviewToolUpdateBusy, localizedTftReleaseNotes } from '../utils/tftReviewToolUpdates';
import { createTftUpdateNoticeHistory, tftNativeUpdateNotice, type TftNativeUpdateNotice } from '../utils/tftUpdateNoticeHistory';

type NoticeHistory = ReturnType<typeof createTftUpdateNoticeHistory>;
type DataRevision = NonNullable<ReturnType<NoticeHistory['claimData']>>;

function useReferenceCompletion(ready: boolean, enabled: boolean, history: NoticeHistory) {
  const [completion, setCompletion] = useState<DataRevision | null>(null);
  const canShow = useRef(enabled);
  canShow.current = enabled;
  useEffect(() => { if (!enabled) setCompletion(null); }, [enabled]);
  useEffect(() => {
    if (!ready) { setCompletion(null); return; }
    let batch: number | undefined;
    let expiry: number | undefined;
    const off = bridge.on('tft-content:changed', payload => {
      // Native sends this only after signature/body verification and atomic
      // publication. Never infer an update from cached presence or progress.
      const next = history.claimData(payload);
      if (!next || !canShow.current) return;
      window.clearTimeout(batch);
      batch = window.setTimeout(() => {
        if (!canShow.current) return;
        setCompletion(next);
        window.clearTimeout(expiry);
        expiry = window.setTimeout(() => setCompletion(null), 6500);
      }, 160);
    });
    return () => { off(); window.clearTimeout(batch); window.clearTimeout(expiry); };
  }, [ready, history]);
  return { completion: ready && enabled ? completion : null, clear: () => setCompletion(null) };
}

function keepThroughProgress(notice: TftNativeUpdateNotice, status: TftReviewToolUpdateStatus | null, pluginStatus: TftPluginStatus) {
  return pluginStatus === 'ready' &&
    isTftReviewToolUpdateBusy(status?.state) && (!status?.hostVersion || notice.hostVersion === status.hostVersion);
}

export function TftReviewToolUpdateNotice({ status, pluginStatus, visible, showInstalled, onOpen, onRestart, restartState }: {
  status: TftReviewToolUpdateStatus | null;
  pluginStatus: TftPluginStatus;
  visible: boolean;
  showInstalled: boolean;
  onOpen: () => void;
  onRestart: () => void;
  restartState: 'idle' | 'busy' | 'error' | 'notReady' | 'restarting';
}) {
  const { t, language } = useI18n();
  const [history] = useState(() => createTftUpdateNoticeHistory(() => window.localStorage));
  const [presented, setPresented] = useState<TftNativeUpdateNotice | null>(null);
  const shown = useRef<TftNativeUpdateNotice | null>(null);
  const updatePresentation = useCallback((next: TftNativeUpdateNotice | null) => {
    if (shown.current?.key === next?.key) return;
    shown.current = next;
    setPresented(next);
  }, []);
  useEffect(() => {
    if (!visible) { updatePresentation(null); return; }
    const candidate = tftNativeUpdateNotice(status, pluginStatus, showInstalled);
    const current = shown.current;
    // Progress can come and go during repeated checks. Keep a still-valid
    // shown notice in place instead of removing and announcing it again.
    if (current && (current.key === candidate?.key ||
        !candidate && (current.kind !== 'installed' || showInstalled) && keepThroughProgress(current, status, pluginStatus))) return;
    updatePresentation(candidate && history.claimNative(candidate.key) ? candidate : null);
  }, [visible, status, pluginStatus, showInstalled, history, updatePresentation]);

  const candidate = tftNativeUpdateNotice(status, pluginStatus, showInstalled);
  const native = visible && presented &&
    (presented.key === candidate?.key || !candidate && (presented.kind !== 'installed' || showInstalled) && keepThroughProgress(presented, status, pluginStatus)) ? presented : null;
  const data = useReferenceCompletion(pluginStatus === 'ready', visible && !native, history);
  const kind = native?.kind ?? (data.completion ? 'data' : null);
  const title = kind ? t(`tftUpdateNotice.${kind}.title`) : '';
  const detail = !kind ? '' : kind === 'data' && data.completion ? t('tftUpdateNotice.data.detail', {
    scope: t('settings.tftData.version', { set: data.completion.setNumber, patch: data.completion.gamePatch, revision: data.completion.revision }),
  }) : t(`tftUpdateNotice.${kind}.detail`, { version: native?.version ?? '' });
  const notes = localizedTftReleaseNotes(native?.releaseNotes, language);
  const restartNow = kind === 'restartOwl' && candidate?.kind === 'restartOwl';
  const restartMessage = restartNow && restartState !== 'idle' && restartState !== 'restarting' ? t(`settings.tftUpdate.restart.${restartState}`) : '';
  const Icon = kind === 'available' ? Download : kind === 'data' || kind === 'installed' ? Check : RotateCw;
  return <>
    <span role="status" aria-atomic="true" data-testid="tft-update-announcement" className="sr-only">{kind ? `${title}. ${detail}${notes ? ` ${notes}` : ''}` : ''}</span>
    {kind && (
      <div className="pointer-events-none absolute inset-x-3 bottom-16 z-40 flex justify-end sm:inset-x-5">
        <aside aria-label={title} data-testid="tft-update-notice" data-kind={kind}
          className="pointer-events-auto w-full max-w-sm rounded-md border border-[#465575] bg-[#151D2D] px-3 py-2.5">
          <div className="flex items-start gap-2.5">
            <Icon aria-hidden="true" className="mt-0.5 size-4 shrink-0 text-[#82DBF7]" />
            <div className="min-w-0 flex-1 space-y-1">
              <p className="text-xs font-semibold text-[#F4F7FF]">{title}</p>
              <p className="break-words text-xs leading-relaxed text-[#BEC9DE]">{detail}</p>
              {notes && <p data-testid="tft-update-notes" dir="auto" className="break-words text-xs leading-relaxed text-[#DFE9FE]">{notes}</p>}
              {restartNow ? <div className="flex flex-wrap items-center gap-2">
                <button type="button" data-testid="tft-restart-now" onClick={onRestart} disabled={restartState === 'restarting'}
                  className="btn-press inline-flex min-h-7 items-center gap-1.5 rounded border border-[#82DBF7]/45 bg-[#82DBF7]/10 px-2 text-[11px] font-semibold text-[#82DBF7] hover:bg-[#82DBF7]/20 focus-visible:outline-2 focus-visible:outline-[#82DBF7]">
                  {t(restartState === 'restarting' ? 'settings.tftUpdate.restart.pending' : 'settings.tftUpdate.restart.now')}
                </button>
                <button type="button" onClick={() => updatePresentation(null)} className="btn-press min-h-7 rounded px-1.5 text-[11px] text-[#DFE9FE] hover:bg-white/10 focus-visible:outline-2 focus-visible:outline-[#82DBF7]">
                  {t('settings.tftUpdate.restart.later')}
                </button>
              </div> : native && <button type="button" onClick={onOpen}
                className="btn-press inline-flex min-h-7 cursor-pointer items-center gap-1.5 rounded border border-white/15 px-2 text-[11px] font-semibold text-[#DFE9FE] hover:bg-white/10 focus-visible:outline-2 focus-visible:outline-[#82DBF7]">
                {t('tftUpdateNotice.open')}<ArrowRight aria-hidden="true" className="size-3.5 shrink-0" />
              </button>}
              {restartMessage && <p role="status" className="text-[11px] text-[#FFD47D]">{restartMessage}</p>}
            </div>
            <button type="button" data-owl-tip={t('tftUpdateNotice.dismiss')} aria-label={t('tftUpdateNotice.dismiss')}
              className="btn-press -mr-1 -mt-0.5 grid size-7 shrink-0 cursor-pointer place-items-center rounded text-[#BEC9DE] hover:bg-white/10 hover:text-white focus-visible:outline-2 focus-visible:outline-[#82DBF7]"
              onClick={() => native ? updatePresentation(null) : data.clear()}>
              <X aria-hidden="true" className="size-4" />
            </button>
          </div>
        </aside>
      </div>
    )}
  </>;
}
