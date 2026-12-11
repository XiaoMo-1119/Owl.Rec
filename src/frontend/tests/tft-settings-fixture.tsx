import { OwlHoverTips } from '../src/components/OwlHoverTips';
import { createRoot } from 'react-dom/client';
import { useState } from 'react';
import '../src/styles/theme.css';
import { I18nProvider } from '../src/i18n';
import { App } from '../src/App';
import { SettingsPage } from '../src/pages/SettingsPage';
import { Sidebar, type NavTab } from '../src/components/Sidebar';
import type { AppLanguage, AppSettings, RecorderStatusSnapshot, TftReviewToolUpdateState } from '../src/types/models';
import { useTftPluginStatus } from '../src/utils/useTftPluginStatus';
import { useTftReviewToolUpdates } from '../src/utils/useTftReviewToolUpdates';
import type { TftReferenceDataStatus } from '../src/utils/tftReferenceDataStatus';

const params = new URLSearchParams(window.location.search);
const language = (params.get('language') ?? 'zh-TW') as AppLanguage;
let installed = params.get('plugin') !== 'missing';
let uiAvailable = params.get('plugin') === 'ready';
let fromHost: ((event: { data: unknown }) => void) | undefined;
let updateState = (params.get('update') ?? 'idle') as TftReviewToolUpdateState;
const signedChannel = params.has('signedChannel');
const activeHelper = params.get('activeHelper');
const hostVersion = params.get('hostVersion') ?? '2.10.17';
const updatePayload = () => ({
  state: installed ? updateState : 'notInstalled',
  // An older host can emit a stale label with an unverified state; Settings
  // may show it only after the independent UI readiness event.
  installedVersion: installed ? activeHelper ?? params.get('reportedVersion') ?? hostVersion : null,
  availableVersion: ['available', 'installing', 'restartRequired', 'hostUpdateRequired'].includes(updateState)
    ? params.get('candidate') ?? (activeHelper ? '1.0.0-beta.1' : '1.0.0-beta') : null,
  hostVersion,
  compatibleHostVersion: updateState === 'hostUpdateRequired' || params.has('wrongHost') ? '2.10.19' : hostVersion,
  installedSource: activeHelper ? 'signed' : 'hostPinned',
  independentUpdatesSupported: signedChannel,
  releaseNotes: params.get('notes') ?? undefined,
  installedReleaseNotes: params.get('installedNotes') ?? undefined,
});
const pushUpdate = () => fromHost?.({ data: { event: 'tft-augments:update-statusChanged', payload: updatePayload() } });
const revision = (n: number) => ({ setNumber: 19, gamePatch: '19.1', revision: n });
let reference: TftReferenceDataStatus = params.get('reference') === 'verified'
  ? { state: 'verified', revisions: [revision(1)], hasFallbackScopes: false }
  : { state: params.get('reference') === 'missing' ? 'missing' : 'noScope', revisions: [], hasFallbackScopes: false };
const pushReference = () => fromHost?.({ data: { event: 'tft-content:update-statusChanged' } });
window.addEventListener('fixture:referenceRace', () => {
  reference = { state: 'updated', revisions: [revision(2)], hasFallbackScopes: false };
  pushReference();
});
window.addEventListener('fixture:tftBackgroundUpdate', () => {
  if (!installed) return;
  updateState = 'available';
  pushUpdate();
});
window.addEventListener('fixture:tftUpdateState', event => {
  const { state, cachedOnly } = (event as CustomEvent<{ state: TftReviewToolUpdateState; cachedOnly?: boolean }>).detail;
  updateState = state;
  if (!cachedOnly) pushUpdate();
});
window.addEventListener('fixture:tftResume', () => {
  fromHost?.({ data: { event: 'window:resumed', payload: { refreshClips: true } } });
});
window.addEventListener('fixture:nav', event => {
  fromHost?.({ data: { event: 'nav:openTab', payload: { tab: (event as CustomEvent<string>).detail } } });
});
window.addEventListener('fixture:referenceCompleted', event => {
  fromHost?.({ data: { event: 'tft-content:changed', payload: (event as CustomEvent<unknown>).detail } });
});
window.addEventListener('fixture:tftPluginRemoved', () => {
  installed = uiAvailable = false;
  fromHost?.({ data: { event: 'tft-augments:statusChanged', payload: { installed, uiAvailable } } });
  fromHost?.({ data: { event: 'tft-augments:update-statusChanged', payload: { state: 'restartTftRequired' } } });
});
const bootstrap = {
  appVersion: hostVersion, previousInstalledVersion: params.get('previousHost') ?? undefined, mediaServerBaseUrl: location.origin, usedStorageBytes: 0,
  monitors: [], playbackDevices: [], recordingDevices: [], darktideDiagnostics: [], darktideLogsDir: '',
  status: {
    state: 'Idle', activeGameId: '', activeGameName: '', recordingMode: 'ReplayBufferAndHighlights',
    activeEncoder: 'h264_nvenc', availableEncoders: ['h264_nvenc'], bufferDurationSeconds: 0, matchElapsedSeconds: 0,
    ffmpegReady: true, ffmpegPath: 'tools/ffmpeg/ffmpeg.exe', isManualRecording: false,
  },
  settings: {
    language, fps: 60, resolution: 'P1080', disclaimerAccepted: true, maxStorageGb: 30, trashRetentionDays: 7,
    replayBufferSeconds: 30, replayPostSeconds: 5, uiZoomPercent: 100, gameProfiles: [],
    tftAugmentReviewEnabled: params.has('enabledTft'), hotkeys: { saveReplay: 'F8', toggleRecording: 'Ctrl+F4' },
  },
};
window.chrome ??= {};
window.chrome.webview = {
  addEventListener(_name, listener) { fromHost = listener; },
  postMessage(payload) {
    const { id, method, params: args } = payload as { id: string; method: string; params?: { url: string; begin: boolean; shortcut: string } };
    const requests = JSON.parse(document.documentElement.dataset.requests ?? '[]') as string[];
    document.documentElement.dataset.requests = JSON.stringify([...requests, method]);
    let result: unknown = null;
    switch (method) {
      case 'app:getBootstrap': result = bootstrap; break;
      case 'clips:list': result = { clips: [], usedStorageBytes: 0 }; break;
      case 'update:getChangelog': result = []; break;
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
      case 'tft-augments:update-status':
        result = updatePayload();
        break;
      case 'tft-content:update-status':
        result = installed && uiAvailable ? reference : null;
        if (params.has('referenceRace') && requests.every(key => key !== method)) {
          const delayed = result;
          window.setTimeout(() => fromHost?.({ data: { id, result: delayed } }), 800);
          return;
        }
        break;
      case 'tft-augments:restart-app':
        result = params.get('restartResult') ?? 'accepted';
        break;
      case 'tft-augments:check-update':
      case 'tft-augments:apply-update': {
        const applying = method === 'tft-augments:apply-update';
        const bounce = applying && params.has('applyRechecks');
        updateState = applying && !bounce ? 'installing' : 'checking';
        pushUpdate();
        if (bounce) {
          window.setTimeout(() => { updateState = 'available'; pushUpdate(); }, 25);
          window.setTimeout(() => { updateState = 'installing'; pushUpdate(); }, 50);
        }
        if (params.has('reference') && installed && uiAvailable) {
          reference = { ...reference, state: 'checking' };
          pushReference();
          window.setTimeout(() => {
            if (!installed || !uiAvailable) return;
            reference = applying && params.has('deferData')
              ? { ...reference, state: 'deferred' }
              : { state: 'updated', revisions: [revision(applying ? 3 : 2)], hasFallbackScopes: false };
            pushReference();
          }, params.has('fastCheck') ? 50 : 750);
        }
        window.setTimeout(() => {
          updateState = applying ? 'restartRequired' : (params.get('check') ?? 'upToDate') as TftReviewToolUpdateState;
          if (updateState === 'hostCompatible' && !uiAvailable) {
            uiAvailable = true;
            fromHost?.({ data: { event: 'tft-augments:statusChanged', payload: { installed, uiAvailable } } });
          }
          pushUpdate();
          fromHost?.({ data: { id, result: updatePayload() } });
        }, params.has('fastCheck') ? 35 : 400);
        return;
      }
      case 'tft-augments:desktopPlannerStatus':
        result = { label: 'Desktop planner (fixture)', hint: 'Fixture', shortcutConflict: false };
        break;
      case 'tft-augments:desktopPlannerShortcutCapture':
        result = uiAvailable;
        document.documentElement.dataset.plannerCapture = String(args?.begin === true);
        break;
      case 'tft-augments:validateDesktopPlannerShortcut':
        if (args?.shortcut === 'F8' || args?.shortcut === 'Ctrl+D') result = { outcome: 'conflict' };
        else if (args?.shortcut === 'F6') result = { outcome: 'unavailable' };
        else if (args?.shortcut === 'Q') result = { outcome: 'invalid' };
        else result = { outcome: 'accepted', shortcut: args?.shortcut };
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
  const tftUpdates = useTftReviewToolUpdates(status);
  const [settings, setSettings] = useState(() => ({ tftAugmentReviewEnabled: true, tftCompSource: 'both', resolution: 'P1080', fps: 60,
    tftDesktopPlannerShortcut: sessionStorage.getItem('fixture-planner-shortcut') ?? 'F10',
    tftPlannerPosition: sessionStorage.getItem('fixture-planner-position') ?? undefined,
    tftCompTitleLanguage: sessionStorage.getItem('fixture-title-language') ?? undefined,
    uiZoomPercent: 100, startWithWindows: params.get('startup') !== 'off', startMinimizedToTray: false }) as AppSettings);
  const save = async (next: AppSettings | ((current: AppSettings) => AppSettings)) => {
    const updated = typeof next === 'function' ? next(settings) : next;
    setSettings(updated);
    sessionStorage.setItem('fixture-planner-shortcut', updated.tftDesktopPlannerShortcut ?? 'F10');
    sessionStorage.setItem('fixture-planner-position', updated.tftPlannerPosition ?? 'underOsd');
    sessionStorage.setItem('fixture-title-language', updated.tftCompTitleLanguage ?? 'auto');
  };
  const [section, setSection] = useState<'general' | 'about' | 'tft'>(params.get('section') === 'general' ? 'general' : params.get('section') === 'about' ? 'about' : 'tft');
  const fixtureStatus = { availableEncoders: [] } as unknown as RecorderStatusSnapshot;
  return <I18nProvider language={language}><div className="dpm-ambient-bg h-screen flex">
    {params.has('sidebar') && <Sidebar appVersion={hostVersion} isLocalTestBuild={false} updateInfo={null}
      activeTab={('settings-' + section) as NavTab} collapsed={params.has('collapsed')} status={fixtureStatus}
      onSelectTab={tab => { if (tab === 'settings-tft') setSection('tft'); }}
      settings={settings} usedStorageBytes={0} />}
    <div className="min-w-0 flex-1">
    <SettingsPage section={section} tftPluginStatus={status} tftUpdates={tftUpdates}
      onRefreshTftPluginStatus={refresh} onOpenDisclaimer={noop} appVersion={hostVersion}
      settings={settings}
      status={{} as RecorderStatusSnapshot} monitors={[]} playbackDevices={[]} recordingDevices={[]} usedStorageBytes={0}
      ffmpegDownloading={null} updateInfo={null} checkingUpdates={false} updateDownloading={null}
      pendingUpdateVersion={null} changelog={[]} loadingChangelog={false} onSaveSettings={save}
      onResetSettingsSection={asyncNoop} onNotify={noop} onReprobeEncoders={asyncNoop} onCheckFfmpeg={asyncNoop}
      onCheckUpdates={asyncNoop} onInstallUpdate={asyncNoop} onApplyPendingRestart={asyncNoop} onRefreshChangelog={asyncNoop} />
    </div>
  </div></I18nProvider>;
}

createRoot(document.getElementById('root')!).render(<>{params.has('mainApp') ? <App /> : <Fixture />}<OwlHoverTips /></>);
