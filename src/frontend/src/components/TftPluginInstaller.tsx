import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Download, Loader2, RefreshCw } from 'lucide-react';
import { TftGameMark } from './GameIcon';
import { PluginSettingsControl } from './PluginSettingsControl';
import { api, bridge } from '../api/bridge';
import { useI18n } from '../i18n';
import type { TftPluginInstallProgress, TftPluginStatus, TftReviewToolUpdateStatus } from '../types/models';
import { canUseTftFeatures, isTftPluginInstalled } from '../utils/tftPluginAvailability';
import { createTftReviewToolUpdates, isTftReviewToolUpdateBusy } from '../utils/tftReviewToolUpdates';
import { parseTftReferenceDataStatus, type TftReferenceDataStatus } from '../utils/tftReferenceDataStatus';

const buttonClass = 'rounded-md border px-2.5 py-1.5 text-xs disabled:opacity-45';
const neutralButton = 'border-white/15 bg-white/[0.04] text-[#CDCECF] hover:bg-white/10';
const accentButton = 'border-[#82DBF7]/45 bg-[#82DBF7]/[0.10] font-semibold text-[#82DBF7] hover:bg-[#82DBF7]/[0.18]';

function TftReferenceDataRow() {
  const { t } = useI18n();
  const [summary, setSummary] = useState<TftReferenceDataStatus | null>();
  useEffect(() => {
    let closed = false;
    let newest = 0;
    const read = async () => {
      const request = ++newest;
      const result = await api.getTftReferenceDataStatus().catch(() => null);
      if (!closed && request === newest) setSummary(parseTftReferenceDataStatus(result));
    };
    const offStatus = bridge.on('tft-content:update-statusChanged', () => void read());
    const offResume = bridge.on('window:resumed', () => void read());
    void read();
    return () => { closed = true; offStatus(); offResume(); };
  }, []);

  const state = summary?.state ?? (summary === undefined ? 'loading' : 'unknown');
  return (
    <div data-testid="tft-reference-data-status" className="space-y-1 border-t border-white/10 pt-3">
      <div className="flex flex-wrap items-baseline gap-x-2.5 gap-y-0.5">
        <h3 className="font-semibold text-[#E8E8E8]">{t('settings.tftData.title')}</h3>
        {!!summary?.revisions.length && (
          <ul className="flex min-w-0 flex-wrap gap-x-2 gap-y-0.5 text-[11px] text-[#B6C1D2]">
            {summary.revisions.map(({setNumber, gamePatch, revision}) => (
              <li key={`${setNumber}:${gamePatch}`} data-testid="tft-reference-data-version">
                {t('settings.tftData.version', { set: setNumber, patch: gamePatch, revision })}
              </li>
            ))}
          </ul>
        )}
      </div>
      <p role="status" className={`text-[11px] leading-relaxed ${state === 'deferred' || state === 'unavailable'
        ? 'text-[#FFD47D]' : 'text-[#CDCECF]'}`}>
        {t(`settings.tftData.status.${state}`)}
        {summary?.hasFallbackScopes ? ` ${t('settings.tftData.fallback')}` : ''}
      </p>
      <p className="text-[11px] leading-relaxed text-[#9B9C9E]">{t('settings.tftData.shared')}</p>
    </div>
  );
}

function TftReviewToolUpdateRow({ status, verifiedReady, blocked, showReferenceStatus, onAction }: {
  status: TftReviewToolUpdateStatus | null;
  verifiedReady: boolean;
  blocked: boolean;
  showReferenceStatus: boolean;
  onAction: (action: 'check' | 'apply') => void;
}) {
  const { t } = useI18n();
  const state = status?.state;
  const busy = isTftReviewToolUpdateBusy(state);
  const available = state === 'available';
  const staged = state === 'restartRequired' || state === 'restartTftRequired';
  const waiting = state === 'notInstalled';
  const action = state === 'checking' ? 'checking'
    : state === 'installing' ? 'installing'
      : available ? 'apply'
        : state === 'restartTftRequired' ? 'restartTft' : staged ? 'staged' : 'check';
  const statusKey = waiting ? 'unavailable' : state === 'idle' || !state ? 'initial'
    : state === 'hostUpdateRequired' && status?.compatibleHostVersion && status.hostVersion !== status.compatibleHostVersion
      ? 'requiresExactHost' : state;
  const Icon = busy ? Loader2 : available ? Download : RefreshCw;
  return (
    <div className="flex flex-wrap items-start justify-between gap-x-4 gap-y-2.5 border-t border-white/10 pt-3">
      <div className={`min-w-0 flex-1 basis-60 ${showReferenceStatus ? 'space-y-3' : ''}`}>
        <div className="space-y-1">
          <div className="flex flex-wrap items-baseline gap-x-2.5 gap-y-0.5">
            <h3 className="font-semibold text-[#E8E8E8]">{t('settings.tftUpdate.title')}</h3>
            {verifiedReady && status?.installedVersion && (
              <span className="font-mono-stats text-[11px] text-[#9B9C9E]">
                {status.installedSource === 'hostPinned' ? t('settings.tftUpdate.hostPinned')
                  : t('settings.tftUpdate.version', { version: status.installedVersion })}
              </span>
            )}
            {status?.hostVersion && <span className="font-mono-stats text-[11px] text-[#B6C1D2]" data-testid="tft-update-host">
              Owl.Rec {status.hostVersion}
            </span>}
          </div>
          <p className={`text-[11px] leading-relaxed ${state === 'error' || state === 'updateRejected' || state === 'repairRequired' || state === 'hostUpdateRequired' || state === 'standardLaunchRequired' || state === 'restartTftRequired'
            ? 'text-[#FFD47D]' : available ? 'text-[#82DBF7]' : 'text-[#CDCECF]'}`} role="status">
            {t(`settings.tftUpdate.status.${statusKey}`, { version: status?.availableVersion ?? '', host: status?.compatibleHostVersion ?? '' })}
          </p>
          <p className="text-[11px] leading-relaxed text-[#9B9C9E]">{t(status?.independentUpdatesSupported === false
            ? 'settings.tftUpdate.hostOnlyNote' : 'settings.tftUpdate.note')}</p>
        </div>
        {showReferenceStatus && <TftReferenceDataRow />}
      </div>
      <button
        type="button"
        data-testid="tft-review-tool-update"
        className={`btn-press ${buttonClass} inline-flex min-h-8 shrink-0 cursor-pointer items-center gap-1.5
          focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[#82DBF7] disabled:cursor-default
          ${available ? accentButton : neutralButton}`}
        disabled={blocked || busy || staged || waiting}
        onClick={() => onAction(available ? 'apply' : 'check')}
      >
        {!staged && <Icon aria-hidden="true" className={`size-3.5 ${busy ? 'motion-safe:animate-spin' : ''}`} />}
        {t(`settings.tftUpdate.action.${action}`)}
      </button>
    </div>
  );
}

export function TftPluginManager({ pluginStatus, onRefreshPluginStatus, children }: {
  children: ReactNode;
  pluginStatus: TftPluginStatus;
  onRefreshPluginStatus: () => void;
}) {
  const { t } = useI18n();
  const installed = isTftPluginInstalled(pluginStatus);
  const updateRequired = pluginStatus === 'updateRequired';
  const canRetry = pluginStatus === 'unknown' || pluginStatus === 'uiUnknown';
  const [operation, setOperation] = useState<'install' | 'remove' | null>(null);
  const [failed, setFailed] = useState(false);
  const [installProgress, setInstallProgress] = useState<TftPluginInstallProgress | null>(null);
  const [update, setUpdate] = useState<TftReviewToolUpdateStatus | null>(null);
  const updateController = useRef<ReturnType<typeof createTftReviewToolUpdates> | null>(null);
  const updating = isTftReviewToolUpdateBusy(update?.state);
  const canRepair = updateRequired && (update?.state === 'unavailable' || update?.state === 'error');
  const canInstall = pluginStatus === 'missing' || canRepair;

  useEffect(() => {
    setUpdate(null);
    if (!installed) return;
    const controller = createTftReviewToolUpdates(api.getTftReviewToolUpdateStatus, api.checkTftReviewToolUpdate,
      api.applyTftReviewToolUpdate, setUpdate);
    updateController.current = controller;
    const off = bridge.on('tft-augments:update-statusChanged', controller.receive);
    void controller.readCached();
    return () => {
      controller.close();
      updateController.current = null;
      off();
    };
  }, [installed]);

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

  const manage = async (action: 'install' | 'remove') => {
    const removing = action === 'remove';
    if (operation || updating || (removing ? !installed : !canInstall)) return;
    setOperation(action);
    setFailed(false);
    setInstallProgress(removing ? null : { phase: 'DownloadingModule', percent: 2, completedItems: 0, totalItems: 0 });
    try {
      const next = await (removing ? api.removeTftAugmentCatalog() : api.installTftAugmentCatalog());
      if (next !== !removing) setFailed(true);
    } catch {
      setFailed(true);
    } finally {
      setOperation(null);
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
              <TftGameMark size={18} />
              {t('settings.tft.plugin')}
            </h2>
            <p className="text-[11px] leading-relaxed text-[#CDCECF]" role="status">
              {t(pluginStatus === 'checking' ? 'settings.tft.checking' : canRetry ? 'settings.tft.statusError' :
                updateRequired ? 'settings.tft.updateRequired' : installed ? 'settings.tft.installed' : 'settings.tft.installRequired')}
            </p>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            {(canInstall || operation === 'install') && (
              <button type="button" className={`btn-press ${buttonClass} ${accentButton} cursor-pointer`}
                disabled={operation !== null || updating} onClick={() => void manage('install')}>
                {operation === 'install' && installProgress
                  ? `${t('tftAugment.installing')} ${Math.round(installProgress.percent)}%`
                  : t(canRepair ? 'settings.tft.reinstall' : 'settings.tft.install')}
              </button>
            )}
            {installed && <PluginSettingsControl pluginName={t('settings.tft.plugin')} icon={<TftGameMark size={26} />}
              disabled={!canUseTftFeatures(pluginStatus) || operation !== null}>
              {children}
            </PluginSettingsControl>}
            {(installed || operation === 'remove') && (
              <button type="button" className={`btn-press ${buttonClass} ${neutralButton} cursor-pointer`}
                disabled={operation !== null || updating} onClick={() => void manage('remove')}>
                {t(operation === 'remove' ? 'tftAugment.working' : 'settings.tft.remove')}
              </button>
            )}
            {canRetry && (
              <button type="button" className={`btn-press ${buttonClass} ${neutralButton} cursor-pointer`} disabled={operation !== null || updating} onClick={onRefreshPluginStatus}>
                {t('settings.tft.retryStatus')}
              </button>
            )}
          </div>
        </div>
        {installed && <TftReviewToolUpdateRow status={update} verifiedReady={pluginStatus === 'ready'} blocked={operation !== null}
          showReferenceStatus={pluginStatus === 'ready' && operation !== 'remove'}
          onAction={action => { if (!operation) void updateController.current?.invoke(action); }} />}
        {operation === 'install' && installProgress && (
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
    </div>
  );
}
