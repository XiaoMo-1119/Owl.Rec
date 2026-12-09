import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { I18nProvider } from '../src/i18n';
import { EditorPage } from '../src/pages/EditorPage';
import type { EditorProject, RecorderStatusSnapshot } from '../src/types/models';
import '../src/styles/theme.css';

const project: EditorProject = {
  id: 'fixture-montage',
  name: 'Fixture Montage',
  createdAtUtc: '2026-12-01T01:00:00Z',
  updatedAtUtc: '2026-12-01T01:10:00Z',
  segments: [{
    id: 'fixture-scene',
    clipId: 'fixture-editor-video',
    clipTitle: 'Synthetic gameplay',
    gameId: 'tft',
    gameName: 'Teamfight Tactics',
    filePath: 'fixture.webm',
    thumbnailPath: '',
    sourceDurationSeconds: 90,
    trimStartSeconds: 0,
    trimEndSeconds: 86,
    volume: 1,
  }],
};
let receive: ((event: { data: unknown }) => void) | undefined;
window.chrome ??= {};
window.chrome.webview = {
  addEventListener: (_type, listener) => { receive = listener; },
  postMessage: (message: unknown) => {
    const { id, method, params } = message as { id: string; method: string; params?: unknown };
    if (method === 'editor:exportMontage') document.documentElement.dataset.montageRequest = JSON.stringify(params);
    queueMicrotask(() => receive?.({ data: { id, result: method === 'editor:listProjects' ? [project] : params } }));
  },
};

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <I18nProvider language="en">
      <main className="h-screen dpm-ambient-bg">
        <EditorPage allClips={[]} gameProfiles={[]} status={{ state: 'Idle', ffmpegReady: true } as RecorderStatusSnapshot}
          mediaServerBaseUrl={location.origin} exportProgress={null} onClipExported={() => {}} onNotify={() => {}} />
      </main>
    </I18nProvider>
  </StrictMode>,
);
