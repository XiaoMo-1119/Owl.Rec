import { createRoot } from 'react-dom/client';
import '../src/styles/theme.css';
import { I18nProvider } from '../src/i18n';
import { SettingsPage } from '../src/pages/SettingsPage';
import type { AppLanguage, AppSettings, RecorderStatusSnapshot } from '../src/types/models';
import { useTftPluginStatus } from '../src/utils/useTftPluginStatus';

const params = new URLSearchParams(window.location.search);
const language = (params.get('language') ?? 'zh-TW') as AppLanguage;
let installed = params.get('plugin') !== 'missing';
let uiAvailable = params.get('plugin') === 'ready';
let fromHost: ((event: { data: unknown }) => void) | undefined;
window.chrome ??= {};
window.chrome.webview = {
  addEventListener(_name, listener) { fromHost = listener; },
  postMessage(payload) {
    const { id, method, params: args } = payload as { id: string; method: string; params?: { url: string } };
    let result: unknown = null;
    switch (method) {
      case 'tft-augments:status': result = installed; break;
      case 'tft-augments:uiStatus':
        result = uiAvailable;
        document.documentElement.dataset.uiChecked = 'true';
        break;
      case 'tft-augments:install':
        installed = uiAvailable = true;
        result = installed;
        fromHost?.({ data: { event: 'tft-augments:statusChanged', payload: { installed, uiAvailable } } });
        break;
      case 'tft-augments:remove':
        installed = uiAvailable = false;
        result = installed;
        fromHost?.({ data: { event: 'tft-augments:statusChanged', payload: { installed, uiAvailable } } });
        break;
      case 'tft-augments:desktopPlannerStatus':
        result = { label: 'Desktop planner (fixture)', hint: 'Fixture', shortcutConflict: false };
        break;
      case 'update:openReleasePage':
        document.documentElement.dataset.openedInExternalBrowser = args?.url;
        break;
    }
    queueMicrotask(() => fromHost?.({ data: { id, result } }));
  },
};

const noop = () => {};
const asyncNoop = async () => {};
function Fixture() {
  const { status, refresh } = useTftPluginStatus();
  return <I18nProvider language={language}><div className="dpm-ambient-bg h-screen">
    <SettingsPage section={params.get('section') === 'about' ? 'about' : 'tft'} tftPluginStatus={status}
      onRefreshTftPluginStatus={refresh} onOpenDisclaimer={noop} appVersion="2.9.23"
      settings={{ tftAugmentReviewEnabled: true, tftCompSource: 'both', resolution: 'P1080', fps: 60 } as AppSettings}
      status={{} as RecorderStatusSnapshot} monitors={[]} playbackDevices={[]} recordingDevices={[]} usedStorageBytes={0}
      ffmpegDownloading={null} updateInfo={null} checkingUpdates={false} updateDownloading={null}
      pendingUpdateVersion={null} changelog={[]} loadingChangelog={false} onSaveSettings={asyncNoop}
      onResetSettingsSection={asyncNoop} onNotify={noop} onReprobeEncoders={asyncNoop} onCheckFfmpeg={asyncNoop}
      onCheckUpdates={asyncNoop} onInstallUpdate={asyncNoop} onApplyPendingRestart={asyncNoop} onRefreshChangelog={asyncNoop} />
  </div></I18nProvider>;
}

createRoot(document.getElementById('root')!).render(<Fixture />);
