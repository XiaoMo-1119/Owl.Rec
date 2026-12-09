---
description: Core architectural, anti-cheat, UI, and React state guardrails for the Owl.Rec workspace.
---

# Owl.Rec Workspace Rules

## 1. Brand, Repo & Release Invariants
- Application name is **`Owl.Rec`** (exact casing); locked GitHub repository is **`XiaoMo-1119/Owl.Rec`**.
- Installer (`installer/Owl.Rec.iss`) uses `PrivilegesRequired=admin` and `DefaultDirName={commonpf32}\Owl.Rec`. Grant `Permissions: users-modify` **only** to `{app}\Videos` and `{app}\tools\ffmpeg` — never grant write permissions on `{app}` binaries.
- Default video storage tracks `<InstallDir>\Videos` dynamically unless `OutputDirectoryIsCustom` is `true`.
- FFmpeg resolves and downloads strictly inside `<InstallDir>\tools\ffmpeg` (dev-repo root fallback allowed only when `OwlRec.sln` exists).
- Stable releases use `owlrec-stable-updates`. v1.0.0 publishes only `Owl.Rec-v1.0.0-Setup.exe`: a full reinstall, never a beta patch. Subsequent stable releases can additionally attach `Owl.Rec-v<ver>-patch.zip`. Never write stable payloads to the historic beta `updates` branch.
- Never author legal disclaimers or README prose via Codex; author them directly with Antigravity (Gemini).

## 2. Anti-Cheat Safety (Strict)
- **Zero DLL injection, zero process memory reading, zero DirectX/API hooking.**
- All game integrations must remain 100% external (official local APIs, local log files, or Win32/Windows native OCR on foreground windows).
- When using `Windows.Media.Ocr.OcrEngine`, resolve available languages dynamically from `OcrEngine.AvailableRecognizerLanguages` (do not assume `en-US` is installed) and wrap all GDI/WinRT handles in `finally`/`using`.

## 3. React Controlled Inputs & Settings Persistence Guardrail
- Never defer reading `e.target.checked` or `e.target.value` into an async `.then(...)` closure: React's controlled-input reconciliation reverts DOM input state synchronously after `onChange` returns, silently breaking checkboxes and sliders.
- Always capture DOM event values synchronously in `onChange`, apply optimistic state updates synchronously in `handleSaveSettings`, serialize saves and section resets on the same promise chain, guard against stale backend `settings:updated` echoes while saves are in flight, and reconcile/rollback on error.

## 4. UI & i18n Conventions
- Keep all user-facing text localized across `zh-TW`, `zh-CN`, and `en` in `src/frontend/src/i18n/index.tsx`.
- Only **Library (`LibraryPage.tsx`)** keeps a full-width fixed top bar; `GamesPage.tsx` and `SettingsPage.tsx` float only their top-right control capsules.
- Always warn before deleting favorited clips (single or batch), and adjust warning copy to permanent-delete wording when `trashRetentionDays === 0`.
