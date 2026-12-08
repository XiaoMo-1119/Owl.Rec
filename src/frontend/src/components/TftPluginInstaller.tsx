import { useEffect, useState } from 'react';
import { Lock, Puzzle } from 'lucide-react';
import { api, bridge } from '../api/bridge';
import { useI18n } from '../i18n';
import type { TftPluginInstallProgress, TftPluginStatus } from '../types/models';
import { isTftPluginInstalled } from '../utils/tftPluginAvailability';

const buttonClass = 'rounded-md border border-white/15 px-2.5 py-1.5 text-xs text-white hover:bg-white/10 disabled:opacity-45';

export function TftPluginManager({ pluginStatus, onRefreshPluginStatus }: {
  pluginStatus: TftPluginStatus;
  onRefreshPluginStatus: () => void;
}) {
  const { t } = useI18n();
  const installed = isTftPluginInstalled(pluginStatus);
  const updateRequired = pluginStatus === 'updateRequired';
  const canInstall = pluginStatus === 'missing' || updateRequired;
  const canRetry = pluginStatus === 'unknown' || pluginStatus === 'uiUnknown';
  const [operation, setOperation] = useState<'install' | 'remove' | null>(null);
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

  const manage = async (action: 'install' | 'remove') => {
    const removing = action === 'remove';
    if (operation || (removing ? !installed : !canInstall)) return;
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
              {pluginStatus === 'ready' ? <Puzzle aria-hidden="true" className="h-4 w-4" /> : <Lock aria-hidden="true" className="h-4 w-4" />}
              {t('settings.tft.plugin')}
            </h2>
            <p className="text-[11px] leading-relaxed text-[#CDCECF]" role="status">
              {t(pluginStatus === 'checking' ? 'settings.tft.checking' : canRetry ? 'settings.tft.statusError' :
                updateRequired ? 'settings.tft.updateRequired' : installed ? 'settings.tft.installed' : 'settings.tft.installRequired')}
            </p>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            {(canInstall || operation === 'install') && (
              <button type="button" className={`btn-press ${buttonClass} cursor-pointer border-[#82DBF7]/35 bg-[#82DBF7]/[0.1] text-[#82DBF7]`}
                disabled={operation !== null} onClick={() => void manage('install')}>
                {operation === 'install' && installProgress
                  ? `${t('tftAugment.installing')} ${Math.round(installProgress.percent)}%`
                  : t(updateRequired ? 'settings.tft.updatePlugin' : 'settings.tft.install')}
              </button>
            )}
            {(installed || operation === 'remove') && (
              <button type="button" className={`btn-press ${buttonClass} cursor-pointer bg-white/[0.04] text-[#CDCECF]`}
                disabled={operation !== null} onClick={() => void manage('remove')}>
                {t(operation === 'remove' ? 'tftAugment.working' : 'settings.tft.remove')}
              </button>
            )}
            {canRetry && (
              <button type="button" className={`btn-press ${buttonClass} cursor-pointer`} disabled={operation !== null} onClick={onRefreshPluginStatus}>
                {t('settings.tft.retryStatus')}
              </button>
            )}
          </div>
        </div>
        <p className="text-[11px] text-[#9B9C9E]">{t('tftAugment.location')}</p>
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
