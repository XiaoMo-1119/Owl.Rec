import { useState } from 'react';
import { createRoot } from 'react-dom/client';
import { I18nProvider } from '../src/i18n';
import { LibraryPage } from '../src/pages/LibraryPage';
import type { AppLanguage, ClipRecord, RecorderStatusSnapshot, TftFinalTrait } from '../src/types/models';
import '../src/styles/theme.css';

const params = new URLSearchParams(window.location.search);
const enabled = params.get('plugin') === 'ready' && params.get('enabled') !== 'false';
const relativeAge = params.get('age');
const createdAtUtc = relativeAge === '33m' || relativeAge === '11h'
  ? new Date(Date.now() - (relativeAge === '33m' ? 33.5 : 11.5 * 60) * 60_000).toISOString()
  : '2026-12-01T00:00:00Z';
const base: ClipRecord = {
  id: 'tft-one', gameId: 'tft', gameName: '聯盟戰棋', title: '戰棋精華（測試資料）',
  filePath: 'fixture.webm', thumbnailPath: '', createdAtUtc,
  durationSeconds: 72.5, fileSizeBytes: 63800000, clipType: 'AutoHighlight', isFavorite: false,
  events: [{
    id: 'one', eventType: 'Objective', label: 'Stage 4-1', timestampUtc: '2026-12-01T00:00:10Z', offsetSeconds: 10,
  }],
  metadata: { result: 'Win', tftFinalBoard: { setNumber: params.get('art') === 'wrongset' ? 18 : 19, units: [
    { championId: 'DA_Nunu19', stars: 2, itemIds: ['DA_WarmogsArmor'] },
    { championId: 'DA_Jinx19', stars: 3, itemIds: [] },
    { championId: 'DA_Ekko19', stars: 2, itemIds: ['DA_InfinityEdge', 'DA_Bloodthirster', 'DA_HandOfJustice'] },
    { championId: 'DA_Ziggs19', stars: 1, itemIds: null },
    { championId: 'DA_Rell19', stars: 2, itemIds: [] },
  ] } },
};
if (params.has('spacing')) base.title = '心鋼之聲 · 決勝回合雙升星精華 · 第 3 名';
// Match a late-game board without using the user's library, account, or media.
if (params.has('lanes')) base.metadata!.tftFinalBoard!.units.push(
  { championId: 'DA_Alune19', stars: 2, itemIds: [] },
  { championId: 'DA_19_Ahri', stars: 2, itemIds: [] },
  { championId: 'DA_Viego19', stars: 2, itemIds: [] },
  { championId: 'DA_Garen19', stars: 1, itemIds: [] },
);
const clips: ClipRecord[] = [
  base,
  { ...base, id: 'tft-empty', title: '尚無覆盤的戰棋影片', metadata: { result: 'Defeat' } },
  { ...base, id: 'tft-trait-only', title: '只有羈絆的戰棋影片', metadata: { result: 'Win' } },
  ...(params.has('rhythm') || params.has('lanes') ? [{ ...base, id: 'tft-unit-only', title: '只有棋子的戰棋影片' }] : []),
  { ...base, id: 'lol-one', gameId: 'lol', gameName: '英雄聯盟', title: '一般遊戲的事件列', metadata: { result: 'Win' }, events: [
    { id: 'lol-event', eventType: 'Kill', label: 'Kill', timestampUtc: '2026-12-01T00:00:10Z', offsetSeconds: 10 },
  ] },
];
if (params.has('modeTime')) {
  clips.push(
    { ...base, id: 'darktide-mode', gameId: 'darktide', gameName: 'Warhammer 40,000: Darktide', clipType: 'FullMatch', metadata: {} },
    { ...base, id: 'valo-mode', gameId: 'valorant', gameName: 'VALORANT', clipType: 'ManualReplay', metadata: {} },
    { ...base, id: 'ow2-mode', gameId: 'overwatch2', gameName: 'Overwatch 2', clipType: 'TrimmedExport', metadata: {} },
  );
}
const traits: TftFinalTrait[] = [
  { apiName: 'disco', name: '迪斯可', count: 1, offsetSeconds: 58, activeStyle: 3, source: 'left_bar', iconFile: 'DA_Disco19.png' },
  { apiName: 'pop', name: '海灘流行樂', count: 6, offsetSeconds: 58, activeStyle: 2, source: 'left_bar' },
  { apiName: 'front', name: '前線支援', count: 3, offsetSeconds: 58, activeStyle: 1, source: 'left_bar' },
  { apiName: 'prismatic', name: '耀光之隊', count: 8, offsetSeconds: 58, activeStyle: 4, source: 'left_bar' },
  { apiName: 'jazz', name: '爵士樂', count: 2, offsetSeconds: 58, activeStyle: 1, source: 'left_bar', iconFile: 'DA_Jazz19.png' },
  { apiName: 'juggernaut', name: '重裝戰士', count: 2, offsetSeconds: 58, activeStyle: 1, source: 'left_bar' },
  { apiName: 'swiftstriker', name: '迅捷先鋒', count: 3, offsetSeconds: 58, activeStyle: 2, source: 'left_bar' },
  { apiName: 'rnb', name: 'R&B', count: 1, offsetSeconds: 58, activeStyle: 1, source: 'left_bar' },
];
const officialFixtureTraits: TftFinalTrait[] = [
  { apiName: 'DA_IonicSpark19', name: 'Ionic Spark', count: 7, activeStyle: 3, offsetSeconds: 12,
    source: 'left_bar', description: 'LEGACY CHOKO COPY', descriptionLocale: 'en', breakpoints: [99] },
  { apiName: 'DA_Malzahar19_UniqueTrait', name: '作曲', count: 1, activeStyle: 3, offsetSeconds: 13, source: 'left_bar' },
  { apiName: 'TFT18_IonicSpark', name: 'Unknown set trait', count: 2, activeStyle: 1, offsetSeconds: 14,
    source: 'left_bar', description: 'LEGACY CHOKO COPY', breakpoints: [99] },
];
if (params.get('details') === 'official') traits.splice(0, traits.length, ...officialFixtureTraits);
if (params.has('lanes')) {
  const samples: [string, string, number, number][] = [
    ['DA_Heartsteel19', '心鋼之聲', 3, 2], ['DA_Choreographer19', '編舞者', 3, 2],
    ['DA_KDA19', 'K/DA', 4, 1], ['DA_Jazz19', '爵士樂', 2, 1],
    ['DA_Illbeats19', '不世之才', 2, 1], ['DA_Swiftstriker19', '迅捷打擊者', 2, 1],
    ['DA_Malzahar19_UniqueTrait', '作曲', 1, 3], ['DA_Garen19_UniqueTrait', '合成波', 1, 3],
  ];
  traits.splice(0, traits.length, ...samples.map(([apiName, name, count, activeStyle]) =>
    ({ apiName, name, count, activeStyle, offsetSeconds: 58, source: 'left_bar', iconFile: apiName + '.png' })));
}
if (params.get('details') === 'tier-effects') {
  traits[0] = { apiName: 'DA_Frontman19', name: '主唱', count: 2, activeStyle: 1, offsetSeconds: 58,
    source: params.get('evidence') === 'deduced' ? 'deduced' : 'left_bar', iconFile: 'DA_Frontman19.png' };
}
if (params.get('traits') === 'unique') {
  traits.unshift(
    { apiName: 'DA_Malzahar19_UniqueTrait', name: '作曲', count: 1, activeStyle: 3, offsetSeconds: 58, source: 'left_bar' },
    { apiName: 'DA_Garen19_UniqueTrait', name: '合成波', count: 1, activeStyle: 3, offsetSeconds: 58, source: 'left_bar' },
  );
}
let fromHost: ((event: { data: unknown }) => void) | undefined;
window.chrome ??= {};
window.chrome.webview = {
  addEventListener(_name, listener) { fromHost = listener; },
  postMessage(payload) {
    const { id, method, params: args } = payload as { id: string; method: string; params?: unknown };
    if (method === 'tft-augments:libraryTraitDetails') {
      const keys = JSON.parse(document.documentElement.dataset.traitDetailsRequests ?? '[]') as string[];
      const clipId = (args as { clipId?: string } | undefined)?.clipId;
      document.documentElement.dataset.traitDetailsRequests = JSON.stringify([...keys, clipId]);
      const result = params.get('details') === 'ready' && clipId === 'tft-one'
        ? [{ ...traits[0], description: 'Verified fixture trait description.', descriptionLocale: 'zh-TW',
            descriptionSource: 'Fixture catalog', descriptionVersion: 'set 19 test', breakpoints: [1] }]
        : [];
      window.setTimeout(() => fromHost?.({ data: { id, result } }), 100);
      return;
    }
    if (method !== 'tft-augments:libraryTraits') return;
    document.documentElement.dataset.tftRequests = String(Number(document.documentElement.dataset.tftRequests ?? 0) + 1);
    document.documentElement.dataset.tftRequestArgs = JSON.stringify(args);
    queueMicrotask(() => fromHost?.({ data: { id, result: { traitsByClip: { 'tft-one': traits, 'tft-trait-only': params.has('lanes') ? traits.slice(0, 6) : [traits[0]] } } } }));
  },
};

const nothing = () => {};
const noopAsync = async () => {};
function Fixture() {
  const [game, setGame] = useState('all');
  const [search, setSearch] = useState('');
  const filtered = clips.filter(clip => (game === 'all' || clip.gameId === game) &&
    (!search.trim() || (clip.title ?? '').toLowerCase().includes(search.trim().toLowerCase())));
  return <div className="dpm-ambient-bg h-screen">
    <LibraryPage clips={filtered} allKnownClips={clips} tftSummariesEnabled={enabled} trashedClipsCount={0}
      trashRetentionDays={7} gameProfiles={[]} status={{ state: 'Idle', ffmpegReady: true } as RecorderStatusSnapshot}
      mediaServerBaseUrl={window.location.origin} selectedGame={game} selectedType="ALL" searchQuery={search} ffmpegDownloading={null}
      onSelectGame={setGame} onSelectType={nothing} onSearchChange={setSearch}
      onOpenClip={clip => { document.documentElement.dataset.rowOpened = clip.id; }}
      onToggleFavorite={noopAsync} onSetFavoriteBatch={noopAsync} onCopyFile={noopAsync}
      onDeleteClip={nothing} onDeleteClipsBatch={noopAsync} onRestoreClip={nothing}
      onRestoreClipsBatch={noopAsync} onPermanentDeleteClip={nothing} onPermanentDeleteClipsBatch={noopAsync}
      onEmptyTrash={noopAsync} onCheckFfmpeg={nothing} />
  </div>;
}
createRoot(document.getElementById('root')!).render(
<I18nProvider language={(params.get('language') ?? 'zh-TW') as AppLanguage}>
  <Fixture />
</I18nProvider>);
