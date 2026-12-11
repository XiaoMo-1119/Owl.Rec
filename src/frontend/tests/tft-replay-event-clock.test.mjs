import test from 'node:test';
import assert from 'node:assert/strict';
import { hasNearbyRecordedAugmentOffer, mapTftReplayEvents } from '../src/utils/matchTimeline.ts';
import { buildTftAugmentReplayEvents, buildTftReplayLossMarkers, buildTftShopReplayEvents } from '../src/components/tftAugmentReplayEvents.ts';
import { focusTftTimeline } from '../src/utils/tftFocusTimeline.ts';
import { activeTftEventIndex, layoutTftEvents, tftEventHitSize } from '../src/components/tftDirectEventLayout.ts';

const slice = (gameStart, gameEnd, videoStart, videoEnd, playbackStart) => ({
  gameStart, gameEnd, videoStart, videoEnd, playbackStart, playbackEnd: playbackStart + videoEnd - videoStart,
});
const event = (id, offsetSeconds, gameTimeSeconds) => Object.freeze({
  id, label: id, eventType: 'Objective', offsetSeconds, gameTimeSeconds,
});

test('events stay on the linear axis, including colliding and simultaneous markers', () => {
  const times = [0, 2, 5, 5, 5, 5.1, 8, 10];
  const slots = layoutTftEvents(times, 400, 10);
  assert.deepEqual(slots.map(s => s.row), [0, 0, 0, 1, 2, 3, 0, 0]);
  for (const [i, { x }] of slots.entries()) {
    assert.ok(Math.abs(x - (400 * times[i] / 10)) < 1e-9);
  }
  assert.equal(slots[2].x, slots[4].x);
  assert.notEqual(slots[2].row, slots[4].row);
});

test('crowded visible icons stack without horizontal overlap at all tested widths', () => {
  const times = Array.from({ length: 51 }, (_, i) => i / 10);
  for (const width of [300, 500, 1000]) {
    const slots = layoutTftEvents(times, width, 5);
    assert.equal(slots.length, times.length);
    assert.equal(slots[0].x, 0);
    assert.equal(slots.at(-1).x, width);
    assert.ok(slots.every((s, i) => slots.slice(0,i).every(a => s.row !== a.row || s.x - a.x >= tftEventHitSize)));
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

test('the focused rail keeps actual stages and one augment milestone, without treating old highlights as round results', () => {
  const row = (id, label, at, eventType = 'Objective', fields = {}) =>
    ({event:{...event(id,at),label,eventType,...fields}});
  const augment = (id, stage, kind, at) => row(id,stage,at,'Objective',{augment:{stage,kind}});
  const rows = [
    row('stage','Stage 3-2',2), row('duplicate','增幅裝置 (Stage 3-2)',2.1),
    augment('offer','3-2','offered',3), augment('changed','3-2','replacement',4), augment('selected','3-2','selected',5),
    row('shop','shop refresh',6), row('oldResult','回合勝利',6.5,'Kill'),
    row('boundResult','Stage 3-2',7,'TftRoundWin'), row('otherStage','Stage 3-3',8),
    row('lateResult','Stage 3-2',8.5,'TftRoundLoss'), augment('fallback','4-2','offered',10),
    row('uncertain','Stage 3-4',11), row('uncertain-win','Stage 3-4',12,'TftRoundWin'),
    row('uncertain-loss','Stage 3-4',13,'TftRoundLoss'),
  ];
  assert.deepEqual(focusTftTimeline(rows).map(x=>[x.event.id,x.event.roundOutcome]),[
    ['stage','win'],['selected',undefined],['otherStage',undefined],['fallback',undefined],['uncertain',undefined],
  ]);
  assert.equal(rows[0].event.roundOutcome,undefined);
  const gap = [row('before-gap','Stage 5-1',3,'Objective',{sourceOffsetSeconds:4}),
    row('after-gap','Stage 5-1',4,'TftRoundWin',{sourceOffsetSeconds:130})];
  assert.equal(focusTftTimeline(gap)[0].event.roundOutcome,undefined);
  const resultOnly = focusTftTimeline([row('result-only','Stage 6-2',6,'TftRoundLoss')]);
  assert.deepEqual(resultOnly.map(({event})=>[event.label,event.offsetSeconds,event.roundOutcome]),[['Stage 6-2',6,'loss']]);
});

test('a recorded 3-2 augment phase survives missing OCR at the kept video frame', () => {
  const slices = [slice(60, 65, 0, 5, 0), slice(145, 155, 7, 17, 5)];
  const row = (id, stage, offsetSeconds, gameTimeSeconds) => ({
    ...event(id, offsetSeconds, gameTimeSeconds), label: `增幅裝置 (Stage ${stage})`,
  });
  const base = [
    row('missing-cut', '2-1', 6, 120),
    row('3-2', '3-2', 9, 147),
    row('3-2-repeat', '3-2', 10, 148),
    {...event('result', 10.5, 148.5), label:'Stage 3-2', eventType:'TftRoundWin'},
    {...event('stage-only', 11, 149), label:'Stage 4-2'},
  ];
  const replay = events => focusTftTimeline(mapTftReplayEvents(slices, events));
  const fallback = replay(base);
  assert.deepEqual(fallback.filter(({event}) => event.augment).map(({event,sourceOffset}) =>
    [event.augment.stage,event.augment.kind,event.offsetSeconds,sourceOffset]), [['3-2','phase',7,9]]);
  assert.equal(fallback.find(({event})=>event.id==='3-2').event.roundOutcome,'win');
  for (const kind of ['offered','selected']) {
    const reviewed = {...event('reviewed',12),augment:{stage:'3-2',kind}};
    assert.deepEqual(replay([...base,reviewed]).filter(({event})=>event.augment).map(({event})=>event.id), ['reviewed']);
  }
  const outside = {...event('unrecorded-review', 6),augment:{stage:'3-2',kind:'selected'}};
  assert.deepEqual(replay([...base,outside]).filter(({event})=>event.augment).map(({event})=>event.augment.kind), ['phase']);
});

test('settled HUD evidence joins the previous stage without conflating red with loss', () => {
  const row = (id,label,offsetSeconds,eventType='Objective') => ({event:{id,label,offsetSeconds,eventType}});
  const stages = [row('prior','Stage 3-5',10), row('next','Stage 3-6',45)];
  const red = row('red','Stage 3-5',48,'TftRoundNonWin');
  const blue = row('blue','Stage 3-5',49,'TftRoundHudWin');
  const lost = row('lost','Stage 3-5',40,'TftRoundLoss');
  const draw = row('draw','Stage 3-5',42,'TftRoundDraw');
  const annotate = (...extra) => focusTftTimeline([...stages,...extra]).map(({event})=>[event.id,event.roundOutcome]);
  assert.deepEqual(annotate(red), [['prior',undefined],['next',undefined]]);
  assert.deepEqual(annotate(blue), [['prior','win'],['next',undefined]]);
  assert.deepEqual(annotate(red,lost), [['prior','loss'],['next',undefined]]);
  assert.deepEqual(annotate(red,draw), [['prior','draw'],['next',undefined]]);
  assert.deepEqual(annotate(red,lost,draw), [['prior',undefined],['next',undefined]]);
  assert.deepEqual(annotate(blue,draw), [['prior',undefined],['next',undefined]]);
  assert.deepEqual(focusTftTimeline([draw,red]).map(({event})=>event.roundOutcome), ['draw']);
  assert.deepEqual(annotate(red,blue), [['prior',undefined],['next',undefined]]);
  assert.deepEqual(annotate(row('late','Stage 3-5',61,'TftRoundNonWin')), [['prior',undefined],['next',undefined]]);
  assert.deepEqual(focusTftTimeline([stages[1],red]).map(({event})=>event.id), ['next']);
});

test('replay loss needs the original recorded red anchor plus a matching settlement', () => {
  const row = (id,label,offsetSeconds,eventType='Objective') => ({id,label,offsetSeconds,eventType});
  const raw=[row('prior','Stage 2-6',10), row('next','Stage 2-7',30),row('red','Stage 2-6',32,'TftRoundNonWin')];
  const tail = [{stage:'2-6',offsetSeconds:32}];
  const display = rows => focusTftTimeline(rows.map(event=>({event})), 'ranked')[0].event.roundOutcome;
  assert.equal(display(raw),undefined);
  assert.deepEqual(buildTftReplayLossMarkers(tail,raw,()=>false),[]);
  assert.deepEqual(buildTftReplayLossMarkers([{stage:'2-6',offsetSeconds:36}],raw,()=>true),[]);
  const evidence=buildTftReplayLossMarkers(tail,raw,()=>true);
  assert.equal(evidence.length,1);
  assert.equal(display([...raw,...evidence]),'loss');
  assert.equal(display([...raw,...evidence,row('draw','Stage 2-6',29,'TftRoundDraw')]),undefined);
  assert.equal(display([...raw,...evidence,row('blue','Stage 2-6',32,'TftRoundHudWin')]),undefined);
});

test('known Standard queues label witnessed PvE stages, never encounters or carousels', () => {
  const row = (id,offsetSeconds,eventType='Objective') => ({event:{id,label:`Stage ${id}`,offsetSeconds,eventType}});
  const rounds = [row('1-1',1),row('1-2',2),row('1-3',3),row('1-4',4),
    row('2-4',21),row('2-7',25),row('2-7',26,'TftRoundLoss'),row('3-1',30),
    row('4-7',50),row('8-7',80),row('7-7',87,'TftRoundWin')];
  for (const mode of ['normal','ranked']) {
    const timeline = focusTftTimeline(rounds, mode).map(({event})=>event);
    const pve = timeline.filter(event=>event.roundKind==='pve');
    assert.deepEqual(pve.map(event=>event.id), ['1-2','1-3','1-4','2-7','4-7','8-7']);
    assert.ok(pve.every(event=>!event.roundOutcome));
    assert.ok(timeline.every(event=>event.id!=='7-7'), 'do not manufacture a recorded PvE stage');
    assert.equal(pve.find(event=>event.id==='2-7').offsetSeconds,25);
  }
  assert.ok(focusTftTimeline(rounds).every(({event})=>!event.roundKind), 'unknown modes stay unclassified');
});

test('only one icon can follow playback and the clicked icon wins in a same-frame cluster', () => {
  const times = [3, 3, 3.03, 11];
  assert.equal(activeTftEventIndex(times, 3), 0);
  assert.equal(activeTftEventIndex(times, 3, 1), 1);
  assert.equal(activeTftEventIndex(times, 3.03), 2);
  assert.equal(activeTftEventIndex(times, 11, 1), 3);
  assert.equal(activeTftEventIndex(times, 8, 1), -1);
});
