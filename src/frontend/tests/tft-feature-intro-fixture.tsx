import { useEffect, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { OptionalFeatureIntroModal } from '../src/components/OptionalFeatureIntroModal';
import { I18nProvider } from '../src/i18n';
import type { RecorderStatusSnapshot, TftPluginStatus } from '../src/types/models';
import { useTftFeatureIntro } from '../src/utils/useTftFeatureIntro';
import '../src/styles/theme.css';

const params = new URLSearchParams(window.location.search);
const fresh = params.get('fresh') === 'true';
const startedWithTft = params.get('enabled') !== 'false';
const pluginStatus: TftPluginStatus = params.get('plugin') === 'missing' ? 'missing' : 'ready';

let host: ((event: { data: unknown }) => void) | undefined;
window.chrome ??= {};
window.chrome.webview = {
  addEventListener(_name, callback) { host = callback; },
  postMessage(payload) {
    const { id, method } = payload as { id: string; method: string };
    if (method !== 'tft-augments:featureIntro') return;
    document.documentElement.dataset.introRequests = String(Number(document.documentElement.dataset.introRequests ?? 0) + 1);
    const result = JSON.stringify({ id: 'tft', locales: {
      'zh-TW': { title: 'TFT 輔助的新功能（測試）', items: [{ title: '覆盤空間更大', body: '兩個陣容來源可並排查看。' }] }
    } });
    queueMicrotask(() => host?.({ data: { id, result } }));
  },
};

function IntroFixture() {
  const [active, setActive] = useState(params.get('playing') === 'true');
  const recorder = {
    state: active ? 'RecordingMatch' : 'Idle',
    activeGameId: active ? 'tft' : '',
    activeGameName: active ? '聯盟戰棋' : '',
    isManualRecording: false,
    isSavingReplay: false,
  } as RecorderStatusSnapshot;
  const { observeBoot, localized, displayVersion, dismiss } = useTftFeatureIntro({
    recorder, pluginStatus, enabled: startedWithTft, unobstructed: true, language: 'zh-TW',
  });
  useEffect(() => { observeBoot('2.9.23', fresh ? undefined : '2.9.22', startedWithTft); }, [observeBoot]);
  return <I18nProvider language="zh-TW">
    <div className="dpm-ambient-bg h-screen p-6 text-[#E8E8E8]">
      <button type="button" onClick={() => setActive(value => !value)}
        className="rounded border border-white/15 px-3 py-2">{active ? '結束測試錄影' : '開始測試錄影'}</button>
      {localized && <OptionalFeatureIntroModal copy={localized} version={displayVersion} onDismiss={dismiss} />}
    </div>
  </I18nProvider>;
}

createRoot(document.getElementById('root')!).render(<IntroFixture />);
