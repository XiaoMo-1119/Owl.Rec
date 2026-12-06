<div align="center">

<img src="../docs/images/logo.png" width="112" height="112" alt="Owl.Rec Logo">

# Owl.Rec

**Lightweight, Local-First, 100% Anti-Cheat Safe Game Clipping & Highlight Editor for Windows**

[繁體中文](../README.md) · [简体中文](README.zh-CN.md) · **English**

[![Latest Release](https://img.shields.io/github/v/release/XiaoMo-1119/Owl.Rec?include_prereleases&sort=semver&label=Latest%20Release&color=2f80ed)](https://github.com/XiaoMo-1119/Owl.Rec/releases)
[![Downloads](https://img.shields.io/github/downloads/XiaoMo-1119/Owl.Rec/total?label=Downloads&color=2ea44f)](https://github.com/XiaoMo-1119/Owl.Rec/releases)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-0078D4)](#-system-requirements)
[![Stack](https://img.shields.io/badge/Stack-.NET%208%20%2B%20React-7c3aed)](#-architecture--anti-cheat-guarantee)
[![Anti-Cheat Safe](https://img.shields.io/badge/Anti--Cheat-Zero%20DLL%20Injection-10b981)](#-architecture--anti-cheat-guarantee)

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/xiaomo1119)

[Features](#-features) · [Screenshots](#-ui-screenshots) · [Supported Games](#-supported-games) · [Download](#-download--installation) · [Quick Start](#-quick-start) · [Hotkeys](#-keyboard-shortcuts) · [Disclaimer](#-disclaimer)

</div>

<br>

<img src="../docs/images/screenshot-main.png" alt="Owl.Rec Library view showing League of Legends, Counter-Strike 2, Apex Legends, Rainbow Six Siege, PUBG, and Teamfight Tactics clips with match stats, event pills, and storage quota.">

<br>

**Owl.Rec** is built with .NET 8 and React, capturing gameplay strictly from the outside via standard Windows APIs (DXGI / WGC / WASAPI) alongside official local game APIs, local logs, or native Windows OCR — with **zero DLL injection, zero process memory reading, and zero API hooking**. Enjoy low-overhead instant replay buffering, automatic multi-event match highlights across 10 games, lossless timeline trimming, and a cross-match montage editor in a sleek dark esports UI.

> [!IMPORTANT]
> **Free Forever Statement**: **Owl.Rec is completely free forever and is never sold or charged anywhere. If you paid to obtain this software, you have been scammed!** Always download it for free exclusively from the official GitHub repository ([`XiaoMo-1119/Owl.Rec`](https://github.com/XiaoMo-1119/Owl.Rec/releases)).

## ⭐ Star History

If **Owl.Rec** helped you save an unforgettable clutch or pentakill, consider giving it a Star on GitHub!

<a href="https://www.star-history.com/#XiaoMo-1119/Owl.Rec&Date">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/svg?repos=XiaoMo-1119/Owl.Rec&type=Date&theme=dark">
    <img src="https://api.star-history.com/svg?repos=XiaoMo-1119/Owl.Rec&type=Date" alt="Owl.Rec Star History">
  </picture>
</a>

## ✨ Features

<table>
<tr>
<td width="50%" valign="top"><img src="../docs/images/features/library.svg" width="410" alt="Smart Clip Library with categories, favorite delete protection, and missing-file guard"><br><b>Smart Library & Protection</b>: Switch between Rows/Grid views, dedicated Trimmed Exports tab, favorite delete confirmation prompts, and automatic missing-file detection.</td>
<td width="50%" valign="top"><img src="../docs/images/features/timeline-trim.svg" width="410" alt="Interactive Event Timeline, Lossless Trim, and Discord Share"><br><b>Event Timeline, Lossless Trim & Discord Export</b>: Jump between event pins, set In/Out bounds (<kbd>I</kbd> / <kbd>O</kbd>), save losslessly (<code>-c copy</code>), compress to 10MB/25MB, or copy <code>.mp4</code> straight to clipboard for Discord.</td>
</tr>
<tr>
<td width="50%" valign="top"><img src="../docs/images/features/montage.svg" width="410" alt="Multi-Clip Cross-Match Montage Editor"><br><b>Cross-Match Montage Editor</b>: Stitch clips across different matches and games on one timeline with split, duplicate, per-segment volume, exact numeric trim inputs, and multi-preset exports.</td>
<td width="50%" valign="top"><img src="../docs/images/features/game-rules.svg" width="410" alt="5 Recording Modes and 10 Supported Games"><br><b>5 Recording Modes & 10 Built-in Games</b>: Choose Highlights Mode, Full Match, Full Game (launch to exit), Manual Only, or Disabled per title; Highlights Mode also supports <kbd>Ctrl</kbd>+<kbd>F4</kbd> manual recording, with up to 180s pre/post-roll and automatic LoL/TFT split detection.</td>
</tr>
<tr>
<td width="50%" valign="top"><img src="../docs/images/features/osd-picker.svg" width="410" alt="Zero-focus In-Game OSD Mode Picker and Event Notifications"><br><b>Non-Intrusive In-Game OSD</b>: Select modes smoothly on first game launch via <kbd>Ctrl</kbd>+<kbd>1</kbd>–<kbd>Ctrl</kbd>+<kbd>5</kbd> + <kbd>Ctrl</kbd>+<kbd>Enter</kbd>, receive instant event toasts, and preview 50%–300% OSD scale directly in Settings.</td>
<td width="50%" valign="top"><img src="../docs/images/features/audio-encoder.svg" width="410" alt="Hardware GPU Encoding and Game+Discord WASAPI Audio Isolation"><br><b>GPU Hardware Encoding & Audio Isolation</b>: Zero-copy DXGI capture powered by NVENC / AMF / QSV (H.264 & H.265 up to 4K 144FPS), with Game-Only or Game + Discord WASAPI isolation to exclude browser/system noise.</td>
</tr>
<tr>
<td colspan="2" valign="top"><img src="../docs/images/features/anticheat-pipeline.svg" width="840" alt="Owl.Rec 100% External Anti-Cheat Safe Architecture"><br><b>100% External Anti-Cheat Safe & Local-First</b>: All video encoding, audio mixing, game event parsing, and clip storage stay locally on your PC — zero DLL injection, zero memory reads, and zero DirectX hooks.</td>
</tr>
</table>

<table>
<tr>
<td width="50%" valign="top"><b>Unified Replay & Bookmarks (<kbd>F8</kbd>)</b><br>Press <kbd>F8</kbd> in Replay/Standby/Manual mode to save <code>5–300s</code> pre-roll + <code>0–300s</code> post-roll replays; press <kbd>F8</kbd> during Full Match or Screen Rec (<kbd>Ctrl</kbd>+<kbd>F4</kbd>) to drop timeline bookmarks.</td>
<td width="50%" valign="top"><b>Click-to-Type Sliders & Window Memory</b><br>Click any numeric readout next to sliders to type exact values directly; window size and maximized state persist cleanly across launches.</td>
</tr>
<tr>
<td width="50%" valign="top"><b>Recently Deleted Trash & Quota Cleanup</b><br>Configurable <code>0–30</code> day trash retention (automatically adapts confirmation prompts when set to <code>0</code> days for permanent deletion) plus automatic disk quota management.</td>
<td width="50%" valign="top"><b>Auto Library Scan & Fullscreen Detection</b><br>Automatically scans Steam & Riot libraries on startup and updates, filters non-game tools, and detects unconfigured fullscreen foreground games automatically.</td>
</tr>
<tr>
<td width="50%" valign="top"><b>~3 MB Delta Auto-Updates</b><br>Downloads compact SHA-256 delta patches (~2.9 MB) from the <code>updates</code> branch in user-writable folders, falling back seamlessly to <code>Setup.exe</code> in protected Program Files installs.</td>
<td width="50%" valign="top"><b>Compact Footprint & Trilingual UI</b><br>Compact ~79 MB installer housing <code>Videos</code> and <code>tools\ffmpeg</code> cleanly in your install folder, with Traditional Chinese, Simplified Chinese, and English UI.</td>
</tr>
</table>

<sub>Animated illustrations depict Owl.Rec v2.6.0 features conceptually; genuine live application screenshots are shown below.</sub>

## 🖼️ UI Screenshots

<table>
<tr>
<td width="50%" valign="top"><img src="../docs/images/screenshots/player-trim.png" alt="Clip Player, Event Timeline, and Lossless Trim UI"><br><b>Player, Event Timeline & Lossless Trim</b>: Jump across chapters, drag trim handles, and export straight to Discord.</td>
<td width="50%" valign="top"><img src="../docs/images/screenshots/editor.png" alt="Cross-Match Montage Editor UI"><br><b>Cross-Match Montage Editor</b>: Arrange LoL, CS2, and Apex highlights together on one timeline and export.</td>
</tr>
<tr>
<td width="50%" valign="top"><img src="../docs/images/screenshots/games.png" alt="Game Recording Rules UI"><br><b>Game Integrations & 5-Mode Rules</b>: Configure per-game recording modes, event filters, and up to 180s pre/post-roll windows.</td>
<td width="50%" valign="top"><img src="../docs/images/screenshots/settings.png" alt="WASAPI Audio Isolation and Capture Settings UI"><br><b>WASAPI Audio Isolation</b>: Isolate Game Audio or Game + Discord cleanly with independent mic gain and dual-track output.</td>
</tr>
</table>

## 🎮 Supported Games

| Game | Detection Method | Auto-Detected Events | Anti-Cheat Safety |
| :--- | :--- | :--- | :--- |
| **League of Legends** | Official Live Client Data API (`:2999`) | Kills, Multikills, Dragons/Baron/Heralds, Deaths, Assists, Champion icon & KDA | Vanguard Safe |
| **Teamfight Tactics** | Live Client (`:2999`) + GameLogs + Native OCR | Auto-switches from LoL lobby (lobby excluded), round wins, 2★/3★ upgrades, stages | Vanguard Safe |
| **VALORANT** | Official Riot Lockfile + Presence | Match start/end & round boundary markers | Vanguard Safe |
| **Counter-Strike 2** | Valve Official GSI (`:41928`) + Native OCR | Auto-generates GSI config, kills, multikills, headshots, bomb/round outcomes | VAC Safe |
| **PUBG: BATTLEGROUNDS** | Personal-Banner Windows Native OCR | Personal kill/eliminated banners (ignores top-right global killfeed) & match placement | BattlEye / Zakynthos Safe |
| **Rainbow Six Siege** | DX11 / Vulkan Personal Score & Banner OCR | Personal score popups, multikills & round win banners (excludes BE launcher) | BattlEye / QB Safe |
| **Apex Legends** | HUD OCR (DXGI / GDI) + Live API | Kills, knockdowns, squad wipes & match completion | EAC Safe |
| **Overwatch 2** | HUD OCR + Workshop Logs | Eliminations, multikills & match boundaries | External Safe |
| **Legends of Runeterra** | Riot Local Client API (`:21337`) | PvP/PvE match start and completion | External Safe |
| **Warhammer 40,000: Darktide** | `console_logs` Parser | Mission start/end boundaries + built-in log diagnostic tester | EAC Safe |
| **Any Other Game / Webhook** | Auto Fullscreen + Local HTTP Webhook | Triggers `Ctrl+1~5` Mode Picker on first launch + custom webhook integration | 100% External |

## 📦 Download & Installation

1. Visit [**GitHub Releases**](https://github.com/XiaoMo-1119/Owl.Rec/releases) and download **`Owl.Rec-vX.X.X-Setup.exe`** (regular users do **not** need `-patch.zip`).
2. If Windows Defender SmartScreen appears, click **More info → Run anyway**.
3. Install to the default **`C:\Program Files (x86)\Owl.Rec`** or any custom drive such as `D:\Owl.Rec` (recordings default to `<InstallDir>\Videos` and FFmpeg lives cleanly inside `<InstallDir>\tools\ffmpeg\`).

## 💻 System Requirements

- **OS**: Windows 10 (1903+) or Windows 11 (x64)
- **GPU Recommended**: NVIDIA NVENC / AMD AMF / Intel Quick Sync (or CPU `libx264` fallback)
- **Runtime**: Microsoft Edge WebView2 Runtime (the installer bundles `.NET 8` and lightweight `ffmpeg.exe`)

## 🚀 Quick Start

1. **Accept Disclaimer & Auto-Scan**: Review and accept the Free-Forever & Local-First disclaimer; Owl.Rec scans Steam and Riot games automatically.
2. **Pick Your Mode In-Game (<kbd>Ctrl</kbd>+<kbd>1</kbd>–<kbd>5</kbd>)**: On first launch of any game, choose one of the 5 modes in the top-right overlay and press <kbd>Ctrl</kbd>+<kbd>Enter</kbd> to confirm.
3. **Save, Trim & Share**: Press <kbd>F8</kbd> anytime to capture instant replays (or let auto highlights stitch full match reels), trim losslessly in Library, and paste directly into Discord.

## 🔑 Keyboard Shortcuts

| Context | Shortcut | Action |
| :--- | :--- | :--- |
| **Replay / Bookmark** | <kbd>F8</kbd> | Save instant replay (Replay/Standby/Manual) or add bookmark (Full Match/Screen Rec) |
| **Screen Recording** | <kbd>Ctrl</kbd>+<kbd>F4</kbd> | Start / Stop manual recording of the active capture source |
| **Manual Bookmark** | <kbd>F9</kbd> | Drop a custom timeline marker anytime during active capture |
| **OSD Mode Selection** | <kbd>Ctrl</kbd>+<kbd>1</kbd> – <kbd>Ctrl</kbd>+<kbd>5</kbd> | Pick Highlights Mode / Full Match / Full Game / Manual Only / Disabled |
| **OSD Confirm** | <kbd>Ctrl</kbd>+<kbd>Enter</kbd> | Apply selected mode and close overlay |
| **Player Navigation** | <kbd>Space</kbd> / <kbd>←</kbd> <kbd>→</kbd> | Play / Pause, or seek backward / forward 5s |
| **Quick Trim Points** | <kbd>I</kbd> / <kbd>O</kbd> | Set Trim In / Out point while Trim mode is enabled |

## 🔧 Build from Source

Requires **.NET 8 SDK**, **Node.js 20+**, and **Inno Setup 6**:

```powershell
.\scripts\setup-ffmpeg.ps1
.\scripts\dev.ps1
.\scripts\build-release.ps1 -Version "2.6.0" -CleanDist
```

## 🛡️ Architecture & Anti-Cheat Guarantee

Owl.Rec strictly enforces:
- **Zero DLL Injection**
- **Zero Process Memory Reading**
- **Zero DirectX / API Hooking**

All video/audio capture uses standard OS APIs (DXGI / WGC / WASAPI), while game detection reads only official local HTTP APIs, game-written log files, or foreground window imagery via `Windows.Media.Ocr`.

## ⚖️ Disclaimer

1. **Local-First Processing & Privacy**: **Owl.Rec** is a local-first desktop application. All screen capture, audio recording, video databases, and montage exports run locally on your machine and are never uploaded to developer servers. Network requests are strictly read-only for GitHub update checks and public champion/manifest assets.
2. **Anti-Cheat Safety & Compliance**: Owl.Rec relies solely on standard Windows capture APIs (DXGI / WGC / WASAPI) and public/local game integration interfaces, with **zero DLL injection** or game memory tampering. Because third-party anti-cheat and Terms of Service policies may evolve over time, users remain responsible for complying with applicable game rules and use this software at their own discretion.
3. **Copyright & Responsible Sharing**: All intellectual property rights for captured game footage, audio, and assets belong to their respective owners. Use recordings responsibly for personal archival, review, and fair-use sharing only.
4. **System Reliability & Backups**: Video encoding, disk quota cleanup, and file operations depend on hardware, drivers, and storage health. The author makes no guarantee against missed captures, corrupted files, or data loss; please back up important clips independently.
5. **Provided "AS IS"**: Owl.Rec is provided on an "AS IS" and "AS AVAILABLE" basis without warranties of any kind, express or implied. By installing or using Owl.Rec, you acknowledge and agree to these terms.
6. **Free Forever Statement**: **Owl.Rec is completely free forever and is never sold or charged anywhere. If you paid to obtain this software, you have been scammed!** Always download it for free exclusively from the official GitHub repository (`XiaoMo-1119/Owl.Rec`).

<div align="center">

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/xiaomo1119)

<br>
<sub>Owl.Rec · Lightweight Local Game Recorder & Highlight Editor · XiaoMo-1119</sub>

</div>
