import { useEffect, useId, useState, type ReactNode } from 'react';
import { ChevronDown, Download, Loader2, RefreshCw } from 'lucide-react';
import { TftGameMark } from './GameIcon';
import { PluginSettingsControl } from './PluginSettingsControl';
import { api, bridge } from '../api/bridge';
import { useI18n } from '../i18n';
import type { TftPluginInstallProgress, TftPluginStatus, TftReviewToolUpdateStatus } from '../types/models';
import { canUseTftFeatures, isTftPluginInstalled } from '../utils/tftPluginAvailability';
import { isTftReviewToolUpdateBusy, localizedTftReleaseNotes } from '../utils/tftReviewToolUpdates';
import { useReadableUpdateStatus, type TftReviewToolUpdates } from '../utils/useTftReviewToolUpdates';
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

  const shown = useReadableUpdateStatus(summary, summary?.state === 'checking');
  const state = shown?.state ?? (shown === undefined ? 'loading' : 'unknown');
  return (
    <div data-testid="tft-reference-data-status" className="space-y-1 border-t border-white/10 pt-3">
      <div className="flex flex-wrap items-baseline gap-x-2.5 gap-y-0.5">
        <h3 className="font-semibold text-[#E8E8E8]">{t('settings.tftData.title')}</h3>
        {!!shown?.revisions.length && (
          <ul className="flex min-w-0 flex-wrap gap-x-2 gap-y-0.5 text-[11px] text-[#B6C1D2]">
            {shown.revisions.map(({setNumber, gamePatch, revision}) => (
              <li key={`${setNumber}:${gamePatch}`} data-testid="tft-reference-data-version">
                {t('settings.tftData.version', { set: setNumber, patch: gamePatch, revision })}
              </li>
            ))}
          </ul>
        )}
      </div>
      <p role="status" aria-atomic="true" className={`text-[11px] leading-relaxed ${state === 'deferred' || state === 'unavailable'
        ? 'text-[#FFD47D]' : 'text-[#CDCECF]'}`}>
        {t(`settings.tftData.status.${state}`)}
        {shown?.hasFallbackScopes ? ` ${t('settings.tftData.fallback')}` : ''}
      </p>
      <p className="text-[11px] leading-relaxed text-[#9B9C9E]">{t('settings.tftData.shared')}</p>
    </div>
  );
}

function TftReviewToolUpdateRow({ status, verifiedReady, blocked, showReferenceStatus, onAction, restart, restartState }: {
  status: TftReviewToolUpdateStatus | null;
  verifiedReady: boolean;
  blocked: boolean;
  showReferenceStatus: boolean;
  onAction: (action: 'check' | 'apply') => void;
  restart: TftReviewToolUpdates['restart'];
  restartState: TftReviewToolUpdates['restartState'];
}) {
  const { t, language } = useI18n();
  const state = status?.state;
  const busy = isTftReviewToolUpdateBusy(state);
  const displayed = useReadableUpdateStatus(status, busy);
  const shownState = displayed?.state;
  const [notesOpen, setNotesOpen] = useState(false);
  const [deferredVersion, setDeferredVersion] = useState<string | null>(null);
  const notesId = useId();
  const candidate = verifiedReady && displayed?.releaseNotes && displayed.availableVersion
    ? { version: displayed.availableVersion, text: localizedTftReleaseNotes(displayed.releaseNotes, language) } : null;
  const installed = verifiedReady && displayed?.installedReleaseNotes && displayed.installedVersion
    ? { version: displayed.installedVersion, text: localizedTftReleaseNotes(displayed.installedReleaseNotes, language) } : null;
  const available = state === 'available';
  const staged = state === 'restartRequired' || state === 'restartTftRequired';
  const canRestart = verifiedReady && state === 'restartRequired' && status?.independentUpdatesSupported === true &&
    !!status.hostVersion && status.compatibleHostVersion === status.hostVersion && !!status.availableVersion;
  const restartMessage = canRestart && restartState !== 'idle' && restartState !== 'restarting' ? t(`settings.tftUpdate.restart.${restartState}`) : '';
  const waiting = state === 'notInstalled';
  const action = available || state === 'installing' ? 'apply'
    : state === 'restartTftRequired' ? 'restartTft' : staged ? 'staged' : 'check';
  const statusKey = shownState === 'notInstalled' ? 'unavailable' : shownState === 'idle' || !shownState ? 'initial'
    : shownState === 'hostUpdateRequired' && displayed?.compatibleHostVersion && displayed.hostVersion !== displayed.compatibleHostVersion
      ? 'requiresExactHost' : shownState;
  const Icon = busy ? Loader2 : available ? Download : RefreshCw;
  return (
    <div data-testid="tft-helper-update-row" className="flex flex-wrap items-start justify-between gap-x-4 gap-y-2.5 border-t border-white/10 pt-3">
      <div className={`min-w-0 flex-1 basis-60 ${showReferenceStatus ? 'space-y-3' : ''}`}>
        <div className="space-y-1">
          <div className="flex flex-wrap items-baseline gap-x-2.5 gap-y-0.5">
            <h3 className="font-semibold text-[#E8E8E8]">{t('settings.tftUpdate.title')}</h3>
            {verifiedReady && status?.installedVersion && (
              <span className="font-mono-stats text-[11px] text-[#9B9C9E]" data-testid="tft-update-installed-version">
                {status.installedSource === 'hostPinned' ? t('settings.tftUpdate.hostPinned', { version: status.installedVersion })
                  : t('settings.tftUpdate.version', { version: status.installedVersion })}
              </span>
            )}
            {status?.hostVersion && <span className="font-mono-stats text-[11px] text-[#B6C1D2]" data-testid="tft-update-host">
              Owl.Rec {status.hostVersion}
            </span>}
            <button type="button" data-testid="tft-whats-new" aria-expanded={notesOpen} aria-controls={notesId}
              onClick={() => setNotesOpen(open => !open)}
              className="btn-press inline-flex min-h-7 shrink-0 items-center gap-1 rounded-md border border-white/15 px-2 text-xs font-medium text-[#DFE9FE] hover:bg-white/10 focus-visible:outline-2 focus-visible:outline-[#82DBF7]">
              {t('settings.tftUpdate.whatsNew')}
              <ChevronDown aria-hidden="true" className={`size-3 ${notesOpen ? 'rotate-180' : ''}`} />
            </button>
          </div>
          <p data-testid="tft-helper-update-status" className={`text-[11px] leading-relaxed ${shownState === 'error' || shownState === 'updateRejected' || shownState === 'repairRequired' || shownState === 'hostUpdateRequired' || shownState === 'standardLaunchRequired' || shownState === 'restartTftRequired'
            ? 'text-[#FFD47D]' : shownState === 'available' ? 'text-[#82DBF7]' : 'text-[#CDCECF]'}`} role="status" aria-atomic="true">
            {t(`settings.tftUpdate.status.${statusKey}`, { version: displayed?.availableVersion ?? '', host: displayed?.compatibleHostVersion ?? '' })}
          </p>
          <div id={notesId} data-testid="tft-whats-new-panel" hidden={!notesOpen}
            className="my-2 space-y-2 border-y border-white/10 py-2 text-xs leading-relaxed text-[#DFE9FE]">
            {candidate && <div data-release="candidate">
              <p className="font-semibold">{t('settings.tftUpdate.notesCandidate', { version: candidate.version })}</p>
              <p dir="auto" data-testid="tft-update-notes" className="[overflow-wrap:anywhere]">{candidate.text}</p>
            </div>}
            {installed && installed.version !== candidate?.version && <div data-release="installed">
              <p className="font-semibold">{t('settings.tftUpdate.notesInstalled', { version: installed.version })}</p>
              <p dir="auto" data-testid="tft-update-notes" className="[overflow-wrap:anywhere]">{installed.text}</p>
            </div>}
            {!candidate && !installed && <p>{t('settings.tftUpdate.notesEmpty')}</p>}
          </div>
          <p className="text-[11px] leading-relaxed text-[#9B9C9E]">{t(status?.independentUpdatesSupported === false
            ? 'settings.tftUpdate.hostOnlyNote' : 'settings.tftUpdate.note')}</p>
        </div>
        {showReferenceStatus && <TftReferenceDataRow />}
      </div>
      <div className="flex max-w-48 flex-col items-start gap-1">
      <button
        type="button"
        data-testid="tft-review-tool-update"
        aria-busy={busy || restartState === 'restarting'}
        className={`btn-press ${buttonClass} inline-flex min-h-8 shrink-0 cursor-pointer items-center gap-1.5
          focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[#82DBF7] disabled:cursor-default
          ${available || canRestart ? accentButton : neutralButton}`}
        disabled={blocked || busy || staged && !canRestart || waiting || restartState === 'restarting'}
        onClick={() => canRestart ? void restart() : onAction(available ? 'apply' : 'check')}
      >
        {canRestart && <RefreshCw aria-hidden="true" className="size-3.5" />}
        {!staged && <Icon aria-hidden="true" className={`size-3.5 ${busy ? 'motion-safe:animate-spin' : ''}`} />}
        {canRestart ? t(restartState === 'restarting' ? 'settings.tftUpdate.restart.pending' : 'settings.tftUpdate.restart.now') : t(`settings.tftUpdate.action.${action}`)}
      </button>
      {canRestart && restartState !== 'restarting' && deferredVersion !== status.availableVersion && <button type="button"
        className="btn-press min-h-7 rounded px-1.5 text-[11px] text-[#DFE9FE] hover:bg-white/10 focus-visible:outline-2 focus-visible:outline-[#82DBF7]"
        onClick={() => setDeferredVersion(status.availableVersion)}>{t('settings.tftUpdate.restart.later')}</button>}
      {restartMessage && <p role="status" className="text-[11px] text-[#FFD47D]">{restartMessage}</p>}
      </div>
    </div>
  );
}

export function TftPluginManager({ pluginStatus, onRefreshPluginStatus, tftUpdates, children }: {
  children: ReactNode;
  pluginStatus: TftPluginStatus;
  onRefreshPluginStatus: () => void;
  tftUpdates: TftReviewToolUpdates;
}) {
  const { t } = useI18n();
  const installed = isTftPluginInstalled(pluginStatus);
  const updateRequired = pluginStatus === 'updateRequired';
  const canRetry = pluginStatus === 'unknown' || pluginStatus === 'uiUnknown';
  const [operation, setOperation] = useState<'install' | 'remove' | null>(null);
  const [failed, setFailed] = useState(false);
  const [installProgress, setInstallProgress] = useState<TftPluginInstallProgress | null>(null);
  const { status: update, invoke } = tftUpdates;
  const updating = isTftReviewToolUpdateBusy(update?.state);
  const canRepair = updateRequired && (update?.state === 'unavailable' || update?.state === 'error');
  const canInstall = pluginStatus === 'missing' || canRepair;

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
        {installed && <TftReviewToolUpdateRow status={update} restart={tftUpdates.restart} restartState={tftUpdates.restartState} verifiedReady={pluginStatus === 'ready'} blocked={operation !== null}
          showReferenceStatus={pluginStatus === 'ready' && operation !== 'remove'}
          onAction={action => { if (!operation) invoke(action); }} />}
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
