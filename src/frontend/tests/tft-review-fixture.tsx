import { createRoot } from 'react-dom/client';
import { useEffect, useState } from 'react';
import { I18nProvider } from '../src/i18n';
import { TftAugmentReviewStandaloneView } from '../src/components/TftAugmentTools';
import { ClipDetailPage } from '../src/pages/ClipDetailPage';
import type { AppLanguage, ClipRecord, TftAugmentReview, TftFinalTrait, TftShopTwoStarReroll } from '../src/types/models';
import { useSelectionExports } from '../src/utils/useSelectionExports';
import { levelReceiptFixture } from './fixtures/tft-level-receipts.mjs';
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
    tftQueueMode: params.has('timelineEvidence') ? 'ranked' : undefined,
    tftFinalBoard: params.get('board') === 'empty' ? undefined : {
      setNumber: params.get('art') === 'wrongset' ? 18 : params.get('art') === 'missingSet' ? undefined : 19, units: [
      { championId: 'DA_19_Ahri', stars: 2, itemIds: ['DA_JeweledGauntlet', 'DA_SpearOfShojin'] },
      { championId: 'DA_Bard19', stars: params.get('luck')?.startsWith('twoStar') ? 2 : 1, itemIds: [] },
      { championId: 'DA_Galio19', stars: 3, itemIds: null },
      ...(params.get('board') === 'wide' ? [
        'DA_BaronNashor19', 'DA_Mordekaiser19', 'DA_RenataGlasc19', 'DA_DrMundo19', 'DA_TwistedFate19',
        'DA_Nunu19', 'DA_MissFortune19', 'DA_Vladimir19', 'DA_Illaoi19',
      ].map(championId => ({ championId, stars: 2, itemIds: [] })) : []),
    ] }, chapters: [
    { id: 'opening', label: 'Stage 2-1', startSeconds: 0, endSeconds: 5, gameStartSeconds: 60, gameEndSeconds: 65 },
    { id: 'midgame', label: 'Stage 3-2', startSeconds: 5, endSeconds: 17, gameStartSeconds: 145, gameEndSeconds: 157 },
  ] } : undefined,
};
if (gameId === 'tft' && params.has('unlockCueProof')) {
  for (const [index, label] of ['DA_Alune19', 'DA_Jinx19'].entries()) {
    clip.events.push({ id: 'unlock-' + index, eventType: 'TftUnlockCue', label,
      offsetSeconds: 11.6, gameTimeSeconds: 149.6, timestampUtc: clip.createdAtUtc });
  }
  clip.events.push({ id:'unlock-unrecorded', eventType:'TftUnlockCue', label:'DA_Zac19',
    offsetSeconds:6, timestampUtc:clip.createdAtUtc });
}

if (gameId === 'tft' && params.has('recordedAugmentPhase')) {
  clip.events.push({ id: 'recorded-augment-3-2', eventType: 'Objective', label: '增幅裝置 (Stage 3-2)',
    offsetSeconds: 11.6, gameTimeSeconds: 149.6, timestampUtc: clip.createdAtUtc });
}
if (gameId === 'tft' && params.get('timeline') === 'dense') {
  const times = [60, 61, 63, 64, 145, 146, 148, 149, 151, 153, 155, 156];
  for (const [index, gameTimeSeconds] of times.entries()) {
    clip.events.push({
      id: `dense-${index}`, eventType: 'Objective', label: `Stage ${4 + Math.floor(index / 7)}-${index % 7 + 1}`,
      gameTimeSeconds, offsetSeconds: gameTimeSeconds < 100 ? gameTimeSeconds - 60 : gameTimeSeconds - 140,
      timestampUtc: new Date(Date.UTC(2026, 11, 1, 0, 0, gameTimeSeconds)).toISOString(),
    });
  }
}
if (gameId === 'tft' && params.get('timeline') === 'polished') {
  // Fictional replay with a busy opening, an isolated stage marker and a bookmark.
  clip.events.push(
    { id: 'fixture-start', eventType: 'MissionStart', label: 'Match start', offsetSeconds: .2, gameTimeSeconds: 60.2, timestampUtc: '2026-12-01T00:01:00Z' },
    { id: 'fixture-augment', eventType: 'Objective', label: 'Augment (Stage 2-1)', offsetSeconds: 3, gameTimeSeconds: 63, timestampUtc: '2026-12-01T00:01:03Z' },
    { id: 'fixture-bookmark', eventType: 'Bookmark', label: 'Bookmark', offsetSeconds: 16.5, gameTimeSeconds: 156.5, timestampUtc: '2026-12-01T00:02:36Z' },
  );
}
if (gameId === 'tft' && params.get('timeline') === 'physicalGap') {
  // The file contains frames at 00:05–00:08, but neither recorded chapter includes them.
  // The linked review transport also skips the much longer 01:05–02:25 match-clock gap.
  const secondChapter = clip.metadata?.chapters?.[1];
  if (secondChapter) secondChapter.startSeconds = 8;
  clip.events.push(
    { id: 'excluded-gap', eventType: 'Bookmark', label: 'Excluded gap marker', offsetSeconds: 6.5, gameTimeSeconds: 100, timestampUtc: '2026-12-01T00:01:40Z' },
    { id: 'late-bookmark', eventType: 'Bookmark', label: 'Late bookmark', offsetSeconds: 16, timestampUtc: '2026-12-01T00:02:36Z' },
  );
}
if (gameId === 'tft' && params.get('timeline') === 'jump') {
  // 1:00–1:05 maps to file 0–5; 2:25–2:35 maps to file 7–17.
  // The displayed highlight reel joins these as 0–15, without either gap.
  const secondChapter = clip.metadata?.chapters?.[1];
  if (secondChapter) {
    secondChapter.startSeconds = 7;
    secondChapter.gameEndSeconds = 155;
  }
  clip.events.push(...([
    ['near-stage-two', 'Objective', 'Stage 1-4', 1.9, 61.9],
    ['same-frame', 'Objective', 'Stage 3-3', 12, 150],
    ['near-stage-three', 'Objective', 'Stage 3-4', 12.2, 150.2],
    ['excluded-match-gap', 'Bookmark', 'Excluded match gap', 8, 100],
    ['excluded-end-of-slice', 'Bookmark', 'Excluded cut endpoint', 5, 65],
    ['excluded-file-gap', 'Bookmark', 'Excluded file gap', 5.5, null],
    ['valid-start-of-slice', 'Objective', 'Stage 3-1', 7, 145],
    ['offset-only', 'Objective', 'Stage 3-5', 13.2, null],
    ['last-bookmark', 'Objective', 'Stage 3-6', 16.8, 154.8],
    ['last-augment', 'Objective', 'Stage 4-2', 16.95, 154.95],
  ] as const).map(([id, eventType, label, offsetSeconds, gameTimeSeconds]) => ({
    id, eventType, label, offsetSeconds, ...(gameTimeSeconds == null ? {} : { gameTimeSeconds }), timestampUtc: clip.createdAtUtc,
  })));
  if (params.has('timelineEvidence')) clip.events.push(
    { id: 'stage-result-win', eventType: 'TftRoundWin', label: 'Stage 2-1', offsetSeconds: 2.2, gameTimeSeconds: 62.2, timestampUtc: clip.createdAtUtc },
    { id: 'stage-result-loss', eventType: 'TftRoundLoss', label: 'Stage 3-4', offsetSeconds: 12.4, gameTimeSeconds: 150.4, timestampUtc: clip.createdAtUtc },
    { id: 'explicit-draw', eventType: 'TftRoundDraw', label: 'Stage 3-3', offsetSeconds: 12.12, gameTimeSeconds: 150.12, timestampUtc: clip.createdAtUtc },
    { id: 'settled-hud-nonwin', eventType: 'TftRoundNonWin', label: 'Stage 3-5', offsetSeconds: 16.90, gameTimeSeconds: 154.90, timestampUtc: clip.createdAtUtc },
    { id: 'legacy-unscoped-result', eventType: 'Kill', label: '回合勝利', offsetSeconds: 12.1, gameTimeSeconds: 150.1, timestampUtc: clip.createdAtUtc },
  );
  if (params.has('timelineOverflow')) {
    const occupied = new Set(clip.events.map(event => event.label));
    const labels = Array.from({length:8}, (_,s) => Array.from({length:s === 0 ? 4 : 7}, (_,r) => `Stage ${s+1}-${r+1}`))
      .flat().filter(label => !occupied.has(label)).slice(0,42);
    clip.events.push(...labels.map((label, i) => ({
    id: `dense-bookmark-${i}`, eventType: 'Objective' as const, label,
    offsetSeconds: (745 + i * 10) / 100, gameTimeSeconds: (14545 + i * 10) / 100, timestampUtc: clip.createdAtUtc,
    })));
  }
}
if (gameId === 'generic' && params.get('timeline') === 'jump') {
  clip.events.push({ id: 'ordinary-bookmark', eventType: 'Bookmark', label: 'Ordinary bookmark', offsetSeconds: 3, timestampUtc: clip.createdAtUtc });
}
const chapterScenario = params.get('chapters');
if (clip.metadata && chapterScenario === 'none') clip.metadata.chapters = [];
if (clip.metadata && chapterScenario === 'long') {
  clip.metadata.chapters = Array.from({ length: 14 }, (_, idx) => ({
    id: `stress-chapter-${idx}`, label: `Stage ${2 + Math.floor(idx / 5)}-${1 + idx % 5}`,
    startSeconds: idx * 1.2, endSeconds: idx * 1.2 + 1,
    gameStartSeconds: 50 + idx * 11, gameEndSeconds: 51 + idx * 11,
  }));
}
const augment = { name: '測試增幅：前線支援', offsetSeconds: 12, category: 'combat' };
const review: TftAugmentReview = {
  state: params.get('progress') === 'busy' ? 'Queued' : 'Ready',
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
if (gameId === 'tft' && params.has('replayLossProof')) {
  review.replayLosses = [{ stage: '3-5', offsetSeconds: 16.90 }];
}

if (gameId === 'lol' && params.has('leagueProof')) {
  ['雙殺', '三殺', '四殺', '五殺 PENTA', '6 連殺'].forEach((label, i) => clip.events.push({
    id: 'lol-multi-' + i, label, eventType: 'Multikill', offsetSeconds: [1, 1.6, 2.2, 9, 17][i], timestampUtc: clip.createdAtUtc,
  }));
}
const boardVariant = params.get('board');
const testExport = params.has('exportProof');
if (testExport) {
  review.rounds = [];
  if (clip.metadata) clip.metadata.encoderUsed = 'hevc_nvenc';
}
if (gameId === 'tft' && params.get('timeline') === 'empty') {
  clip.events = [];
  review.rounds = [];
}
if (gameId === 'tft' && params.has('augmentTimeline')) {
  clip.events.push({ id: 'raw-2-1-augment', clipId: clip.id, eventType: 'Objective', label: '增幅裝置 (Stage 2-1)',
    offsetSeconds: 1.25, gameTimeSeconds: 61.25, timestampUtc: clip.createdAtUtc });
  const choice = (name: string, offsetSeconds: number) => ({ name, offsetSeconds });
  review.rounds = [
    { stage: '2-1', offsetSeconds: 1, selected: choice('Silver Fixture', 2.2),
      slots: [{ slot: 1, initial: choice('Silver Fixture', 1.4), replacements: [] }] },
    { stage: '3-2', offsetSeconds: 8.2, selected: choice('Golden Fixture', 12.6),
      slots: [{ slot: 1, initial: choice('Golden Fixture', 10.1), replacements: [choice('Observed replacement', 11.25)] },
        { slot: 2, initial: choice('Same offer screen', 10.1), replacements: [choice('Same replacement screen', 11.25)] }] },
    { stage: '4-2', offsetSeconds: 15, selected: choice('No Recorded Pick', 5.5),
      slots: [{ slot: 1, initial: choice('Valid Late Offer', 15.1), replacements: [] }] },
  ];
}
if (gameId === 'tft' && params.has('timelineEvidence')) {
  const cards = [{ slot: 1, name: 'Ahri', cost: 4 }, { slot: 2, name: 'Bard', cost: 2 }];
  review.shopRounds = [{ stage: '3-2', offsetSeconds: 7, rollCount: 15, rollGoldSpent: 18, xpBuyCount: 4,
    totalGoldSpent: 30, isRollDown: true, snapshots: [
      { offsetSeconds: 8.5, rollIndex: 0, isFreeRoll: false, cards },
      { offsetSeconds: 9.5, rollIndex: 1, isFreeRoll: true, cards },
      { offsetSeconds: 13, rollIndex: 2, isFreeRoll: false, cards },
      { offsetSeconds: 5.9, rollIndex: 3, isFreeRoll: false, cards },
    ], starHits: [
      { unitName: 'Ahri', starLevel: 2, source: 'ownedLog', offsetSeconds: 12.75, cost: 4 },
      { unitName: 'Bard', starLevel: 3, source: 'ownedHudFeed', offsetSeconds: 15.5, cost: 2 },
      { unitName: 'Unverified Hero', starLevel: 2, source: 'shop', offsetSeconds: 14.7, cost: 3 },
    ] }];
  review.shopLuck = { confirmedRerolls: 3, confirmedFreeRerolls: 1, sampledRerolls: 3, sampledSlots: 6,
    baselineStatus: 'noCompleteSamples', targets: [],
    priceCoverage: { confirmedPaidRerolls: 0, confirmedFreeRerolls: 1, unknownPriceRerolls: 2, unmatchedInputRerolls: 3, confirmedPaidGold: 0 } };
}
const recentSample: ClipRecord = { ...clip, id: 'synthetic-export', title: '02:04 · Export fixture', durationSeconds: 124 };
const fixtureBoard = clip.metadata?.tftFinalBoard;
if (fixtureBoard && boardVariant === 'single') fixtureBoard.units = fixtureBoard.units.slice(0, 1);
if (fixtureBoard && boardVariant === 'duplicate') {
  fixtureBoard.units = [fixtureBoard.units[0], { ...fixtureBoard.units[0], championId: 'DA_Ahri19' }];
}
const officialFixtureTraits: TftFinalTrait[] = [
  { apiName: 'DA_GlitterBomb19', name: 'Hyperpop', count: 5, activeStyle: 3, offsetSeconds: 15, source: 'left_bar' },
  { apiName: 'DA_IonicSpark19', name: 'Ionic Spark', count: 7, activeStyle: 3, offsetSeconds: 12,
    source: 'left_bar', description: 'LEGACY CHOKO COPY', descriptionLocale: 'en', breakpoints: [99] },
  { apiName: 'DA_Malzahar19_UniqueTrait', name: '作曲', count: 1, activeStyle: 3, offsetSeconds: 13, source: 'left_bar' },
  { apiName: 'TFT18_IonicSpark', name: 'Unknown set trait', count: 2, activeStyle: 1, offsetSeconds: 14,
    source: 'left_bar', description: 'LEGACY CHOKO COPY', breakpoints: [99] },
];
const traitVariant = params.get('traits');
if (traitVariant === 'official') review.finalTraits = officialFixtureTraits;
if (traitVariant === 'unique' || traitVariant === 'uniqueOnly') {
  review.finalTraits = [
    { apiName: 'DA_Malzahar19_UniqueTrait', name: '作曲', count: 0, activeStyle: 0, offsetSeconds: 14, source: 'left_bar_name', breakpoints: [1] },
    { apiName: 'DA_Garen19_UniqueTrait', name: '合成波', count: 1, activeStyle: 3, offsetSeconds: 14, source: 'left_bar', breakpoints: [1] },
    ...(traitVariant === 'unique' ? [
      { apiName: 'DA_RnB19', name: '節奏藍調', count: 0, activeStyle: 0, offsetSeconds: 14, source: 'left_bar_name', breakpoints: [1, 2] },
    ] : []),
  ];
}
const compVariant = params.get('comp');
if (compVariant === 'noMatch' || compVariant === 'unavailable') {
  review.compProviderReviews = compVariant === 'unavailable'
    ? [{ provider: 'chokomkp', status: 'unavailable' }, { provider: 'tftacademy', status: 'notAnalyzed' }]
    : [{ provider: 'chokomkp', status: 'stale' }, { provider: 'tftacademy', status: 'cached' }];
}
const luckFixture = params.get('luck');
if (luckFixture) {
  const noSamples = luckFixture === 'noSamples';
  const hasBaseline = luckFixture === 'reference';
  const twoStarVariant = luckFixture.startsWith('twoStar');
  const zeroConfirmedPaid = luckFixture === 'twoStarZero';
  const twoStar: TftShopTwoStarReroll | null | undefined = !twoStarVariant ? undefined
    : luckFixture === 'twoStarUnverified' ? null : {
      firstObservedAtSeconds: 16,
      startOffsetSeconds: 5,
      stage: '3-2',
      confirmedRerolls: 6,
      confirmedPaidRerolls: zeroConfirmedPaid ? 0 : 4,
      confirmedFreeRerolls: zeroConfirmedPaid ? 5 : 1,
      unknownPriceRerolls: 1,
      unmatchedInputRerolls: 1,
      confirmedPaidGold: zeroConfirmedPaid ? 0 : 8,
      sampledRerolls: 3,
      sampledSlots: 15,
      offeredCopies: 3,
      equalTierReference: luckFixture === 'twoStar' ? {
        expectedCopies: 8 / 11, sameTierSlots: 8, ordinaryChampionCount: 11, catalogVersion: '16.24.1',
      } : null,
    };
  review.shopRounds = [{
    stage: '3-2', offsetSeconds: 10, rollCount: 9, rollGoldSpent: 16, totalGoldSpent: 18,
    isRollDown: true, snapshots: [], starHits: [], level: 8,
  }];
  if (luckFixture !== 'legacy') {
    review.shopLuck = {
      confirmedRerolls: 8,
      confirmedFreeRerolls: null,
      sampledRerolls: noSamples ? 0 : 4,
      sampledSlots: noSamples ? 0 : 20,
      baselineStatus: noSamples ? 'noCompleteSamples' : hasBaseline ? 'available' : 'unknownPatch',
      baselinePatch: hasBaseline ? '19.1' : null,
      twoStarAnalysisVersion: twoStarVariant ? 1 : null,
      playedChampionIds: twoStarVariant && luckFixture !== 'twoStarNoBoard'
        ? clip.metadata?.tftFinalBoard?.units.map(unit => unit.championId) : null,
      targets: noSamples ? [] : [
        { championId: 'DA_19_Ahri', name: 'Ahri', names: { zh_TW: '阿璃', zh_CN: '阿狸', en_US: 'Ahri' },
          cost: 4, offeredCopies: 3, acquiredCopies: null, expectedCopies: hasBaseline ? 1.875 : null,
          equalTierReference: luckFixture === 'equalTier' || luckFixture === 'twoStar'
            ? { expectedCopies: 8 / 11, sameTierSlots: 8, ordinaryChampionCount: 11, catalogVersion: '16.24.1' }
            : null, twoStarReroll: twoStar ?? null },
        { championId: 'DA_Jax19', name: 'Jax', names: { zh_TW: '賈克斯', zh_CN: '贾克斯', en_US: 'Jax' },
          cost: 2, offeredCopies: 0, acquiredCopies: null, expectedCopies: hasBaseline ? 0.985 : null,
          twoStarReroll: null },
        ...(twoStarVariant ? [{
          championId: 'DA_Bard19', name: 'Bard', names: { zh_TW: '巴德', zh_CN: '巴德', en_US: 'Bard' },
          cost: 2, offeredCopies: 1, acquiredCopies: null, expectedCopies: null,
          equalTierReference: luckFixture === 'twoStar' ? {
            expectedCopies: 0.5, sameTierSlots: 4, ordinaryChampionCount: 8, catalogVersion: '16.24.1',
          } : null,
          twoStarReroll: twoStar && {
            ...twoStar, firstObservedAtSeconds: 15, confirmedRerolls: 2, confirmedPaidRerolls: 1,
            confirmedFreeRerolls: 1, unknownPriceRerolls: 0, unmatchedInputRerolls: 0, confirmedPaidGold: 2,
            sampledRerolls: 1, sampledSlots: 5, offeredCopies: 1, equalTierReference: null,
          },
        }] : []),
      ],
    };
  }
}
if (params.has('chronology') && review.shopLuck?.targets.length) {
  const noPrior = params.get('chronology') === 'noPrior';
  review.shopLuck.earlierOfferStatus = 'analyzed';
  review.shopLuck.targets = review.shopLuck.targets.map(target => target.championId === 'DA_19_Ahri' ? {
    ...target,
    earlierOffer: { firstObservedAtSeconds: 12.2, earlierConfirmedRerolls: 3,
      earlierCompleteRerolls: noPrior ? 0 : 2, earlierUnmatchedInputs: 2, scope: 'stitched',
      equalTierReference: noPrior ? null : { expectedCopies: 3 / 11, sameTierSlots: 3, ordinaryChampionCount: 11, catalogVersion: '16.24.1' } },
  } : target);
}
if (luckFixture === 'archiveLevels' && clip.metadata && fixtureBoard) {
  const sample = levelReceiptFixture();
  clip.metadata.tftQueueMode = 'ranked';
  fixtureBoard.units = ['DA_Alune19', 'DA_Locke19'].map(championId => ({ championId, stars:2, itemIds:[] }));
  review.shopRounds = sample.rounds;
  review.shopLuck = sample.luck;
}
if (luckFixture === 'shopProofOld' || luckFixture === 'shopProofNew') {
  const hasProof = luckFixture === 'shopProofNew';
  if (fixtureBoard) {
    fixtureBoard.units = [
      'DA_19_Ahri', 'DA_Alune19', 'DA_KSante19', 'DA_Yone19', 'DA_Malzahar19', 'DA_Garen19', 'DA_Leona19', 'DA_Viego19',
    ].map((championId, i) => ({ championId, stars: i < 5 ? 2 : 1, itemIds: [] }));
  }
  review.shopRounds = [{
    stage: '4-2', offsetSeconds: 10, rollCount: 20, rollGoldSpent: 6, totalGoldSpent: 66, xpGoldSpent: 40, xpBuyCount: 14,
    isRollDown: true, snapshots: [], level: 8,
    starHits: hasProof ? [
      { unitName: 'Ahri', cost: 4, starLevel: 2, offsetSeconds: 12, source: 'ownedHudFeed' },
      { unitName: 'Viego', cost: 5, starLevel: 3, offsetSeconds: 13, source: 'ownedLog' },
      { unitName: 'UnverifiedOnly', cost: 4, starLevel: 3, offsetSeconds: 14, source: 'shop' },
    ] : [],
  }];
  review.shopLuck = {
    confirmedRerolls: 4, confirmedFreeRerolls: null, sampledRerolls: 0, sampledSlots: 0, baselineStatus: 'noCompleteSamples',
    twoStarAnalysisVersion: 1, targets: [], playedChampionIds: fixtureBoard?.units.map(unit => unit.championId),
    priceCoverage: hasProof ? {
      confirmedPaidRerolls: 2, confirmedFreeRerolls: 1, unknownPriceRerolls: 1, unmatchedInputRerolls: 11, confirmedPaidGold: 4,
    } : null,
  };
}

if (luckFixture === 'waves' && fixtureBoard && clip.metadata) {
  clip.metadata.tftQueueMode = 'ranked';
  fixtureBoard.gamePatch = '19.1';
  const ahri = 'DA_19_Ahri', bard = 'DA_Bard19';
  fixtureBoard.units = [{championId:ahri,stars:3,itemIds:[]}];
  clip.events.push({id:'wave-loss',eventType:'TftRoundNonWin',label:'Stage 4-1',offsetSeconds:16.5,timestampUtc:clip.createdAtUtc});
  review.replayLosses = [{stage:'4-1',offsetSeconds:16.5}];
  review.shopRounds = [{
    stage:'4-1', offsetSeconds:10, isRollDown:true, rollCount:5, rollGoldSpent:4, xpBuyCount:0,
    totalGoldSpent:4, snapshots:[], starHits:[{unitName:'Ahri',cost:4,starLevel:3,offsetSeconds:15,source:'ownedLog'}],
  }];
  review.shopLuck = {
    confirmedRerolls:5, sampledRerolls:2, sampledSlots:10, baselineStatus:'available', earlierOfferStatus:'analyzed',
    completeShopLevels:[0,0,0,0,0,0,0,2,0,0,0], twoStarAnalysisVersion:1, playedChampionIds:[ahri],
    targets:[
      {championId:ahri,name:'Ahri',cost:4,offeredCopies:0,additionalVisibleCopies:1,acquiredCopies:null,expectedCopies:null},
      {championId:bard,name:'Bard',cost:3,offeredCopies:10,acquiredCopies:null,expectedCopies:null},
    ],
    draws:[10,11,12,13,14].map((input,i) => ({
      input, seen:input+.5, stage:'4-1', segment:0, level:8, source:'focused',
      price:i<2 ? 2 : i===2 ? 0 : null, gold:25,
      slots:i===0 ? [ahri,null,null,null,null] : Array(5).fill(i<=2 ? bard : null),
      ...(i===0 && {nextInput:11,passedSlots:[1]}),
    })),
  };
}

if (params.get('shopSlots') === 'ready') {
  const slot = (number: number, name: string, id: string, cost: number, purchased = false) =>
    ({ slot: number, name, cost, purchased, imageFile: id + '.png' });
  const kenn = slot(1, '凱能', 'DA_Kennen19', 1);
  const varus = slot(2, '法洛士', 'DA_Varus19', 1);
  const gragas = slot(3, '古拉格斯', 'DA_Gragas19', 2, true);
  const qiyana = slot(4, '姬亞娜', 'DA_Qiyana19', 2);
  const amumu = slot(5, '阿姆姆', 'DA_Amumu19', 3);
  review.shopRounds = [{
    stage: '2-2', offsetSeconds: 2, level: 4, startGold: 5, endGold: 6,
    rollCount: 3, rollGoldSpent: 4, totalGoldSpent: 4, isRollDown: false, starHits: [],
    snapshots: [
      { offsetSeconds: 2, rollIndex: 0, isFreeRoll: false, gold: 5, cards: [amumu, kenn, qiyana, gragas, varus] },
      { offsetSeconds: 6, rollIndex: 1, isFreeRoll: true, gold: 5, cards: [amumu, varus, kenn, qiyana] },
      { offsetSeconds: 9, rollIndex: 2, isFreeRoll: false, gold: 3, cards: [
        kenn, { ...varus, slot: 1 }, gragas, qiyana, amumu, { ...kenn, slot: 0 }, { ...varus, slot: 6 },
      ] },
      { offsetSeconds: 12, rollIndex: 3, isFreeRoll: false, gold: 1, cards: [] },
    ],
  }];
}

const waveGoals: Record<string, unknown> = {};
let webViewListener: ((event: { data: unknown }) => void) | undefined;
const fixturePush = (event: string, payload: unknown) => webViewListener?.({ data: { event, payload } });
const fixtureProgress = (percent: number) => ({ clipId: clip.id, phase: 'AnalyzingTraits', percent, completedRounds: 3, totalRounds: 4 });
window.addEventListener('fixture:analysisProgress', event => fixturePush('tft-augments:progress', fixtureProgress((event as CustomEvent<number>).detail)));
window.addEventListener('fixture:analysisReady', () => {
  review.state = 'Ready';
  fixturePush('tft-augments:progress', { clipId: clip.id, phase: 'Done', percent: 100, completedRounds: 4, totalRounds: 4 });
  fixturePush('tft-augments:updated', { clipId: clip.id });
});
window.addEventListener('fixture:boardArtUpdated', event => fixturePush('tft-augments:itemArtUpdated', (event as CustomEvent).detail));
window.addEventListener('fixture:shopRescan', () => fixturePush('tft-augments:progress',
  { clipId: clip.id, phase: 'AnalyzingShop', completedRounds: 0, totalRounds: 2, percent: 2 }));
window.addEventListener('fixture:shopRescanDone', () => {
  if (params.has('purchaseRescan') && review.shopLuck && review.shopRounds?.length) {
    review.shopRounds[0].starHits = [
      { unitName: 'Ahri', cost: 4, starLevel: 2, offsetSeconds: 12, source: 'ownedHudFeed' },
      { unitName: 'Viego', cost: 5, starLevel: 3, offsetSeconds: 13, source: 'ownedLog' },
    ];
    review.shopLuck.targets = [{ championId: 'DA_19_Ahri', name: 'Ahri', names: { en_US: 'Ahri' }, cost: 4,
      offeredCopies: null, acquiredCopies: 1, expectedCopies: null, twoStarReroll: {
        firstObservedAtSeconds: 12, startOffsetSeconds: 5, confirmedRerolls: 0, confirmedPaidRerolls: 0,
        confirmedFreeRerolls: 0, unknownPriceRerolls: 0, unmatchedInputRerolls: 0, confirmedPaidGold: 0,
        sampledRerolls: 0, sampledSlots: 0, offeredCopies: null,
      } }];
  }
  fixturePush('tft-augments:progress', { clipId: clip.id, phase: 'Done', completedRounds: 2, totalRounds: 2, percent: 100 });
  fixturePush('tft-augments:updated', { clipId: clip.id });
});
window.addEventListener('fixture:selectAnotherClip', () => fixturePush('tft-augments:selectClip', { clipId: 'another-synthetic-clip' }));
window.chrome ??= {};
window.chrome.webview = {
  addEventListener(_name, listener) { webViewListener = listener; },
  postMessage(payload) {
    const { id, method, params: args } = payload as { id: string; method: string; params?: unknown };
    if (testExport && ['clips:copyToClipboard', 'clips:exportSelection'].includes(method))
      document.documentElement.dataset.exportCalls = JSON.stringify([...JSON.parse(document.documentElement.dataset.exportCalls ?? '[]'), { method, args }]);
    if (method.startsWith('window:')) document.documentElement.dataset.windowRequests =
      JSON.stringify([...JSON.parse(document.documentElement.dataset.windowRequests ?? '[]'), method]);
    if (method.startsWith('tft-augments:')) document.documentElement.dataset.reviewCalls =
      String(Number(document.documentElement.dataset.reviewCalls ?? 0) + 1);
    if (params.has('purchaseRescan') && method === 'tft-augments:reanalyze')
      document.documentElement.dataset.purchaseRescan = JSON.stringify(args);
    if (method === 'tft-augments:review') {
      document.documentElement.dataset.reviewLoads = String(Number(document.documentElement.dataset.reviewLoads ?? 0) + 1);
    }
    if (method === 'tft-augments:seek') document.documentElement.dataset.reviewSeek = JSON.stringify(args);
    if (method === 'tft-augments:saveWaveGoals') {
      const {startMs,goals} = args as {startMs:number;goals:unknown};
      waveGoals[startMs] = goals;
      document.documentElement.dataset.waveGoals = JSON.stringify(waveGoals);
    }
    if (method === 'tft-augments:refineWave') document.documentElement.dataset.refineWave = JSON.stringify(args);
    const result = method === 'tft-augments:waveGoals'
      ? (document.documentElement.dataset.failGoals ? null : structuredClone(waveGoals))
      : method === 'tft-augments:saveWaveGoals' || method === 'tft-augments:refineWave' ? true
      : method === 'tft-augments:review' && params.get('review') !== 'missing' ? structuredClone(review)
      : method === 'tft-augments:progress' && params.get('progress') === 'busy' ? fixtureProgress(93)
      : method === 'clips:get' ? clip : null;
    queueMicrotask(() => webViewListener?.({ data: { id, result } }));
  },
};

function Fixture() {
  const selectionExports = useSelectionExports();
  const [reviewAvailable, setReviewAvailable] = useState(ready);
  const [open, setOpen] = useState(true);
  useEffect(() => {
    const onAvailability = (event: Event) => setReviewAvailable((event as CustomEvent<boolean>).detail);
    window.addEventListener('fixture:helperAvailability', onAvailability);
    return () => window.removeEventListener('fixture:helperAvailability', onAvailability);
  }, []);
  const nothing = () => {};
  const noopAsync = async () => {};
  return <I18nProvider language={(params.get('language') ?? 'zh-TW') as AppLanguage}>
    <div className="dpm-ambient-bg h-screen">
      {params.get('window') === 'standalone' && ready ? <TftAugmentReviewStandaloneView initialClipId={clip.id}
        mediaServerBaseUrl={window.location.origin + '/tests'} />
      : !open ? <button type="button" onClick={() => setOpen(true)}>Open fixture clip</button>
      : <ClipDetailPage clip={clip} tftFeaturesAvailable={reviewAvailable}
        selectionExports={selectionExports} recentExports={testExport ? [recentSample] : []} mediaServerBaseUrl={window.location.origin + '/tests'}
        onBack={() => setOpen(false)} onOpenClip={testExport ? item => { document.documentElement.dataset.openedExport = item.id; } : nothing} onClipUpdated={nothing}
        onDeleteClip={testExport ? async item => { document.documentElement.dataset.deletedExport = item.id; } : noopAsync} onDeleteClipsBatch={noopAsync} onSetFavoriteBatch={noopAsync} onNotify={nothing} />}
    </div>
  </I18nProvider>;
}
createRoot(document.getElementById('root')!).render(<Fixture />);
