# TFT reference packs (schema 1)

This channel updates display data in the optional TFT Helper: trait descriptions
and tier tables, champion names and descriptions, and augment names and
descriptions. It does **not** distribute executables, pictures, OCR algorithms,
planner rules, or WebView code; those keep their existing release mechanisms.
It also cannot add an event, infer a final board, change a recorded result, or
correct a missing timestamp. A version of Owl.Rec that contains the new
reference reader is required; earlier hosts cannot enable it via a feed edit.

### What the installed app does

When the optional Helper is installed, verified and idle, Owl.Rec checks the
set/patch pairs saved with its recent TFT final boards. The existing Helper
**Check for updates** button also starts this data check. A given recorded
scope is normally checked at most once per six hours. Without the Helper,
or without an explicitly recorded set/patch, no reference feed is queried.
Local read-only UI requests never cause HTTP requests.

A valid higher revision replaces the data for that scope atomically, without
restarting Owl.Rec or the game, rerunning OCR, or modifying an old result.
Open matching views refresh. Invalid downloads leave the previous verified
copy available; offline playback uses that copy or its normal stock reference.
Only a choice captured with an exact augment catalog ID can receive new
localized text. Old name-only OCR choices are not matched by fuzzy text.

The current recorder accepts an explicit numeric game version, or a matching
full Riot production Windows shipping label, in the same local result that
confirmed the board. If a particular client omits that field, its clips keep
their ordinary stock reference instead of silently selecting today's pack.

## Identity and source review

A pack is a complete editorial overlay for **one set and one recorded client
patch**, not the latest catalog for every clip. Keep the exact game-client
major/minor (e.g. `16.24`) distinct from a TFT marketing patch (e.g. `19.1`),
a Data Dragon build, and the Owl.Rec version. Do not infer the recording's
patch from its date, filename, set, or currently installed game. Old/unknown
clips without a matching scope keep the packaged/offline fallback. A missing
record stays on its normal fallback; no name, item, or event is guessed.

Use exact identifiers from the source and check all three translations. For
Set 19's existing curated trait mechanics, preserve the reviewed tier tables,
conditions, and exceptions in `tftSet19EffectDetails.ts`; do not overwrite
them with name-only data. Cite and review patch-specific differences alongside
the proposed content change. Do not claim the retired hero-augment file
contains ordinary augments. Distinguish which fields are actually present
in the official localized data from editorial explanations. Never make up
missing mechanics, statistics, or mappings to fill a pack.

### Build a Set 19 baseline from reviewed inputs

Two offline steps let a maintainer reuse all 50 localized curated traits,
including their detailed tables and five traits' Dec 8 adjustment notes.
The exporter imports the two fixed checked-in TypeScript sources; it never
imports code or retrieves data from the reviewed input. Use Node with native
TypeScript type stripping:

```text
node --experimental-strip-types scripts/export-tft19-reference-traits.mjs NEW_TRAITS.json
dotnet run --project scripts/TftReferenceStage -- assemble REVIEWED_INPUT.json NEW_TRAITS.json NEW_CATALOG.json
```

`REVIEWED_INPUT.json` must have exactly the following top-level fields:

| Field | Value |
|---|---|
| `setNumber`, `gamePatch`, `revision` | Set 19; the verified **client** patch; the next revision for that scope. |
| `compatibility.traitsSource` | `riot-tft-set19-19.1-dec8` |
| `compatibility.clientPatchEvidence` | Specific evidence that the *recorded client* version matches this editorial data. A shared number, recording date, or Data Dragon marketing label alone is not evidence. |
| `compatibility.championsSource`, `compatibility.augmentsSource` | Reviewed source/version for each set of translated rows. |
| `compatibility.reviewed` | `true`, only after checking the sources above. |
| `champions`, `augments` | Nonempty exact-ID arrays of three-locale names/descriptions as specified below. |

Assembly performs the full host schema check, writes one previously
nonexistent, **unsigned** JSON file, and does not establish trust or publish
anything. Keep the reviewed input, source evidence, and trait source revision
in the content review; evidence URLs are not copied into the display pack.
Don't sign the synthetic fixture or claim it constitutes a complete roster.

## Format

The [synthetic sample](../tests/fixtures/tft-reference/fixture-only.json)
is a complete example of the shape, **not** releasable game data. The
production and offline stage use the same bounded parser.

* Envelope: `schema: 1`, `channel: "owlrec-tft-reference-v1"`, exact
  `setNumber` (1–999), `gamePatch` (two positive 1–3 digit components, no
  leading zero), and `revision` (positive 32-bit integer).
* `traits`, `champions`, `augments`: all nonempty; maximum 256, 512, and
  2,048 rows, respectively. Each has an exact `id` (1–120 ASCII letters,
  digits, underscores; only augment variants may have one literal trailing
  `+`, which is retained as part of the distinct ID; no duplicate/case-colliding or reserved object names)
  and exactly `en`, `zh-TW`, `zh-CN` in `locales`.
* Champion/augment locale: `name`, `description`. Trait locale:
  `description`, ascending `breakpoints`, optional `effects` with plain
  `intro`, `basis` (units/stars/unique/related), `columns`, ascending
  `rows` (`at` and one value per column), and `notes` (`label`, `text`).
  Strings are bounded; HTML, control characters, and remote links are not
  content. There are no asset-path, URL, command, or executable fields.
* UTF-8 JSON, no BOM, no duplicate or unknown keys. Payload ≤4 MiB; signed
  index ≤2 KiB. The index carries the same envelope plus `size` (exact byte
  count) and `sha256` (64 hex digits). Both index and payload bind the scope
  and revision. Sign **the exact index bytes**, not a canonicalized JSON or
  hash string. Use ECDSA P-256/SHA-256, raw 64-byte IEEE P1363 signature.
* Entries are keyed by ID, not a localized-name search or observed shop
  position. Consumers treat text as data, not HTML. A newly published revision
  is an entire overlay; preserve previously reviewed rows you want to retain.

## Stage locally (no network, signing, publishing, or installation)

Use .NET SDK 8 or later; the preparer has no NuGet package dependencies.
Use a reviewed checkout whose pinned public key matches the protected
host's already-embedded public key. The CLI has **no private-key argument
or signing command**. Normal Owl.Rec builds do not run it.

1. Store a reviewed catalog in an ordinary local directory. Start each new
   exact scope at revision 1; for revision 2 or later obtain the current
   published scope's `manifest.json`, `manifest.sig`, and its immutable
   `revisions/N/catalog.json`. The last argument below is the directory
   holding that index, signature, and `revisions` subdirectory. Omit it
   **only** when starting revision 1 for an unpublished scope.

   ```text
   dotnet run --project scripts/TftReferenceStage -- prepare catalog.json NEW_UNSIGNED_DIR [PREVIOUS_SCOPE_DIR]
   ```

2. Have the authorized signer sign the exact bytes of
   `NEW_UNSIGNED_DIR/manifest-to-sign.json` and return the 64-byte detached
   signature. Do not copy a private key into the project or staging directory.
   Open a *different, previously nonexistent* output directory:

   ```text
   dotnet run --project scripts/TftReferenceStage -- stage catalog.json NEW_UNSIGNED_DIR/manifest-to-sign.json manifest.sig NEW_FEED_DIR [PREVIOUS_SCOPE_DIR]
   ```

   This re-verifies scope, revision, predecessor, exact digest and size, schema,
   and signature before emitting exactly these files:

   ```text
   v1/sets/<set>/patches/<client-patch>/manifest.json
   v1/sets/<set>/patches/<client-patch>/manifest.sig
   v1/sets/<set>/patches/<client-patch>/revisions/<revision>/catalog.json
   ```

3. Inspect this tree and test against the target host in an isolated fixture.
   A successful stage **does not enable or publish updates**. If separately
   authorized, publish the three verified files together on the dedicated
   `tft-reference-updates` branch of `XiaoMo-1119/Owl.Rec`. Recheck the
   predecessor against the remote head immediately before publishing;
   never overwrite an immutable revision or remove old patch scopes. The
   client uses fixed feed paths, never URLs chosen by the payload. No native
   Helper DLL or Owl.Rec release asset belongs on this feed.

Offline staging and rejection smoke test (a process-local ephemeral signer;
neither the installed Owl.Rec nor any production signer is opened):

```text
dotnet run --project tests/TftReferenceStage.Smoke
```
