<div align="center">

<img src="../docs/images/logo.png" width="64" height="64" alt="Owl.Rec 标志">

# Owl.Rec

**轻量、本地优先的 Windows 游戏录制与精华剪辑软件**

**[下载 Windows 安装程序 · v1.0.2 (x64)](https://github.com/XiaoMo-1119/Owl.Rec/releases/download/v1.0.2/Owl.Rec-v1.0.2-Setup.exe)** · [版本说明](https://github.com/XiaoMo-1119/Owl.Rec/releases/tag/v1.0.2)

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/xiaomo1119)

[繁體中文](../README.md) · **简体中文** · [English](README.en.md)

</div>

[![Owl.Rec v1.0.1 · 对局时间轴 · 演示数据](../docs/images/screenshots/readme-v1.0.1-player.png)](../docs/images/screenshots/readme-v1.0.1-player.png)

<sub>Owl.Rec v1.0.1 · 对局时间轴 · 演示数据</sub>

## 快速上手

1. **同意声明与扫描游戏**：首次启动同意永久免费与本地隐私声明后，自动扫描 Steam 与 Riot 游戏库。
2. **游戏内按 <kbd>Ctrl</kbd>+<kbd>1</kbd>～<kbd>5</kbd> 选模式**：选择对应模式并按 <kbd>Ctrl</kbd>+<kbd>Enter</kbd> 确认。
3. **重播、剪辑分享**：<kbd>F8</kbd>：待机时保存回放；整局录制或手动录屏期间添加书签。前往视频库裁剪或导出。

## 支持游戏

**内置对局／事件识别** · 英雄联盟、云顶之弈、VALORANT、CS2、PUBG、彩虹六号、Apex 英雄、守望先锋 2、LoR、战锤 40K：暗潮

**其他游戏** · 手动录制／重播

<details>
<summary>各游戏自动识别事件</summary>

| 游戏 | 自动识别事件与功能 |
| :--- | :--- |
| **英雄联盟 (LoL)** | 击杀、多杀、大小龙／先锋、阵亡、助攻、英雄头像与 KDA／胜负 |
| **云顶之弈 / 联盟战棋 (TFT)** | 自动与 LoL 分流（大厅不录制），检测回合胜负、二／三星升级、阶段切换 |
| **无畏契约 (VALORANT)** | 自动识别开局、回合结束与对局边界 |
| **Counter-Strike 2 (CS2)** | 自动生成 GSI 配置，检测击杀、多杀、爆头、下包拆弹与胜负 |
| **PUBG: BATTLEGROUNDS** | 仅识别个人击杀／淘汰横幅（忽略右上全局击杀播报）与名次结算 |
| **彩虹六号：围攻 (R6 Siege)** | 检测个人得分弹窗、连续击杀与回合胜利横幅（排除 BE 启动器） |
| **Apex 英雄** | 自动检测击杀、击倒、小队团灭与结算 |
| **守望先锋 2 (Overwatch 2)** | 检测消灭、连续消灭与对局边界 |
| **符文之地传说 (LoR)** | 自动检测对局开始与结束 |
| **战锤 40K：暗潮 (Darktide)** | 精确提取任务起止与日志诊断测试工具 |

</details>

## 特性

- **播放器、事件时间轴与无损裁剪**：一键跳转高光章节、启用黄金裁剪区间与 Discord 快速分享。
- **跨对局多片段剪辑器**：将来自不同游戏和不同对局的精彩片段拖入同一时间轴。
- **GPU 硬件编码与游戏 + Discord 音频隔离**：「仅录游戏」或「仅录游戏 + Discord」。

<details>
<summary>视频库 · 演示数据</summary>

[![英雄联盟、彩虹六号与战锤 40K：暗潮的演示片段](../docs/images/screenshots/readme-v1.0.1-library.png)](../docs/images/screenshots/readme-v1.0.1-library.png)

</details>

## 安装与技术资料

<details>
<summary>系统要求</summary>

- **操作系统**：Windows 10（1903 及以上）或 Windows 11（64 位）
- **硬件编码推荐**：NVIDIA NVENC / AMD AMF / Intel QSV（亦支持 CPU `libx264`）
- **运行组件**：Windows 内置 WebView2 Runtime（安装包已自含 `.NET 8` 与 `ffmpeg.exe`）

- 默认录像保存路径跟随 `<InstallDir>\Videos`，FFmpeg 核心收纳于 `<InstallDir>\tools\ffmpeg\`。

</details>

<details>
<summary>快捷键</summary>

| 操作场景 | 快捷键 | 功能说明 |
| :--- | :--- | :--- |
| **即时重播 / 书签** | <kbd>F8</kbd> | 回放／待机／手动模式下保存重播；整局／手动录屏期间添加书签 |
| **手动屏幕录制** | <kbd>Ctrl</kbd>+<kbd>F4</kbd> | 开始／停止当前捕获源的屏幕录制 |
| **手动事件书签** | <kbd>F9</kbd> | 手动插入自定义时间轴书签 |
| **OSD 模式选择** | <kbd>Ctrl</kbd>+<kbd>1</kbd> ～ <kbd>Ctrl</kbd>+<kbd>5</kbd> | 切换 5 种录制模式 |
| **OSD 确认应用** | <kbd>Ctrl</kbd>+<kbd>Enter</kbd> | 确认所选模式并保存 |
| **播放器控制** | <kbd>Space</kbd> / <kbd>←</kbd> <kbd>→</kbd> | 播放／暂停，或快退／快进 5 秒 |
| **裁剪快速设点** | <kbd>I</kbd> / <kbd>O</kbd> | 在裁剪模式下快速设定起止点 |

</details>

<details>
<summary>从源码构建</summary>

需安装 **.NET 8 SDK**、**Node.js 20+** 与 **Inno Setup 6**：

```powershell
.\scripts\setup-ffmpeg.ps1
.\scripts\dev.ps1
.\scripts\build-release.ps1
```

</details>

<details>
<summary>系统架构与防作弊原则</summary>

Owl.Rec 严格恪守以下安全红线：
- **零 DLL 注入**、**零进程内存读取**、**零 DirectX / API Hooking**。
- 仅依赖 Windows 标准图形与音频采集接口（DXGI / WGC / WASAPI），以及官方公开本地 HTTP 接口、本地日志与 Windows 原生前台 OCR。

</details>

<a name="disclaimer"></a>

<details>
<summary>免责声明</summary>

1. **本地运行与隐私保护**：**Owl.Rec** 为本地优先应用，所有录像、音频与数据库均保存在您的本地计算机，不会向开发者服务器上传任何个人或视频数据；仅在检查更新或拉取公开英雄／版本清单时发起只读请求。
2. **游戏兼容与防作弊原则**：Owl.Rec 仅采用标准操作系统采集接口及游戏公开／本地日志接口，**不会**进行 DLL 注入、内存读取或外挂行为；因游戏厂商政策可能调整，请遵守相关游戏服务条款（ToS）并自行评估使用风险。
3. **内容版权与合法使用**：录制的画面、音频与第三方素材版权归原权利人所有，请仅用于个人存档、复盘交流与合理使用。
4. **系统稳定性与文件保管**：编码性能与磁盘配额受硬件及驱动环境影响，开发者不对录像失败或磁盘空间问题承担担保责任，建议定期备份重要片段。
5. **按现状提供**：本软件按「AS IS」与「按可用状态」提供，不作任何明示或默示担保。
6. **永久免费声明**：**本软件永久免费且从不在任何地方收费使用，如果你是付费获得本软件，那你被骗啦！** 请仅通过官方 GitHub 仓库（`XiaoMo-1119/Owl.Rec`）下载。

</details>

## 致谢与支持

<a name="credits"></a>

[<img src="../docs/images/contributors/stevennnccc.jpg" width="36" height="36" alt="">](https://github.com/stevennnccc) **[@stevennnccc](https://github.com/stevennnccc)** · 云顶之弈插件制作（可选）

[FFmpeg](https://ffmpeg.org/) · [.NET 8 & WPF](https://dotnet.microsoft.com/) · [React](https://react.dev/) · [Lucide Icons](https://lucide.dev/) · [Microsoft Edge WebView2](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) · [Inno Setup](https://jrsoftware.org/isinfo.php)

[GitHub Issues](https://github.com/XiaoMo-1119/Owl.Rec/issues) · [Ko-fi](https://ko-fi.com/xiaomo1119) · [Star History](https://www.star-history.com/#XiaoMo-1119/Owl.Rec&Date)
