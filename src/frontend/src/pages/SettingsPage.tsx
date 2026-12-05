import { useState } from 'react';
import {
  Download,
  FolderOpen,
  RefreshCw,
  Loader2,
  ArrowUpCircle,
  ExternalLink,
  Sparkles,
  Lock,
  RotateCcw,
  SlidersHorizontal,
  Video,
  Cpu,
} from 'lucide-react';
import { api, formatBytes } from '../api/bridge';
import type {
  AppSettings,
  AudioDeviceInfo,
  CaptureSourceMode,
  CloseWindowBehavior,
  DownloadProgress,
  EncoderPreference,
  MonitorInfo,
  RecorderStatusSnapshot,
  UpdateCheckResult,
  VideoResolutionPreset,
} from '../types/models';

export type SettingsSection = 'general' | 'recording' | 'system';

interface SettingsPageProps {
  section: SettingsSection;
  onSelectSection: (section: SettingsSection) => void;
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
  onResetSettings: () => Promise<void>;
  onReprobeEncoders: () => Promise<void>;
  onDownloadFfmpeg: () => Promise<void>;
  onCheckUpdates: () => Promise<void>;
  onInstallUpdate: (update: UpdateCheckResult) => Promise<void>;
}

const ZOOM_OPTIONS = [100, 125, 150, 175, 200, 225, 250, 275, 300];

const SECTION_TABS: { id: SettingsSection; label: string; icon: typeof SlidersHorizontal }[] = [
  { id: 'general', label: '通用設定', icon: SlidersHorizontal },
  { id: 'recording', label: '錄影與音訊', icon: Video },
  { id: 'system', label: '系統與更新', icon: Cpu },
];

export function SettingsPage({
  section,
  onSelectSection,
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
  onResetSettings,
  onReprobeEncoders,
  onDownloadFfmpeg,
  onCheckUpdates,
  onInstallUpdate,
}: SettingsPageProps) {
  const [recordingHotkeyField, setRecordingHotkeyField] = useState<'saveReplay' | 'toggleRecording' | 'addBookmark' | null>(null);
  const [probing, setProbing] = useState(false);
  const [confirmingReset, setConfirmingReset] = useState(false);
  const [resetting, setResetting] = useState(false);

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

  const handleConfirmReset = async () => {
    setResetting(true);
    try {
      await onResetSettings();
      setConfirmingReset(false);
    } finally {
      setResetting(false);
    }
  };

  const sectionTitle =
    section === 'general'
      ? { title: '通用設定', subtitle: '介面縮放比例、關閉行為記憶、開機自動啟動與桌面提示設定。' }
      : section === 'recording'
      ? { title: '錄影與音訊', subtitle: '畫面擷取、硬體編碼器、WASAPI 遊戲音訊隔離與全域快捷鍵。' }
      : { title: '系統與更新', subtitle: '儲存空間配額、FFmpeg 核心路徑、軟體版本與 GitHub 自動更新。' };

  return (
    <div className="h-full overflow-y-auto p-6 pb-14 space-y-6 max-w-4xl mx-auto">
      {/* Header + Split Category Switcher */}
      <div className="flex flex-wrap items-center justify-between gap-4 border-b border-white/[0.08] pb-4">
        <div>
          <h1 className="text-base font-bold text-white">{sectionTitle.title}</h1>
          <p className="text-xs text-[#9B9C9E] mt-0.5">{sectionTitle.subtitle}</p>
        </div>

        <div className="flex items-center gap-1 p-1 rounded-md dpm-glass">
          {SECTION_TABS.map((t) => {
            const Icon = t.icon;
            const active = section === t.id;
            return (
              <button
                key={t.id}
                onClick={() => onSelectSection(t.id)}
                className={`btn-press flex items-center gap-1.5 px-3 py-1.5 rounded text-xs font-semibold cursor-pointer ${
                  active
                    ? 'bg-[#A6B0F2]/20 text-white border border-[#A6B0F2]/45'
                    : 'text-[#9B9C9E] hover:text-white hover:bg-white/[0.05] border border-transparent'
                }`}
              >
                <Icon className={`w-3.5 h-3.5 ${active ? 'text-[#A6B0F2]' : ''}`} />
                {t.label}
              </button>
            );
          })}
        </div>
      </div>

      {/* SECTION 1: GENERAL */}
      {section === 'general' && (
        <div className="space-y-5">
          <section className="dpm-glass neon-edge-bottom neon-edge-bottom--indigo rounded-md p-5 space-y-4 text-xs">
            <h2 className="text-[11px] font-bold text-[#A6B0F2] uppercase tracking-[0.08em]">介面與視窗</h2>

            <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
              <label className="space-y-1.5">
                <span className="text-[#9B9C9E]">介面縮放比例</span>
                <select
                  value={settings.uiZoomPercent}
                  onChange={(e) => patch({ uiZoomPercent: Number(e.target.value) })}
                  className="w-full px-3 py-2 rounded-md bg-[#0A0D16]/90 border border-white/[0.1] text-white font-mono-stats"
                >
                  {ZOOM_OPTIONS.map((pct) => (
                    <option key={pct} value={pct}>
                      {pct}%
                    </option>
                  ))}
                </select>
                <p className="text-[11px] text-[#686B6E]">已停用 Ctrl+滾輪縮放，請固定由此調整介面比例。</p>
              </label>

              <label className="space-y-1.5">
                <span className="text-[#9B9C9E]">關閉視窗時動作</span>
                <select
                  value={settings.closeBehavior}
                  onChange={(e) => patch({ closeBehavior: e.target.value as CloseWindowBehavior })}
                  className="w-full px-3 py-2 rounded-md bg-[#0A0D16]/90 border border-white/[0.1] text-white"
                >
                  <option value="Ask">每次詢問（彈出確認視窗）</option>
                  <option value="HideToTray">縮小到系統匣繼續背景運作</option>
                  <option value="ExitApp">直接關閉結束 OWLREC</option>
                </select>
                <p className="text-[11px] text-[#686B6E]">若在關閉確認視窗勾選「記住選擇」，可隨時在此重新修改。</p>
              </label>
            </div>
          </section>

          <section className="dpm-glass neon-edge-bottom neon-edge-bottom--cyan rounded-md p-5 space-y-4 text-xs">
            <h2 className="text-[11px] font-bold text-[#82DBF7] uppercase tracking-[0.08em]">開機啟動與通知</h2>

            <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
              <label className="flex items-center justify-between p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
                <div>
                  <p className="font-semibold text-white">開機自動啟動</p>
                  <p className="text-[11px] text-[#686B6E] mt-0.5">登入 Windows 時自動啟動 OWLREC</p>
                </div>
                <input
                  type="checkbox"
                  checked={settings.startWithWindows}
                  onChange={(e) => patch({ startWithWindows: e.target.checked })}
                  className="w-4 h-4 accent-[#A6B0F2]"
                />
              </label>

              <label
                className={`flex items-center justify-between p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] ${
                  settings.startWithWindows ? 'cursor-pointer' : 'opacity-50 cursor-not-allowed'
                }`}
              >
                <div>
                  <p className="font-semibold text-white">開機自啟時縮到系統匣</p>
                  <p className="text-[11px] text-[#686B6E] mt-0.5">不彈出主視窗，直接於背景待命</p>
                </div>
                <input
                  type="checkbox"
                  disabled={!settings.startWithWindows}
                  checked={settings.startMinimizedToTray}
                  onChange={(e) => patch({ startMinimizedToTray: e.target.checked })}
                  className="w-4 h-4 accent-[#A6B0F2]"
                />
              </label>

              <label className="flex items-center justify-between p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
                <div>
                  <p className="font-semibold text-white">存檔 / 標記提示音</p>
                  <p className="text-[11px] text-[#686B6E] mt-0.5">儲存即時重播或標記書籤時播放音效</p>
                </div>
                <input
                  type="checkbox"
                  checked={settings.enableSoundFeedback}
                  onChange={(e) => patch({ enableSoundFeedback: e.target.checked })}
                  className="w-4 h-4 accent-[#A6B0F2]"
                />
              </label>

              <label className="flex items-center justify-between p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
                <div>
                  <p className="font-semibold text-white">角落通知 OSD</p>
                  <p className="text-[11px] text-[#686B6E] mt-0.5">遊戲內顯示無干擾儲存通知</p>
                </div>
                <input
                  type="checkbox"
                  checked={settings.enableToastOverlay}
                  onChange={(e) => patch({ enableToastOverlay: e.target.checked })}
                  className="w-4 h-4 accent-[#A6B0F2]"
                />
              </label>
            </div>
          </section>
        </div>
      )}

      {/* SECTION 2: RECORDING & AUDIO */}
      {section === 'recording' && (
        <div className="space-y-5">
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

                <label
                  className={`flex items-center justify-between px-2.5 py-2 rounded bg-white/[0.03] border border-white/[0.08] ${
                    settings.audio.captureSystemAudio ? 'cursor-pointer' : 'opacity-50 cursor-not-allowed'
                  }`}
                >
                  <div>
                    <span className="text-[#E8E8E8] font-medium">只錄製遊戲音訊</span>
                    <p className="text-[10px] text-[#686B6E]">隔離遊戲進程音效，排除 Discord 與網頁聲</p>
                  </div>
                  <input
                    type="checkbox"
                    disabled={!settings.audio.captureSystemAudio}
                    checked={settings.audio.captureGameAudioOnly}
                    onChange={(e) =>
                      patch({ audio: { ...settings.audio, captureGameAudioOnly: e.target.checked } })
                    }
                    className="accent-[#82DBF7]"
                  />
                </label>

                <select
                  value={settings.audio.systemDeviceId}
                  disabled={!settings.audio.captureSystemAudio || settings.audio.captureGameAudioOnly}
                  onChange={(e) => patch({ audio: { ...settings.audio, systemDeviceId: e.target.value } })}
                  className="w-full px-2.5 py-1.5 rounded bg-[#101420] border border-white/[0.09] text-[#E8E8E8] disabled:opacity-45"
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
                  disabled={!settings.audio.captureMicrophone}
                  onChange={(e) => patch({ audio: { ...settings.audio, microphoneDeviceId: e.target.value } })}
                  className="w-full px-2.5 py-1.5 rounded bg-[#101420] border border-white/[0.09] text-[#E8E8E8] disabled:opacity-45"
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
        </div>
      )}

      {/* SECTION 3: SYSTEM, STORAGE & GITHUB UPDATES */}
      {section === 'system' && (
        <div className="space-y-5">
          <section className="dpm-glass neon-edge-bottom neon-edge-bottom--cyan rounded-md p-5 space-y-4 text-xs">
            <h2 className="text-[11px] font-bold text-[#82DBF7] uppercase tracking-[0.08em]">儲存空間與 FFmpeg 核心</h2>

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

          <section className="dpm-glass neon-edge-bottom neon-edge-bottom--win rounded-md p-5 space-y-4 text-xs">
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
              <div className="space-y-1.5">
                <span className="text-[#9B9C9E]">GitHub Release 來源 (owner/repo)</span>
                <div className="flex items-center gap-2 px-3 py-2 rounded-md bg-[#0A0D16]/60 border border-white/[0.08] font-mono-stats text-[#9B9C9E] select-none cursor-not-allowed">
                  <Lock className="w-3.5 h-3.5 text-[#686B6E] shrink-0" />
                  <span className="truncate">{settings.gitHubRepo || 'Kaice1119/OWLREC'}</span>
                </div>
              </div>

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
      )}

      {/* Footer: Restore Default Settings */}
      <div className="dpm-glass rounded-md px-5 py-3.5 flex flex-wrap items-center justify-between gap-3 text-xs">
        <span className="text-[#9B9C9E]">
          重設所有畫質、音訊、快捷鍵（F8 / Ctrl+F4 / F9）、縮放與關閉行為至出廠預設值（保留已錄製影片）。
        </span>

        {!confirmingReset ? (
          <button
            onClick={() => setConfirmingReset(true)}
            className="btn-press flex items-center gap-1.5 px-3 py-1.5 rounded-md bg-white/[0.05] hover:bg-[#F03A38]/15 border border-white/[0.1] hover:border-[#F03A38]/40 text-[#E8E8E8] hover:text-[#FCA5A5] font-semibold cursor-pointer"
          >
            <RotateCcw className="w-3.5 h-3.5" />
            恢復默認設置
          </button>
        ) : (
          <div className="flex items-center gap-2">
            <span className="text-[#FFD47D] font-semibold">確定恢復預設？</span>
            <button
              onClick={() => setConfirmingReset(false)}
              className="btn-press px-2.5 py-1 rounded bg-white/[0.06] hover:bg-white/[0.1] text-[#CDCECF] cursor-pointer"
            >
              取消
            </button>
            <button
              onClick={() => void handleConfirmReset()}
              disabled={resetting}
              className="btn-press px-3 py-1 rounded bg-[#F03A38] hover:bg-[#DC2626] text-white font-bold disabled:opacity-50 cursor-pointer"
            >
              {resetting ? '重設中...' : '確認恢復'}
            </button>
          </div>
        )}
      </div>
    </div>
  );
}
