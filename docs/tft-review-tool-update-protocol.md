# TFT Review Tool: independent native updates

The recorder's regular Setup/patch/delta flow still supplies the first matching
Review Tool build and the protected tft-helper.sha256. Installing the recorder
does not install the tool. Existing opt-ins can repair the exact protected base
build using the old feed. The independent channel never replaces the recorder,
requests elevation, or restarts the app. It only checks in the background, and
only a manual Update stages the new module for the next ordinary launch.

## One-time bootstrap (not provisioned)

There is no configured independent update signer or published signed channel in
this repository. Without the trusted public key, Settings reports the
independent check unavailable and sends no request. Do not treat the companion
manifest's own SHA-256 as authorization for a different DLL.

A release maintainer must provision an authorized ECDSA P-256 signing identity
and commit only its canonical DER SubjectPublicKeyInfo at
installer/trust/tft-review-tool-update.spki. The regular base release embeds
this public key in OwlRec.Core.dll; CI verifies that Setup, patch and delta agree
with the checked-in authority. The private key must stay in the maintainer's
authorized secret store. Neither the app nor the regular base release workflow
uses the private key. To retire/rotate a key, ship a base release with the old
key removed/replaced; this also prevents stale loose files from retaining trust.

## Create a native-only update

1. Start with the exact verified base package for the target host. Build the
   optional native project against that host's OwlRec.Core.dll using the
   TftReviewToolHostCore MSBuild property. Reuse the base host's exact optional
   UI asset inputs and set RequireTftUiPackage=true. Only use this lane if the
   host ABI and protected optional UI bytes are still identical and tested.
   A change to base behavior or the UI descriptor/module graph needs a regular
   recorder release, not an independent update.
2. With the authorized private signing identity provided as the
   OWLREC_TFT_REVIEW_TOOL_SIGNING_KEY environment secret, run
   scripts/stage-tft-review-tool-update.ps1 with VerifiedHostDirectory,
   CompatibleDll, PackageVersion and a fresh NewStagingDirectory. The script
   verifies the embedded public key, protected base module pin, and exact
   optional UI resources before signing. It does not publish.
3. Publish the staged v1 tree to the separately controlled
   tft-review-tool-updates branch in one reviewed change. The fixed paths are
   v1/hosts/<host>/manifest.json and manifest.sig, and
   v1/hosts/<host>/releases/<packageVersion>/OwlRec.Plugin.TftAugments.dll.
   Never replace an already published DLL for a host/package version, and never
   publish the index before its DLL. Package versions are numeric x.y.z, start
   above the target host version, and increase independently. Do not touch the
   regular updates branch or install the helper for users when publishing here.

The signature is 64 raw bytes (ECDSA P-256, SHA-256, IEEE P1363) over the exact
UTF-8 JSON index bytes. The index is domain-separated by
owlrec-tft-review-tool-v1 and binds the exact host version, protected base
module hash, protected UI descriptor hash, and new module size and SHA-256.
Unsigned, incompatible, stale, incomplete, and oversized packages do not
replace a live module. An ordinary launch re-verifies the signed cached package
and only loads DLL bytes matching that independently authenticated digest;
the code is never loaded from the user cache when elevated. Network errors do
not deactivate a working tool, and uninstall clears the managed update cache.
