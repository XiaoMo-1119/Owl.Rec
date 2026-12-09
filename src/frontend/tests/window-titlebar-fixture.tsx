import { createRoot } from 'react-dom/client';
import { TitleBar } from '../src/components/TitleBar';
import { I18nProvider } from '../src/i18n';
import type { AppSettings, RecorderStatusSnapshot } from '../src/types/models';
import '../src/styles/theme.css';

const root = document.documentElement;
const record = (method: string) => { root.dataset.requests = JSON.stringify([...JSON.parse(root.dataset.requests ?? '[]'), method]); };
let fromHost: ((event: { data: unknown }) => void) | undefined;
window.chrome ??= {};
window.chrome.webview = {
  addEventListener(_type, listener) { fromHost = listener; },
  postMessage(payload) {
    const { id, method } = payload as { id: string; method: string };
    record(method);
    if (method === 'window:maximize') root.dataset.state = root.dataset.state === 'maximized' ? 'normal' : 'maximized';
    if (method === 'window:center') root.dataset.state = 'normal';
    queueMicrotask(() => fromHost?.({ data: { id, result: { ok: true } } }));
  },
};
root.dataset.state = 'normal';

const baseSettings = { resolution: 'P1080', fps: 60, replayBufferSeconds: 60, replayPostSeconds: 8,
  hotkeys: { saveReplay: 'F7', toggleRecording: 'F8' } } as AppSettings;
const status = { state: 'Idle', ffmpegReady: true } as RecorderStatusSnapshot;
createRoot(document.getElementById('root')!).render(<I18nProvider language="zh-TW">
  <div className="dpm-ambient-bg h-screen">
    <TitleBar settings={baseSettings} status={status}
      onStartStandby={() => record('standby')} onStartScreenRec={() => record('record')}
      onTriggerReplayOrBookmark={() => record('replay')} onStopRecorder={() => record('stop')}
      onRequestClose={() => record('close')} onOpenRecordingSettings={() => record('recording-settings')} />
  </div>
</I18nProvider>);
