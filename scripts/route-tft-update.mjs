import { execFileSync } from 'node:child_process';
import { pathToFileURL } from 'node:url';
import { resolve } from 'node:path';
import { readFileSync } from 'node:fs';

const optionalUi = new Set(JSON.parse(readFileSync(new URL('../src/frontend/tft-ui-feature-files.json', import.meta.url), 'utf8'))
  .map(file => 'src/frontend/src/components/' + file));
optionalUi.add('src/frontend/tft-ui-package.css');

const referenceInput = /^scripts\/tft-reference-source\/set[1-9][0-9]*-[1-9][0-9]*\.[1-9][0-9]*\/(?:reviewed-input\.json|source-lock\.json|riot-pc-live-[A-Z0-9]+\.snapshot\.json)$/;
const nativeImplementation = /^src\/OwlRec\.Plugin\.TftAugments\/Tft(?:Augment|Shop|Comp|Smitch|Trait|FinalBoard|HiddenTrait|OwnedUpgrade|Postgame|OptionalCapture)[A-Za-z.]*\.cs$/;
const nativeBoundaries = new Set(['TftAugmentPluginEntry.cs', 'TftOptionalCaptureExtras.cs', 'TftOwnedUpgradeInterop.cs']);
const supporting = /^(?:docs\/|\.agents\/skills\/owlrec-release\/|scripts\/route-tft-update\.mjs$|tests\/route-tft-update\.test\.mjs$|tests\/OwlRec\.Core\.Tests\/|src\/frontend\/tests\/|tests\/TftReferenceStage\.Smoke\/)/;

export function classifyTftRelease(paths, { supportsSignedUi = false } = {}) {
  const result = { reference: [], helper: [], helperUi: [], host: [], supporting: [] };
  for (const raw of new Set(paths)) {
    const path = raw.replaceAll('\\', '/');
    const name = path.slice(path.lastIndexOf('/') + 1);
    if (referenceInput.test(path)) result.reference.push(path);
    else if (nativeImplementation.test(path) && !nativeBoundaries.has(name)) result.helper.push(path);
    else if (supportsSignedUi && optionalUi.has(path)) result.helperUi.push(path);
    else if (supporting.test(path)) result.supporting.push(path);
    else result.host.push(path);
  }
  const channels = result.host.length ? ['host'] : [
    ...(result.reference.length ? ['reference'] : []),
    ...(result.helperUi.length ? ['helper-ui-candidate'] : result.helper.length ? ['helper-candidate'] : []),
  ];
  return { channels, ...result };
}

function main(args) {
  const [base, head = 'HEAD', flag] = args;
  if (!base || args.length > 3 || (flag && flag !== '--require-host') ||
      base.startsWith('-') || head.startsWith('-')) {
    throw new Error('Usage: node scripts/route-tft-update.mjs <base> [head] [--require-host]');
  }
  const commit = ref => execFileSync('git', ['rev-parse', '--verify', '--end-of-options', ref + '^{commit}'],
    { encoding: 'utf8' }).trim();
  // Compare complete trees and report both names on rename (never hide a removed host file).
  const baseCommit = commit(base);
  let supportsSignedUi = false;
  try {
    const marker = execFileSync('git', ['show', baseCommit + ':src/OwlRec.Core/Plugins/tft-independent-update-protocol.txt'],
      { encoding: 'utf8', stdio: ['ignore','pipe','ignore'] });
    supportsSignedUi = marker.split(/\r?\n/).includes('owlrec-tft-ui-entry-v1');
  } catch { /* Do not assume compatibility on older hosts. */ }
  const raw = execFileSync('git', ['diff', '--name-only', '--no-renames', '-z', baseCommit, commit(head), '--'],
    { encoding: 'utf8' });
  const verdict = classifyTftRelease(raw.split('\0').filter(Boolean), { supportsSignedUi });
  process.stdout.write(JSON.stringify(verdict, null, 2) + '\n');
  if (flag && !verdict.channels.includes('host')) {
    console.error('No host change found. Use the signed TFT channel(s) or leave this unpublished.');
    process.exitCode = 2;
  }
}
if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  try { main(process.argv.slice(2)); } catch (error) {
    console.error(error instanceof Error ? error.message : String(error));
    process.exitCode = 1;
  }
}
