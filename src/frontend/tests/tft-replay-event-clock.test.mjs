import test from 'node:test';
import assert from 'node:assert/strict';
import { mapTftReplayEvents } from '../src/utils/matchTimeline.ts';

const slice = (gameStart, gameEnd, videoStart, videoEnd, playbackStart) => ({
  gameStart, gameEnd, videoStart, videoEnd, playbackStart, playbackEnd: playbackStart + videoEnd - videoStart,
});
const event = (id, offsetSeconds, gameTimeSeconds) => Object.freeze({
  id, label: id, eventType: 'Objective', offsetSeconds, gameTimeSeconds,
});

test('recorded TFT event keeps match clock, actual file position, and compressed replay position distinct', () => {
  const recorded = [slice(60, 65, 0, 5, 0), slice(145, 155, 7, 17, 5)];
  const result = mapTftReplayEvents(recorded, [
    event('scaled', 9, 150), event('offset-only', 9), event('valid-cut-start', 1, 145),
  ]);
  assert.deepEqual(result.map(x=>[x.event.id,x.event.gameTimeSeconds,x.sourceOffset,x.event.offsetSeconds]), [
    ['scaled',150,12,10], ['offset-only',147,9,7], ['valid-cut-start',145,7,5],
  ]);
  // Older clips can have a video span that is shorter than the stored match-clock span.
  const scaled = mapTftReplayEvents([slice(60, 70, 1, 6, 0)], [event('rate', 5, 65)])[0];
  assert.deepEqual([scaled.sourceOffset, scaled.event.offsetSeconds], [3.5, 2.5]);
});

test('TFT markers never jump to an unrelated recording when evidence lies in a gap or an exclusive endpoint', () => {
  const recorded = [slice(60, 65, 0, 5, 0), slice(145, 155, 7, 17, 5)];
  assert.deepEqual(mapTftReplayEvents(recorded, [
    event('game-gap', 8, 101), event('file-gap', 6), event('cut-end', 5, 65), event('video-end', 17),
    event('invalid', 1, Number.NaN), event('invalid-offset', Number.POSITIVE_INFINITY),
  ]), []);
  const [adjacentStart] = mapTftReplayEvents([recorded[0], slice(65, 70, 7, 12, 5)], [event('shared-game-tick', 5, 65)]);
  assert.deepEqual([adjacentStart.event.offsetSeconds, adjacentStart.sourceOffset], [5, 7]);
});
