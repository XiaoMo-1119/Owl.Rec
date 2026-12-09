import test from 'node:test';
import assert from 'node:assert/strict';
import { englishTftPlacement, getRecordedTftPlacement } from '../src/utils/tftRecordedPlacement.ts';

const result = (label, eventType='MissionEnd') => ({ eventType, label });
const tft = (...events) => ({ gameId:'tft', title:'Custom 第 1 名', metadata:{result:'Win'}, events });

test('Library rank recognizes only the exact persisted TFT match-end records', () => {
  for (let n=1; n<=8; n++) {
    const label = `第 ${n} 名${n<=4?' · 前四勝出':''}`;
    assert.equal(getRecordedTftPlacement([tft(result(label))]), n);
    assert.equal(getRecordedTftPlacement([tft(result(label,'Objective'))]), undefined);
  }
  for (const label of ['第 6 名\n','對局結束','第 1 名','第 6 名 · 前四勝出','第 9 名','6th place','前四勝出','勝利'])
    assert.equal(getRecordedTftPlacement([tft(result(label))]), undefined);
  assert.equal(getRecordedTftPlacement([tft()]), undefined);
  assert.equal(getRecordedTftPlacement([{...tft(result('第 6 名')),gameId:'lol'}]), undefined);
});

test('same-match sources preserve agreeing rank and conflicts do not pick a result', () => {
  const sixth=tft(result('第 6 名'));
  assert.equal(getRecordedTftPlacement([tft(),sixth]),6);
  assert.equal(getRecordedTftPlacement([tft(),sixth,sixth]),6);
  assert.equal(getRecordedTftPlacement([tft(),sixth,tft(result('第 7 名'))]),undefined);
  assert.deepEqual([1,2,3,4,5,6,7,8].map(englishTftPlacement),['1st','2nd','3rd','4th','5th','6th','7th','8th']);
});
