import test from 'node:test';
import assert from 'node:assert/strict';
import { leagueMultikillBadge, leagueMultikillName, layoutLeagueMultikills } from '../src/utils/leagueMultikill.ts';

test('single labels and repeated counts stay distinct and localized', () => {
  assert.equal(leagueMultikillBadge('五殺 PENTA', 'en'), 'Penta');
  assert.equal(leagueMultikillBadge('四殺', 'en', 2), 'Quadra ×2');
  assert.equal(leagueMultikillBadge('雙殺', 'zh-TW', 2), '雙殺 ×2');
  assert.equal(leagueMultikillName('六杀', 'zh-CN'), '六杀');
  assert.equal(leagueMultikillName('6 連殺', 'en'), 'Hexa');
  assert.equal(leagueMultikillName('7-kill', 'en'), '7 kills');
});

test('multikill badge boxes stay inside the rail and stagger before overlapping', () => {
  const { placements, extraHeight } = layoutLeagueMultikills([
    { id: 'first', x: 0, label: 'Double' },
    { id: 'second', x: 24, label: 'Quadra' },
    { id: 'last', x: 160, label: 'Penta' },
  ], 160);
  assert.equal(placements.get('first').left, 0);
  assert.equal(placements.get('second').row, 1);
  assert.equal(placements.get('last').left + placements.get('last').width, 160);
  assert.equal(extraHeight, 15);
});
