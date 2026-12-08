import assert from 'node:assert/strict';
import test from 'node:test';
import { getClipTypeLabel } from '../src/utils/clipTypeLabel.ts';

const t = (key, { mode, n } = {}) => ({
  'games.mode.highlights': '精華模式',
  'clip.chapterParts': mode + ' × ' + n + ' 段',
  'games.mode.fullMatch': '完整對局',
  'library.tab.trimmedExport': '匯出影片',
})[key];

test('TFT auto highlights use the same localized mode label regardless of chapters or grouping', () => {
  const metadata = { chapters: [{ id: 'one' }, { id: 'two' }, { id: 'three' }] };
  const clip = { gameId: 'tft', clipType: 'AutoHighlight', metadata };
  assert.equal(getClipTypeLabel(clip, t), '精華模式');
  assert.equal(getClipTypeLabel(clip, t, [clip, { ...clip, id: 'second' }]), '精華模式');
  assert.equal(getClipTypeLabel({ ...clip, gameId: 'TFT' }, t), '精華模式');
  assert.equal(clip.metadata.chapters.length, 3);
});

test('other game badges and other recording types remain unchanged', () => {
  const clip = { gameId: 'lol', clipType: 'AutoHighlight', metadata: { chapters: [{}, {}] } };
  assert.equal(getClipTypeLabel(clip, t), '精華模式 × 2 段');
  assert.equal(getClipTypeLabel(clip, t, [clip, clip]), '精華模式');
  assert.equal(getClipTypeLabel({ ...clip, gameId: 'tft', clipType: 'FullMatch' }, t), '完整對局');
  assert.equal(getClipTypeLabel({ ...clip, gameId: 'tft', clipType: 'TrimmedExport' }, t), '匯出影片');
});
