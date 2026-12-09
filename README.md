<div align="center">

<img src="docs/images/logo.png" width="64" height="64" alt="Owl.Rec 標誌">

# Owl.Rec

**輕量、本機優先的 Windows 遊戲錄影與精華剪輯軟體**

**[下載 Windows 安裝程式 · v1.0.1 (x64)](https://github.com/XiaoMo-1119/Owl.Rec/releases/download/v1.0.1/Owl.Rec-v1.0.1-Setup.exe)** · [版本說明](https://github.com/XiaoMo-1119/Owl.Rec/releases/tag/v1.0.1)

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/xiaomo1119)

**繁體中文** · [简体中文](readme/README.zh-CN.md) · [English](readme/README.en.md)

</div>

[![Owl.Rec v1.0.1 · 對局時間軸 · 示範資料](docs/images/screenshots/readme-v1.0.1-player.png)](docs/images/screenshots/readme-v1.0.1-player.png)

<sub>Owl.Rec v1.0.1 · 對局時間軸 · 示範資料</sub>

## 快速上手

1. **首次啟動與授權確認**：開啟 Owl.Rec 後閱讀並同意永久免費與本機隱私聲明，軟體隨即自動掃描本機的 Steam 與 Riot 遊戲庫。
2. **進入遊戲按 <kbd>Ctrl</kbd>+<kbd>1</kbd>～<kbd>5</kbd> 選模式**：右上角會彈出不搶焦點的模式選擇器，挑選 **精華模式**、**完整對局**、**完整遊戲**、**僅手動** 或 **停用**，按 <kbd>Ctrl</kbd>+<kbd>Enter</kbd> 確認即可。
3. **重播、剪輯與貼上 Discord**：<kbd>F8</kbd>：在待機時儲存重播；在整場對局／螢幕錄影期間標記書籤。至「影片庫」裁切或匯出。

## 支援遊戲

**內建對局／事件辨識** · 英雄聯盟、聯盟戰棋、VALORANT、CS2、PUBG、虹彩六號、Apex 英雄、鬥陣特攻 2、LoR、戰鎚 40K：黑潮

**其他遊戲** · 手動錄影／重播

<details>
<summary>各遊戲自動辨識事件</summary>

| 遊戲 | 自動識別事件與功能 |
| :--- | :--- |
| **英雄聯盟 (League of Legends)** | 擊殺、多殺、飛龍／巴龍／預示者、陣亡、助攻、英雄頭像與 KDA／勝負 |
| **聯盟戰棋 (Teamfight Tactics)** | 自動與 LoL 分流（大廳不錄影），偵測回合勝負、二／三星升級、階段切換 |
| **特戰英豪 (VALORANT)** | 自動偵測開局、回合結束與整場對戰邊界，精準對應對局存檔 |
| **Counter-Strike 2 (CS2)** | 首次自動生成 GSI 設定檔，偵測擊殺、連殺、爆頭、炸彈／回合與比賽勝負 |
| **PUBG: BATTLEGROUNDS** | 僅辨識個人擊殺／淘汰橫幅（排除右上全局擊殺牆）與名次結算 |
| **虹彩六號：圍攻行動 (R6 Siege)** | 偵測個人分數彈窗、連續擊殺與回合勝利橫幅（排除 BattlEye 啟動器） |
| **Apex 英雄 (Apex Legends)** | 自動偵測擊殺、擊倒、小隊殲滅與回合結算 |
| **鬥陣特攻 2 (Overwatch 2)** | 偵測消滅、連續消滅與對局邊界標記 |
| **符文大地傳說 (LoR)** | 自動偵測 PvP / PvE 對局開始與結束 |
| **戰鎚 40K：黑潮 (Darktide)** | 精準擷取任務開局、結算與診斷紀錄測試工具 |

<details>
<summary><b>查看各遊戲最佳化提示（OCR 無邊框模式 / CS2 GSI / LoR 端點）</b></summary>

- **使用 HUD OCR 偵測的遊戲**（Apex 英雄、鬥陣特攻 2、PUBG、虹彩六號）：建議於遊戲畫面設定選擇 **「無邊框全螢幕 (Borderless Windowed)」** 或預設解析度，可讓 Windows 原生 OCR 發揮最穩定、最低延遲的文字辨識率；請確認系統已安裝對應語系的 Windows 語言包或 OCR 辨識元件（軟體會自動從系統已安裝語言動態選用）。
- **Counter-Strike 2 (CS2)**：切換至 CS2 規則或開啟遊戲時，Owl.Rec 會嘗試自動寫入官方 `gamestate_integration_owlrec.cfg` 至 Steam CS2 設定資料夾，無需手動設定。
- **符文大地傳說 (Legends of Runeterra)**：請於遊戲設定中啟用「第三方端點 (Third-Party Endpoints)」並維持預設連接埠 `21337`。

</details>

</details>

## 特性

- **播放器、事件時間軸與無損裁切**：一鍵跳轉高光章節、啟用黃金裁切區間與 Discord 一鍵分享。
- **跨對局多片段剪輯器**：把來自不同遊戲與不同對局的精華片段拖入同一條時間軸。
- **GPU 硬體編碼與遊戲 + Discord 音訊隔離**：「只錄遊戲」或「只錄遊戲 + Discord」。

<details>
<summary>影片庫 · 示範資料</summary>

[![英雄聯盟、虹彩六號與戰鎚 40K：黑潮的示範片段](docs/images/screenshots/readme-v1.0.1-library.png)](docs/images/screenshots/readme-v1.0.1-library.png)

</details>

## 安裝與技術資料

<details>
<summary>系統要求</summary>

- **作業系統**：Windows 10（1903 以上）或 Windows 11（64 位元）
- **顯示卡建議**：NVIDIA GTX 10 系列以上（NVENC）、AMD Radeon RX 5000 以上（AMF）或 Intel Quick Sync（QSV），亦支援純 CPU `libx264` 軟體編碼
- **執行環境**：Windows 內建 Microsoft Edge WebView2 Runtime（若缺漏將由安裝程式引導安裝）；安裝程式已自帶 `.NET 8` 執行檔與輕量化 `ffmpeg.exe`

- 預設影片輸出位置會自動跟隨 `<InstallDir>\Videos`（例如 `D:\Owl.Rec\Videos`），可隨時於 **「設定 → 儲存空間」** 變更。

</details>

<details>
<summary>快捷鍵</summary>

| 操作情境 | 快捷鍵（預設 / 固定） | 功能說明 |
| :--- | :--- | :--- |
| **即時重播 / 書籤** | <kbd>F8</kbd> | 在重播／待機／手動模式下儲存重播；在整場對局／螢幕錄影期間標記書籤 |
| **手動螢幕錄影** | <kbd>Ctrl</kbd>+<kbd>F4</kbd> | 立即開始／停止目前來源的螢幕或遊戲視窗錄影 |
| **手動事件書籤** | <kbd>F9</kbd> | 獨立於重播之外手動加上自訂時間軸書籤 |
| **OSD 模式選擇** | <kbd>Ctrl</kbd>+<kbd>1</kbd> ～ <kbd>Ctrl</kbd>+<kbd>5</kbd> | 切換 1.精華模式 / 2.完整對局 / 3.完整遊戲 / 4.僅手動 / 5.停用 |
| **OSD 確認套用** | <kbd>Ctrl</kbd>+<kbd>Enter</kbd> | 確認目前選中的遊戲錄影模式並關閉 OSD |
| **播放器控制** | <kbd>Space</kbd> / <kbd>←</kbd> <kbd>→</kbd> | 播放／暫停，或快退／快進 5 秒 |
| **裁切快速設點** | <kbd>I</kbd> / <kbd>O</kbd> | 開啟裁切工具後，快速設定裁切起點（In）與終點（Out） |

</details>

<details>
<summary>從原始碼建置</summary>

需具備 **.NET 8 SDK**、**Node.js 20+** 與 **Inno Setup 6**（打包安裝檔時需要）：

```powershell
# 1. 下載 FFmpeg 核心至 tools\ffmpeg\
.\scripts\setup-ffmpeg.ps1

# 2. 開發模式（編譯前端並啟動桌面應用）
.\scripts\dev.ps1

# 3. 正式發布建置與產出安裝包 + 差異補丁（dist\）
.\scripts\build-release.ps1
```

</details>

<details>
<summary>系統架構與防作弊原則</summary>

Owl.Rec 嚴格遵守以下技術邊界：
- **零 DLL 注入（Zero DLL Injection）**：不將任何 `.dll` 注入遊戲處理程序。
- **零記憶體讀取（Zero Process Memory Reading）**：絕不呼叫 `ReadProcessMemory` 或解析遊戲內部指標。
- **零系統掛鉤（Zero DirectX / API Hooking）**：不掛鉤 `d3d11.dll`、`dxgi.dll` 或任何 Win32 API。
- **純外部安全來源**：畫面依賴作業系統標準 DXGI / WGC、音訊依賴 WASAPI Audio Session 隔離、對局資訊則嚴格限制為遊戲廠商公開之本機 HTTP API、遊戲自寫之本機文字日誌，以及針對遊戲視窗區域的 `Windows.Media.Ocr` 螢幕影像辨識。

</details>

<a name="disclaimer"></a>

<details>
<summary>免責聲明</summary>

1. **本機運作與隱私保護**：**Owl.Rec** 為本機優先（Local-First）應用程式，所有螢幕錄影、音訊擷取、影片資料庫與剪輯匯出均在您的本機電腦完成，不會將錄影檔案或個人資料上傳至任何開發者伺服器；僅於自動更新檢查或讀取公開英雄／版本資料時向 GitHub／Riot Data Dragon 發起唯讀請求。
2. **遊戲相容與防作弊原則**：Owl.Rec 僅透過作業系統標準擷取介面（DXGI / WGC / WASAPI）及遊戲公開或本機記錄介面運作，**不會**進行 DLL 注入、記憶體修改或外掛行為。然各家遊戲廠商與反作弊系統政策仍可能調整，使用者應自行遵守相關遊戲之服務條款（ToS），並自行承擔執行錄影工具之風險。
3. **內容版權與合法使用**：透過本軟體錄製、剪輯或分享之畫面、音訊與第三方遊戲素材，其智慧財產權歸屬各自原權利人所有；請僅用於個人紀錄、學習交流與合理使用，嚴禁非法散布或侵權用途。
4. **系統穩定性與檔案保管**：螢幕編碼、FFmpeg 處理與儲存空間配額清理功能受限於硬體效能、驅動程式與磁碟狀況，開發者不對錄影失敗、影像遺失或磁碟容量滿載負任何擔保或賠償責任；建議使用者自行定期備份重要影片與專案資料。
5. **現狀提供與無擔保條款**：本軟體依「現狀（AS IS）」與「可取得性」提供，不附帶任何明示或默示之擔保。繼續安裝或使用 Owl.Rec 即表示您已閱讀、理解並同意本免責聲明之全部條款。
6. **永久免費聲明**：**本軟體永久免費且從不在任何地方收費使用，如果你是付費獲得本軟體，那你被騙啦！** 請務必僅透過官方 GitHub 倉庫（`XiaoMo-1119/Owl.Rec`）免費下載使用。

</details>

## 致謝與支持

<a name="credits"></a>

[<img src="docs/images/contributors/stevennnccc.jpg" width="36" height="36" alt="">](https://github.com/stevennnccc) **[@stevennnccc](https://github.com/stevennnccc)** · 聯盟戰棋插件製作（選用）

Owl.Rec 建置於優秀的開源生態之上：[FFmpeg](https://ffmpeg.org/)、[.NET 8 & WPF](https://dotnet.microsoft.com/)、[React](https://react.dev/)、[Lucide Icons](https://lucide.dev/)、[Microsoft Edge WebView2](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) 與 [Inno Setup](https://jrsoftware.org/isinfo.php)。

[GitHub Issues](https://github.com/XiaoMo-1119/Owl.Rec/issues) · [Ko-fi](https://ko-fi.com/xiaomo1119) · [Star History](https://www.star-history.com/#XiaoMo-1119/Owl.Rec&Date)
