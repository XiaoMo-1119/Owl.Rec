import test from 'node:test';
import assert from 'node:assert/strict';
import { classifyTftRelease } from '../scripts/route-tft-update.mjs';

test('reviewed exact-patch data can use the reference feed on its own', () => {
  assert.deepEqual(classifyTftRelease([
    'scripts/tft-reference-source/set19-19.1/reviewed-input.json',
    'scripts/tft-reference-source/set19-19.1/riot-pc-live-TW2.snapshot.json',
    'docs/release-notes/unreleased-tft.md',
  ]).channels, ['reference']);
});

test('plugin-only OCR and solver implementations are candidates, not an ABI or signing approval', () => {
  assert.deepEqual(classifyTftRelease([
    'src/OwlRec.Plugin.TftAugments/TftAugmentReviewer.Identity.cs',
    'src\\OwlRec.Plugin.TftAugments\\TftSmitchPlannerExactSearch.cs',
    'tests/OwlRec.Core.Tests/TftAugmentIdentityOcrTests.cs',
  ]).channels, ['helper-candidate']);
});

test('two independent changes do not require bundling with the main app', () => {
  assert.deepEqual(classifyTftRelease([
    'scripts/tft-reference-source/set19-19.1/reviewed-input.json',
    'src/OwlRec.Plugin.TftAugments/TftShopReviewer.cs',
  ]).channels, ['reference', 'helper-candidate']);
});

test('route shared UI, pinned optional UI, loading boundaries, and unknown files conservatively', () => {
  for (const path of [
    'src/frontend/src/components/tftDirectEventRail.css',
    'src/frontend/src/components/TftAugmentTools.tsx',
    'src/OwlRec.Plugin.TftAugments/OwlRec.Plugin.TftAugments.csproj',
    'src/OwlRec.Plugin.TftAugments/TftAugmentPluginEntry.cs',
    'src/OwlRec.Core/Services/TftReviewToolUpdater.cs',
    'scripts/tft-reference-source/build-set19-19.1.mjs',
    'unrecognized-file',
  ]) assert.deepEqual(classifyTftRelease([path]).channels, ['host'], path);
});

test('test and release-note-only changes do not recommend a release', () => {
  assert.deepEqual(classifyTftRelease([
    'docs/release-notes/v1.0.4.md', 'src/frontend/tests/tft-replay-event-clock.test.mjs',
  ]).channels, []);
});

test('TFT panel assets use the Helper only when the released host supports signed UI', () => {
  const files = ['src/frontend/src/components/TftAugmentTools.tsx', 'src/frontend/tft-ui-package.css'];
  assert.deepEqual(classifyTftRelease(files).channels, ['host']);
  assert.deepEqual(classifyTftRelease(files, { supportsSignedUi: true }).channels, ['helper-ui-candidate']);
  assert.deepEqual(classifyTftRelease([...files, 'src/frontend/src/components/EventTimeline.tsx'],
    { supportsSignedUi: true }).channels, ['host']);
});
