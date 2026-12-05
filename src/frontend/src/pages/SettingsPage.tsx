import { useState } from 'react';
import { Download, FolderOpen, RefreshCw, Loader2, ArrowUpCircle, ExternalLink, Sparkles } from 'lucide-react';
import { api, formatBytes } from '../api/bridge';
import type {
  AppSettings,
  AudioDeviceInfo,
  CaptureSourceMode,
  DownloadProgress,
  EncoderPreference,
  MonitorInfo,
  RecorderStatusSnapshot,
  UpdateCheckResult,
  VideoResolutionPreset,
} from '../types/models';

interface SettingsPageProps {
  appVersion: string;
  settings: AppSettings;
  status: RecorderStatusSnapshot;
  monitors: MonitorInfo[];
  playbackDevices: AudioDeviceInfo[];
  recordingDevices: AudioDeviceInfo[];
  ffmpegDownloading: DownloadProgress | null;
  updateInfo: UpdateCheckResult | null;
  checkingUpdates: boolean;
  updateDownloading: DownloadProgress | null;
  onSaveSettings: (next: AppSettings) => Promise<void>;
  onReprobeEncoders: () => Promise<void>;
  onDownloadFfmpeg: () => Promise<void>;
  onCheckUpdates: () => Promise<void>;
  onInstallUpdate: (update: UpdateCheckResult) => Promise<void>;
}

export function SettingsPage({
  appVersion,
  settings,
  status,
  monitors,
  playbackDevices,
  recordingDevices,
  ffmpegDownloading,
  updateInfo,
  checkingUpdates,
  updateDownloading,
  onSaveSettings,
  onReprobeEncoders,
  onDownloadFfmpeg,
  onCheckUpdates,
  onInstallUpdate,
}: SettingsPageProps) {
  const [recordingHotkeyField, setRecordingHotkeyField] = useState<'saveReplay' | 'toggleRecording' | 'addBookmark' | null>(null);
  const [probing, setProbing] = useState(false);

  const patch = (partial: Partial<AppSettings>) => {
    void onSaveSettings({ ...settings, ...partial });
  };

  const handleHotkeyKeyDown = (
    field: 'saveReplay' | 'toggleRecording' | 'addBookmark',
    e: React.KeyboardEvent
  ) => {
    e.preventDefault();
    if (['Control', 'Alt', 'Shift', 'Meta'].includes(e.key)) return;

    const parts: string[] = [];
    if (e.ctrlKey) parts.push('Ctrl');
    if (e.altKey) parts.push('Alt');
    if (e.shiftKey) parts.push('Shift');

    let keyName = e.key.length === 1 ? e.key.toUpperCase() : e.key;
    if (/^F\d+$/i.test(keyName)) keyName = keyName.toUpperCase();
    parts.push(keyName);

    setRecordingHotkeyField(null);
    patch({
      hotkeys: {
        ...settings.hotkeys,
        [field]: parts.join('+'),
      },
    });
  };

  const handlePickOutputFolder = async () => {
    const picked = await api.pickFolder();
    if (picked) {
      patch({ outputDirectory: picked });
    }
  };

  const handlePickFfmpeg = async () => {
    const picked = await api.pickExe('ffmpeg.exe|ffmpeg.exe|所有檔案 (*.*)|*.*');
    if (picked) {
      patch({ customFfmpegPath: picked });
    }
  };

  const handleReprobe = async () => {
    setProbing(true);
    try {
      await onReprobeEncoders();
    } finally {
      setProbing(false);
    }
  };

  return (
    <div className="h-full overflow-y-auto p-6 space-y-6 max-w-4xl mx-auto">
      <div className="border-b border-white/[0.08] pb-4">
        <h1 className="text-base font-bold text-white">系統與錄影設定</h1>
        <p className="text-xs text-[#9B9C9E] mt-0.5">畫面擷取、硬體編碼器、音訊裝置、全域快捷鍵、容量管理與 GitHub 自動更新。</p>
      </div>

      {/* Video & Capture */}
      <section className="dpm-glass neon-edge-bottom neon-edge-bottom--indigo rounded-md p-5 space-y-4">
        <h2 className="text-[11px] font-bold text-[#A6B0F2] uppercase tracking-[0.08em]">畫面擷取與編碼</h2>

        <div className="grid grid-cols-1 md:grid-cols-2 gap-4 text-xs">
          <label className="space-y-1.5">
            <span className="text-[#9B9C9E]">擷取來源</span>
            <select
              value={settings.captureSource}
              onChange={(e) => patch({ captureSource: e.target.value as CaptureSourceMode })}
              className="w-full px-3 py-2 rounded-md bg-[#0A0D16]/90 border border-white/[0.1] text-white"
            >
              <option value="AutoGameMonitorDxgi">自動跟隨遊戲螢幕 (DXGI GPU 零拷貝)</option>
              <option value="SpecificMonitorDxgi">指定螢幕 (DXGI)</option>
              <option value="GameWindowWgc">僅擷取遊戲視窗 (WGC)</option>
            </select>
          </label>

          <label className="space-y-1.5">
            <span className="text-[#9B9C9E]">目標螢幕</span>
            <select
              value={settings.monitorIndex}
              onChange={(e) => patch({ monitorIndex: Number(e.target.value) })}
              className="w-full px-3 py-2 rounded-md bg-[#0A0D16]/90 border border-white/[0.1] text-white"
            >
              {monitors.map((m) => (
                <option key={m.index} value={m.index}>
                  #{m.index + 1} {m.name} {m.isPrimary ? '(主螢幕)' : ''}
                </option>
              ))}
            </select>
          </label>

          <label className="space-y-1.5">
            <span className="text-[#9B9C9E]">解析度</span>
            <select
              value={settings.resolution}
              onChange={(e) => patch({ resolution: e.target.value as VideoResolutionPreset })}
              className="w-full px-3 py-2 rounded-md bg-[#0A0D16]/90 border border-white/[0.1] text-white"
            >
              <option value="P720">720p</option>
              <option value="P1080">1080p</option>
              <option value="P1440">1440p</option>
              <option value="Native">原生解析度</option>
            </select>
          </label>

          <label className="space-y-1.5">
            <span className="text-[#9B9C9E]">幀率 (FPS)</span>
            <select
              value={settings.fps}
              onChange={(e) => patch({ fps: Number(e.target.value) })}
              className="w-full px-3 py-2 rounded-md bg-[#0A0D16]/90 border border-white/[0.1] text-white"
            >
              <option value={60}>60 FPS</option>
              <option value={30}>30 FPS</option>
            </select>
          </label>

          <label className="space-y-1.5">
            <span className="text-[#9B9C9E]">硬體編碼器</span>
            <div className="flex gap-2">
              <select
                value={settings.encoderPreference}
                onChange={(e) => patch({ encoderPreference: e.target.value as EncoderPreference })}
                className="flex-1 px-3 py-2 rounded-md bg-[#0A0D16]/90 border border-white/[0.1] text-white"
              >
                <option value="Auto">自動選擇最佳 GPU</option>
                <option value="Nvenc">NVIDIA NVENC</option>
                <option value="Amf">AMD AMF</option>
                <option value="Qsv">Intel QuickSync</option>
                <option value="X264">CPU x264</option>
              </select>
              <button
                onClick={handleReprobe}
                className="btn-press px-2.5 rounded-md bg-white/[0.06] hover:bg-white/[0.11] border border-white/[0.1] text-white cursor-pointer"
                title="重新偵測硬體編碼器"
              >
                <RefreshCw className={`w-3.5 h-3.5 ${probing ? 'animate-spin' : ''}`} />
              </button>
            </div>
            <p className="text-[11px] font-mono-stats text-[#82DBF7]">
              可用：{status.availableEncoders.length > 0 ? status.availableEncoders.join(', ') : '尚未探測'}
            </p>
          </label>

          <label className="space-y-1.5">
            <div className="flex justify-between">
              <span className="text-[#9B9C9E]">視訊碼率</span>
              <span className="font-mono-stats text-[#FFD47D]">{(settings.videoBitrateKbps / 1000).toFixed(1)} Mbps</span>
            </div>
            <input
              type="range"
              min={4000}
              max={35000}
              step={1000}
              value={settings.videoBitrateKbps}
              onChange={(e) => patch({ videoBitrateKbps: Number(e.target.value) })}
              className="w-full accent-[#A6B0F2]"
            />
          </label>
        </div>

        <div className="pt-2 border-t border-white/[0.07]">
          <div className="flex justify-between text-xs mb-1.5">
            <span className="text-[#9B9C9E]">一鍵重播緩衝長度</span>
            <span className="font-mono-stats text-[#4AC97E] font-bold">{settings.replayBufferSeconds} 秒</span>
          </div>
          <input
            type="range"
            min={15}
            max={300}
            step={5}
            value={settings.replayBufferSeconds}
            onChange={(e) => patch({ replayBufferSeconds: Number(e.target.value) })}
            className="w-full accent-[#4AC97E]"
          />
        </div>
      </section>

      {/* Audio */}
      <section className="dpm-glass neon-edge-bottom neon-edge-bottom--violet rounded-md p-5 space-y-4 text-xs">
        <h2 className="text-[11px] font-bold text-[#DECCFB] uppercase tracking-[0.08em]">音訊裝置 (WASAPI)</h2>

        <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
          <div className="p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-2.5">
            <label className="flex items-center justify-between cursor-pointer">
              <span className="font-semibold text-white">系統 / 遊戲音訊</span>
              <input
                type="checkbox"
                checked={settings.audio.captureSystemAudio}
                onChange={(e) =>
                  patch({ audio: { ...settings.audio, captureSystemAudio: e.target.checked } })
                }
                className="accent-[#A6B0F2]"
              />
            </label>
            <select
              value={settings.audio.systemDeviceId}
              onChange={(e) => patch({ audio: { ...settings.audio, systemDeviceId: e.target.value } })}
              className="w-full px-2.5 py-1.5 rounded bg-[#101420] border border-white/[0.09] text-[#E8E8E8]"
            >
              <option value="">系統預設播放裝置</option>
              {playbackDevices.map((d) => (
                <option key={d.id} value={d.id}>
                  {d.name}
                </option>
              ))}
            </select>
            <div className="flex items-center gap-2">
              <span className="text-[#9B9C9E]">增益</span>
              <input
                type="range"
                min={0}
                max={1.5}
                step={0.05}
                value={settings.audio.systemVolume}
                onChange={(e) =>
                  patch({ audio: { ...settings.audio, systemVolume: Number(e.target.value) } })
                }
                className="flex-1 accent-[#A6B0F2]"
              />
              <span className="font-mono-stats w-10 text-right text-[#82DBF7]">{Math.round(settings.audio.systemVolume * 100)}%</span>
            </div>
          </div>

          <div className="p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-2.5">
            <label className="flex items-center justify-between cursor-pointer">
              <span className="font-semibold text-white">麥克風輸入</span>
              <input
                type="checkbox"
                checked={settings.audio.captureMicrophone}
                onChange={(e) =>
                  patch({ audio: { ...settings.audio, captureMicrophone: e.target.checked } })
                }
                className="accent-[#A6B0F2]"
              />
            </label>
            <select
              value={settings.audio.microphoneDeviceId}
              onChange={(e) => patch({ audio: { ...settings.audio, microphoneDeviceId: e.target.value } })}
              className="w-full px-2.5 py-1.5 rounded bg-[#101420] border border-white/[0.09] text-[#E8E8E8]"
            >
              <option value="">系統預設麥克風</option>
              {recordingDevices.map((d) => (
                <option key={d.id} value={d.id}>
                  {d.name}
                </option>
              ))}
            </select>
            <div className="flex items-center gap-2">
              <span className="text-[#9B9C9E]">增益</span>
              <input
                type="range"
                min={0}
                max={1.5}
                step={0.05}
                value={settings.audio.microphoneVolume}
                onChange={(e) =>
                  patch({ audio: { ...settings.audio, microphoneVolume: Number(e.target.value) } })
                }
                className="flex-1 accent-[#A6B0F2]"
              />
              <span className="font-mono-stats w-10 text-right text-[#82DBF7]">{Math.round(settings.audio.microphoneVolume * 100)}%</span>
            </div>
          </div>
        </div>

        <label className="flex items-center gap-3">
          <span className="text-[#9B9C9E]">音軌輸出：</span>
          <select
            value={settings.audio.trackMode}
            onChange={(e) =>
              patch({
                audio: { ...settings.audio, trackMode: e.target.value as 'SingleMixed' | 'DualTrack' },
              })
            }
            className="px-3 py-1.5 rounded-md bg-[#0A0D16]/90 border border-white/[0.1] text-white"
          >
            <option value="SingleMixed">單音軌混音（Discord / 瀏覽器直接有聲）</option>
            <option value="DualTrack">雙獨立音軌（遊戲與麥克風分離）</option>
          </select>
        </label>
      </section>

      {/* Hotkeys */}
      <section className="dpm-glass neon-edge-bottom neon-edge-bottom--gold rounded-md p-5 space-y-3 text-xs">
        <h2 className="text-[11px] font-bold text-[#FFD47D] uppercase tracking-[0.08em]">全域快捷鍵</h2>
        <div className="grid grid-cols-1 md:grid-cols-3 gap-3">
          {(
            [
              ['saveReplay', '儲存前 N 秒重播'],
              ['toggleRecording', '開始 / 停止手動錄影'],
              ['addBookmark', '新增時間軸書籤'],
            ] as const
          ).map(([field, label]) => {
            const listening = recordingHotkeyField === field;
            return (
              <div key={field} className="p-3 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-1.5">
                <p className="text-[#9B9C9E]">{label}</p>
                <button
                  onClick={() => setRecordingHotkeyField(field)}
                  onKeyDown={(e) => listening && handleHotkeyKeyDown(field, e)}
                  onBlur={() => setRecordingHotkeyField(null)}
                  className={`btn-press w-full py-1.5 px-3 rounded font-mono-stats text-center border cursor-pointer ${
                    listening
                      ? 'bg-[#FFD47D] border-[#FFD47D] text-[#060708] font-bold'
                      : 'bg-[#101420] border-white/[0.1] text-white hover:border-[#A6B0F2]/50'
                  }`}
                >
                  {listening ? '請按下按鍵組合...' : settings.hotkeys[field]}
                </button>
              </div>
            );
          })}
        </div>
      </section>

      {/* Storage, Startup & FFmpeg */}
      <section className="dpm-glass neon-edge-bottom neon-edge-bottom--cyan rounded-md p-5 space-y-4 text-xs">
        <h2 className="text-[11px] font-bold text-[#82DBF7] uppercase tracking-[0.08em]">儲存空間、系統與 FFmpeg</h2>

        <div className="space-y-1.5">
          <span className="text-[#9B9C9E]">輸出資料夾</span>
          <div className="flex gap-2">
            <input
              readOnly
              value={settings.outputDirectory}
              className="flex-1 px-3 py-2 rounded-md bg-[#0A0D16]/90 border border-white/[0.1] font-mono-stats text-[#E8E8E8]"
            />
            <button
              onClick={handlePickOutputFolder}
              className="btn-press flex items-center gap-1.5 px-3 py-2 rounded-md bg-white/[0.06] hover:bg-white/[0.11] border border-white/[0.1] text-white font-semibold cursor-pointer"
            >
              <FolderOpen className="w-3.5 h-3.5" />
              瀏覽
            </button>
          </div>
        </div>

        <div className="grid grid-cols-1 md:grid-cols-2 gap-4 items-center">
          <div>
            <div className="flex justify-between mb-1">
              <span className="text-[#9B9C9E]">容量上限</span>
              <span className="font-mono-stats text-[#82DBF7]">{settings.maxStorageGb} GB</span>
            </div>
            <input
              type="range"
              min={5}
              max={500}
              step={5}
              value={settings.maxStorageGb}
              onChange={(e) => patch({ maxStorageGb: Number(e.target.value) })}
              className="w-full accent-[#A6B0F2]"
            />
          </div>

          <label className="flex items-center justify-between p-3 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
            <span>超額自動清理最舊未收藏片段</span>
            <input
              type="checkbox"
              checked={settings.autoCleanStorage}
              onChange={(e) => patch({ autoCleanStorage: e.target.checked })}
              className="accent-[#A6B0F2]"
            />
          </label>
        </div>

        <div className="grid grid-cols-1 md:grid-cols-3 gap-3">
          <label className="flex items-center justify-between p-3 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
            <span>開機自啟縮到系統匣</span>
            <input
              type="checkbox"
              checked={settings.startWithWindows}
              onChange={(e) => patch({ startWithWindows: e.target.checked })}
              className="accent-[#A6B0F2]"
            />
          </label>

          <label className="flex items-center justify-between p-3 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
            <span>存檔 / 標記提示音</span>
            <input
              type="checkbox"
              checked={settings.enableSoundFeedback}
              onChange={(e) => patch({ enableSoundFeedback: e.target.checked })}
              className="accent-[#A6B0F2]"
            />
          </label>

          <label className="flex items-center justify-between p-3 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
            <span>角落通知 OSD</span>
            <input
              type="checkbox"
              checked={settings.enableToastOverlay}
              onChange={(e) => patch({ enableToastOverlay: e.target.checked })}
              className="accent-[#A6B0F2]"
            />
          </label>
        </div>

        <div className="pt-3 border-t border-white/[0.08] flex flex-wrap items-center justify-between gap-2">
          <span className="text-[#9B9C9E]">
            FFmpeg：
            {status.ffmpegReady ? (
              <span className="text-[#4AC97E] ml-1 font-mono-stats">{status.ffmpegPath}</span>
            ) : (
              <span className="text-[#F03A38] ml-1">尚未找到</span>
            )}
          </span>

          <div className="flex items-center gap-2">
            <button
              onClick={handlePickFfmpeg}
              className="btn-press px-2.5 py-1.5 rounded-md bg-white/[0.05] hover:bg-white/[0.1] border border-white/[0.1] text-[#E8E8E8] cursor-pointer"
            >
              指定路徑
            </button>
            <button
              onClick={() => void onDownloadFfmpeg()}
              disabled={Boolean(ffmpegDownloading)}
              className="btn-press dpm-gold-cta flex items-center gap-1.5 px-3 py-1.5 rounded-md text-xs font-bold disabled:opacity-45 cursor-pointer"
            >
              {ffmpegDownloading ? (
                <>
                  <Loader2 className="w-3.5 h-3.5 animate-spin" />
                  {Math.round(ffmpegDownloading.percent)}%
                </>
              ) : (
                <>
                  <Download className="w-3.5 h-3.5" />
                  下載 / 更新 FFmpeg
                </>
              )}
            </button>
          </div>
        </div>
      </section>

      {/* GitHub Releases Auto-Update */}
      <section className="dpm-glass neon-edge-bottom neon-edge-bottom--win rounded-md p-5 space-y-4 text-xs mb-6">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div>
            <h2 className="text-[11px] font-bold text-[#4AC97E] uppercase tracking-[0.08em]">軟體版本與 GitHub 自動更新</h2>
            <p className="text-[#9B9C9E] mt-1">
              目前版本：<span className="font-mono-stats text-white font-bold">v{appVersion}</span>
            </p>
          </div>

          <div className="flex items-center gap-2">
            <button
              onClick={() => void onCheckUpdates()}
              disabled={checkingUpdates || Boolean(updateDownloading)}
              className="btn-press flex items-center gap-1.5 px-3 py-1.5 rounded-md bg-white/[0.06] hover:bg-white/[0.11] border border-white/[0.1] text-white font-semibold disabled:opacity-45 cursor-pointer"
            >
              <RefreshCw className={`w-3.5 h-3.5 ${checkingUpdates ? 'animate-spin' : ''}`} />
              {checkingUpdates ? '檢查中...' : '檢查更新'}
            </button>

            {updateInfo?.hasUpdate && updateInfo.downloadUrl && (
              <button
                onClick={() => void onInstallUpdate(updateInfo)}
                disabled={Boolean(updateDownloading)}
                className="btn-press dpm-gold-cta flex items-center gap-1.5 px-3 py-1.5 rounded-md font-bold disabled:opacity-50 cursor-pointer"
              >
                {updateDownloading ? (
                  <>
                    <Loader2 className="w-3.5 h-3.5 animate-spin" />
                    {Math.round(updateDownloading.percent)}%
                  </>
                ) : (
                  <>
                    <ArrowUpCircle className="w-3.5 h-3.5" />
                    一鍵更新至 v{updateInfo.latestVersion}
                  </>
                )}
              </button>
            )}
          </div>
        </div>

        <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
          <label className="space-y-1.5">
            <span className="text-[#9B9C9E]">GitHub Release 來源 (owner/repo)</span>
            <input
              type="text"
              value={settings.gitHubRepo}
              onChange={(e) => patch({ gitHubRepo: e.target.value })}
              placeholder="Kaice1119/OWLREC"
              className="w-full px-3 py-2 rounded-md bg-[#0A0D16]/90 border border-white/[0.1] font-mono-stats text-white focus:outline-none focus:border-[#A6B0F2]/60"
            />
          </label>

          <label className="flex items-center justify-between p-3 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer self-end">
            <span>啟動時自動檢查 GitHub 更新</span>
            <input
              type="checkbox"
              checked={settings.autoCheckUpdates}
              onChange={(e) => patch({ autoCheckUpdates: e.target.checked })}
              className="accent-[#4AC97E]"
            />
          </label>
        </div>

        {updateDownloading && (
          <div className="p-3 rounded-md bg-[#0A0D16]/85 border border-[#FFD47D]/35 space-y-2">
            <div className="flex items-center justify-between text-[11px]">
              <span className="text-[#FFD47D] font-semibold">{updateDownloading.statusText}</span>
              <span className="font-mono-stats text-white">{Math.round(updateDownloading.percent)}%</span>
            </div>
            <div className="h-1.5 rounded-full bg-white/[0.08] overflow-hidden">
              <div
                className="h-full bg-[#FFD47D] rounded-full transition-[width] duration-150"
                style={{ width: `${updateDownloading.percent}%` }}
              />
            </div>
          </div>
        )}

        {updateInfo && (
          <div className="p-3 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-1.5">
            <div className="flex items-center justify-between">
              <span className="inline-flex items-center gap-1.5 font-semibold text-white">
                <Sparkles className={`w-3.5 h-3.5 ${updateInfo.hasUpdate ? 'text-[#FFD47D]' : 'text-[#4AC97E]'}`} />
                {updateInfo.error
                  ? `更新檢查失敗：${updateInfo.error}`
                  : updateInfo.hasUpdate
                  ? `發現新版本：v${updateInfo.latestVersion} (${updateInfo.assetName ?? 'GitHub Release'}${
                      updateInfo.assetSizeBytes > 0 ? ` · ${formatBytes(updateInfo.assetSizeBytes)}` : ''
                    })`
                  : `目前已是最新版本 (v${updateInfo.currentVersion})`}
              </span>
              <button
                onClick={() => void api.openReleasePage(updateInfo.releaseUrl)}
                className="btn-press inline-flex items-center gap-1 text-[#82DBF7] hover:underline cursor-pointer"
              >
                Release 頁面
                <ExternalLink className="w-3 h-3" />
              </button>
            </div>
            {updateInfo.hasUpdate && updateInfo.releaseNotes && (
              <p className="text-[11px] text-[#CDCECF] whitespace-pre-line line-clamp-4">{updateInfo.releaseNotes}</p>
            )}
          </div>
        )}
      </section>
    </div>
  );
}
