<div align="center">

<img src="../docs/images/logo.png" width="112" height="112" alt="Owl.Rec 标志">

# Owl.Rec

**轻量、本地优先、100% 防作弊安全的 Windows 游戏录制与精华剪辑软件**

[繁體中文](../README.md) · **简体中文** · [English](README.en.md)

[![最新版本](https://img.shields.io/github/v/release/XiaoMo-1119/Owl.Rec?include_prereleases&sort=semver&label=%E6%9C%80%E6%96%B0%E7%89%88%E6%9C%AC&color=2f80ed)](https://github.com/XiaoMo-1119/Owl.Rec/releases)
[![下载量](https://img.shields.io/github/downloads/XiaoMo-1119/Owl.Rec/total?label=%E4%B8%8B%E8%BD%BD%E9%87%8F&color=2ea44f)](https://github.com/XiaoMo-1119/Owl.Rec/releases)
[![平台](https://img.shields.io/badge/%E5%B9%B3%E5%8F%B0-Windows%2010%20%2F%2011%20(x64)-0078D4)](#-系统要求)
[![技术架构](https://img.shields.io/badge/%E6%9E%B6%E6%9E%84-.NET%208%20%2B%20React-7c3aed)](#-系统架构与防作弊原则)
[![防作弊安全](https://img.shields.io/badge/%E9%98%B2%E4%BD%9C%E5%BC%8A-%E9%9B%B6%20DLL%20%E6%B3%A8%E5%85%A5-10b981)](#-系统架构与防作弊原则)

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/xiaomo1119)

[特性](#-特性) · [实机截图](#-实机界面截图) · [支持游戏](#-支持游戏) · [下载](#-下载与安装) · [快速上手](#-快速上手) · [快捷键](#-快捷键) · [免责声明](#disclaimer)

</div>

<br>

<img src="../docs/images/screenshot-main.png" alt="Owl.Rec 视频库主界面，展示英雄联盟、CS2、Apex 英雄、彩虹六号、PUBG 与金铲铲/云顶之弈的精华片段与事件标记。">

<br>

**Owl.Rec** 基于 .NET 8 与 React 构建，通过 Windows 标准采集接口（DXGI / WGC / WASAPI）与游戏官方本地公开 API、本地日志或 Windows 原生 OCR 进行 **100% 外部检测与录制**，全程零 DLL 注入、零内存读取、零系统挂钩。内置即时回放缓冲、10 款热门游戏自动精华拼接、无损时间轴裁剪与多片段合集剪辑器，极简暗黑电竞界面开箱即用。

> [!IMPORTANT]
> **永久免费与防诈骗声明**：**本软件永久免费且从不在任何地方收费使用，如果你是付费获得本软件，那你被骗啦！** 请务必仅通过官方 GitHub 仓库（[`XiaoMo-1119/Owl.Rec`](https://github.com/XiaoMo-1119/Owl.Rec/releases)）免费下载使用。

## ⭐ Star 趋势

如果 **Owl.Rec** 帮你留住了精彩的五杀与残局时刻，欢迎在 GitHub 上点亮 Star！这是对开源项目最直接的支持，也能让更多玩家发现它。

<a href="https://www.star-history.com/#XiaoMo-1119/Owl.Rec&Date">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/svg?repos=XiaoMo-1119/Owl.Rec&type=Date&theme=dark">
    <img src="https://api.star-history.com/svg?repos=XiaoMo-1119/Owl.Rec&type=Date" alt="Owl.Rec Star 趋势图">
  </picture>
</a>

## ✨ 特性

<table>
<tr>
<td width="50%" valign="top"><img src="../docs/images/features/library.svg" width="410" alt="Owl.Rec 视频库分类筛选、收藏保护与缺漏文件检测"><br><b>智能视频库与安全防护</b>：列表／网格双视图、独立「剪辑导出」分类、收藏删除二次确认保护（支持彻底删除文案自适应），并自动检测源文件是否丢失避免黑屏误导。</td>
<td width="50%" valign="top"><img src="../docs/images/features/timeline-trim.svg" width="410" alt="交互式事件时间轴、无损裁剪与 Discord 一键分享"><br><b>交互时间轴、无损裁剪与 Discord 分享</b>：直接拖动黄金裁剪区间或按 <kbd>I</kbd> / <kbd>O</kbd> 设点，快速「取消剪辑 / 保存剪辑」无损直出（<code>-c copy</code>），支持一键复制 <code>.mp4</code> 粘贴到 Discord 与 10MB / 25MB 压缩。</td>
</tr>
<tr>
<td width="50%" valign="top"><img src="../docs/images/features/montage.svg" width="410" alt="跨对局多片段合集剪辑器"><br><b>跨对局多片段剪辑器</b>：将来自不同游戏和不同对局的精彩片段拖入同一时间轴，支持分割、复制、独立音量调节、起止秒数精确输入与多规格合成导出。</td>
<td width="50%" valign="top"><img src="../docs/images/features/game-rules.svg" width="410" alt="10 款游戏自动检测与 5 种录制模式"><br><b>5 种录制模式与 10 款游戏规则</b>：细分「精华模式」、「完整对局」、「完整游戏（从开启录到退出）」、「仅手动」与「禁用」；精华模式同时支持 <kbd>F8</kbd> 重播与 <kbd>Ctrl</kbd>+<kbd>F4</kbd> 手动录制，前导／延伸秒数上限达 180 秒，并自动分流 LoL 与云顶之弈大厅。</td>
</tr>
<tr>
<td width="50%" valign="top"><img src="../docs/images/features/osd-picker.svg" width="410" alt="游戏内无干扰 OSD 与模式选择器"><br><b>零干扰游戏内 OSD 与模式选择器</b>：首次启动新游戏在右上角无焦点弹窗（<kbd>Ctrl</kbd>+<kbd>1</kbd>～<kbd>Ctrl</kbd>+<kbd>5</kbd> 选择、<kbd>Ctrl</kbd>+<kbd>Enter</kbd> 确认），触发事件实时弹窗提醒，并可在通用设置中 50%–300% 缩放预览。</td>
<td width="50%" valign="top"><img src="../docs/images/features/audio-encoder.svg" width="410" alt="GPU 硬件编码与游戏+Discord 音频隔离"><br><b>GPU 硬件编码与游戏 + Discord 音频隔离</b>：通过 DXGI（<code>ddagrab</code>）零拷贝支持 NVIDIA NVENC / AMD AMF / Intel QSV（H.264 / H.265，最高 4K 144FPS），并支持「仅录游戏」或「仅录游戏 + Discord」排除浏览器杂音。</td>
</tr>
<tr>
<td colspan="2" valign="top"><img src="../docs/images/features/anticheat-pipeline.svg" width="840" alt="Owl.Rec 100% 外部采集与本地优先架构"><br><b>100% 外部防作弊安全与本地优先架构</b>：所有画面采集、音频混音、事件识别与视频数据库全部在本地完成，零 DLL 注入、零内存读取、零 DirectX Hook，安心兼容 Vanguard、EAC、VAC、BattlEye。</td>
</tr>
</table>

<table>
<tr>
<td width="50%" valign="top"><b>统一即时回放与书签（<kbd>F8</kbd>）</b><br>在回放／待机／手动模式下按 <kbd>F8</kbd> 保存前 <code>5–300</code> 秒（默认 30 秒）+ 后 <code>0–300</code> 秒回放；在整场对局／手动录屏（<kbd>Ctrl</kbd>+<kbd>F4</kbd>）期间按下则添加时间轴书签。</td>
<td width="50%" valign="top"><b>点击输入数值与窗口记忆</b><br>所有滑块旁的数值均支持直接点击并手动输入精准数字；每次调整主窗口宽高与最大化状态都会自动记忆，下次启动自动还原。</td>
</tr>
<tr>
<td width="50%" valign="top"><b>回收站保留与磁盘配额清理</b><br>内置「最近删除」回收站（<code>0–30</code> 天可调；设为 <code>0</code> 天时自动切换永久删除警示），配合磁盘配额上限自动清理旧录像。</td>
<td width="50%" valign="top"><b>自动扫描游戏库与自定义 <kbd>.exe</kbd></b><br>首次启动与更新后自动扫描 Steam 与 Riot 已安装游戏（过滤非游戏工具），亦可随时指定盘符扫描或启用「自动检测全屏前景游戏」。</td>
</tr>
<tr>
<td width="50%" valign="top"><b>~3 MB 轻量增量更新</b><br>基于 <code>updates</code> 差异分支自动下载约 2.9 MB 的 SHA-256 变更文件补丁；若安装于受保护目录则自动启动 <code>Setup.exe</code> 提权更新。</td>
<td width="50%" valign="top"><b>紧凑安装包与整洁目录结构</b><br>安装包约 79 MB，默认将 <code>Videos</code> 与 <code>tools\ffmpeg</code> 统一收纳于安装路径下，支持繁中／简中／English 三语切换与各分页独立重置。</td>
</tr>
</table>

<sub>以上动态图示依 Owl.Rec v2.6.0 界面机制绘制，下方为软件实际运行截图。</sub>

## 🖼️ 实机界面截图

<table>
<tr>
<td width="50%" valign="top"><img src="../docs/images/screenshots/player-trim.png" alt="播放器、事件时间轴与无损裁剪界面截图"><br><b>播放器、事件时间轴与无损裁剪</b>：一键跳转高光章节、启用黄金裁剪区间与 Discord 快速分享。</td>
<td width="50%" valign="top"><img src="../docs/images/screenshots/editor.png" alt="跨对局多片段剪辑器截图"><br><b>跨对局多片段剪辑器</b>：自由排列 LoL、CS2、Apex 片段，实时预览、分割与微调区间。</td>
</tr>
<tr>
<td width="50%" valign="top"><img src="../docs/images/screenshots/games.png" alt="游戏录制规则界面截图"><br><b>游戏录制规则</b>：5 种录制模式自由切换、事件勾选、180 秒前后延伸与 LoL / 云顶之弈自动分流。</td>
<td width="50%" valign="top"><img src="../docs/images/screenshots/settings.png" alt="WASAPI 游戏与 Discord 音频隔离设置截图"><br><b>WASAPI 音频隔离与画质设置</b>：勾选「仅录制游戏 + Discord」即刻获得纯净无杂音的游戏音轨。</td>
</tr>
</table>

## 🎮 支持游戏

| 游戏 | 检测方式 | 自动识别事件与功能 | 反作弊兼容 |
| :--- | :--- | :--- | :--- |
| **英雄联盟 (LoL)** | 官方 Live Client Data API (`:2999`) | 击杀、多杀、大小龙／先锋、阵亡、助攻、英雄头像与 KDA／胜负 | Vanguard 安全 |
| **云顶之弈 / 联盟战棋 (TFT)** | Live Client (`:2999`) + GameLogs + OCR | 自动与 LoL 分流（大厅不录制），检测回合胜负、二／三星升级、阶段切换 | Vanguard 安全 |
| **无畏契约 (VALORANT)** | Riot 本地 Lockfile + Presence | 自动识别开局、回合结束与对局边界 | Vanguard 安全 |
| **Counter-Strike 2 (CS2)** | Valve 官方 GSI (`:41928`) + 原生 OCR | 自动生成 GSI 配置，检测击杀、多杀、爆头、下包拆弹与胜负 | VAC 安全 |
| **PUBG: BATTLEGROUNDS** | 个人横幅 Windows 原生 HUD OCR | 仅识别个人击杀／淘汰横幅（忽略右上全局击杀播报）与名次结算 | BattlEye / Zakynthos 安全 |
| **彩虹六号：围攻 (R6 Siege)** | DX11 / Vulkan 专属 HUD OCR | 检测个人得分弹窗、连续击杀与回合胜利横幅（排除 BE 启动器） | BattlEye / QB 安全 |
| **Apex 英雄** | HUD OCR（DXGI / GDI）+ Live API | 自动检测击杀、击倒、小队团灭与结算 | EAC 安全 |
| **守望先锋 2 (Overwatch 2)** | HUD OCR + Workshop Logs | 检测消灭、连续消灭与对局边界 | 外部安全 |
| **符文之地传说 (LoR)** | Riot 本地 Client API (`:21337`) | 自动检测对局开始与结束 | 外部安全 |
| **战锤 40K：暗潮 (Darktide)** | `console_logs` 实时解析 | 精确提取任务起止与日志诊断测试工具 | EAC 安全 |
| **其他游戏 / Webhook** | 全屏前景检测 + 本地 HTTP Webhook | 首次启动弹出 `Ctrl+1~5` 选择器，支持自定义本地 Webhook 接入 | 100% 外部 |

## 📦 下载与安装

前往 [**GitHub Releases**](https://github.com/XiaoMo-1119/Owl.Rec/releases) 下载最新版本：

- **`Owl.Rec-vX.X.X-Setup.exe`**：完整安装程序（普通用户下载此文件即可）。若 Windows Defender SmartScreen 弹出提示，点击 **「更多信息」→「仍要运行」**。
- **`Owl.Rec-vX.X.X-patch.zip`**：供软件内「系统与更新」自动增量更新使用，无需手动下载。
- 默认录像保存路径跟随 `<InstallDir>\Videos`，FFmpeg 核心收纳于 `<InstallDir>\tools\ffmpeg\`。

## 💻 系统要求

- **操作系统**：Windows 10（1903 及以上）或 Windows 11（64 位）
- **硬件编码推荐**：NVIDIA NVENC / AMD AMF / Intel QSV（亦支持 CPU `libx264`）
- **运行组件**：Windows 内置 WebView2 Runtime（安装包已自含 `.NET 8` 与 `ffmpeg.exe`）

## 🚀 快速上手

1. **同意声明与扫描游戏**：首次启动同意永久免费与本地隐私声明后，自动扫描 Steam 与 Riot 游戏库。
2. **游戏内按 <kbd>Ctrl</kbd>+<kbd>1</kbd>～<kbd>5</kbd> 选模式**：首次打开游戏会在右上角弹出不抢焦点的选择器，选择对应模式并按 <kbd>Ctrl</kbd>+<kbd>Enter</kbd> 确认。
3. **随时重播與剪辑分享**：按 <kbd>F8</kbd> 保存精彩瞬间（或自动拼接对局精华），前往视频库无损裁剪并一键复制到剪贴板粘贴至 Discord。

## 🔑 快捷键

| 操作场景 | 快捷键 | 功能说明 |
| :--- | :--- | :--- |
| **即时重播 / 书签** | <kbd>F8</kbd> | 回放／待机／手动模式下保存重播；整局／手动录屏期间添加书签 |
| **手动屏幕录制** | <kbd>Ctrl</kbd>+<kbd>F4</kbd> | 开始／停止当前捕获源的屏幕录制 |
| **手动事件书签** | <kbd>F9</kbd> | 手动插入自定义时间轴书签 |
| **OSD 模式选择** | <kbd>Ctrl</kbd>+<kbd>1</kbd> ～ <kbd>Ctrl</kbd>+<kbd>5</kbd> | 切换 5 种录制模式 |
| **OSD 确认应用** | <kbd>Ctrl</kbd>+<kbd>Enter</kbd> | 确认所选模式并保存 |
| **播放器控制** | <kbd>Space</kbd> / <kbd>←</kbd> <kbd>→</kbd> | 播放／暂停，或快退／快进 5 秒 |
| **裁剪快速设点** | <kbd>I</kbd> / <kbd>O</kbd> | 在裁剪模式下快速设定起止点 |

## 🔧 从源码构建

需安装 **.NET 8 SDK**、**Node.js 20+** 与 **Inno Setup 6**：

```powershell
.\scripts\setup-ffmpeg.ps1
.\scripts\dev.ps1
.\scripts\build-release.ps1
```

## 🛡️ 系统架构与防作弊原则

Owl.Rec 严格恪守以下安全红线：
- **零 DLL 注入**、**零进程内存读取**、**零 DirectX / API Hooking**。
- 仅依赖 Windows 标准图形与音频采集接口（DXGI / WGC / WASAPI），以及官方公开本地 HTTP 接口、本地日志与 Windows 原生前台 OCR。

<a name="disclaimer"></a>

## ⚖️ 免责声明

1. **本地运行与隐私保护**：**Owl.Rec** 为本地优先应用，所有录像、音频与数据库均保存在您的本地计算机，不会向开发者服务器上传任何个人或视频数据；仅在检查更新或拉取公开英雄／版本清单时发起只读请求。
2. **游戏兼容与防作弊原则**：Owl.Rec 仅采用标准操作系统采集接口及游戏公开／本地日志接口，**不会**进行 DLL 注入、内存读取或外挂行为；因游戏厂商政策可能调整，请遵守相关游戏服务条款（ToS）并自行评估使用风险。
3. **内容版权与合法使用**：录制的画面、音频与第三方素材版权归原权利人所有，请仅用于个人存档、复盘交流与合理使用。
4. **系统稳定性与文件保管**：编码性能与磁盘配额受硬件及驱动环境影响，开发者不对录像失败或磁盘空间问题承担担保责任，建议定期备份重要片段。
5. **按现状提供**：本软件按「AS IS」与「按可用状态」提供，不作任何明示或默示担保。
6. **永久免费声明**：**本软件永久免费且从不在任何地方收费使用，如果你是付费获得本软件，那你被骗啦！** 请仅通过官方 GitHub 仓库（`XiaoMo-1119/Owl.Rec`）下载。

<div align="center">

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/xiaomo1119)

<br>
<sub>Owl.Rec · 轻量本地游戏录制与精华剪辑套件 · XiaoMo-1119</sub>

</div>
