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
| `host` | Use a regular Owl.Rec release when the host, update compatibility, or UI bytes really change. Extract unrelated catalog/native changes into separate commits when practical. |
| No channels | No release. |

The path check is intentionally conservative. A candidate is **not** proof of binary compatibility. Test against the released host and do not bypass signature, ABI, asset-pin, or rollback verification. Run the preflight before version stamping; version stamps themselves affect host files.

## UI migration boundary

The replay clock, ordinary video seeking, and no-Helper fallback stay in the host. TFT-only controls can move behind an optional UI interface with an explicit API version. The existing optional JS/CSS is pinned byte-for-byte by the host, so a source-file move alone does not make UI updates independent. A future host release must ship a separate signed UI package contract that covers exact host/API compatibility, a fixed resource allowlist, size and byte hashes, and rollback rules. Verify the whole bundle before making it active on a clean app restart. Do not loosen the current pin or let data packs distribute executable UI.
