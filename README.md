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
