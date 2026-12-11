import { lazy, Suspense, useEffect, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { I18nProvider } from '../src/i18n';
import { Sidebar } from '../src/components/Sidebar';
import { LibraryPage } from '../src/pages/LibraryPage';
import type { AppLanguage, AppSettings, ClipRecord, RecorderStatusSnapshot, TftFinalTrait, TimelineEvent } from '../src/types/models';
import '../src/styles/theme.css';

const params = new URLSearchParams(window.location.search);
const ReferenceReview = lazy(() => import('../src/components/TftAugmentTools').then(m => ({ default: m.TftAugmentReviewStandaloneView })));
const enabled = params.get('plugin') === 'ready' && params.get('enabled') !== 'false';
const presentation = params.get('example') === 'withoutHelper';
const uniformExample = params.get('example') === 'uniformCards';
const trashExample = uniformExample && params.has('trash');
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
if (params.has('content') && params.get('content') !== 'unknown') base.metadata!.tftFinalBoard!.gamePatch = '16.24';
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
if (params.has('leagueProof')) {
  const leagueClip = clips.find(c => c.id === 'lol-one')!;
  const labels = ['雙殺', '雙殺', '三殺', '四殺', '四殺', '五殺 PENTA', '6 連殺'];
  leagueClip.events.push(...labels.map((label, i) => ({
    id: 'multi-' + i, label, eventType: 'Multikill' as const, offsetSeconds: 2 + i, timestampUtc: createdAtUtc,
  })));
}
if (params.has('valorantPortraitProof')) {
  const val = { ...base, gameId: 'riot_valorant', gameName: 'VALORANT', events: [] };
  clips.push(
    { ...val, id: 'val-confirmed', title: 'Confirmed VALORANT fixture', metadata: { characterName: 'Jett' } },
    { ...val, id: 'val-unknown', title: 'Unconfirmed VALORANT fixture', metadata: {} },
  );
}
if (params.get('content') === 'split') {
  const match = { gameSessionId: 'synthetic-split', matchStartedAtUtc: createdAtUtc };
  clips.push({ ...base, id: 'tft-content-board', clipType: 'FullMatch', metadata: { ...base.metadata, ...match } });
  base.metadata = { ...base.metadata, ...match, tftFinalBoard: null };
}
if (params.has('placement')) {
  const end = (clipId: string, label: string) => ({ id: `${clipId}:${label}`, clipId, eventType: 'MissionEnd' as const,
    label, timestampUtc: createdAtUtc, offsetSeconds: 40 });
  base.title = '自訂標題 · 第 8 名';
  base.events = [...base.events, end(base.id, '第 3 名 · 前四勝出')];
  clips[1].title = '未記名次的自訂標題 · 第 1 名';
  clips[1].events = [end(clips[1].id, '對局結束')];
  clips[2].events = [{ ...end(clips[2].id, '第 2 名 · 前四勝出'), eventType: 'Objective' }];
  clips.find(c => c.id === 'lol-one')!.metadata = { result: 'Win', kills: 8, deaths: 2, assists: 11 };
  const sameMatch = { result: 'Lose', gameSessionId: 'fixture-match', matchStartedAtUtc: createdAtUtc };
  clips.push(
    { ...base, id: 'placement-group-a', title: '同場精華片段', metadata: sameMatch, events: [] },
    { ...base, id: 'placement-group-b', title: '同場含結局的片段', clipType:'FullMatch', metadata: sameMatch,
      events: [end('placement-group-b', '第 6 名')] },
    { ...base, id: 'placement-conflict', title: '兩個不同名次的舊片段', metadata:{result:'Win'},
      events: [end('placement-conflict', '第 2 名 · 前四勝出'), end('placement-conflict', '第 7 名')] },
  );
}
if (presentation) {
  const samples: Array<[string,string,string,string,number,number,ClipRecord['metadata'],number?]> = [
    ['tft','tft','聯盟戰棋','週末精華 · 三星逆轉',33,38,{result:'Win'},3],
    ['lol','lol','英雄聯盟','下路雙排 · 巴龍團戰',95,42,{result:'Win',kills:8,deaths:2,assists:11}],
    ['valorant','valorant','VALORANT','霓虹町 · 守方回合',128,29,{result:'Lose',kills:16,deaths:12,assists:5}],
    ['darktide','darktide','Warhammer 40,000: Darktide','黑潮 · 礦場撤離',166,64,{result:'Win',characterName:'Veteran'}],
    ['tft-missing','tft','聯盟戰棋','開局片段 · 未錄到結算',209,16,{}],
  ];
  clips.splice(0, clips.length, ...samples.map(([slug,gameId,gameName,title,age,duration,metadata,rank]) => {
    const id = `example-${slug}`;
    const stamp = new Date(Date.now()-age*60_000).toISOString();
    return { ...base, id, gameId, gameName, title, createdAtUtc: stamp, durationSeconds:duration,
      clipType:slug==='tft'?'AutoHighlight':'ManualReplay', thumbnailPath:'synthetic-thumbnail', metadata,
      events:rank ? [{ id:`${id}:end`, clipId:id, eventType:'MissionEnd', label:`第 ${rank} 名 · 前四勝出`,
        timestampUtc:stamp, offsetSeconds:duration-1 }] : [] } as ClipRecord;
  }));
}
if (uniformExample) {
  const eventsFor = (id: string, entries: [TimelineEvent['eventType'], string][]): TimelineEvent[] =>
    entries.map(([eventType, label], index) => ({ id: `${id}:${index}`, clipId: id, eventType, label,
      timestampUtc: createdAtUtc, offsetSeconds: index + 1 }));
  const make = (id: string, gameId: string, gameName: string, title: string, ageMins: number, fileSizeBytes: number,
    extra: Partial<ClipRecord> = {}): ClipRecord => ({
      ...base, id, gameId, gameName, title, fileSizeBytes,
      createdAtUtc: new Date(Date.now() - ageMins * 60_000).toISOString(),
      thumbnailPath: 'synthetic-thumbnail', events: [],
      ...(trashExample ? { deletedAtUtc: new Date(Date.now() - 30 * 60_000).toISOString() } : {}),
      ...extra,
    });
  clips.splice(0, clips.length,
    make('tft-one', 'tft', '聯盟戰棋', '心鋼之聲 · 決勝回合', 31, 1_438_000_000, {
      events: eventsFor('tft-one', [['MissionEnd', '第 3 名 · 前四勝出']]),
    }),
    make('tft-trait-only', 'tft', '聯盟戰棋', '爵士樂 · 只有羈絆', 47, 840_000_000, {
      metadata: { result: 'Win' }, events: eventsFor('tft-trait-only', [['MissionEnd', '第 4 名 · 前四勝出']]),
    }),
    make('tft-empty', 'tft', '聯盟戰棋', '尚未結算 · 暫無本局資料', 81, 120_668_160, { metadata: {} }),
    make('example-lol', 'lol', '英雄聯盟', '下路雙排：龍魂、巴龍、拆塔，直到最後一波團戰全部留下來', 101, 2_683_000_000, {
      clipType: 'FullMatch', metadata: { result: 'Win', kills: 8, deaths: 2, assists: 11 },
      events: eventsFor('example-lol', [['Kill', 'Kill'], ['Kill', 'Kill'], ['Death', 'Death'], ['Assist', 'Assist'],
        ['Objective', 'Baron'], ['Objective', 'Dragon'], ['Objective', 'Turret'], ['Objective', 'Herald'],
        ['Objective', 'Voidgrub'], ['Objective', 'Inhibitor'], ['Multikill', 'Quadra Kill'],
        ['Bookmark', 'Bookmark'], ['Victory', 'Victory'], ['Custom', 'Enemy base']]),
    }),
    make('example-lol-empty', 'lol', '英雄聯盟', '沒有事件的短片', 113, 8_122_180, {
      clipType: 'TrimmedExport', fileMissing: true, metadata: {},
    }),
    make('example-valorant', 'valorant', 'VALORANT', '霓虹町 · 守方回合', 129, 186_637_122, {
      clipType: 'ManualReplay', metadata: { result: 'Lose', kills: 16, deaths: 12, assists: 5 },
      events: eventsFor('example-valorant', [['Kill', 'Kill'], ['Objective', 'Spike planted']]),
    }),
    make('example-darktide', 'darktide', 'Warhammer 40,000: Darktide', '黑潮 · 礦場撤離', 165, 1_794_711_884, {
      clipType: 'ManualReplay', metadata: { result: 'Win', characterName: 'Veteran' },
      events: eventsFor('example-darktide', [['MissionEnd', 'Mission Complete']]),
    }),
  );
}
if (params.has('queueMode')) {
  const normal = clips.find(clip => clip.id === 'tft-trait-only');
  const fakeLoL = clips.find(clip => clip.gameId === 'lol');
  base.metadata!.tftQueueMode = 'ranked';
  if (normal?.metadata) normal.metadata.tftQueueMode = 'normal';
  if (fakeLoL?.metadata) fakeLoL.metadata.tftQueueMode = 'ranked'; // hostile/stale projection; must never show
  if (params.get('language') === 'en') {
    for (const clip of clips.filter(clip => clip.gameId === 'tft')) clip.gameName = 'Teamfight Tactics';
  }
}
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
    source: params.get('evidence') === 'deduced' ? 'deduced' :
      params.get('evidence') === 'final-board' ? 'final_board' : 'left_bar', iconFile: 'DA_Frontman19.png' };
  traits[1] = { apiName: 'DA_Pentakill19', name: '殺五社', count: 3, activeStyle: 1, offsetSeconds: 58,
    source: 'left_bar', iconFile: 'DA_Pentakill19.png' };
}
if (params.get('evidence') === 'kda-board') {
  traits[0] = { apiName: 'DA_KDA19', name: 'K/DA', count: 13, activeStyle: 4, offsetSeconds: 58,
    source: 'final_board', nextBreakpoint: 15 };
}
if (params.get('evidence') === 'pentakill-board') {
  traits[0] = { apiName: 'DA_Pentakill19', name: '殺五社', count: 7, activeStyle: 4, offsetSeconds: 58,
    source: 'final_board' };
}
if (params.get('details') === 'all-effects') {
  const samples: [string, string, number][] = [
    ['DA_KDA19', 'K/DA', 3], ['DA_Garen19_UniqueTrait', '合成波', 1],
    ['DA_Malzahar19_UniqueTrait', '作曲', 1], ['DA_MysticInstrument19', '神祕樂器', 1],
    ['DA_Illbeats19', 'ILLBEATS', 3], ['DA_TrueDamage19', 'True Damage', 5],
    ['DA_Seraphine19_RisingStarTrait', '閃耀新星', 1], ['DA_EDM19', '電子舞曲', 2],
  ];
  traits.splice(0, traits.length, ...samples.map(([apiName, name, count]) =>
    ({ apiName, name, count, activeStyle: 1, offsetSeconds: 58, source: 'left_bar', iconFile: apiName + '.png' })));
}
if (params.get('traits') === 'unique') {
  traits.unshift(
    { apiName: 'DA_Malzahar19_UniqueTrait', name: '作曲', count: 1, activeStyle: 3, offsetSeconds: 58, source: 'left_bar' },
    { apiName: 'DA_Garen19_UniqueTrait', name: '合成波', count: 1, activeStyle: 3, offsetSeconds: 58, source: 'left_bar' },
  );
}
let fromHost: ((event: { data: unknown }) => void) | undefined;
let contentRevision = 1;
let lateBoard: ClipRecord | undefined;
const immediateTraits = params.has('immediateTraits');
window.addEventListener('fixture:boardArrived', () => {
  if (!immediateTraits) return;
  lateBoard = { ...clips.find(clip => clip.id === 'tft-empty')!,
    metadata: { tftFinalBoard: { setNumber: 19, gamePatch: '16.24', units: [
      { championId: 'DA_Nunu19', stars: 2, itemIds: [] }, { championId: 'DA_Rell19', stars: 2, itemIds: [] },
    ] } } };
  fromHost?.({ data: { event: 'clip:updated', payload: lateBoard } });
});
// Synthetic native replies only. This fixture never contacts the real feed or reads an installed Helper.
window.addEventListener('fixture:nextContent', () => {
  contentRevision++;
  fromHost?.({ data: { event: 'tft-content:changed', payload: { setNumber: 19, gamePatch: '16.24' } } });
});
window.addEventListener('fixture:otherContent', () => {
  fromHost?.({ data: { event: 'tft-content:changed', payload: { setNumber: 19, gamePatch: '16.25' } } });
});
window.chrome ??= {};
window.chrome.webview = {
  addEventListener(_name, listener) { fromHost = listener; },
  postMessage(payload) {
    const { id, method, params: args } = payload as { id: string; method: string; params?: unknown };
    if (params.get('preview') === 'contentReview' && method !== 'tft-content:get') {
      const augmented = { name: 'Synthetic selection', description: 'Verified augment r' + contentRevision, offsetSeconds: 12 };
      const calls = JSON.parse(document.documentElement.dataset.reviewMethods ?? '[]');
      document.documentElement.dataset.reviewMethods = JSON.stringify([...calls, method]);
      const result = method === 'clips:get' ? base : method === 'tft-augments:review' ? {
        state: 'Ready', rounds: [{stage:'3-2', offsetSeconds:10, selected:augmented, slots:[{slot:1,initial:augmented,replacements:[]}]}],
      } : null;
      queueMicrotask(() => fromHost?.({ data: { id, result } }));
      return;
    }
    if (method === 'tft-content:get') {
      const requests = JSON.parse(document.documentElement.dataset.contentReads ?? '[]') as unknown[];
      document.documentElement.dataset.contentReads = JSON.stringify([...requests, args]);
      const en = { name: 'Reference Nunu r' + contentRevision, description: 'Synthetic ability' };
      const localized = <T,>(value: T) => ({ en: value, 'zh-TW': value, 'zh-CN': value });
      const pack = {
        schema: 1, channel: 'owlrec-tft-reference-v1', revision: contentRevision, setNumber: 19,
        gamePatch: params.get('content') === 'mismatch' ? '16.23' : '16.24',
        traits: [{ id: 'DA_Heartsteel19', locales: localized({ description: 'Patch-specific fixture',
          breakpoints: [3, 6], effects: { intro: 'Signed fixture tier r' + contentRevision, basis: 'units',
            columns: ['Bonus'], rows: [{ at: 3, values: ['Synthetic value'] }], notes: [] } }) }],
        champions: [{ id: 'DA_Nunu19', locales: localized(en) }],
        augments: [{ id: 'DA_SyntheticAugment', locales: localized({ name: 'Synthetic augment', description: 'Fixture text' }) }],
      };
      queueMicrotask(() => fromHost?.({ data: { id, result: pack } }));
      return;
    }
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
    if (method !== 'tft-augments:libraryTraits') {
      if (immediateTraits && (method.startsWith('tft-augments:') || method === 'clips:get'))
        document.documentElement.dataset.unexpectedAnalysis = method;
      return;
    }
    document.documentElement.dataset.tftRequests = String(Number(document.documentElement.dataset.tftRequests ?? 0) + 1);
    document.documentElement.dataset.tftRequestArgs = JSON.stringify(args);
    const traitsByClip = { 'tft-one': traits, 'tft-trait-only': params.has('lanes') ? traits.slice(0, 6) : [traits[0]],
      ...(lateBoard ? { [lateBoard.id]: [{ apiName: 'DA_LateBoardFixture19', name: 'Late Board Trait', count: 9, activeStyle: 1,
        offsetSeconds: 72, source: 'final_board' }] } : {}) };
    queueMicrotask(() => fromHost?.({ data: { id, result: { traitsByClip } } }));
  },
};

const nothing = () => {};
const noopAsync = async () => {};
const rememberAction = (kind: string, clip: ClipRecord) => { document.documentElement.dataset[kind] = clip.id; };
function Fixture() {
  const [game, setGame] = useState('all');
  const [search, setSearch] = useState('');
  const [knownClips, setKnownClips] = useState(clips);
  useEffect(() => {
    const update = () => queueMicrotask(() => {
      if (lateBoard) setKnownClips(prev => prev.map(clip => clip.id === lateBoard!.id ? lateBoard! : clip));
    });
    window.addEventListener('fixture:boardArrived', update);
    return () => window.removeEventListener('fixture:boardArrived', update);
  }, []);
  const filtered = knownClips.filter(clip => (game === 'all' || clip.gameId === game) &&
    (!search.trim() || (clip.title ?? '').toLowerCase().includes(search.trim().toLowerCase())));
  return <div className="dpm-ambient-bg h-screen flex">
    {(presentation || (uniformExample && !params.has('compact'))) && <Sidebar appVersion="2.10.17" isLocalTestBuild updateInfo={null} activeTab="library"
      collapsed={false} status={{ availableEncoders: [], activeEncoder:'NVENC' } as RecorderStatusSnapshot}
      onSelectTab={nothing} settings={{ maxStorageGb: 100 } as AppSettings} usedStorageBytes={1200000000} />}
    <div className="min-w-0 min-h-0 flex-1">
    <LibraryPage clips={filtered} allKnownClips={knownClips} tftSummariesEnabled={enabled} trashedClipsCount={trashExample ? clips.length : 0}
      trashRetentionDays={7} gameProfiles={[]} status={{ state: 'Idle', ffmpegReady: true } as RecorderStatusSnapshot}
      mediaServerBaseUrl={window.location.origin} selectedGame={game} selectedType={trashExample ? 'TRASH' : 'ALL'} searchQuery={search} ffmpegDownloading={null}
      onSelectGame={setGame} onSelectType={nothing} onSearchChange={setSearch}
      onOpenClip={clip => { document.documentElement.dataset.rowOpened = clip.id; }}
      onToggleFavorite={async clip => rememberAction('favorite', clip)} onSetFavoriteBatch={noopAsync}
      onCopyFile={async clip => rememberAction('copied', clip)}
      onDeleteClip={clip => rememberAction('deleted', clip)} onDeleteClipsBatch={noopAsync}
      onRestoreClip={clip => rememberAction('restored', clip)}
      onRestoreClipsBatch={noopAsync} onPermanentDeleteClip={clip => rememberAction('permanentlyDeleted', clip)}
      onPermanentDeleteClipsBatch={noopAsync}
      onEmptyTrash={noopAsync} onCheckFfmpeg={nothing} />
    </div>
  </div>;
}
createRoot(document.getElementById('root')!).render(
<I18nProvider language={(params.get('language') ?? 'zh-TW') as AppLanguage}>
  {params.get('preview') === 'contentReview' && enabled
    ? <Suspense fallback={null}><ReferenceReview initialClipId={base.id} mediaServerBaseUrl="" /></Suspense> : <Fixture />}
</I18nProvider>);
