import assert from 'node:assert/strict';
import test from 'node:test';
import { getRecordingTitle } from '../src/utils/recordingTitle.ts';

const darktide = {
  title: '黑潮：hm_cartel · 完成',
  gameName: 'Warhammer 40,000: Darktide',
  gameId: 'darktide',
  metadata: { missionName: 'hm_cartel', characterName: 'dauntless' },
};

test('keeps only the localized class and result on auto-titled Darktide clips', () => {
  assert.equal(getRecordingTitle(darktide, '見習修女', '勝利'), '見習修女 · 勝利');
  assert.equal(
    getRecordingTitle({ ...darktide, title: '黑潮：hm_cartel · 失敗' }, 'Zealot', 'Defeat'),
    'Zealot · Defeat',
  );
  assert.equal(getRecordingTitle({ ...darktide, title: '黑潮：hm_cartel' }, 'Zealot', ''), 'Zealot');
  assert.equal(getRecordingTitle(darktide, '', '勝利'), '勝利');
});

test('handles generic automatic titles while preserving custom titles and other games', () => {
  assert.equal(getRecordingTitle({ ...darktide, title: '黑潮：任務實錄', metadata: null }, '', ''), darktide.gameName);
  assert.equal(getRecordingTitle({ ...darktide, title: '和朋友的第一次通關' }, '見習修女', '勝利'), '和朋友的第一次通關');
  assert.equal(getRecordingTitle({ ...darktide, gameId: 'lol', title: '艾希 · 勝利 (3/1/0)' }, '艾希', '勝利'), '艾希 · 勝利 (3/1/0)');
});
