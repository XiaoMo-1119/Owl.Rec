// Offline by default. Only --download requests Riot's exact public CDN files.
// This is a reviewed source recipe, not a live updater, gameplay reader or signer.
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const here = fileURLToPath(new URL('./set19-19.1/', import.meta.url));
const stockFixture = new URL('../../src/frontend/tests/fixtures/riot-tft-traits-16.24.1.json', import.meta.url);
const lock = JSON.parse(await readFile(join(here, 'source-lock.json'), 'utf8'));
const locales = { en: 'en_US', 'zh-TW': 'zh_TW', 'zh-CN': 'zh_CN' };
const kinds = ['tft-champion', 'tft-unlockable', 'tft-augments', 'tft-trait'];
const kindsWithCounts = { 'tft-champion': 94, 'tft-unlockable': 32, 'tft-augments': 345, 'tft-trait': 50 };
const publicBuild = '16.24.1';
const gamePatch = '19.1';
const setNumber = 19;
const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');
const strictKeys = (item, keys, label) => assert.deepEqual(Object.keys(item).sort(), [...keys].sort(), label);
const sorted = value => Object.keys(value).sort();
const keyFor = (locale, kind) => locale + '-' + kind + '.json';
const rows = (ids, build) => ids.map(id => ({ id, locales: Object.fromEntries(
  Object.entries(locales).map(([lang, locale]) => [lang, build(id, lang, locale)])) }));
const inventory = Object.values(locales).flatMap(locale => kinds.map(kind => ({ locale, kind })))
  .concat({ locale: 'en_US', kind: 'tft-stage-round-data' });
const digestFor = (bytes, expected, label) => {
  assert.equal(bytes.length, expected.bytes, label + ' byte length changed');
  assert.equal(sha256(bytes), expected.sha256, label + ' SHA-256 changed');
};

// Strip only the formatting actually reviewed in this exact source snapshot.
// Decorative icons sit next to their localized text, not in place of it.
// Reject new/unknown markup or unresolved placeholders rather than guessing.
export function plainText(value, { rules = false, icons = false } = {}) {
  assert.equal(typeof value, 'string', 'expected localized text');
  let s = value;
  if (rules) s = s.replace(/<(?:Rules|rules|Keyword)>|<\/>/g, '');
  if (icons) s = s.replace(/<img id="Icon\.(?:TrueDamage|KDA|Heartsteel|Prodigy|OceanSong|Renegade|IonicSpark|Hitmaker|Pentakill|Swiftstriker|Glitterbomb|Virtuoso|Trickshot|Collab|Demonvision|Slayer|Juggernaut)"\/>/g, '');
  s = s.replace(/[\t\r\n ]+/g, ' ').trim();
  assert.ok(s && !/[<>{}@\p{Cc}\p{Cf}\p{Zl}\p{Zp}\uFFFD]|%[a-z]:|\b(?:https?:|javascript:|data:|www\.)/iu.test(s),
    'unsafe, unresolved or empty localized text');
  return s;
}

// Only public release metadata is retained. Raw bytes are locked even though
// the public channel listing is inherently mutable (it is NOT a build input at run time).
export async function verifyPatchEvidence() {
  assert.equal(lock.schema, 1);
  assert.equal(lock.setNumber, setNumber);
  assert.equal(lock.clientFamily, gamePatch);
  assert.equal(lock.dataDragonBuild, publicBuild);
  assert.equal(lock.revision, 1);
  strictKeys(lock.registries, ['TW2', 'NA1'], 'expected two Windows registry snapshots');
  strictKeys(lock.files, inventory.map(({ locale, kind }) => keyFor(locale, kind)), 'incomplete locked Riot inventory');
  for (const region of Object.keys(lock.registries)) {
    const file = 'riot-pc-live-' + region + '.snapshot.json';
    const bytes = await readFile(join(here, file));
    digestFor(bytes, lock.registries[region], file);
    const { releases } = JSON.parse(bytes);
    // NA1's observed registry no longer lists the Dec 1 launch build. Both
    // regional registries independently return the same Dec 8 Windows build.
    for (const { releaseId, fullBuild, created } of (region === 'TW2'
      ? [lock.windowsClientEvidence.launch, lock.windowsClientEvidence.dec8]
      : [lock.windowsClientEvidence.dec8])) {
      const { release, download } = releases.find(x => x.release.id === releaseId) ?? {};
      assert.equal(release?.product, 'teamfighttactics', 'missing Riot PC release');
      assert.equal(release.created_at, created);
      const label = key => release.labels[key].values;
      assert.deepEqual(label('BuildRecipesPackage'), ['Set19']);
      assert.deepEqual(label('Target'), ['Client']);
      assert.deepEqual(label('Patchline'), ['live']);
      assert.deepEqual(label('Platform'), ['Win64']);
      assert.equal(fullBuild.split('.').slice(0, 2).join('.'), gamePatch);
      assert.deepEqual(label('riot:artifact_id'), ['rls-' + fullBuild + '.Set19.Shipping.live.windows.client']);
      assert.equal(download.url, 'https://teamfighttactics.secure.dyn.riotcdn.net/channels/public/releases/' + releaseId + '.manifest');
    }
  }
}

// Buffer only the pre-reviewed number of bytes; no redirect, credentials,
// generic source URL, execution or binary downloads.
async function getOfficialBytes(locale, kind, expected) {
  const url = 'https://ddragon.leagueoflegends.com/cdn/' + publicBuild + '/data/' + locale + '/' + kind + '.json';
  const response = await fetch(url, { redirect: 'error', signal: AbortSignal.timeout(30000) });
  assert.equal(response.status, 200, 'HTTP ' + response.status + ': ' + url);
  const chunks = []; let length = 0;
  for await (const chunk of response.body) {
    length += chunk.length;
    assert.ok(length <= expected.bytes, 'oversized source: ' + url);
    chunks.push(chunk);
  }
  const bytes = Buffer.concat(chunks);
  digestFor(bytes, expected, url);
  return bytes;
}

async function download(cache) {
  await verifyPatchEvidence();
  await mkdir(cache); // Refuse to overwrite any existing directory or file.
  const files = await Promise.all(inventory.map(async ({ locale, kind }) => {
    const name = keyFor(locale, kind);
    return [name, await getOfficialBytes(locale, kind, lock.files[name])];
  }));
  for (const [name, bytes] of files) await writeFile(join(cache, name), bytes, { flag: 'wx' });
  console.log('Downloaded and verified ' + files.length + ' public Riot JSON files for Data Dragon ' + publicBuild + '.');
}

// These labels are Owl.Rec UI wording; names/condition text come from Riot's
// matching locale. We never derive a shop price from tier. Smeech is 7g, tier 5.
const wording = {
  en: {
    shop: (cost, tier) => 'Shop cost: ' + cost + ' gold. Tier: ' + tier + '.',
    level: n => 'Minimum player level: ' + n + '.',
    combat: 'Checked after combat.',
    conditions: 'Unlock condition:', entries: 'Unlock entries (relationship not specified in the export):',
  },
  'zh-TW': {
    shop: (cost, tier) => '商店售價：' + cost + ' 金幣。階級：' + tier + '。',
    level: n => '玩家至少需達 ' + n + ' 等。',
    combat: '戰鬥結束後判定。',
    conditions: '解鎖條件：', entries: '解鎖條目（資料未說明需擇一或全部達成）：',
  },
  'zh-CN': {
    shop: (cost, tier) => '商店售价：' + cost + ' 金币。阶级：' + tier + '。',
    level: n => '玩家至少需达到 ' + n + ' 级。',
    combat: '战斗结束后判定。',
    conditions: '解锁条件：', entries: '解锁条目（数据未说明需选择一项或全部达成）：',
  },
};

function championText(id, lang, locale, boards) {
  const hero = boards[locale]['tft-champion'][id];
  const en = boards.en_US['tft-champion'][id];
  const unlock = boards[locale]['tft-unlockable'][id];
  const canonical = boards.en_US['tft-unlockable'][id];
  assert.equal(hero.cost, en.cost); assert.equal(hero.tier, en.tier);
  assert.ok(Number.isSafeInteger(hero.cost) && hero.cost >= 1 && hero.cost <= 7);
  assert.ok(Number.isSafeInteger(hero.tier) && hero.tier >= 1 && hero.tier <= 5);
  const w = wording[lang];
  const lines = [w.shop(hero.cost, hero.tier)];
  if (unlock) {
    for (const key of ['requiredPlayerLevel', 'requiresPostCombatUnlock', 'fieldInCombat']) assert.equal(unlock[key], canonical[key]);
    assert.ok(Number.isSafeInteger(unlock.requiredPlayerLevel) && unlock.requiredPlayerLevel >= 0 && unlock.requiredPlayerLevel <= 10);
    assert.equal(typeof unlock.fieldInCombat, 'boolean'); assert.equal(typeof unlock.requiresPostCombatUnlock, 'boolean');
    assert.ok(unlock.conditions.length && unlock.conditions.length === canonical.conditions.length);
    if (unlock.requiredPlayerLevel > 0) lines.push(w.level(unlock.requiredPlayerLevel));
    if (unlock.requiresPostCombatUnlock) lines.push(w.combat);
    const detail = unlock.conditions.map((c, i) => {
      assert.equal(c.name, canonical.conditions[i].name); assert.equal(c.requiredValue, canonical.conditions[i].requiredValue);
      return plainText(c.description, { icons: true });
    });
    const separator = lang === 'en' ? ' ' : '';
    lines.push((detail.length === 1 ? w.conditions : w.entries) + separator + detail.join(' / '));
  }
  return { name: plainText(hero.name), description: lines.join(lang === 'en' ? ' ' : '') };
}

export async function buildReviewedInput(cache) {
  await verifyPatchEvidence();
  const boards = Object.fromEntries(Object.values(locales).map(x => [x, {}]));
  for (const { locale, kind } of inventory) {
    const name = keyFor(locale, kind);
    const bytes = await readFile(join(cache, name)); digestFor(bytes, lock.files[name], name);
    const doc = JSON.parse(bytes);
    assert.equal(doc.version, publicBuild, name + ' wrong embedded version');
    assert.equal(doc.type, kind === 'tft-augments' ? 'tft-augment' : kind, name + ' wrong document type');
    if (kind === 'tft-stage-round-data') {
      assert.ok(Object.hasOwn(doc.data, 'Standard19'), 'missing Riot evidence of Set 19');
      continue;
    }
    assert.equal(Object.keys(doc.data).length, kindsWithCounts[kind], name + ' wrong inventory');
    if (kind !== 'tft-unlockable') for (const [key, row] of Object.entries(doc.data)) {
      assert.equal(row.id, key); // Don't normalize, infer or silently merge distinct IDs.
      assert.ok((kind === 'tft-augments' ? /^[A-Za-z0-9_]+\+?$/ : /^[A-Za-z0-9_]+$/).test(key));
    }
    boards[locale][kind] = doc.data;
  }
  const ids = Object.fromEntries(kinds.map(k => [k, sorted(boards.en_US[k])]));
  for (const locale of Object.values(locales)) for (const kind of kinds)
    assert.deepEqual(sorted(boards[locale][kind]), ids[kind], kind + ': missing or foreign locale ID');
  for (const id of ids['tft-unlockable']) assert.ok(Object.hasOwn(boards.en_US['tft-champion'], id), 'no exact champion for unlock: ' + id);
  const fixture = JSON.parse(await readFile(stockFixture, 'utf8'));
  assert.equal(fixture.dataDragonVersion, publicBuild);
  assert.equal(fixture.patch, gamePatch);
  assert.deepEqual([...fixture.ids].sort(), ids['tft-trait'], 'curated trait ID inventory mismatch');
  for (const locale of Object.values(locales)) assert.equal(fixture.sha256[locale], lock.files[keyFor(locale, 'tft-trait')].sha256);
  return {
    setNumber, gamePatch, revision: lock.revision,
    compatibility: {
      traitsSource: 'riot-tft-set19-19.1-dec8',
      clientPatchEvidence: 'Riot Patchsieve live-TW2: Set19 Windows client EB87D6806DA5CAAB (19.1.0.6056524; 2026-12-01) and 8BF1C30520823093 (19.1.0.6110175; 2026-12-08); live-NA1 independently lists the Dec 8 build. Archived public responses and hashes in source-lock.json. 19.1 is a client family, not proof of a recording’s exact hotfix; 16.24 is not an alias.',
      championsSource: 'Riot Data Dragon 16.24.1/en_US,zh_TW,zh_CN: tft-champion.json (94 names and separate cost/tier); tft-unlockable.json (32 exact-ID unlock entries). Formatting labels are Owl.Rec; no champion abilities or inferred values. See source-lock.json.',
      augmentsSource: 'Riot Data Dragon 16.24.1/en_US,zh_TW,zh_CN: all 345 IDs in the live-set tft-augments.json, including published trailing +; only reviewed rich-text formatting removed. This is static reference text, not a recording observation. See source-lock.json.',
      reviewed: true,
    },
    champions: rows(ids['tft-champion'], (id, lang, locale) => championText(id, lang, locale, boards)),
    augments: rows(ids['tft-augments'], (id, _lang, locale) => {
      const a = boards[locale]['tft-augments'][id];
      return { name: plainText(a.name), description: plainText(a.description, { rules: true }) };
    }),
  };
}

async function main(args) {
  if (args.length === 2 && args[0] === '--download') return download(resolve(args[1]));
  if (args.length === 3 && args[0] === '--build') {
    assert.ok(args[2].endsWith('.json'), 'expected a new JSON output file');
    const doc = await buildReviewedInput(resolve(args[1]));
    const bytes = Buffer.from(JSON.stringify(doc, null, 2) + '\n', 'utf8');
    await writeFile(resolve(args[2]), bytes, { flag: 'wx' });
    console.log('Unsigned reviewed authoring input: 94 champions, 32 exact unlock links, 345 augments, three locales. SHA-256 ' + sha256(bytes));
    return;
  }
  throw new Error('Usage: node scripts/tft-reference-source/build-set19-19.1.mjs --download NEW_CACHE | --build CACHE NEW_INPUT.json');
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href)
  main(process.argv.slice(2)).catch(e => { console.error(e.message); process.exitCode = 1; });
