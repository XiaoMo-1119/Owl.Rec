import test from 'node:test';
import assert from 'node:assert/strict';
import { createTftContentStore, findContentTrait, indexTftContent, tftContentKey } from '../src/components/tftContentReference.ts';

const key = {setNumber:19,gamePatch:'16.24'};
const pack = revision => ({
  schema:1,channel:'owlrec-tft-reference-v1',...key,revision,
  traits:[{id:'DA_Sample19',locales:{en:{description:'New reference',breakpoints:[2,4]}}}],
  champions:[{id:'DA_Unit19',locales:{en:{name:'Display name',description:'Ability'}}}],
  augments:[{id:'DA_Card',locales:{en:{name:'Augment',description:'Reference'}}}],
});
const turn = () => new Promise(done => setImmediate(done));

test('requires canonical recorded set and patch rather than an alias or latest', () => {
  assert.deepEqual(tftContentKey(19,'16.24'),key);
  for (const patch of [null, undefined, '', 'latest', '16.24.1', '16.0','016.24','16.024','16.24\n',' 16.24',19.1]) {
    assert.equal(tftContentKey(19,patch),null,String(patch));
  }
  for (const set of [null, undefined, '19', 0, 19.5, 1000]) assert.equal(tftContentKey(set,'16.24'),null);
});
test('refuses mismatched set, patch or protocol and only finds the exact identifier and locale', () => {
  const value=pack(1), result=indexTftContent(value,key);
  assert.equal(findContentTrait(result,'DA_Sample19','en').description,'New reference');
  assert.equal(findContentTrait(result,'da_sample19','en'),null);
  assert.equal(findContentTrait(result,'DA_Sample19','zh-TW'),null);
  assert.equal(result.champions.get('DA_Unit19').en.name,'Display name');
  for (const bad of [{setNumber:18},{gamePatch:'16.25'},{schema:2},{channel:'helper-v2'},{revision:-1},{traits:[value.traits[0],value.traits[0]]}]) {
    assert.equal(indexTftContent({...value,...bad},key),null);
  }
});
test('shares work, never serves a different patch, ignores stale in-flight reads, releases on unmount', async () => {
  const reads=[], events=[], stops=[];
  const store=createTftContentStore(scope => new Promise(resolve => reads.push({scope,resolve})),
    (scope,changed)=>{events.push(changed); return ()=>stops.push(scope);});
  let count=0;
  const first=store.subscribe(key,()=>count++),second=store.subscribe({...key},()=>count++);
  store.subscribe(null,()=>assert.fail('unknown scope cannot be notified'));
  assert.equal(reads.length,1);
  events[0]();
  reads[1].resolve(pack(2)); await turn();
  assert.equal(store.get(key).revision,2);
  reads[0].resolve(pack(1)); await turn();
  assert.equal(store.get(key).revision,2);
  assert.equal(store.get({...key,gamePatch:'16.25'}),null);
  assert.equal(count,2);
  first(); assert.equal(stops.length,0);
  events[0](); reads[2].resolve(null); await turn();
  assert.equal(store.get(key),null);
  second(); assert.equal(stops.length,1);
  const off=store.subscribe(key,()=>{});
  assert.equal(reads.length,4);
  off(); reads[3].resolve(pack(3)); await turn(); assert.equal(store.get(key),null);
});
