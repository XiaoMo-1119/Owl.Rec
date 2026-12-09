import test from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { getTftTraitReference } from '../src/frontend/src/components/tftOfficialTraitReference.ts';

test('offline export retains all reviewed localized tiers, notes, and original hotfix meaning', async () => {
  const root = fileURLToPath(new URL('../', import.meta.url));
  const tmp = await mkdtemp(path.join(os.tmpdir(), 'owl-tft-curated-'));
  try {
    const target = path.join(tmp, 'traits.json');
    const run = () => spawnSync(process.execPath, ['--experimental-strip-types', 'scripts/export-tft19-reference-traits.mjs', target], {cwd:root, encoding:'utf8'});
    const result = run();
    assert.equal(result.status, 0, result.stderr);
    assert.notEqual(run().status, 0, 'must not overwrite output');
    const bytes = await readFile(target);
    const pack = JSON.parse(bytes);
    assert.equal(pack.source, 'riot-tft-set19-19.1-dec8');
    assert.equal(new Set(pack.traits.map(t => t.id)).size, 50);
    let hotfixCount = 0;
    for (const {id,locales} of pack.traits) {
      for (const locale of ['en','zh-TW','zh-CN']) {
        const original = getTftTraitReference(id,locale,19);
        const copy = structuredClone(locales[locale]);
        if (original.effects.dec8) {
          hotfixCount++;
          assert.match(copy.effects.notes.pop().text, /Dec 8|12\/8/);
        }
        const {dec8, ...effects} = original.effects;
        assert.deepEqual(copy, {description: original.description, breakpoints: original.breakpoints ?? [], effects});
      }
    }
    assert.equal(hotfixCount, 5 * 3);
    const builder = await readFile(path.join(root, 'scripts/TftReferenceStage/OfflineAssembly.cs'), 'utf8');
    const pinned = builder.match(/CuratedExportSha256 = "([0-9A-F]{64})"/)?.[1];
    assert.equal(createHash('sha256').update(bytes).digest('hex').toUpperCase(), pinned);
  } finally { await rm(tmp, {recursive:true, force:true}); }
});
