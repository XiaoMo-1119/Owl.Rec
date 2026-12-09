// Maintainer audit of an official downloaded snapshot; normal tests are offline.
// From frontend: node --experimental-strip-types tests/audit-set19-trait-catalog.mjs <snapshot-directory>
// Save the fixture's exact Data Dragon URLs as riot-en_US.json, riot-zh_TW.json, riot-zh_CN.json.
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFileSync, statSync } from 'node:fs';
import { resolve } from 'node:path';
import { set19EffectDetails } from '../src/components/tftSet19EffectDetails.ts';

const inventory = JSON.parse(readFileSync(new URL('./fixtures/riot-tft-traits-16.24.1.json', import.meta.url), 'utf8'));
const folder = process.argv[2];
if (!folder || process.argv.length !== 3) throw new Error('Pass one directory containing the three pinned Riot snapshots.');
for (const [locale, hash] of Object.entries(inventory.sha256)) {
  const path = resolve(folder, 'riot-' + locale + '.json');
  const stat = statSync(path);
  assert.ok(stat.isFile() && stat.size > 0 && stat.size < 32 * 1024);
  const bytes = readFileSync(path);
  assert.equal(createHash('sha256').update(bytes).digest('hex'), hash, inventory.source.replace('{locale}', locale));
  const payload = JSON.parse(bytes);
  assert.equal(payload.type, 'tft-trait');
  assert.equal(payload.version, inventory.dataDragonVersion);
  assert.deepEqual(Object.keys(payload.data).sort(), inventory.ids);
  for (const id of inventory.ids) {
    assert.equal(payload.data[id].id, id);
    assert.ok(typeof payload.data[id].name === 'string' && payload.data[id].name.trim());
  }
}
assert.deepEqual(Object.keys(set19EffectDetails).sort(), inventory.ids);
console.log(`Riot Data Dragon ${inventory.dataDragonVersion} / TFT ${inventory.patch}: ${inventory.ids.length} effects, exact IDs in all three pinned locales.`);
