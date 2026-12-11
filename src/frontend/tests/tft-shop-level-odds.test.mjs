import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { levelSampleModel, levelTableScope, observedTierCopies, recoverArchiveSampleLevels,
  referenceUnit, sampleLevelHistogram, set19LevelOdds } from '../src/components/tftShopLevelOdds.ts';
import { levelReceiptFixture } from './fixtures/tft-level-receipts.mjs';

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
