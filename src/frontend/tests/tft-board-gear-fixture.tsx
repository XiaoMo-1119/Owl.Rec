import { createRoot } from 'react-dom/client';
import { I18nProvider } from '../src/i18n';
import { TftBoardGrid } from '../src/components/TftBoardVisuals';
import { TftLibrarySummary } from '../src/components/TftLibrarySummary';
import type { TftBoardUnit } from '../src/types/models';
import '../src/styles/theme.css';

const champions = ['DA_Malzahar19', 'DA_Viego19', 'DA_Leona19', 'DA_19_Ahri', 'DA_KSante19', 'DA_Garen19',
  'DA_Yasuo19', 'DA_Alune19'];
const items = ['DA_Artifact_VoidGauntlet', 'DA_BlueBuff', 'DA_Component_GiantsBelt', 'DA_EdgeOfNight', 'DA_GargoyleStoneplate',
  'DA_HextechGunblade', 'DA_JeweledGauntlet', 'DA_Morellonomicon', 'DA_SteraksGage', 'DA_VoidStaff'];
// Public assets assigned synthetically. There are no player, match, or recording identifiers.
const params = new URLSearchParams(window.location.search);
const slowCase = params.get('scenario') === 'slow';
const slowItems = ['DA_ArchangelsStaff', 'DA_SpearOfShojin', 'DA_SteadfastHeart', 'DA_Crownguard',
  'DA_GargoyleStoneplate_Radiant', 'DA_ThiefsGloves', 'DA_Quicksilver', 'DA_ProtectorsVow', 'DA_SpiritVisage'];
const equipped = slowCase ? [...items.slice(5), ...slowItems] : items;
const slots = slowCase ? 3 : 2;
const archiveItems = [
  { championId: 'DA_Mel19', stars: 1, itemIds: ['DA_RabadonsDeathcap', 'DA_IllBeats19_Emblem', 'DA_HextechGunblade'] },
  { championId: 'DA_Yuumi19', stars: 2, itemIds: ['DA_SpearOfShojin', 'DA_RabadonsDeathcap', 'DA_Morellonomicon'] },
  { championId: 'DA_Leona19', stars: 2, itemIds: ['DA_GargoyleStoneplate_Radiant'] },
];
const units: TftBoardUnit[] = params.get('scenario') === 'offline-equipment' ? archiveItems : champions.map((championId, i) => ({ championId, stars: i % 3 + 1, itemIds: equipped.slice(i * slots, i * slots + slots) }));
const library = params.get('view') === 'library';
const setNumber = params.get('set') === 'archive' ? 18 : params.get('set') === 'missing' ? undefined : 19;
let fromHost: ((event: { data: unknown }) => void) | undefined;
window.chrome ??= {};
window.chrome.webview = {
  addEventListener(_type, listener) { fromHost = listener; },
  postMessage(payload) {
    const { id, method, params: args } = payload as { id: string; method: string; params?: unknown };
    const logs = JSON.parse(document.documentElement.dataset.requests ?? '[]');
    document.documentElement.dataset.requests = JSON.stringify([...logs, { method, args }]);
    queueMicrotask(() => fromHost?.({ data: { id, result: true } }));
  },
};
window.addEventListener('fixture:artReady', event => {
  const payload = (event as CustomEvent).detail;
  fromHost?.({ data: { event: 'tft-augments:itemArtUpdated', payload } });
});
const common = { units, setNumber, mediaServerBaseUrl: window.location.origin };
createRoot(document.getElementById('root')!).render(<I18nProvider language="zh-TW">
  <main className="dpm-ambient-bg min-h-screen p-5">
    {library ? <TftLibrarySummary {...common} traits={[]} boardClipId="synthetic-recording" />
      : <TftBoardGrid {...common} openedClipId="synthetic-recording" />}
  </main>
</I18nProvider>);
