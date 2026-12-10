# TFT release routing

Run before bumping the main app version, using the exact published base and the candidate commit:

```sh
node scripts/route-tft-update.mjs v1.0.4 HEAD
node scripts/route-tft-update.mjs v1.0.4 HEAD --require-host
```

The second command exits 2 when there are only independent TFT changes or no product changes. This preflight never publishes, signs, or changes user notification settings.

| Result | Release path |
| --- | --- |
| `reference` | Publish an exact-set, exact-client-patch [signed data revision](tft-reference-packs.md). Use this for trait effects and champion/augment descriptions. Keep the installed app version unchanged. |
| `helper-candidate` | Use the [native TFT Helper update](tft-review-tool-update-protocol.md) after verifying the exact public host, unchanged protected ABI and optional UI assets, and signing a new revision. Do not bump Owl.Rec just to obtain a new Helper version. |
| `helper-ui-candidate` | A compatible host can receive a signed replacement for the optional TFT panels. Stage against its exact released web assets and run the isolated restart test. |
| `host` | Use a regular Owl.Rec release when the host, update compatibility, or UI bytes really change. Extract unrelated catalog/native changes into separate commits when practical. |
| No channels | No release. |

The path check is intentionally conservative. A candidate is **not** proof of binary compatibility. Test against the released host and do not bypass signature, ABI, asset-pin, or rollback verification. Run the preflight before version stamping; version stamps themselves affect host files.

## Plugin notification and release notes

Do not advance the Helper version or feed when only Owl.Rec changes. Before staging,
run the routing check on source changes; rebuilt bytes alone do not imply a product
change. Staging rejects byte-identical Helper packages. For hosts advertising
`owlrec-tft-release-notes-v1`, include a new, user-facing one-line summary with
`-ReleaseNotes`. It is signed with the same manifest as the candidate and is shown
with that candidate in Plugins and in the update notice. After verified activation,
the installed version and the same notes appear in Plugins; the app announces that
Helper version once, without relying on Owl.Rec's version. Hosts without the marker
still use their previous format without that field. Same-host compatibility repairs
can show actionable guidance in Plugins but do not produce a new-update popup.

## UI migration boundary

The replay clock, ordinary video seeking, and no-Helper fallback stay in the
host. TFT-only controls inside the optional TFT UI package can be updated
independently after a host ships the fixed optional entry aliases and the
[signed UI protocol](tft-review-tool-update-protocol.md#independently-signed-optional-ui-requires-a-host-with-the-new-ui-capability).
The staging tool requires that the normal host web assets remain byte-identical.
If an interface change also modifies shared player or settings code, it still
needs a host release.