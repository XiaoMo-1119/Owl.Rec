# TFT Helper: independent native updates

The Helper remains optional. Owl.Rec Setup, patch, and delta publish the
protected `tft-helper.sha256` pin, not the Helper itself. Existing opt-ins can
repair the exact host-compatible Helper using the normal updates channel. The
independent v2 channel cannot install the missing Helper, replace Owl.Rec,
download unsigned code, request elevation, or restart anything.

## One-time bootstrap for the base host

No production key or published v2 feed is provisioned by this code. An old
host remains on same-host repair. It cannot start independent updates from a
new manifest, DLL, or local key file. An authorized maintainer must first ship
a host containing this protocol and the trusted public key.

1. Use the project's authorized ECDSA P-256 signing identity. Commit only
   the canonical DER SubjectPublicKeyInfo at
   `installer/trust/tft-review-tool-update.spki`. The private half stays in
   its authorized signing environment, never in this repository, a package,
   a command argument, or the normal Owl.Rec release workflow.
2. Build and verify that the same pinned public key is embedded in
   `OwlRec.Core.dll` in Setup, patch, and delta. This uses the existing built-in
   trust verification; neither the app nor its normal CI accesses a signer.
3. Keep the separately reviewed `tft-review-tool-updates` feed branch under
   the maintainers' publish controls. No normal Owl.Rec release job writes
   that branch. Builds with no embedded key make no independent requests.

To revoke or rotate the public key, publish a new authorized host with the
old key removed or replaced. A feed edit is not a substitute for that host
trust change.

## Stage an independent release

Use the exact verified public host package. Compile the optional native
project against that host's `OwlRec.Core.dll` using
`-p:TftReviewToolHostCore=<published-path>`. Reuse the exact host's optional
UI artifact inputs with `-p:TftUiPackageDir=<verified-dir>
-p:RequireTftUiPackage=true`. Set `-p:Version=<exact-host-version>` when
building this independent artifact so the offline tool can verify its
product stamp. The loader manifest still matches the host; the independent
public release label does not change the assembly ABI.

For a host's first independent release use `-PackageVersion 1.0.0-beta
-Revision 1`; the next may be `1.0.0-beta.1` / revision 2. Use canonical
`MAJOR.MINOR.PATCH` or the supported `-beta[.N]` / `-rc[.N]` prereleases.
The signed positive integer revision and semantic release label must both
advance per exact compatible host. Revision is used on disk and on the feed,
never the display string. A rebuilt exact host pin is not interchangeable
with the previous build.

1. Run `scripts/stage-tft-review-tool-update.ps1` with
   `-VerifiedHostDirectory`, `-CompatibleDll`, `-PackageVersion`,
   `-Revision`, and a new `-NewStagingDirectory`. For revision >1 also pass
   `-PreviousIndex` and `-PreviousSignature` from that host's currently
   published channel. Use revision 1 only if there is no previous index for
   that host. This pass outputs only `manifest-to-sign.json`, not a feed.
2. Have the authorized signer sign the exact UTF-8 file bytes with
   ECDSA P-256 / SHA-256. Return the 64-byte detached IEEE P1363 signature
   (fixed-width `r || s`), not a DER signature or edited JSON. Rerun the same
   inputs with `-DetachedSignature` and a **different** new staging
   directory. The script validates the public key embedded in the host,
   both indices if applicable, base module pin and the exact UI resources.
   It stages files locally only; it never receives the private key or pushes.
3. Test with the exact host and an isolated fixture profile. Confirm the
   installed Helper version is not updated until app exit/reopen. After
   separate release approval, publish the staged tree in one reviewed
   change to the dedicated branch. Do not overwrite an existing release's
   DLL or announce an index before its payload:

   - `v2/hosts/<exact-host>/manifest.json`
   - `v2/hosts/<exact-host>/manifest.sig`
   - `v2/hosts/<exact-host>/releases/<revision>/OwlRec.Plugin.TftAugments.dll`

The schema-2 index binds the channel `owlrec-tft-review-tool-v2`, release,
revision, exact host version, the reviewed native ABI identifier, protected
same-build DLL pin and UI descriptor hash, byte length, and SHA-256 of the
replacement DLL. v1 data/cache cannot be interpreted as v2. The app verifies
before staging, before using the cache, and via the normal native loader.

## Availability, recording and recovery

Checks are automatic for opt-ins when idle (or manual in Settings); only
an explicit Update stages a signed package. Checking, publishing to the
cache and choosing a signed plugin at startup require closed TFT or a
verified standalone lobby and no active match, manual capture or replay
operation. An unverifiable phase is not a lobby. Exit Owl.Rec completely
from the system tray, then reopen; closing its window into the tray does
not replace a running Helper. The updater does not touch independent
recording or saved preferences.

The signed acceptance record and nearby verified cached indices retain the
maximum accepted revision even if a DLL is damaged. An older remote release
is never staged as a rollback. Startup may use a previously verified local
package or the exact host-compatible base package to keep working. Publish
corrections at a new release/revision rather than modifying old files.
Explicit Helper removal clears its managed v2 cache and opt-in. Deleting
the entire local user cache also removes its local update history; the host
trust root and exact compatibility verification still apply.

## Scope of independent updates

Schema 2 remains **native-only**. A compatible OCR or solver change can
be independently staged if neither the host ABI nor the exact optional UI
resources change. Updating the data or strings compiled into the Library,
including the current all-traits UI, changes the published descriptor and
requires a regular host release. A future format for independent content
should be bounded, validated and non-executable, bound in its own signed
manifest to an exact host/API schema and versioned by set/patch. Do not
relax the current WebView route, byte pins or ABI checks to deliver it.

## Independently signed optional UI (requires a host with the new UI capability)

Hosts that ship the fixed `owl-tft-ui-entry-v1.js` and `.css` assets and the
`owlrec-tft-ui-entry-v1` protocol marker support signed schema 3 on the same exact-host
feed. Released hosts without these aliases retain their existing schema-2
native-only behavior.

- Build from the exact released host, against its Core and package version.
  Cleanly rebuild the optional plugin with the replacement Vite package, not the base
  host's optional descriptor. Pass `-ReplacementWebRoot <candidate-wwwroot>` to
  both calls of `stage-tft-review-tool-update.ps1`. The script compares every
  ordinary base web asset to the protected released files byte-for-byte.
  If the ordinary files change, use an app release instead.
- The schema-3 signed index keeps the base Helper pin and the baseline UI
  descriptor digest, and additionally binds `replacementUiManifestSha256`.
  The whole DLL remains size- and SHA-256-pinned. The embedded descriptor and
  both exact resource paths, MIME types, lengths and digests are verified
  before staging and again on startup. No unsigned package or new WebView
  route is allowed.
- Revision ordering and rollback rules are shared with schema 2. Existing
  safe-idle and restart requirements apply. Ordinary recording, no-plugin
  playback, and the shared timeline continue to use the installed host.
