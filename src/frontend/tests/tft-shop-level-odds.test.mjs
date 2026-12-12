import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { highTierLuck, rosterOfferRange, levelSampleModel, levelTableScope, observedTierCopies, recoverArchiveSampleLevels,
  referenceUnit, sampleLevelHistogram, set19LevelOdds } from '../src/components/tftShopLevelOdds.ts';
import { levelReceiptFixture } from './fixtures/tft-level-receipts.mjs';

test('lineup counts each slot once and excludes unlock odds and duplicate IDs', () => {
  const levels = [0,0,0,0,0,0,0,26,0,0,0];
  const mel = { championId:'DA_Mel19', cost:4, offeredCopies:0 };
  const jhin = { championId:'DA_Jhin19', cost:4, offeredCopies:1 };
  const result = rosterOfferRange([mel,jhin],levels,26);
  assert.ok(Math.abs(result.expected - 6) < 1e-9);
  assert.equal(result.verdict,'cold');
  assert.equal(rosterOfferRange([mel,mel],levels,26),null);
  assert.equal(rosterOfferRange([{...mel,championId:'DA_Kayle19'}],levels,26),null);
  assert.equal(rosterOfferRange([mel,jhin],levels,25),null);
});

test('match luck follows observed levels and counts only complete shops, regardless of final picks', () => {
  const levels = [0,0,0,2,0,0,0,6,2,0,0];
  const sample = n => ({ confirmedRerolls:25, sampledRerolls:10, sampledSlots:50,
    priceCoverage:{unmatchedInputRerolls:3}, targets:[
      {championId:'DA_Mel19',cost:4,offeredCopies:n,additionalVisibleCopies:8},
      {championId:'DA_Ziggs19',cost:1,offeredCopies:50-n},
    ] });
  const result = highTierLuck(sample(12), levels);
  assert.equal(result.expected,14.7);
  assert.deepEqual([result.low,result.high,result.actual,result.attempts],[11,19,12,28]);
  assert.equal(result.lowCoverage,true);
  assert.equal(result.verdict,'unlucky');
  assert.equal(highTierLuck(sample(10),levels).verdict,'unlucky');
  assert.equal(highTierLuck(sample(20),levels).verdict,'hot');
  assert.equal(highTierLuck(sample(10),levels.slice(1)),null);
  assert.equal(highTierLuck({...sample(12),sampledSlots:51},levels),null);
  assert.equal(highTierLuck(sample(41),levels),null);
  const {luck,rounds}=levelReceiptFixture();
  assert.equal(highTierLuck(luck,sampleLevelHistogram(luck,recoverArchiveSampleLevels(luck,rounds))).verdict,'limited');
});

test('19.1 rows, 94 exact Riot identities, special legendary prices and unlock flags', () => {
  assert.equal(set19LevelOdds.length,11);
  for(const row of set19LevelOdds) assert.equal(row.reduce((x,y)=>x+y,0),100);
  assert.deepEqual(set19LevelOdds[6],[16,30,43,10,1]);
  const data=JSON.parse(readFileSync(new URL('../../../scripts/tft-reference-source/set19-19.1/reviewed-input.json',import.meta.url)));
  assert.equal(data.champions.length,94);
  const ordinary=[14,13,14,13,8];
  for (const unit of data.champions) {
    const text=unit.locales.en.description;
    const [,price,tier]=/^Shop cost: (\d+) gold\. Tier: (\d+)\./.exec(text).map(Number);
    assert.deepEqual(referenceUnit(unit.id,price),{price,tier,ordinaryCount:/Unlock/.test(text)?null:ordinary[tier-1]},unit.id);
  }
  assert.equal(referenceUnit('DA_Alune19',3),null);
  assert.equal(referenceUnit('Alune',4),null);
});

test('no patch is an explicit reference only; unsupported queues, sets, edited clips or versions cannot borrow it', () => {
  const {luck}=levelReceiptFixture(); const board={setNumber:19};
  assert.equal(levelTableScope(board,'ranked',luck),'reference');
  for (const patch of ['16.24','19.1']) assert.equal(levelTableScope({...board,gamePatch:patch},'normal',luck),'matched');
  for (const patch of ['19.2','', '16.25','today']) assert.equal(levelTableScope({...board,gamePatch:patch},'normal',luck),null);
  for(const queue of [undefined,'double','turbo']) assert.equal(levelTableScope(board,queue,luck),null);
  for(const status of ['unsupportedRules','editedClip',undefined]) assert.equal(levelTableScope(board,'ranked',{...luck,earlierOfferStatus:status}),null);
  assert.equal(levelTableScope({setNumber:18},'ranked',luck),null);
});

test('realistic old cache, no OCR: 4/7 complete at level 7, 20 slots, 2 tier-4 expected versus 0 observed (NOT 2 Alunes)', () => {
  const {luck,rounds}=levelReceiptFixture(), archive=recoverArchiveSampleLevels(luck,rounds);
  assert.deepEqual(archive,[null,null,7,7,7,null,7]);
  const hist=sampleLevelHistogram(luck,archive);
  assert.equal(hist[6],4);
  assert.equal(levelSampleModel(hist,4).expectedCopies,2);
  assert.equal(referenceUnit('DA_Alune19',4).ordinaryCount,null);
  assert.equal(observedTierCopies(luck,4),0);
  assert.equal(luck.targets.find(t=>t.championId==='DA_Alune19').offeredCopies,0);
  const earlier=luck.targets.find(x=>x.championId==='DA_Locke19').earlierOffer;
  const before=sampleLevelHistogram(luck,archive,earlier);
  assert.equal(before[6],3); // exclude hit itself, unread shops, and later samples.
  assert.ok(Math.abs(levelSampleModel(before,4,13).atLeastOne-(1-(1-0.1/13)**15))<1e-12);
});

test('old receipt conflicts, reordered offsets, changed counts, missing anchors and stitched-segment scope fail closed',()=>{
  for (const tamper of [
    (l)=>{for (const t of l.targets) if(t.earlierOffer?.earlierConfirmedRerolls===2) t.earlierOffer=null;},
    (l)=>{l.targets.find(t=>t.earlierOffer?.earlierConfirmedRerolls===3).earlierOffer.earlierCompleteRerolls=0;},
    (l)=>{for (const t of l.targets) if(t.earlierOffer?.earlierConfirmedRerolls===3)t.earlierOffer.firstObservedAtSeconds=6;},
    (l)=>{l.targets.find(t=>t.earlierOffer).earlierOffer.scope='segment';},
    (l)=>{l.sampledRerolls=5;l.sampledSlots=25;},
    (l)=>{l.sampledSlots=10;},
  ]) {
    const {luck,rounds}=levelReceiptFixture(); tamper(luck);
    assert.equal(recoverArchiveSampleLevels(luck,rounds),null);
  }
});

test('do not project a 7→8 stage, duplicate or partial shop, unconfirmed visual or final level into old samples',()=>{
  const {luck,rounds}=levelReceiptFixture();
  assert.equal(sampleLevelHistogram(luck,recoverArchiveSampleLevels(luck,[{...rounds[0],endLevel:8,level:8}])).reduce((a,b)=>a+b),0);
  rounds[0].snapshots.push({...rounds[0].snapshots[2]});
  rounds[0].snapshots[3].cards[0].slot=2;
  rounds[0].snapshots.push({...rounds[0].snapshots[4],offsetSeconds:30});
  assert.equal(sampleLevelHistogram(luck,recoverArchiveSampleLevels(luck,rounds))[6],2);
  assert.equal(observedTierCopies({...luck, targets:luck.targets.slice(3)},4),null);
});

test('new mixed-level histograms use independent products, not mean level, not cost odds times already observed same-tier slots',()=>{
  const {luck}=levelReceiptFixture(), levels=[0,0,0,0,0,0,1,3,0,0,0];
  assert.deepEqual(sampleLevelHistogram({...luck,completeShopLevels:levels},null),levels);
  const estimate=levelSampleModel(levels,4,13);
  assert.ok(Math.abs(estimate.expectedCopies-5*(.1+3*.3)/13)<1e-12);
  assert.ok(Math.abs(estimate.atLeastOne-(1-(1-.1/13)**5*(1-.3/13)**15))<1e-12);
  assert.deepEqual(levelSampleModel([1,0,0,0,0,0,0,0,0,0,0],1),{shops:1,expectedCopies:5,atLeastOne:1});
  assert.deepEqual(levelSampleModel([1,0,0,0,0,0,0,0,0,0,0],5),{shops:1,expectedCopies:0,atLeastOne:0});
  assert.equal(sampleLevelHistogram({...luck,completeShopLevels:[]},[7,7,7,7]),null);
  assert.equal(sampleLevelHistogram({...luck,completeShopLevels:levels.map(n=>n*2)},null),null);
});

import { chaseModel, shopWaves, targetOdds, highlights, simulateBudget, passedOffers, reviewMoments } from '../src/components/tftShopWaves.ts';

const mel = {championId:'DA_Mel19',cost:4};
const ziggs = {championId:'DA_Ziggs19',cost:1};
const goalMel = {championId:mel.championId,owned:2,stars:2};

test('budget simulation reserves copies, caps paid rolls, and never assumes unknown rules', () => {
  const result = simulateBudget(mel,goalMel,true,8,25,50);
  assert.equal(result.rolls,10);
  assert.equal(result.remaining,1);
  assert.ok(Math.abs(result.chance - (1-(1-.3/13)**50)) < 1e-10);
  assert.equal(simulateBudget(mel,goalMel,true,8,25,0).chance,0);
  assert.equal(simulateBudget(mel,goalMel,true,8,3,20).remaining,null);
  assert.equal(simulateBudget(mel,goalMel,false,8,25,20),null);
  assert.equal(simulateBudget(mel,goalMel,true,12,25,20),null);
  assert.equal(simulateBudget(mel,goalMel,true,8,-1,20),null);
});

test('passed targets need direct evidence within the same wave and a matching next roll', () => {
  const catalog = new Map([[mel.championId,mel]]);
  const check = extra => {
    const [w] = shopWaves([roll(1,{slots:Array(5).fill(mel.championId),...extra}),roll(2),roll(3)],scoreTeam);
    return passedOffers(w,[goalMel],catalog);
  };
  assert.equal(check({}).length,0);
  assert.equal(check({nextInput:2,passedSlots:[1],gold:3}).length,0);
  assert.equal(check({nextInput:3,passedSlots:[1]}).length,0);
  assert.deepEqual(check({nextInput:2,passedSlots:[1,1,3],gold:4}).map(x => x.slot),[1,3]);
});

test('verified upgrades and recorded losses can be navigated without shop data', () => {
  const hit = {unitName:'Mel',starLevel:2,offsetSeconds:9,source:'ownedLog'};
  const moments = reviewMoments({replayLosses:[{stage:'4-2',offsetSeconds:22},{stage:'4-1',offsetSeconds:16}],
    shopRounds:[{stage:'3-2',starHits:[hit,{...hit,offsetSeconds:17},{...hit,starLevel:3,source:'estimate'}]}]},[],()=>[],new Map(),
    [{eventType:'TftRoundNonWin',label:'Stage 4-2',offsetSeconds:22}]);
  assert.deepEqual(moments.map(m => [m.kind,m.at]),[['upgrade',9],['loss',22]]);
  const review = {replayLosses:[{stage:'4-2',offsetSeconds:22}]};
  const anchor = {eventType:'TftRoundNonWin',label:'Stage 4-2',offsetSeconds:22};
  assert.deepEqual(reviewMoments(review,[],()=>[],new Map()),[]);
  assert.deepEqual(reviewMoments(review,[],()=>[],new Map(),[anchor],n => n < 22),[]);
  assert.deepEqual(reviewMoments(review,[],()=>[],new Map(),[{...anchor,label:'Stage 4-1'}]),[]);
});
const lineup = [mel,...['Leona','Garen','Yone'].map(name => ({championId:'DA_'+name+'19',cost:4}))];
const teamModel = chaseModel({targets:lineup,playedChampionIds:lineup.map(u=>u.championId)},null,[]);
const scoreTeam = samples => teamModel.score(samples,()=>teamModel.defaults(0));
const roll = (input, extra = {}) => ({input,seen:input+.3,stage:'4-2',segment:1,level:8,
  slots:Array(5).fill(ziggs.championId), ...extra});

test('waves use confirmed inputs, split on boundaries, and never infer a missing price', () => {
  const data = [roll(1,{price:2}),roll(1),roll(9,{price:0}),roll(17),roll(25.1),
    roll(26,{level:9}),roll(27,{level:9}),roll(28,{segment:2}),roll(29,{segment:2}),roll(30,{stage:'4-3'})];
  const waves = shopWaves(data,scoreTeam);
  assert.equal(waves.length,1);
  const [w] = waves;
  assert.deepEqual([w.key,w.end,w.gold,w.paid,w.free,w.unknown],[1000,17,2,1,1,1]);
  assert.equal(w.score.verdict,'limited');
  assert.deepEqual([...highlights(waves)],[[1000,['costliest']]]);
});

test('starting copies, incomplete slots, unsupported modes and never seen ordinary targets', () => {
  const [wave] = shopWaves([roll(1),roll(2),roll(3,{slots:[mel.championId,null,null,null,null]})],scoreTeam);
  const goal = {championId:mel.championId,owned:7,stars:3};
  const result = targetOdds(wave,mel,goal,true);
  const p = .30/13;
  assert.equal(result.needed,2);
  assert.equal(result.offers,0);
  assert.equal(result.extra,1);
  assert.ok(Math.abs(result.expected - 10*p)<1e-10);
  assert.ok(Math.abs(result.chance - (1-(1-p)**10-10*p*(1-p)**9))<1e-10);
  assert.equal(targetOdds(wave,mel,goal,false),null);
  assert.equal(targetOdds(wave,{...mel,championId:'DA_Kayle19'},goal,true),null);
  assert.equal(targetOdds(wave,mel,{...goal,owned:9},true),null);
});

test('best and most expensive wave share one link, unknown levels never contribute to ranking', () => {
  const waves=shopWaves(Array.from({length:10},(_,i) => i+1)
    .flatMap(n => [roll(n),roll(10+n,{level:9,price:2,slots:Array(5).fill(mel.championId)}),
      roll(20+n,{level:null})]),scoreTeam);
  assert.equal(waves.length,3);
  assert.equal(waves[2].score,null);
  assert.deepEqual([...highlights(waves)],[[11000,['costliest','best']],[1000,['worst']]]);
  const timeline = reviewMoments({},waves,()=>[],new Map());
  assert.equal(timeline.length,2);
  assert.equal(timeline[1].secondary,'best');
});

test('short or sparse waves may show a spend highlight, but cannot be ranked as lucky', () => {
  const rolls=Array.from({length:10},(_,i) => roll(30+i));
  const sparse=Array.from({length:21},(_,i) => roll(60+i,{slots:Array(5).fill(i<10 ? mel.championId : null)}));
  const waves=shopWaves([roll(1,{price:2}),roll(2),roll(3),...rolls,...sparse],scoreTeam);
  assert.equal(waves[0].score.verdict,'limited');
  assert.equal(waves[2].score.verdict,'hot');
  assert.deepEqual([...highlights(waves)],[[1000,['costliest']]]);
  for(const invalid of [{stage:''},{seen:NaN},{seen:1}])
    assert.deepEqual(shopWaves([roll(1),roll(2,invalid),roll(3)],scoreTeam),[]);
});

test('one-cost three-star chase and normal two-star front line stop independently', () => {
  const model = chaseModel({targets:[mel,ziggs]}, {units:[{...mel,stars:2},{...ziggs,stars:3}]}, [
    {starHits:[
      {unitName:ziggs.championId,starLevel:2,source:'ownedLog',offsetSeconds:1},
      {unitName:mel.championId,starLevel:2,source:'ownedHudFeed',offsetSeconds:2},
      {unitName:ziggs.championId,starLevel:3,source:'unknown',offsetSeconds:2},
      {unitName:ziggs.championId,starLevel:3,source:'ownedLog',offsetSeconds:3},
    ]},
  ]);
  const goals = model.defaults(0);
  assert.deepEqual(goals.map(g=>g.stars),[3,2]);
  assert.deepEqual(model.defaults(2),[goals[0]]);
  assert.deepEqual(model.defaults(3),[]);
  const result = model.score([roll(1),roll(2),roll(3)],()=>goals);
  assert.equal(result.shops,2);
  assert.equal(result.actual,10);
  assert.deepEqual(result.breakdown.map(r => [r.unit.championId,r.stars,r.shops,r.actual]),
    [[ziggs.championId,3,2,10],[mel.championId,2,1,0]]);
  const [wave] = shopWaves([roll(1),roll(2),roll(3)],scoreTeam);
  const odds = targetOdds(wave,ziggs,goals[0],true,model.active);
  assert.equal(odds.shops,2);
  assert.equal(odds.offers,10);
  assert.ok(Math.abs(result.expected - 5*(.15/14*2+.30/13)) < 1e-9);
});

test('low-cost target offers can rate hot without high tiers and cold with only high tiers', () => {
  const model = chaseModel({targets:[mel,ziggs],playedChampionIds:[ziggs.championId]},null,[]);
  const goals = model.defaults(0);
  assert.equal(goals[0].stars,2);
  const rolls = Array.from({length:24},(_,i)=>roll(i,{level:5,slots:Array(5).fill(mel.championId)}));
  const cold = model.score(rolls,()=>goals);
  assert.equal(cold.verdict,'cold');
  assert.ok(Math.abs(cold.expected-120*.45/14)<1e-9);
  const low = rolls.map(d=>({...d,slots:[ziggs.championId,...Array(4).fill('DA_Olaf19')]}));
  assert.equal(model.score(low,()=>[...goals,...goals]).verdict,'hot');
  assert.equal(model.score(low,()=>[{...goals[0],championId:mel.championId}]).actual,0);
  assert.equal(model.score([roll(1,{slots:[null,...Array(4).fill(ziggs.championId)]})],()=>goals),null);
  assert.equal(model.score(low,()=>[]),null);
});

test('all confirmed losses are navigable once, excluding conflicted and unverified rounds', () => {
  const event = (stage,offsetSeconds,eventType='TftRoundNonWin') => ({label:'Stage '+stage,offsetSeconds,eventType});
  const events = [event('2-1',12),event('2-2',22),event('2-3',32),event('2-5',52),
    event('2-3',31,'TftRoundDraw'),event('2-6',62,'TftRoundLoss'),event('2-6',63,'TftRoundLoss')];
  const review = {replayLosses:events.slice(0,3).map(e=>({stage:e.label.slice(6),offsetSeconds:e.offsetSeconds}))};
  assert.deepEqual(reviewMoments(review,[],()=>[],new Map(),events).map(m=>[m.stage,m.at]),
    [['2-1',12],['2-2',22],['2-6',62]]);
});
