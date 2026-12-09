import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdtemp, readFile, rmdir, unlink, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { buildReviewedInput, plainText, verifyPatchEvidence } from './build-set19-19.1.mjs';

const expectedSha = '4c9f275440c509285a5f8f1b50264a7c56a2275b35c4e8ce30d72907ec49714c';
const checkedIn = await readFile(new URL('./set19-19.1/reviewed-input.json', import.meta.url));
const reviewed = JSON.parse(checkedIn);

test('preserves the client-family evidence separately from the Data Dragon build', async () => {
  await verifyPatchEvidence(); // archived independently obtained first-party PC registry responses
  assert.equal(reviewed.gamePatch, '19.1'); assert.equal(reviewed.setNumber, 19);
  assert.equal(reviewed.compatibility.traitsSource, 'riot-tft-set19-19.1-dec8');
  assert.match(reviewed.compatibility.championsSource, /16\.24\.1/);
  assert.equal(createHash('sha256').update(checkedIn).digest('hex'), expectedSha);
});

test('contains complete localized entries without commands, URLs, markup or unresolved template values', () => {
  assert.equal(reviewed.champions.length, 94); assert.equal(reviewed.augments.length, 345);
  for (const group of [reviewed.champions, reviewed.augments]) {
    assert.equal(new Set(group.map(x => x.id.toLowerCase())).size, group.length);
    for (const { locales } of group) {
      assert.deepEqual(Object.keys(locales).sort(), ['en', 'zh-CN', 'zh-TW']);
      for (const copy of Object.values(locales)) {
        assert.equal(plainText(copy.name), copy.name);
        assert.equal(plainText(copy.description), copy.description);
      }
    }
  }
  assert.equal(reviewed.champions.filter(x => x.locales.en.description.includes('Unlock ')).length, 32);
});

test('preserves the 7-gold/tier-5 distinction and exact Riot unlock data for Smeech', () => {
  const smeech = reviewed.champions.find(x => x.id === 'DA_Smeech19').locales;
  assert.equal(smeech['zh-TW'].name, '斯米奇');
  assert.match(smeech.en.description, /Shop cost: 7 gold\. Tier: 5\./);
  assert.match(smeech.en.description, /Minimum player level: 9\./);
  assert.match(smeech.en.description, /Checked after combat\./);
  assert.match(smeech.en.description, /Activate 9 or more non-unique traits\./);
  const rakan = reviewed.champions.find(x => x.id === 'DA_Rakan19').locales;
  assert.match(rakan.en.description, /relationship not specified/);
  assert.match(rakan.en.description, /Win 4 combats.+Lose 3 combats/);
});

test('keeps the ordinary and plus augment identities separate, using Riot’s exact spellings', () => {
  const original = reviewed.augments.find(x => x.id === 'DA_AllThatShimmers');
  const plus = reviewed.augments.find(x => x.id === 'DA_AllThatShimmers+');
  assert.equal(original.locales.en.name, 'All That Shimmers'); assert.equal(plus.locales.en.name, 'All That Shimmers+');
  assert.notEqual(plus.locales.en.description, original.locales.en.description);
  const recurring = reviewed.augments.find(x => x.id === 'DA_18_FOURcing');
  assert.equal(recurring.locales.en.name, 'FOURcing'); // a prefix is not proof an augment is unavailable in Set 19
});

test('removes only reviewed decorative markup and preserves localized adjacent text/numbers', () => {
  assert.equal(plainText('One.\r\n\r\n<rules>Keep 12%.</>', { rules: true }), 'One. Keep 12%.');
  assert.equal(plainText('讓<img id="Icon.Glitterbomb"/>超流行施放 10 次。', { icons: true }), '讓超流行施放 10 次。');
  for (const value of ['<script>x</script>', '<img id="Icon.WithoutKnownText"/>', '1 @Value@', '2 {n}', 'https://example.test', 'xx\u2028yy', 'x\u0000y', ''])
    assert.throws(() => plainText(value, { icons: true, rules: true }));
});

test('modified even by one byte: refuses before admitting any source row', async () => {
  const dir = await mkdtemp(join(tmpdir(), 'owl-tft-seed-'));
  const file = join(dir, 'en_US-tft-champion.json');
  // Same byte count, deliberately not the reviewed official file.
  await writeFile(file, Buffer.alloc(14926, 0x20), { flag: 'wx' });
  try { await assert.rejects(buildReviewedInput(dir), /SHA-256 changed/); }
  finally { await unlink(file); await rmdir(dir); } // only our single file and empty directory
});

test('optional pinned raw cache regenerates the exact checked-in bytes', {
  skip: !process.env.OWL_TFT_REFERENCE_SOURCE_CACHE,
}, async () => {
  const data = await buildReviewedInput(process.env.OWL_TFT_REFERENCE_SOURCE_CACHE);
  assert.deepEqual(Buffer.from(JSON.stringify(data, null, 2) + '\n', 'utf8'), checkedIn);
});
