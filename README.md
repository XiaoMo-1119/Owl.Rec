# Owl.Rec

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/xiaomo1119)

輕量、本機優先（Local-First）、防作弊安全（零 DLL 注入、零記憶體讀取）的 Windows 遊戲錄影、即時重播與精華合輯剪輯軟體，極簡暗黑電競風格介面。

## 核心特色

- **統一即時重播與時間軸書籤 (`F8`)**：支援分別設定重播前 `5 ～ 300` 秒（預設 30 秒）與重播後 `0 ～ 300` 秒（預設 5 秒）；在「重播／待機／僅手動」模式儲存重播，在「整場對局／螢幕錄影 (`Ctrl+F4`)」模式標記時間軸書籤。
- **遊戲自動偵測與首次模式選擇 OSD**：
  - **英雄聯盟（LoL）**：透過官方 Live Client Data API (`127.0.0.1:2999`) 自動擷取擊殺、死亡、助攻、多殺、大型物件與勝負／KDA／使用英雄頭像。
  - **聯盟戰棋（TFT）**：支援回合勝負、二星／三星升級、階段與勝負名次自動標記。
  - **特戰英豪（VALORANT）**：透過官方本機 Lockfile 與 Presence 自動偵測開局、回合與對戰結束。
  - **通用遊戲與遊戲庫掃描**：支援掃描 Steam / Riot 已安裝遊戲（自動過濾非遊戲工具軟體）、擷取工作列圖標、自訂 `.exe` 與全螢幕前景遊戲偵測；首次啟動遊戲時彈出無干擾角落模式選擇器（`Ctrl+1` ~ `Ctrl+4` 選擇、`Ctrl+Enter` 確認）。
- **四種錄影模式與跨對局剪輯器**：支援「重播 + 事件精華（LoL / TFT / VALORANT 專屬）」、「整場對局錄影」、「僅手動錄影」與「停用」，並內建**影片剪輯器**與**最近刪除回收桶（0 ～ 30 天保留）**。
- **硬體加速擷取（H.264 / H.265）與音訊混音**：DXGI (`ddagrab`) 自動跟隨遊戲螢幕／指定螢幕／WGC 視窗擷取，支援 H.264 與 H.265 (HEVC) 之 NVENC / AMF / QSV / CPU 編碼與 WASAPI 系統／遊戲音訊隔離與麥克風混音。
- **互動式時間軸剪輯與 Discord 匯出**：頭尾裁切、無損快速匯出、Discord 10MB / 25MB 壓縮、直接複製 `.mp4` 到剪貼簿貼上 Discord，支援 GitHub 自動更新與繁中／簡中／英文介面。

---

## 免責聲明 / Disclaimer

### 繁體中文

1. **本機運作與隱私保護**：**Owl.Rec** 為本機優先（Local-First）應用程式，所有螢幕錄影、音訊擷取、影片資料庫與剪輯匯出均在您的本機電腦完成，不會將錄影檔案或個人資料上傳至任何開發者伺服器；僅於自動更新檢查或讀取公開英雄／版本資料時向 GitHub／Riot Data Dragon 發起唯讀請求。
2. **遊戲相容與防作弊原則**：Owl.Rec 僅透過作業系統標準擷取介面（DXGI / WGC / WASAPI）及遊戲公開或本機記錄介面運作，**不會**進行 DLL 注入、記憶體修改或外掛行為。然各家遊戲廠商與反作弊系統政策仍可能調整，使用者應自行遵守相關遊戲之服務條款（ToS），並自行承擔執行錄影工具之風險。
3. **內容版權與合法使用**：透過本軟體錄製、剪輯或分享之畫面、音訊與第三方遊戲素材，其智慧財產權歸屬各自原權利人所有；請僅用於個人紀錄、學習交流與合理使用，嚴禁非法散布或侵權用途。
4. **系統穩定性與檔案保管**：螢幕編碼、FFmpeg 處理與儲存空間配額清理功能受限於硬體效能、驅動程式與磁碟狀況，開發者不對錄影失敗、影像遺失或磁碟容量滿載負任何擔保或賠償責任；建議使用者自行定期備份重要影片與專案資料。
5. **現狀提供與無擔保條款**：本軟體依「現狀（AS IS）」與「可取得性」提供，不附帶任何明示或默示之擔保。繼續安裝或使用 Owl.Rec 即表示您已閱讀、理解並同意本免責聲明之全部條款。
6. **永久免費聲明**：**本軟體永久免費且從不在任何地方收費使用，如果你是付費獲得本軟體，那你被騙啦！**請務必僅透過官方 GitHub 倉庫（`XiaoMo-1119/Owl.Rec`）免費下載使用。

### English

1. **Local-First Processing & Privacy**: **Owl.Rec** is a local-first desktop application. All screen capture, audio recording, video databases, and montage exports run locally on your machine and are never uploaded to developer servers. Network requests are strictly read-only for GitHub update checks and public champion/manifest assets.
2. **Anti-Cheat Safety & Compliance**: Owl.Rec relies solely on standard Windows capture APIs (DXGI / WGC / WASAPI) and public/local game integration interfaces, with **zero DLL injection** or game memory tampering. Because third-party anti-cheat and Terms of Service policies may evolve over time, users remain responsible for complying with applicable game rules and use this software at their own discretion.
3. **Copyright & Responsible Sharing**: All intellectual property rights for captured game footage, audio, and assets belong to their respective owners. Use recordings responsibly for personal archival, review, and fair-use sharing only.
4. **System Reliability & Backups**: Video encoding, disk quota cleanup, and file operations depend on hardware, drivers, and storage health. The author makes no guarantee against missed captures, corrupted files, or data loss; please back up important clips independently.
5. **Provided "AS IS"**: Owl.Rec is provided on an "AS IS" and "AS AVAILABLE" basis without warranties of any kind, express or implied. By installing or using Owl.Rec, you acknowledge and agree to these terms.
6. **Free Forever Statement**: **Owl.Rec is completely free forever and is never sold or charged anywhere. If you paid to obtain this software, you have been scammed!** Always download it for free exclusively from the official GitHub repository (`XiaoMo-1119/Owl.Rec`).

---

## 安裝與使用指南 / Installation & User Guide

### 繁體中文

#### 一、下載與安裝方式
1. 前往本專案的 [**GitHub Releases**](https://github.com/XiaoMo-1119/Owl.Rec/releases) 頁面，展開最新版本的 **Assets** 區塊。
2. 下載安裝包檔案 **`Owl.Rec-vX.X.X-Setup.exe`**（一般使用者無需下載 `-patch.zip`，僅安裝 `.exe` 即可）。
3. 執行下載好的 `.exe` 安裝程式（若 Windows Defender SmartScreen 出現「保護您的電腦」提示，點選 **「其他資訊」→「仍要執行」** 即可）。
4. 選擇安裝語言後，可直接使用預設安裝路徑 **`C:\Program Files (x86)\Owl.Rec`**，或依需求更改至其他磁碟（例如 `D:\Owl.Rec`）：
   - **預設影片輸出資料夾**：會自動設於您的安裝路徑底下（例如 `D:\Owl.Rec\Videos`），可在「設定 → 儲存空間」手動變更。
   - **FFmpeg 錄影核心**：直接整合放置於安裝路徑底下的 `tools\ffmpeg\`（例如 `D:\Owl.Rec\tools\ffmpeg\ffmpeg.exe`），不會額外散落在使用者目錄。

#### 二、首次啟動與遊戲掃描
1. **閱讀並同意免責聲明**：首次開啟 Owl.Rec 會彈出免責聲明，勾選同意後即可進入主畫面。
2. **自動掃描遊戲庫**：首次啟動（或版本更新後啟動）會自動掃描 Steam 與 Riot（英雄聯盟、聯盟戰棋、特戰英豪）遊戲，您也可隨時於 **「遊戲錄製規則」→「掃描遊戲」** 挑選指定磁碟手動刷新掃描，或點擊 **「新增遊戲 (.exe)」** 加入任意遊戲。

#### 三、日常錄影與操作教學
1. **初次啟動新遊戲（模式選擇浮窗）**：
   - 當開啟尚未確認過錄影規則的遊戲時，右上角會彈出選擇器，可用 **滑鼠直接點擊** 或按 **`Ctrl + 1~4`** 挑選模式，再點擊確認或按 **`Ctrl + Enter`** 套用：
     - **重播 + 事件精華**（支援 英雄聯盟 LoL、聯盟戰棋 TFT、特戰英豪 VALORANT）：自動偵測擊殺／回合／大型物件並串接成對局精華，同時支援隨時按 `F8` 存即時重播。
     - **整場對局錄影**：從開局自動錄製至對戰結束；錄影途中按 `F8` 可新增時間軸書籤。
     - **僅手動錄影**：進入遊戲後只待命不自動存檔，按 `F8` 時才儲存重播，或按 `Ctrl + F4` 手動錄屏。
     - **停用**：不自動開啟錄影。
2. **沒有開遊戲也能隨時錄（標題列快速操作）**：
   - **啟動待機錄影**：僅於背景寫入重播緩衝，**按下 `F8`（儲存重播）時才輸出影片檔**，平常不會無端佔用硬碟。
   - **開始螢幕錄影 (`Ctrl + F4`)**：立即錄製目前設定的螢幕或視窗，再按一次停止並儲存（錄製期間按 `F8` 可加上書籤）。
3. **進階設定推薦**：
   - **音訊隔離**：可於 **「錄影與音訊 → 音訊」** 勾選 **「只錄製遊戲音訊」** 或 **「只錄製遊戲 + Discord」**，輕鬆排除瀏覽器與系統提示音。
   - **畫質與編碼**：點擊軟體最上方青藍色的 **`1080p 60FPS`** 膠囊按鈕可直達錄影設定，推薦使用 GPU 硬體編碼器（NVENC / AMF / QSV）與系統建議碼率。
   - **剪輯與匯出**：於 **「影片庫」** 點開影片即可開關裁切把手、快速跳轉事件時間軸，支援無損匯出、Discord 10MB / 25MB 壓縮與 **一鍵複製檔案貼上 Discord**；亦可在左側 **「剪輯器」** 跨對局串接多段精華。
   - **線上增量更新**：之後若有新版，只需在 **「設定 → 系統與更新」** 點擊一鍵更新；若安裝於可寫入目錄將優先以增量更新下載變更的應用程式檔案，若安裝於 `C:\Program Files (x86)\Owl.Rec` 等受保護目錄則會自動透過 `Setup.exe` 完成提權升級（`tools\ffmpeg` 核心可於系統設定中獨立更新或隨安裝包更新）。

---

### English

#### 1. Download & Installation
1. Open the [**GitHub Releases**](https://github.com/XiaoMo-1119/Owl.Rec/releases) page and expand **Assets** on the latest release.
2. Download the installer **`Owl.Rec-vX.X.X-Setup.exe`** (you do **not** need `-patch.zip` for installation).
3. Run the `.exe` installer (if Windows Defender SmartScreen appears, click **More info → Run anyway**).
4. Pick your installer language and install to the default path **`C:\Program Files (x86)\Owl.Rec`** or any custom drive/folder such as `D:\Owl.Rec`:
   - **Default Recordings Folder**: Automatically maps to `<InstallDir>\Videos` (e.g., `D:\Owl.Rec\Videos`), and can be customized anytime under **Settings → Storage**.
   - **FFmpeg Engine**: Stored directly inside `<InstallDir>\tools\ffmpeg\` (e.g., `D:\Owl.Rec\tools\ffmpeg\ffmpeg.exe`) cleanly alongside the app.

#### 2. First Launch & Game Library Setup
1. **Disclaimer Consent**: On first launch, review and accept the Free-Forever & Local-First disclaimer.
2. **Automatic Game Scan**: Owl.Rec automatically scans installed Steam and Riot titles (League of Legends, Teamfight Tactics, VALORANT) on first launch and updates. You can re-scan specific drives anytime from **Game Integrations → Scan Games**, or click **Add Game (.exe)** to add custom titles.

#### 3. Recording & Everyday Workflow
1. **First-Time Game Mode Picker**:
   - The first time you launch an unconfigured game, an unobtrusive overlay appears in the top-right corner without stealing focus. Choose a mode using **Mouse Click** or **`Ctrl + 1~4`**, then click **Confirm** or press **`Ctrl + Enter`**:
     - **Replay + Auto Highlights** *(LoL, TFT, VALORANT)*: Automatically stitches kills, rounds, and major objectives into a match highlight reel, while still letting you save instant replays with `F8`.
     - **Full Match Recording**: Records the entire match start-to-finish; press `F8` anytime to drop a timeline bookmark.
     - **Manual Only**: Keeps a lightweight standby buffer without saving automatically until you press `F8` (Save Replay) or `Ctrl + F4` (Screen Rec).
     - **Disabled**: Disables automatic capture for that game.
2. **Quick Actions Anytime (Title Bar)**:
   - **Standby Recording**: Buffers quietly and saves clips **only when you press `F8`**.
   - **Screen Recording (`Ctrl + F4`)**: Starts recording your configured capture source immediately; press `F8` while recording to add bookmarks, and press `Ctrl + F4` again to stop & save.
3. **Useful Features & Tips**:
   - **Audio Isolation**: Under **Recording & Audio → Audio**, pick **Record Game Audio Only** or **Record Game + Discord** to exclude browser tabs and Windows system sounds cleanly.
   - **Quality Shortcut**: Click the glowing cyan **`1080p 60FPS`** pill in the title bar to jump directly to Video Capture settings.
   - **Trim, Share & Montage**: Open any clip in **Library** to toggle trim handles, jump to event markers, export for Discord (10 MB / 25 MB), or **copy `.mp4` straight to your clipboard** to paste into Discord; use **Video Editor** to merge highlights across matches.
   - **One-Click Updates**: Check **System & Updates** anytime; user-writable folders (e.g., `D:\Owl.Rec`) apply lightweight delta updates for changed app files automatically, while protected Program Files installs fall back cleanly to the elevated `Setup.exe` installer (FFmpeg binaries under `tools\ffmpeg` update via Settings or the installer).
