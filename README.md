# OWLREC

輕量、防作弊安全（零 DLL 注入、零記憶體讀取）的 Windows 遊戲錄影與即時重播軟體，結合 **dpm.lol** 極簡暗黑電競風格介面。

## 核心特色

- **一鍵即時重播（15 秒 ～ 5 分鐘）**：預設 `Alt+F10` 無損秒存前 60 秒精彩畫面。
- **遊戲自動偵測與事件標記**：
  - **英雄聯盟（LoL）**：透過官方 Live Client Data API (`127.0.0.1:2999`) 自動擷取擊殺、死亡、助攻、多殺、大型物件與勝負/KDA。
  - **戰鎚 40K：黑潮（Darktide）**：偵測 `Darktide.exe` 並監看 `console_logs` 自動辨識任務起訖分段，同時支援 `Alt+B` 手動書籤與 `Alt+F10` 回溯。
  - **通用遊戲**：支援自訂 `.exe` 與全螢幕前景遊戲自動啟動緩衝或整場錄影。
- **雙錄影模式**：支援「重播緩衝＋自動精華片段」與「整場對局錄影＋事件時間軸標記」，可依遊戲個別設定。
- **硬體加速擷取與音訊混音**：DXGI (`ddagrab`) 自動跟隨遊戲螢幕／指定螢幕／WGC 視窗擷取，支援 NVENC / AMF / QSV 硬體編碼與 WASAPI 系統音訊＋麥克風（單音軌混音或雙軌分離）。
- **互動式時間軸剪輯與 Discord 匯出**：頭尾裁切、無損快速匯出、Discord 10MB / 25MB 壓縮、直接複製 `.mp4` 到剪貼簿貼上 Discord。

## 快速開始

```powershell
# 1. 下載免安裝 FFmpeg（一次即可）
pwsh -File scripts/setup-ffmpeg.ps1

# 2. 一鍵建置可雙擊執行的發行版
pwsh -File scripts/build-release.ps1

# 3. 執行
.\dist\OWLREC\OwlRec.exe
```

## 開發與測試

```powershell
# 啟動開發模式（Vite HMR + .NET App）
pwsh -File scripts/dev.ps1

# 執行單元與整合測試
dotnet test tests/OwlRec.Core.Tests -c Release
```
