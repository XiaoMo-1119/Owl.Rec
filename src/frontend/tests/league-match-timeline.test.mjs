import test from 'node:test';
import assert from 'node:assert/strict';
import { buildMatchTimeline, buildHighlightReel, matchEventTime, segmentAt } from '../src/utils/matchTimeline.ts';

const chapters = [
  { id: 'first', label: 'Kill', startSeconds: 0, endSeconds: 72, gameStartSeconds: 37, gameEndSeconds: 109 },
  { id: 'overlap', label: 'Objective', startSeconds: 72, endSeconds: 158, gameStartSeconds: 47, gameEndSeconds: 133 },
  { id: 'later', label: 'Bookmark', startSeconds: 158, endSeconds: 178, gameStartSeconds: 270, gameEndSeconds: 290 },
];
const clip = (matchDurationSeconds) => ({
  id: 'lol-highlight', gameId: 'lol', clipType: 'AutoHighlight', events: [], metadata: { matchDurationSeconds },
});

test('League keeps real match time and joins overlapping footage even if GameEnd clock reset', () => {
  const timeline = buildMatchTimeline(clip(4.588), chapters, 178);
  assert.equal(timeline.duration, 290);
  assert.deepEqual(timeline.segments.map(s => [s.gameStart, s.gameEnd, s.duration, s.labels]), [
    [37, 133, 96, ['Kill', 'Objective']], [270, 290, 20, ['Bookmark']],
  ]);
  assert.equal(segmentAt(timeline, 20), undefined);
  assert.equal(segmentAt(timeline, 200), undefined);
  const events = [
    { id: 'kill', gameTimeSeconds: 100, offsetSeconds: 63 },
    { id: 'objective', gameTimeSeconds: 100, offsetSeconds: 125 },
  ];
  assert.deepEqual(events.map(e => matchEventTime(timeline, e)), [100, 100]);
  const reel = buildHighlightReel(timeline, events);
  assert.equal(reel.playback.duration, 116);
  assert.deepEqual(reel.events.map(e => e.offsetSeconds), [63, 63]);
});

test('a valid end time preserves the unrecorded tail on the match rail', () => {
  const timeline = buildMatchTimeline(clip(360), chapters, 178);
  assert.equal(timeline.duration, 360);
  assert.equal(segmentAt(timeline, 330), undefined);
});
