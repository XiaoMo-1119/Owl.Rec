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

4. **Final Tests, Delta Branch & GitHub Release**
   - Re-run `dotnet test tests\OwlRec.Core.Tests\OwlRec.Core.Tests.csproj -c Release --verbosity minimal` (`$LASTEXITCODE -ne 0`).
   - Run `powershell -ExecutionPolicy Bypass -File scripts\publish-delta-branch.ps1` (`$LASTEXITCODE -ne 0`).
   - Write bilingual (Traditional Chinese + English) release notes to a scratch markdown file.
   - Commit `main`, create annotated tag `v<X.Y.Z>`, push `main` and `v<X.Y.Z>`, and run `gh release create` titled `Owl.Rec beta <X.Y.Z>` attaching **both** `-Setup.exe` and `-patch.zip`.

5. **CI & Release Asset Verification**
   - Watch the triggered `Release Owl.Rec` workflow via `gh run watch <runId> --exit-status`.
   - Confirm release assets via `gh release view v<X.Y.Z> --json tagName,name,url,assets`.
