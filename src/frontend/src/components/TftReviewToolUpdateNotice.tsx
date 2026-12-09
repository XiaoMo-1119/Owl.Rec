import { useEffect, useRef, useState } from 'react';
import { ArrowRight, Check, Download, RotateCw, X } from 'lucide-react';
import { bridge } from '../api/bridge';
import { useI18n } from '../i18n';
import type { TftPluginStatus, TftReviewToolUpdateStatus } from '../types/models';
import { isTftPluginInstalled } from '../utils/tftPluginAvailability';
import { parseTftReferenceDataStatus, type TftReferenceDataStatus } from '../utils/tftReferenceDataStatus';

type DataRevision = TftReferenceDataStatus['revisions'][number];

function useReferenceCompletion(ready: boolean, enabled: boolean) {
  const [completion, setCompletion] = useState<DataRevision | null>(null);
  const canShow = useRef(enabled);
  canShow.current = enabled;
  useEffect(() => { if (!enabled) setCompletion(null); }, [enabled]);
  useEffect(() => {
    if (!ready) { setCompletion(null); return; }
    const seen = new Map<string, number>();
    let batch: number | undefined;
    let expiry: number | undefined;
    const off = bridge.on('tft-content:changed', payload => {
      // Native sends this only after signature/body verification and atomic
      // publication. Never infer an update from cached presence or progress.
      const next = parseTftReferenceDataStatus({ state: 'updated', revisions: [payload], hasFallbackScopes: false })?.revisions[0];
      if (!next) return;
      const key = `${next.setNumber}:${next.gamePatch}`;
      if ((seen.get(key) ?? 0) >= next.revision) return;
      if (seen.size >= 32 && !seen.has(key)) seen.delete(seen.keys().next().value!);
      seen.set(key, next.revision);
      if (!canShow.current) return;
      window.clearTimeout(batch);
      batch = window.setTimeout(() => {
        if (!canShow.current) return;
        setCompletion(next);
        window.clearTimeout(expiry);
        expiry = window.setTimeout(() => setCompletion(null), 6500);
      }, 160);
    });
    return () => { off(); window.clearTimeout(batch); window.clearTimeout(expiry); };
  }, [ready]);
  return { completion: ready && enabled ? completion : null, clear: () => setCompletion(null) };
}

export function TftReviewToolUpdateNotice({ status, pluginStatus, visible, onOpen }: {
  status: TftReviewToolUpdateStatus | null;
  pluginStatus: TftPluginStatus;
  visible: boolean;
  onOpen: () => void;
}) {
  const { t } = useI18n();
  const [dismissed, setDismissed] = useState<string[]>([]);
  const installed = isTftPluginInstalled(pluginStatus);
  useEffect(() => { if (pluginStatus === 'missing') setDismissed([]); }, [pluginStatus]);
  const state = status?.state;
  const compatible = pluginStatus === 'ready' && status?.independentUpdatesSupported === true &&
    !!status.hostVersion && status.hostVersion === status.compatibleHostVersion && !!status.availableVersion;
  const nativeKind = !installed ? null : state === 'restartTftRequired' ? 'restartTft'
    : compatible && state === 'available' ? 'available' : compatible && state === 'restartRequired' ? 'restartOwl' : null;
  const key = `${nativeKind}:${status?.hostVersion ?? ''}:${status?.availableVersion ?? ''}`;
  const native = visible && nativeKind && !dismissed.includes(key) ? nativeKind : null;
  const data = useReferenceCompletion(pluginStatus === 'ready', visible && !native);
  const kind = native ?? (data.completion ? 'data' : null);
  const title = kind ? t(`tftUpdateNotice.${kind}.title`) : '';
  const detail = !kind ? '' : kind === 'data' && data.completion ? t('tftUpdateNotice.data.detail', {
    scope: t('settings.tftData.version', { set: data.completion.setNumber, patch: data.completion.gamePatch, revision: data.completion.revision }),
  }) : t(`tftUpdateNotice.${kind}.detail`, { version: status?.availableVersion ?? '' });
  const Icon = kind === 'available' ? Download : kind === 'data' ? Check : RotateCw;
  return <>
    <span role="status" aria-atomic="true" className="sr-only">{kind ? `${title}. ${detail}` : ''}</span>
    {kind && (
      <div className="pointer-events-none absolute inset-x-3 bottom-16 z-40 flex justify-end sm:inset-x-5">
        <aside aria-label={title} data-testid="tft-update-notice" data-kind={kind}
          className="pointer-events-auto w-full max-w-sm rounded-md border border-[#465575] bg-[#151D2D] px-3 py-2.5">
          <div className="flex items-start gap-2.5">
            <Icon aria-hidden="true" className={`mt-0.5 size-4 shrink-0 ${kind === 'restartTft' ? 'text-[#FFD47D]' : 'text-[#82DBF7]'}`} />
            <div className="min-w-0 flex-1 space-y-1">
              <p className="text-xs font-semibold text-[#F4F7FF]">{title}</p>
              <p className="break-words text-xs leading-relaxed text-[#BEC9DE]">{detail}</p>
              {native && <button type="button" onClick={onOpen}
                className="btn-press inline-flex min-h-7 cursor-pointer items-center gap-1.5 rounded border border-white/15 px-2 text-[11px] font-semibold text-[#DFE9FE] hover:bg-white/10 focus-visible:outline-2 focus-visible:outline-[#82DBF7]">
                {t('tftUpdateNotice.open')}<ArrowRight aria-hidden="true" className="size-3.5 shrink-0" />
              </button>}
            </div>
            <button type="button" title={t('tftUpdateNotice.dismiss')} aria-label={t('tftUpdateNotice.dismiss')}
              className="btn-press -mr-1 -mt-0.5 grid size-7 shrink-0 cursor-pointer place-items-center rounded text-[#BEC9DE] hover:bg-white/10 hover:text-white focus-visible:outline-2 focus-visible:outline-[#82DBF7]"
              onClick={() => native ? setDismissed(keys => [...keys.slice(-7), key]) : data.clear()}>
              <X aria-hidden="true" className="size-4" />
            </button>
          </div>
        </aside>
      </div>
    )}
  </>;
}
