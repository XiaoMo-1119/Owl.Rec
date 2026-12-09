import test from 'node:test';
import assert from 'node:assert/strict';
import { hasNearbyRecordedAugmentOffer, mapTftReplayEvents } from '../src/utils/matchTimeline.ts';
import { buildTftAugmentReplayEvents, buildTftShopReplayEvents } from '../src/components/tftAugmentReplayEvents.ts';
import { activeTftEventIndex, layoutTftEvents } from '../src/components/tftDirectEventLayout.ts';

const slice = (gameStart, gameEnd, videoStart, videoEnd, playbackStart) => ({
  gameStart, gameEnd, videoStart, videoEnd, playbackStart, playbackEnd: playbackStart + videoEnd - videoStart,
});
const event = (id, offsetSeconds, gameTimeSeconds) => Object.freeze({
  id, label: id, eventType: 'Objective', offsetSeconds, gameTimeSeconds,
});

test('events stay on the linear axis, including colliding and simultaneous markers', () => {
  const times = [0, 2, 5, 5, 5, 5.1, 8, 10];
  const slots = layoutTftEvents(times, 400, 10);
  assert.deepEqual(slots.map(s => s.compact), [false, false, true, true, true, true, false, false]);
  for (const [i, { x }] of slots.entries()) {
    assert.ok(Math.abs(x - (400 * times[i] / 10)) < 1e-9);
  }
  assert.equal(slots[2].x, slots[4].x);
  assert.ok(slots[2].width <= 4.01);
});

test('dense events all fit in one row at both desktop and narrow viewport sizes', () => {
  const times = Array.from({ length: 51 }, (_, i) => i / 10);
  for (const width of [300, 500, 1000]) {
    const slots = layoutTftEvents(times, width, 5);
    assert.equal(slots.length, times.length);
    assert.equal(slots[0].x, 0);
    assert.equal(slots.at(-1).x, width);
    assert.ok(slots.every((s, i) => i === 0 || slots[i - 1].x + slots[i - 1].width / 2 <= s.x - s.width / 2 + 1e-9));
  }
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

test('saved review supplies the observed offer and picked frame independently, never a round anchor', () => {
  const recorded = [slice(60, 65, 0, 5, 0), slice(145, 155, 7, 17, 5)];
  const validates = n => recorded.some(s=>n>=s.videoStart && n<s.videoEnd);
  const choice = (name,offsetSeconds) => ({name,offsetSeconds});
  const round = (stage,offsetSeconds,selected,initial,replacements=[]) => ({
    stage,offsetSeconds,selected,slots:[{slot:1,initial,replacements}],
  });
  const events = buildTftAugmentReplayEvents([
    round('3-2', 8, choice('Golden Fixture',12.6), choice('Same side',10.1), [choice('Later reroll',11)]),
    round('4-2', 7, choice('Unrecorded',6), choice('Corrupt',NaN), [choice('Valid later',15.8)]),
    round('4-2', 16, null, null), round('9-8',7,choice('Invalid stage',8),null),
    round('2-1', 0, {name:'Missing physical time'}, choice('  ',1)),
  ], validates);
  assert.deepEqual(events.map(x=>[x.id,x.offsetSeconds,x.augment.name]), [
    ['tft-review-augment:3-2:selected',12.6,'Golden Fixture'], ['tft-review-augment:3-2:offered',10.1,undefined],
    ['tft-review-augment:4-2:offered',15.8,undefined], ['tft-review-augment:3-2:replacement:11',11,undefined],
  ]);
  assert.ok(events.every(row=>!('timestampUtc' in row) && !('gameTimeSeconds' in row)));
  const legacy = {...event('legacy',9),label:'增幅裝置 (Stage 3-2)'};
  assert.equal(hasNearbyRecordedAugmentOffer(legacy,9,events),true);
  assert.equal(hasNearbyRecordedAugmentOffer(legacy,13.2,events),false);
  assert.equal(hasNearbyRecordedAugmentOffer({...legacy,label:'Stage 3-2'},9,events),false);
  assert.equal(hasNearbyRecordedAugmentOffer(legacy,12.6,events.filter(x=>x.augment.kind==='selected')),false);
});

test('shop evidence uses real frames and owned star upgrades, not roll/XP totals or input hints', () => {
  const recorded = [slice(60, 65, 0, 5, 0), slice(145, 155, 7, 17, 5)];
  const validates = n => recorded.some(s=>n>=s.videoStart && n<s.videoEnd);
  const snap = (offsetSeconds, rollIndex, isFreeRoll = false, cards = [{slot:1,name:'Bard',cost:2}]) => ({
    offsetSeconds, rollIndex, isFreeRoll, cards,
  });
  const upgrade = (unitName, starLevel, source, offsetSeconds) => ({unitName, starLevel, source, offsetSeconds});
  const rounds = [{
    stage:'3-2', offsetSeconds:7.1, rollCount:17, xpBuyCount:9,
    snapshots:[snap(8.5,0), snap(9.5,1,true), snap(5.5,2,true), snap(11.3,2,false,[]), snap(17,3)],
    starHits:[upgrade('Ahri',2,'ownedLog',12.75), upgrade('Bard',3,'ownedHudFeed',15.5),
      upgrade('Unverified',2,'shop',10.5), upgrade('Not recorded',3,'ownedLog',6)],
  }];
  const current = buildTftShopReplayEvents(rounds, validates, true);
  assert.deepEqual(current.map(m=>[m.offsetSeconds,m.shop?.kind,m.upgrade?.name]), [
    [8.5,'snapshot',undefined], [9.5,'freeReroll',undefined], [12.75,undefined,'Ahri'], [15.5,undefined,'Bard'],
  ]);
  const legacy = buildTftShopReplayEvents(rounds, validates, false);
  assert.equal(legacy[1].shop.kind, 'snapshot', 'legacy free labels without evidence remain just shop imagery');
  assert.deepEqual(mapTftReplayEvents(recorded, current).map(({event,sourceOffset})=>[event.offsetSeconds,sourceOffset]),
    [[6.5,8.5], [7.5,9.5], [10.75,12.75], [13.5,15.5]]);
  assert.ok(current.every(m=>!('gameTimeSeconds' in m) && !('timestampUtc' in m)));
});

test('only one icon can follow playback and the clicked icon wins in a same-frame cluster', () => {
  const times = [3, 3, 3.03, 11];
  assert.equal(activeTftEventIndex(times, 3), 0);
  assert.equal(activeTftEventIndex(times, 3, 1), 1);
  assert.equal(activeTftEventIndex(times, 3.03), 2);
  assert.equal(activeTftEventIndex(times, 11, 1), 3);
  assert.equal(activeTftEventIndex(times, 8, 1), -1);
});
