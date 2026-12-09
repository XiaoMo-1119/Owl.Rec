<div align="center">

<img src="docs/images/logo.png" width="112" height="112" alt="Owl.Rec 標誌">

# Owl.Rec

**輕量、本機優先、100% 防作弊安全的 Windows 遊戲錄影與精華剪輯軟體**

**繁體中文** · [简体中文](readme/README.zh-CN.md) · [English](readme/README.en.md)

[![最新版本](https://img.shields.io/github/v/release/XiaoMo-1119/Owl.Rec?include_prereleases&sort=semver&label=%E6%9C%80%E6%96%B0%E7%89%88%E6%9C%AC&color=2f80ed)](https://github.com/XiaoMo-1119/Owl.Rec/releases)
[![下載量](https://img.shields.io/github/downloads/XiaoMo-1119/Owl.Rec/total?label=%E4%B8%8B%E8%BC%89%E9%87%8F&color=2ea44f)](https://github.com/XiaoMo-1119/Owl.Rec/releases)
[![平台](https://img.shields.io/badge/%E5%B9%B3%E5%8F%B0-Windows%2010%20%2F%2011%20(x64)-0078D4)](#-系統要求)
[![技術架構](https://img.shields.io/badge/%E6%9E%B6%E6%A7%8B-.NET%208%20%2B%20React-7c3aed)](#-系統架構與防作弊原則)
[![防作弊安全](https://img.shields.io/badge/%E9%98%B2%E4%BD%9C%E5%BC%8A-%E9%9B%B6%20DLL%20%E6%B3%A8%E5%85%A5-10b981)](#-系統架構與防作弊原則)

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/xiaomo1119)

[特性](#-特性) · [實機截圖](#-實機介面截圖) · [支援遊戲](#-支援遊戲) · [下載](#-下載與安裝) · [快速上手](#-快速上手) · [快捷鍵](#-快捷鍵) · [免責聲明](#disclaimer)

</div>

<br>

<img src="docs/images/screenshot-main.png" alt="Owl.Rec 影片庫主介面，展示英雄聯盟、CS2、Apex 英雄、虹彩六號、PUBG 與聯盟戰棋的精華片段與事件標記、KDA 戰績與容量配額狀態。">

<br>

**Owl.Rec** 採用 .NET 8 與 React 打造，透過 Windows 標準擷取介面（DXGI / WGC / WASAPI）與遊戲官方公開本機 API、本機日誌或 Windows 原生 OCR 進行 **100% 外部偵測與錄影**，全程零 DLL 注入、零記憶體讀取、零任何系統掛鉤。內建即時重播緩衝、10 款熱門遊戲自動精華串接、無損時間軸裁切與多片段合輯剪輯器，極簡暗黑電競風格一次到位。

> [!IMPORTANT]
> **永久免費與防詐騙聲明**：**本軟體永久免費且從不在任何地方收費使用，如果你是付費獲得本軟體，那你被騙啦！** 請務必僅透過官方 GitHub 倉庫（[`XiaoMo-1119/Owl.Rec`](https://github.com/XiaoMo-1119/Owl.Rec/releases)）免費下載使用。

## ⭐ Star 趨勢

如果 **Owl.Rec** 幫你留住了精彩的五連殺與殘局瞬間，歡迎在 GitHub 上點亮 Star！這是對這個軟體最直接的支持，也能讓更多玩家認識它。

<a href="https://www.star-history.com/#XiaoMo-1119/Owl.Rec&Date">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/svg?repos=XiaoMo-1119/Owl.Rec&type=Date&theme=dark">
    <img src="https://api.star-history.com/svg?repos=XiaoMo-1119/Owl.Rec&type=Date" alt="Owl.Rec 的 Star 趨勢圖">
  </picture>
</a>

## ✨ 特性

<table>
<tr>
<td width="50%" valign="top"><img src="docs/images/features/library.svg" width="410" alt="Owl.Rec 影片庫支持全部、對局精華、即時重播、完整對局、剪輯匯出與已收藏分類，具備收藏保護彈窗與檔案遺失偵測"><br><b>智慧影片庫與安全防護</b>：清單／格狀雙視圖、獨立「剪輯匯出」分類、收藏刪除二次警示保護（支援徹底刪除文案切換），並自動偵測原檔遺失避免黑畫面誤導。</td>
<td width="50%" valign="top"><img src="docs/images/features/timeline-trim.svg" width="410" alt="互動式事件時間軸與無損裁切介面，可一鍵取消或保存剪輯並壓縮至 Discord 10MB/25MB"><br><b>互動時間軸、無損裁切與 Discord 分享</b>：直接於時間軸拖曳黃金裁切區間或按 <kbd>I</kbd> / <kbd>O</kbd> 快速設點，「取消剪輯 / 保存剪輯」無損直出（<code>-c copy</code>），支援一鍵複製 <code>.mp4</code> 貼上 Discord 與 10MB / 25MB 壓縮。</td>
</tr>
<tr>
<td width="50%" valign="top"><img src="docs/images/features/montage.svg" width="410" alt="跨對局多片段剪輯器，將英雄聯盟、CS2 與 Apex 精華片段排列至時間軸匯出合輯"><br><b>跨對局多片段剪輯器</b>：把來自不同遊戲與不同對局的精華片段拖入同一條時間軸，支援段落分割、複製、獨立音量微調、起訖秒數輸入與多預設畫質合成匯出。</td>
<td width="50%" valign="top"><img src="docs/images/features/game-rules.svg" width="410" alt="支援 10 款遊戲自動偵測與 5 種錄影模式，事件前導與延伸秒數皆可達 180 秒且支援點擊輸入"><br><b>5 種錄影模式與 10 款遊戲規則</b>：細分「精華模式」、「完整對局錄影」、「完整遊戲（開到關）」、「僅手動」與「停用」；精華模式同時支援 <kbd>F8</kbd> 重播與 <kbd>Ctrl</kbd>+<kbd>F4</kbd> 手動錄影，事件前導／延伸上限高達 180 秒，並嚴格分流 LoL 與聯盟戰棋大廳。</td>
</tr>
<tr>
<td width="50%" valign="top"><img src="docs/images/features/osd-picker.svg" width="410" alt="遊戲內不搶焦點 ModePickerWindow 與即時事件通知 ToastWindow"><br><b>零干擾遊戲內 OSD 與模式選擇器</b>：首次開啟新遊戲於右上角優雅浮現選擇器（<kbd>Ctrl</kbd>+<kbd>1</kbd>～<kbd>Ctrl</kbd>+<kbd>5</kbd> 挑選、<kbd>Ctrl</kbd>+<kbd>Enter</kbd> 確認），事件當下即時推播，可在通用設定自由調整 50%–300% 縮放並即時預覽。</td>
<td width="50%" valign="top"><img src="docs/images/features/audio-encoder.svg" width="410" alt="GPU 硬體編碼與 WASAPI 遊戲和 Discord 音訊隔離"><br><b>GPU 硬體編碼與遊戲 + Discord 音訊隔離</b>：透過 DXGI（<code>ddagrab</code>）零拷貝支援 NVIDIA NVENC / AMD AMF / Intel QSV（H.264 / H.265，最高 4K 144FPS），並可勾選「只錄遊戲」或「只錄遊戲 + Discord」徹底排除瀏覽器與系統雜音。</td>
</tr>
<tr>
<td colspan="2" valign="top"><img src="docs/images/features/anticheat-pipeline.svg" width="840" alt="Owl.Rec 100% 外部擷取與本機優先資料流，無 DLL 注入與記憶體讀取"><br><b>100% 外部防作弊安全與本機優先架構</b>：所有影像擷取、音訊混音、事件辨識與影片資料庫均在您的電腦本機執行，不讀取遊戲記憶體、不注入任何 DLL 或掛鉤 DirectX，安心相容 Vanguard、EAC、VAC、BattlEye 等主流反作弊系統。</td>
</tr>
</table>

<table>
<tr>
<td width="50%" valign="top"><b>統一重播與書籤（<kbd>F8</kbd>）</b><br>在重播／待機／手動模式下按下 <kbd>F8</kbd> 立即回溯儲存 <code>5–300</code> 秒（預設 30 秒）+ 後續 <code>0–300</code> 秒重播；在整場對局／螢幕錄影（<kbd>Ctrl</kbd>+<kbd>F4</kbd>）期間按下則標記時間軸書籤。</td>
<td width="50%" valign="top"><b>點擊輸入數值與視窗尺寸記憶</b><br>全介面所有滑桿旁的數值皆可直接點擊手動輸入精確數字（秒數、碼率、音量與縮放比例）；每次調整主視窗大小與最大化狀態都會自動記憶，下次開啟完整還原。</td>
</tr>
<tr>
<td width="50%" valign="top"><b>回收桶保留與磁碟容量配額</b><br>內建「最近刪除」回收桶（支援 <code>0–30</code> 天自動清理；設為 <code>0</code> 天時將提示永久刪除），搭配自訂容量上限自動淘汰舊檔，兼顧安全與硬碟空間。</td>
<td width="50%" valign="top"><b>全自動遊戲庫掃描與自訂 <kbd>.exe</kbd></b><br>首次啟動與更新後自動掃描 Steam 與 Riot 已安裝遊戲（自動過濾非遊戲工具），亦可指定磁碟重新掃描，或開啟「自動偵測全螢幕前景遊戲」隨時納入任意遊戲。</td>
</tr>
<tr>
<td width="50%" valign="top"><b>~3 MB 輕量增量更新</b><br>透過 <code>updates</code> 差異更新分支自動下載 SHA-256 變更檔案補丁（約 2.9 MB），若安裝於受保護的 <code>Program Files</code> 目錄亦會無縫呼叫 <code>Setup.exe</code> 提權升級。</td>
<td width="50%" valign="top"><b>極簡精實安裝包與獨立目錄</b><br>安裝包僅約 79 MB，預設將 <code>Videos</code> 與 <code>tools\ffmpeg</code> 整潔收納於安裝目錄內，支援繁體中文、簡體中文、English 三語介面與分頁獨立重設預設值。</td>
</tr>
</table>

<sub>以上動態圖示依 Owl.Rec v2.6.0 介面機制繪製，以下為軟體實際執行擷取之真實畫面。</sub>

## 🖼️ 實機介面截圖

<table>
<tr>
<td width="50%" valign="top"><img src="docs/images/screenshots/player-trim.png" alt="影片播放器、多章節事件時間軸與無損裁切實機畫面"><br><b>播放器、事件時間軸與無損裁切</b>：一鍵跳轉高光章節、啟用黃金裁切區間與 Discord 一鍵分享。</td>
<td width="50%" valign="top"><img src="docs/images/screenshots/editor.png" alt="跨對局多片段剪輯器實機畫面"><br><b>跨對局多片段剪輯器</b>：自由排列 LoL、CS2、Apex 片段，即時預覽、分割與微調區間。</td>
</tr>
<tr>
<td width="50%" valign="top"><img src="docs/images/screenshots/games.png" alt="遊戲錄製規則與五種錄影模式設定實機畫面"><br><b>遊戲錄製規則</b>：5 種錄影模式自由切換、事件勾選、180 秒前後延伸與 LoL / TFT 自動分流。</td>
<td width="50%" valign="top"><img src="docs/images/screenshots/settings.png" alt="WASAPI 遊戲與 Discord 音訊隔離設定實機畫面"><br><b>WASAPI 音訊隔離與畫質設定</b>：勾選「只錄製遊戲 + Discord」即刻擁有純淨無雜音的遊戲音軌。</td>
</tr>
</table>

## 🎮 支援遊戲

Owl.Rec 針對下列 **10 款遊戲** 內建專門的外部對局與事件辨識引擎，並對任何 Steam、Riot 或自訂全螢幕前景遊戲提供完整手動錄影／重播體驗：

| 遊戲 | 偵測方式 | 自動識別事件與功能 | 反作弊相容 |
| :--- | :--- | :--- | :--- |
| **英雄聯盟 (League of Legends)** | 官方 Live Client Data API (`:2999`) | 擊殺、多殺、飛龍／巴龍／預示者、陣亡、助攻、英雄頭像與 KDA／勝負 | Vanguard 安全 |
| **聯盟戰棋 (Teamfight Tactics)** | Live Client (`:2999`) + GameLogs + 原生 OCR | 自動與 LoL 分流（大廳不錄影），偵測回合勝負、二／三星升級、階段切換 | Vanguard 安全 |
| **特戰英豪 (VALORANT)** | Riot 本機 Lockfile + Presence | 自動偵測開局、回合結束與整場對戰邊界，精準對應對局存檔 | Vanguard 安全 |
| **Counter-Strike 2 (CS2)** | Valve 官方 GSI (`:41928`) + 原生 OCR | 首次自動生成 GSI 設定檔，偵測擊殺、連殺、爆頭、炸彈／回合與比賽勝負 | VAC 安全 |
| **PUBG: BATTLEGROUNDS** | 個人橫幅 Windows 原生 HUD OCR | 僅辨識個人擊殺／淘汰橫幅（排除右上全局擊殺牆）與名次結算 | BattlEye / Zakynthos 安全 |
| **虹彩六號：圍攻行動 (R6 Siege)** | DX11 / Vulkan 專屬 HUD OCR | 偵測個人分數彈窗、連續擊殺與回合勝利橫幅（排除 BattlEye 啟動器） | BattlEye / QB 安全 |
| **Apex 英雄 (Apex Legends)** | HUD OCR（DXGI / GDI）+ Live API | 自動偵測擊殺、擊倒、小隊殲滅與回合結算 | EAC 安全 |
| **鬥陣特攻 2 (Overwatch 2)** | HUD OCR + Workshop Logs | 偵測消滅、連續消滅與對局邊界標記 | 外部安全 |
| **符文大地傳說 (LoR)** | Riot 本機 Client API (`:21337`) | 自動偵測 PvP / PvE 對局開始與結束 | 外部安全 |
| **戰鎚 40K：黑潮 (Darktide)** | `console_logs` 即時解析 | 精準擷取任務開局、結算與診斷紀錄測試工具 | EAC 安全 |
| **其他所有遊戲 / Webhook** | 全螢幕前景偵測 + 本機 HTTP Webhook | 首次啟動彈出 `Ctrl+1~5` 模式選擇器，並提供本機 Webhook 端口供進階串接 | 100% 外部 |

<details>
<summary><b>查看各遊戲最佳化提示（OCR 無邊框模式 / CS2 GSI / LoR 端點）</b></summary>

- **使用 HUD OCR 偵測的遊戲**（Apex 英雄、鬥陣特攻 2、PUBG、虹彩六號）：建議於遊戲畫面設定選擇 **「無邊框全螢幕 (Borderless Windowed)」** 或預設解析度，可讓 Windows 原生 OCR 發揮最穩定、最低延遲的文字辨識率；請確認系統已安裝對應語系的 Windows 語言包或 OCR 辨識元件（軟體會自動從系統已安裝語言動態選用）。
- **Counter-Strike 2 (CS2)**：切換至 CS2 規則或開啟遊戲時，Owl.Rec 會嘗試自動寫入官方 `gamestate_integration_owlrec.cfg` 至 Steam CS2 設定資料夾，無需手動設定。
- **符文大地傳說 (Legends of Runeterra)**：請於遊戲設定中啟用「第三方端點 (Third-Party Endpoints)」並維持預設連接埠 `21337`。

</details>

## 📦 下載與安裝

前往 [**GitHub Releases**](https://github.com/XiaoMo-1119/Owl.Rec/releases) 下載最新版本的安裝包檔案：

| 檔案名稱 | 用途說明 |
| :--- | :--- |
| **`Owl.Rec-vX.X.X-Setup.exe`** | **完整安裝程式（一般玩家下載此檔）**。內含程式本體、WebView2 執行檢查與獨立 `tools\ffmpeg` 目錄，預設安裝至 `C:\Program Files (x86)\Owl.Rec`，亦可自行選擇如 `D:\Owl.Rec`。 |
| **`Owl.Rec-vX.X.X-patch.zip`** | **增量更新補丁包（免手動下載）**。供軟體內「設定 → 系統與更新」進行約 2.9 MB 的差異自動更新使用，一般使用者直接下載 `.exe` 安裝即可。 |

- 若 Windows Defender SmartScreen 出現「保護您的電腦」提示，點選 **「其他資訊」→「仍要執行」** 即可（獨立開發無購買商業 EV 簽章，倉庫原始碼與 CI 建置流程完全公開可檢視）。
- 預設影片輸出位置會自動跟隨 `<InstallDir>\Videos`（例如 `D:\Owl.Rec\Videos`），可隨時於 **「設定 → 儲存空間」** 變更。

## 💻 系統要求

- **作業系統**：Windows 10（1903 以上）或 Windows 11（64 位元）
- **顯示卡建議**：NVIDIA GTX 10 系列以上（NVENC）、AMD Radeon RX 5000 以上（AMF）或 Intel Quick Sync（QSV），亦支援純 CPU `libx264` 軟體編碼
- **執行環境**：Windows 內建 Microsoft Edge WebView2 Runtime（若缺漏將由安裝程式引導安裝）；安裝程式已自帶 `.NET 8` 執行檔與輕量化 `ffmpeg.exe`

## 🚀 快速上手

1. **首次啟動與授權確認**：開啟 Owl.Rec 後閱讀並同意永久免費與本機隱私聲明，軟體隨即自動掃描本機的 Steam 與 Riot 遊戲庫。
2. **進入遊戲按 <kbd>Ctrl</kbd>+<kbd>1</kbd>～<kbd>5</kbd> 選模式**：首次執行任何遊戲時，右上角會彈出不搶焦點的模式選擇器，挑選 **精華模式**、**完整對局**、**完整遊戲**、**僅手動** 或 **停用**，按 <kbd>Ctrl</kbd>+<kbd>Enter</kbd> 確認即可。
3. **重播、剪輯與貼上 Discord**：平時在背景待機不佔空間，精彩時刻按 <kbd>F8</kbd> 存下重播（或由遊戲事件自動串接成對局精華，亦可隨時按 <kbd>Ctrl</kbd>+<kbd>F4</kbd> 額外手動錄影），隨後至 **「影片庫」** 點開影片使用無損裁切與一鍵複製貼上 Discord！

## 🔑 快捷鍵

| 操作情境 | 快捷鍵（預設 / 固定） | 功能說明 |
| :--- | :--- | :--- |
| **即時重播 / 書籤** | <kbd>F8</kbd> | 在重播／待機／手動模式下儲存重播；在整場對局／螢幕錄影期間標記書籤 |
| **手動螢幕錄影** | <kbd>Ctrl</kbd>+<kbd>F4</kbd> | 立即開始／停止目前來源的螢幕或遊戲視窗錄影 |
| **手動事件書籤** | <kbd>F9</kbd> | 獨立於重播之外手動加上自訂時間軸書籤 |
| **OSD 模式選擇** | <kbd>Ctrl</kbd>+<kbd>1</kbd> ～ <kbd>Ctrl</kbd>+<kbd>5</kbd> | 切換 1.精華模式 / 2.完整對局 / 3.完整遊戲 / 4.僅手動 / 5.停用 |
| **OSD 確認套用** | <kbd>Ctrl</kbd>+<kbd>Enter</kbd> | 確認目前選中的遊戲錄影模式並關閉 OSD |
| **播放器控制** | <kbd>Space</kbd> / <kbd>←</kbd> <kbd>→</kbd> | 播放／暫停，或快退／快進 5 秒 |
| **裁切快速設點** | <kbd>I</kbd> / <kbd>O</kbd> | 開啟裁切工具後，快速設定裁切起點（In）與終點（Out） |

## 🔧 從原始碼建置

需具備 **.NET 8 SDK**、**Node.js 20+** 與 **Inno Setup 6**（打包安裝檔時需要）：

```powershell
# 1. 下載 FFmpeg 核心至 tools\ffmpeg\
.\scripts\setup-ffmpeg.ps1

# 2. 開發模式（編譯前端並啟動桌面應用）
.\scripts\dev.ps1

# 3. 正式發布建置與產出安裝包 + 差異補丁（dist\）
.\scripts\build-release.ps1
```

## 🛡️ 系統架構與防作弊原則

Owl.Rec 嚴格遵守以下技術邊界：
- **零 DLL 注入（Zero DLL Injection）**：不將任何 `.dll` 注入遊戲處理程序。
- **零記憶體讀取（Zero Process Memory Reading）**：絕不呼叫 `ReadProcessMemory` 或解析遊戲內部指標。
- **零系統掛鉤（Zero DirectX / API Hooking）**：不掛鉤 `d3d11.dll`、`dxgi.dll` 或任何 Win32 API。
- **純外部安全來源**：畫面依賴作業系統標準 DXGI / WGC、音訊依賴 WASAPI Audio Session 隔離、對局資訊則嚴格限制為遊戲廠商公開之本機 HTTP API、遊戲自寫之本機文字日誌，以及針對遊戲視窗區域的 `Windows.Media.Ocr` 螢幕影像辨識。

<a name="disclaimer"></a>

## ⚖️ 免責聲明

1. **本機運作與隱私保護**：**Owl.Rec** 為本機優先（Local-First）應用程式，所有螢幕錄影、音訊擷取、影片資料庫與剪輯匯出均在您的本機電腦完成，不會將錄影檔案或個人資料上傳至任何開發者伺服器；僅於自動更新檢查或讀取公開英雄／版本資料時向 GitHub／Riot Data Dragon 發起唯讀請求。
2. **遊戲相容與防作弊原則**：Owl.Rec 僅透過作業系統標準擷取介面（DXGI / WGC / WASAPI）及遊戲公開或本機記錄介面運作，**不會**進行 DLL 注入、記憶體修改或外掛行為。然各家遊戲廠商與反作弊系統政策仍可能調整，使用者應自行遵守相關遊戲之服務條款（ToS），並自行承擔執行錄影工具之風險。
3. **內容版權與合法使用**：透過本軟體錄製、剪輯或分享之畫面、音訊與第三方遊戲素材，其智慧財產權歸屬各自原權利人所有；請僅用於個人紀錄、學習交流與合理使用，嚴禁非法散布或侵權用途。
4. **系統穩定性與檔案保管**：螢幕編碼、FFmpeg 處理與儲存空間配額清理功能受限於硬體效能、驅動程式與磁碟狀況，開發者不對錄影失敗、影像遺失或磁碟容量滿載負任何擔保或賠償責任；建議使用者自行定期備份重要影片與專案資料。
5. **現狀提供與無擔保條款**：本軟體依「現狀（AS IS）」與「可取得性」提供，不附帶任何明示或默示之擔保。繼續安裝或使用 Owl.Rec 即表示您已閱讀、理解並同意本免責聲明之全部條款。
6. **永久免費聲明**：**本軟體永久免費且從不在任何地方收費使用，如果你是付費獲得本軟體，那你被騙啦！** 請務必僅透過官方 GitHub 倉庫（`XiaoMo-1119/Owl.Rec`）免費下載使用。

## 🙏 致謝與支持

Owl.Rec 建置於優秀的開源生態之上：[FFmpeg](https://ffmpeg.org/)、[.NET 8 & WPF](https://dotnet.microsoft.com/)、[React](https://react.dev/)、[Lucide Icons](https://lucide.dev/)、[Microsoft Edge WebView2](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) 與 [Inno Setup](https://jrsoftware.org/isinfo.php)。

<a name="credits"></a>

<table align="center">
  <tr>
    <td align="center" width="160">
      <a href="https://github.com/stevennnccc">
        <img src="docs/images/contributors/stevennnccc.jpg" width="88" height="88" alt=""><br>
        <b>@stevennnccc</b><br>
        <b>聯盟戰棋插件製作</b>
      </a>
    </td>
  </tr>
</table>

歡迎透過 [GitHub Issues](https://github.com/XiaoMo-1119/Owl.Rec/issues) 回報問題或建議支援的新遊戲；如果這款免費軟體對您有幫助，也歡迎請作者喝杯咖啡：

<div align="center">

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/xiaomo1119)

<br>
<sub>Owl.Rec · 輕量本機遊戲錄影與精華剪輯套件 · XiaoMo-1119</sub>

</div>
