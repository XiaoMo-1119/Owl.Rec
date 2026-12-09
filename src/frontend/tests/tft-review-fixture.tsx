import { createRoot } from 'react-dom/client';
import { I18nProvider } from '../src/i18n';
import { ClipDetailPage } from '../src/pages/ClipDetailPage';
import type { ClipRecord, TftAugmentReview } from '../src/types/models';
import { useSelectionExports } from '../src/utils/useSelectionExports';
import '../src/styles/theme.css';

const params = new URLSearchParams(window.location.search);
const ready = params.get('plugin') === 'ready';
const gameId = params.get('game') ?? 'tft';
const clip: ClipRecord = {
  id: 'tft-review-fixture.webm', gameId, gameName: gameId === 'tft' ? '聯盟戰棋' : 'Generic Recorder',
  title: '陣容比較 · 測試影片', filePath: 'fixture.webm', thumbnailPath: '',
  createdAtUtc: '2026-12-01T00:00:00Z', durationSeconds: 327,
  fileSizeBytes: 1048576, clipType: 'FullMatch', isFavorite: false, fileMissing: params.get('fileMissing') === 'true',
  events: gameId === 'tft' ? [
    { id: 'stage-two', eventType: 'Objective', label: 'Stage 2-1', offsetSeconds: 2, gameTimeSeconds: 62, timestampUtc: '2026-12-01T00:01:02Z' },
    { id: 'stage-three', eventType: 'Objective', label: 'Stage 3-2', offsetSeconds: 10, gameTimeSeconds: 150, timestampUtc: '2026-12-01T00:02:30Z' },
  ] : [],
  metadata: gameId === 'tft' ? { matchDurationSeconds: 210,
    tftFinalBoard: params.get('board') === 'empty' ? undefined : { setNumber: params.get('art') === 'wrongset' ? 18 : 19, units: [
      { championId: 'DA_19_Ahri', stars: 2, itemIds: ['DA_JeweledGauntlet', 'DA_SpearOfShojin'] },
      { championId: 'DA_Bard19', stars: 1, itemIds: [] },
      { championId: 'DA_Galio19', stars: 3, itemIds: null },
    ] }, chapters: [
    { id: 'opening', label: 'Stage 2-1', startSeconds: 0, endSeconds: 5, gameStartSeconds: 60, gameEndSeconds: 65 },
    { id: 'midgame', label: 'Stage 3-2', startSeconds: 5, endSeconds: 17, gameStartSeconds: 145, gameEndSeconds: 157 },
  ] } : undefined,
};
const augment = { name: '測試增幅：前線支援', offsetSeconds: 12, category: 'combat' };
const review: TftAugmentReview = {
  state: 'Ready',
  rounds: [{ stage: '2-1', offsetSeconds: 10, selected: augment, slots: [{ slot: 1, initial: augment, replacements: [] }] }],
  finalTraits: [
    { apiName: 'fixture-disco', name: '迪斯可', activeStyle: 3, count: 1, offsetSeconds: 15, source: 'left_bar', description: '這是羈絆效果說明的介面測試資料。', breakpoints: [1] },
    { apiName: 'fixture-pop', name: '海灘流行樂', activeStyle: 2, count: 5, offsetSeconds: 15, source: 'left_bar', nextBreakpoint: 7 },
  ],
  compProviderReviews: [
    { provider: 'chokomkp', status: 'live', match: { name: '迪斯可主唱 × 推進型雙前排（介面測試資料）', tier: 'A', confidence: 0.87, source: 'chokomkp', url: 'https://www.chokomkp.com/' } },
    { provider: 'tftacademy', status: 'cached', match: { name: '海灘流行樂・彈性雙核心轉型路線（介面測試資料）', tier: 'S', confidence: 0.91, source: 'tftacademy', url: 'https://tftacademy.com/' } },
  ],
};
let webViewListener: ((event: { data: unknown }) => void) | undefined;
window.chrome ??= {};
window.chrome.webview = {
  addEventListener(_name, listener) { webViewListener = listener; },
  postMessage(payload) {
    const { id, method } = payload as { id: string; method: string };
    if (method === 'tft-augments:review') {
      document.documentElement.dataset.reviewLoads = String(Number(document.documentElement.dataset.reviewLoads ?? 0) + 1);
    }
    const result = method === 'tft-augments:review' && params.get('review') !== 'missing' ? review : method === 'clips:get' ? clip : null;
    queueMicrotask(() => webViewListener?.({ data: { id, result } }));
  },
};

function Fixture() {
  const selectionExports = useSelectionExports();
  const nothing = () => {};
  const noopAsync = async () => {};
  return <I18nProvider language="zh-TW">
    <div className="dpm-ambient-bg h-screen">
      <ClipDetailPage clip={clip} tftFeaturesAvailable={ready}
        selectionExports={selectionExports} recentExports={[]} mediaServerBaseUrl={window.location.origin + '/tests'}
        onBack={nothing} onOpenClip={nothing} onClipUpdated={nothing}
        onDeleteClip={noopAsync} onDeleteClipsBatch={noopAsync} onSetFavoriteBatch={noopAsync} onNotify={nothing} />
    </div>
  </I18nProvider>;
}
createRoot(document.getElementById('root')!).render(<Fixture />);
