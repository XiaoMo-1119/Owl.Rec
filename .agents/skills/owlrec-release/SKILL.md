---
name: owlrec-release
description: >-
  Use this skill when building, verifying, packaging, or publishing a new Owl.Rec release
  (version bump, Inno Setup installer, delta updates branch, GitHub Release, and CI verification).
---

# Owl.Rec Release & Verification Runbook

## PowerShell Gotchas (Mandatory)
- Always pass `git -c safe.directory=C:/Antigravity/game_clip_software` on Git commands.
- `$ErrorActionPreference = 'Stop'` does **not** halt on non-zero exit codes from native binaries (`npm`, `dotnet`, `git`, `gh`, `powershell`). Check `if ($LASTEXITCODE -ne 0) { throw "..." }` after every native command.

## Choose the update channel first

Before bumping the version or creating a release tag, run the preflight in
[the TFT release routing guide](../../../docs/tft-release-routing.md). Compare
the current published host tag to the candidate before version stamping.
Pure reference data or compatible native TFT work goes through its own signed
feed; do not roll a new Owl.Rec installer for those changes alone.
A path result never replaces compatibility checks or signature verification.

## Release Procedure

1. **Pre-Release Build & Test Verification**
   ```powershell
   npm --prefix src\frontend run build
   if ($LASTEXITCODE -ne 0) { throw "frontend build failed" }
   dotnet build OwlRec.sln --no-restore
   if ($LASTEXITCODE -ne 0) { throw "solution build failed" }
   dotnet test tests\OwlRec.Core.Tests\OwlRec.Core.Tests.csproj -c Release --verbosity minimal
   if ($LASTEXITCODE -ne 0) { throw "core tests failed" }
   ```

2. **Read-Only Code Review (Codex)**
   - Run `codex_review` (`uncommitted: true`, omit `prompt`, `model: "gpt-6.2-sol"`, `reasoning_effort: "medium"`, `timeout_sec: 150`).
   - If it times out returning a `session_id`, immediately call `codex_reply` with that `session_id` to obtain the concise findings list (excluding `wwwroot` assets).
   - Fix actionable findings and re-run Step 1.

3. **Version Bump & Packaging**
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\bump-version.ps1 -SetVersion "<X.Y.Z>"
   if ($LASTEXITCODE -ne 0) { throw "bump-version failed" }
   powershell -ExecutionPolicy Bypass -File scripts\build-release.ps1 -SkipFfmpegDownload -SkipRestore
   if ($LASTEXITCODE -ne 0) { throw "build-release failed" }
   ```
   Confirm `dist\releases\Owl.Rec-v<X.Y.Z>-Setup.exe`, `dist\releases\Owl.Rec-v<X.Y.Z>-patch.zip`, and `dist\updates-payload\manifest.json`.

4. **Final tests and release**
   - Recheck the canonical Owl.Rec remote, main and unused tag. Do not overwrite any tag or other contributor’s commits.
   - The tag workflow verifies a single Windows build, stages the draft, publishes only `owlrec-stable-updates`, then marks the GitHub release public and latest. Do not also run a second publisher manually.
   - v1.0.0 publishes only the full installer. Future stable versions may attach a patch alongside Setup. Never publish a stable payload to the legacy beta `updates` branch.
   - Check the public release, uploaded assets, version and SHA-256 in the published manifest.
