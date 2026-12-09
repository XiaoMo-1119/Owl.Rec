<div align="center">

<img src="../docs/images/logo.png" width="64" height="64" alt="Owl.Rec Logo">

# Owl.Rec

**Local-First Game Recorder & Highlight Editor for Windows**

**[Download Windows installer · v1.0.1 (x64)](https://github.com/XiaoMo-1119/Owl.Rec/releases/download/v1.0.1/Owl.Rec-v1.0.1-Setup.exe)** · [Release notes](https://github.com/XiaoMo-1119/Owl.Rec/releases/tag/v1.0.1)

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/xiaomo1119)

[繁體中文](../README.md) · [简体中文](README.zh-CN.md) · **English**

</div>

[![Owl.Rec v1.0.1 · Match timeline · Demo data](../docs/images/screenshots/readme-v1.0.1-player.png)](../docs/images/screenshots/readme-v1.0.1-player.png)

<sub>Owl.Rec v1.0.1 · Match timeline · Demo data</sub>

## Quick Start

1. **Accept Disclaimer & Auto-Scan**: Review and accept the Free-Forever & Local-First disclaimer; Owl.Rec scans Steam and Riot games automatically.
2. **Pick Your Mode In-Game (<kbd>Ctrl</kbd>+<kbd>1</kbd>–<kbd>5</kbd>)**: Choose one of the 5 modes in the top-right overlay and press <kbd>Ctrl</kbd>+<kbd>Enter</kbd> to confirm.
3. **Save, Trim & Share**: <kbd>F8</kbd>: Save instant replay in standby or add a bookmark during full-match or screen recording. Trim losslessly in Library.

## Supported Games

**Built-in match / event detection** · League of Legends, Teamfight Tactics, VALORANT, CS2, PUBG, Rainbow Six Siege, Apex Legends, Overwatch 2, LoR, Darktide

**Other games** · Manual recording / instant replay

<details>
<summary>Auto-detected events by game</summary>

| Game | Auto-detected events |
| :--- | :--- |
| **League of Legends** | Kills, Multikills, Dragons/Baron/Heralds, Deaths, Assists, Champion icon & KDA |
| **Teamfight Tactics** | Auto-switches from LoL lobby (lobby excluded), round wins, 2★/3★ upgrades, stages |
| **VALORANT** | Match start/end & round boundary markers |
| **Counter-Strike 2** | Auto-generates GSI config, kills, multikills, headshots, bomb/round outcomes |
| **PUBG: BATTLEGROUNDS** | Personal kill/eliminated banners (ignores top-right global killfeed) & match placement |
| **Rainbow Six Siege** | Personal score popups, multikills & round win banners (excludes BE launcher) |
| **Apex Legends** | Kills, knockdowns, squad wipes & match completion |
| **Overwatch 2** | Eliminations, multikills & match boundaries |
| **Legends of Runeterra** | PvP/PvE match start and completion |
| **Warhammer 40,000: Darktide** | Mission start/end boundaries + built-in log diagnostic tester |

</details>

## Features

- **Player, Event Timeline & Lossless Trim**: Jump across chapters, drag trim handles, and export straight to Discord.
- **Cross-Match Montage Editor**: Stitch clips across different matches and games on one timeline.
- **GPU Hardware Encoding & Audio Isolation**: Game-Only or Game + Discord WASAPI isolation.

<details>
<summary>Clip library · Demo data</summary>

[![Demo clips from League of Legends, Rainbow Six Siege, and Darktide](../docs/images/screenshots/readme-v1.0.1-library.png)](../docs/images/screenshots/readme-v1.0.1-library.png)

</details>

## Installation & reference

<details>
<summary>System Requirements</summary>

- **OS**: Windows 10 (1903+) or Windows 11 (x64)
- **GPU Recommended**: NVIDIA NVENC / AMD AMF / Intel Quick Sync (or CPU `libx264` fallback)
- **Runtime**: Microsoft Edge WebView2 Runtime (the installer bundles `.NET 8` and lightweight `ffmpeg.exe`)

- Install to the default **`C:\Program Files (x86)\Owl.Rec`** or any custom drive such as `D:\Owl.Rec` (recordings default to `<InstallDir>\Videos` and FFmpeg lives cleanly inside `<InstallDir>\tools\ffmpeg\`).

</details>

<details>
<summary>Keyboard Shortcuts</summary>

| Context | Shortcut | Action |
| :--- | :--- | :--- |
| **Replay / Bookmark** | <kbd>F8</kbd> | Save instant replay (Replay/Standby/Manual) or add bookmark (Full Match/Screen Rec) |
| **Screen Recording** | <kbd>Ctrl</kbd>+<kbd>F4</kbd> | Start / Stop manual recording of the active capture source |
| **Manual Bookmark** | <kbd>F9</kbd> | Drop a custom timeline marker anytime during active capture |
| **OSD Mode Selection** | <kbd>Ctrl</kbd>+<kbd>1</kbd> – <kbd>Ctrl</kbd>+<kbd>5</kbd> | Pick Highlights Mode / Full Match / Full Game / Manual Only / Disabled |
| **OSD Confirm** | <kbd>Ctrl</kbd>+<kbd>Enter</kbd> | Apply selected mode and close overlay |
| **Player Navigation** | <kbd>Space</kbd> / <kbd>←</kbd> <kbd>→</kbd> | Play / Pause, or seek backward / forward 5s |
| **Quick Trim Points** | <kbd>I</kbd> / <kbd>O</kbd> | Set Trim In / Out point while Trim mode is enabled |

</details>

<details>
<summary>Build from Source</summary>

Requires **.NET 8 SDK**, **Node.js 20+**, and **Inno Setup 6**:

```powershell
.\scripts\setup-ffmpeg.ps1
.\scripts\dev.ps1
.\scripts\build-release.ps1
```

</details>

<details>
<summary>Architecture</summary>

Owl.Rec strictly enforces:
- **Zero DLL Injection**
- **Zero Process Memory Reading**
- **Zero DirectX / API Hooking**

All video/audio capture uses standard OS APIs (DXGI / WGC / WASAPI), while game detection reads only official local HTTP APIs, game-written log files, or foreground window imagery via `Windows.Media.Ocr`.

</details>

<a name="disclaimer"></a>

<details>
<summary>Disclaimer</summary>

1. **Local-First Processing & Privacy**: **Owl.Rec** is a local-first desktop application. All screen capture, audio recording, video databases, and montage exports run locally on your machine and are never uploaded to developer servers. Network requests are strictly read-only for GitHub update checks and public champion/manifest assets.
2. **Anti-Cheat Safety & Compliance**: Owl.Rec relies solely on standard Windows capture APIs (DXGI / WGC / WASAPI) and public/local game integration interfaces, with **zero DLL injection** or game memory tampering. Because third-party anti-cheat and Terms of Service policies may evolve over time, users remain responsible for complying with applicable game rules and use this software at their own discretion.
3. **Copyright & Responsible Sharing**: All intellectual property rights for captured game footage, audio, and assets belong to their respective owners. Use recordings responsibly for personal archival, review, and fair-use sharing only.
4. **System Reliability & Backups**: Video encoding, disk quota cleanup, and file operations depend on hardware, drivers, and storage health. The author makes no guarantee against missed captures, corrupted files, or data loss; please back up important clips independently.
5. **Provided "AS IS"**: Owl.Rec is provided on an "AS IS" and "AS AVAILABLE" basis without warranties of any kind, express or implied. By installing or using Owl.Rec, you acknowledge and agree to these terms.
6. **Free Forever Statement**: **Owl.Rec is completely free forever and is never sold or charged anywhere. If you paid to obtain this software, you have been scammed!** Always download it for free exclusively from the official GitHub repository (`XiaoMo-1119/Owl.Rec`).

</details>

## Credits & Support

<a name="credits"></a>

[<img src="../docs/images/contributors/stevennnccc.jpg" width="36" height="36" alt="">](https://github.com/stevennnccc) **[@stevennnccc](https://github.com/stevennnccc)** · Teamfight Tactics plugin (optional)

[FFmpeg](https://ffmpeg.org/) · [.NET 8 & WPF](https://dotnet.microsoft.com/) · [React](https://react.dev/) · [Lucide Icons](https://lucide.dev/) · [Microsoft Edge WebView2](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) · [Inno Setup](https://jrsoftware.org/isinfo.php)

[GitHub Issues](https://github.com/XiaoMo-1119/Owl.Rec/issues) · [Ko-fi](https://ko-fi.com/xiaomo1119) · [Star History](https://www.star-history.com/#XiaoMo-1119/Owl.Rec&Date)
