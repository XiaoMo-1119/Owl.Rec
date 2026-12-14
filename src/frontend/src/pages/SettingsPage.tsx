import { lazy, useEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import {
  FolderOpen,
  FolderInput,
  RefreshCw,
  Loader2,
  ArrowUpCircle,
  ExternalLink,
  Sparkles,
  Lock,
  RotateCcw,
  History,
  ChevronDown,
  ShieldCheck,
  Github,
  Coffee,
  Volume2,
  Globe,
  Video,
  Headphones,
  Keyboard,
  AlertTriangle,
  X,
} from 'lucide-react';
import { api, bridge, formatBytes } from '../api/bridge';
import './settingsLayout.css';
import { StorageIntegerField } from '../components/StorageIntegerField';
import { EditableNumberValue } from '../components/EditableNumberValue';
import { MarkdownRenderer } from '../components/MarkdownRenderer';
import { SelectDropdown } from '../components/SelectDropdown';
import { TftPluginManager } from '../components/TftPluginInstaller';
import type { TftReviewToolUpdates } from '../utils/useTftReviewToolUpdates';
import { useI18n } from '../i18n';
import type {
  AppLanguage,
  AppSettings,
  AudioDeviceInfo,
  AudioTrackMode,
  CaptureSourceMode,
  CloseWindowBehavior,
  DownloadProgress,
  EncoderPreference,
  MonitorInfo,
  RecorderStatusSnapshot,
  ReleaseChangelogEntry,
  StorageMigrationProgress,
  StorageMigrationResult,
  TftPluginStatus,
  UpdateCheckResult,
  VideoCodec,
  VideoResolutionPreset,
} from '../types/models';

const TftDesktopCompanionSettings = lazy(() => import('../components/TftDesktopCompanionSettings').then(m => ({ default: m.TftDesktopCompanionSettings })));
const TftAugmentSettings = lazy(() => import('../components/TftAugmentTools').then(m => ({ default: m.TftAugmentSettings })));
const TftAssistanceCredits = lazy(() => import('../components/TftAugmentTools').then(m => ({ default: m.TftAssistanceCredits })));

export type SettingsSection = 'general' | 'recording' | 'storage' | 'tft' | 'system' | 'about';
type RecordingSubTab = 'video' | 'audio' | 'hotkeys';

interface SettingsPageProps {
  section: SettingsSection;
  tftPluginStatus: TftPluginStatus;
  onRefreshTftPluginStatus: () => void;
  tftUpdates: TftReviewToolUpdates;
  recordingSubTabResetTick?: number;
  onOpenDisclaimer: () => void;
  appVersion: string;
  settings: AppSettings;
  status: RecorderStatusSnapshot;
  monitors: MonitorInfo[];
  playbackDevices: AudioDeviceInfo[];
  recordingDevices: AudioDeviceInfo[];
  usedStorageBytes: number;
  ffmpegDownloading: DownloadProgress | null;
  updateInfo: UpdateCheckResult | null;
  checkingUpdates: boolean;
  updateDownloading: DownloadProgress | null;
  pendingUpdateVersion: string | null;
  changelog: ReleaseChangelogEntry[];
  loadingChangelog: boolean;
  onSaveSettings: (next: AppSettings | ((prev: AppSettings) => AppSettings)) => Promise<void>;
  onResetSettingsSection: (section: 'general' | 'recording' | 'storage' | 'system') => Promise<void>;
  onNotify: (msg: string) => void;
  onStorageMigrated?: () => Promise<void>;
  onReprobeEncoders: () => Promise<void>;
  onCheckFfmpeg: () => Promise<void>;
  onCheckUpdates: () => Promise<void>;
  onInstallUpdate: (update: UpdateCheckResult) => Promise<void>;
  onApplyPendingRestart: () => Promise<void>;
  onRefreshChangelog: () => Promise<void>;
}

const ZOOM_OPTIONS = [50, 75, 100, 125, 150, 175, 200, 225, 250, 275, 300].map((v) => ({
  value: v,
  label: `${v}%`,
}));

const NOTIFY_SCALE_OPTIONS = [50, 75, 100, 125, 150, 175, 200, 225, 250, 275, 300].map((v) => ({
  value: v,
  label: `${v}%`,
}));

function getRecommendedBitrateKbps(
  resolution: VideoResolutionPreset,
  fps: number,
  codec: VideoCodec,
  monitor?: MonitorInfo
): number {
  const effectiveHeight =
    resolution === 'P720'
      ? 720
      : resolution === 'P1080'
      ? 1080
      : resolution === 'P1440'
      ? 1440
      : resolution === 'P2160'
      ? 2160
      : monitor?.height ?? 1080;

  const base60 =
    effectiveHeight <= 720
      ? 6000
      : effectiveHeight <= 1080
      ? 12000
      : effectiveHeight <= 1440
      ? 22000
      : 38000;

  const fpsMult = fps <= 30 ? 0.65 : fps <= 60 ? 1.0 : fps <= 120 ? 1.55 : 1.75;
  const codecMult = codec === 'H265' ? 2 / 3 : 1;
  const rounded = Math.round((base60 * fpsMult * codecMult) / 1000) * 1000;
  return Math.min(80000, Math.max(4000, rounded));
}

const LANGUAGE_OPTIONS: { value: AppLanguage; label: string }[] = [
  { value: 'zh-TW', label: '繁體中文' },
  { value: 'zh-CN', label: '简体中文' },
  { value: 'en', label: 'English' },
];

export function SettingsPage({
  section,
  tftPluginStatus,
  onRefreshTftPluginStatus,
  tftUpdates,
  recordingSubTabResetTick = 0,
  onOpenDisclaimer,
  appVersion,
  settings,
  status,
  monitors,
  playbackDevices,
  recordingDevices,
  usedStorageBytes,
  ffmpegDownloading,
  updateInfo,
  checkingUpdates,
  updateDownloading,
  pendingUpdateVersion,
  changelog,
  loadingChangelog,
  onSaveSettings,
  onResetSettingsSection,
  onNotify,
  onStorageMigrated,
  onReprobeEncoders,
  onCheckFfmpeg,
  onCheckUpdates,
  onInstallUpdate,
  onApplyPendingRestart,
  onRefreshChangelog,
}: SettingsPageProps) {
  const { t } = useI18n();
  const [recordingSubTab, setRecordingSubTab] = useState<RecordingSubTab>('video');
  const [recordingHotkeyField, setRecordingHotkeyField] = useState<'saveReplay' | 'toggleRecording' | null>(null);
  const [probing, setProbing] = useState(false);
  const [confirmingReset, setConfirmingReset] = useState(false);
  const [fullResetWarningOpen, setFullResetWarningOpen] = useState(false);
  const [resetting, setResetting] = useState(false);
  const [changelogExpanded, setChangelogExpanded] = useState(false);
  const [soundVolDraft, setSoundVolDraft] = useState(() => Math.round((settings.soundFeedbackVolume ?? 0.8) * 100));
  const [pendingMoveTarget, setPendingMoveTarget] = useState<string | null>(null);
  const [deleteOldFolderOnMove, setDeleteOldFolderOnMove] = useState(true);
  const [migratingFolder, setMigratingFolder] = useState(false);
  const [migrationProgress, setMigrationProgress] = useState<StorageMigrationProgress | null>(null);
  const [migrationResult, setMigrationResult] = useState<StorageMigrationResult | null>(null);
  const scrollContainerRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const off = bridge.on<StorageMigrationProgress>('storage:migrateProgress', (prog) => {
      if (prog) setMigrationProgress(prog);
    });
    return off;
  }, []);

  useEffect(() => {
    setConfirmingReset(false);
    setFullResetWarningOpen(false);
    if (scrollContainerRef.current) {
      scrollContainerRef.current.scrollTop = 0;
    }
  }, [section]);

  useEffect(() => {
    if (scrollContainerRef.current) {
      scrollContainerRef.current.scrollTop = 0;
    }
  }, [recordingSubTab]);

  useEffect(() => {
    if (recordingSubTabResetTick > 0) {
      setRecordingSubTab('video');
    }
  }, [recordingSubTabResetTick]);

  useEffect(() => {
    setSoundVolDraft(Math.round((settings.soundFeedbackVolume ?? 0.8) * 100));
  }, [settings.soundFeedbackVolume]);

  const patch = (partial: Partial<AppSettings>) => {
    void onSaveSettings((prev) => ({ ...prev, ...partial }));
  };

  const patchAudio = (updater: (prevAudio: AppSettings['audio']) => AppSettings['audio']) => {
    void onSaveSettings((prev) => ({ ...prev, audio: updater(prev.audio) }));
  };

  const handleHotkeyKeyDown = (
    field: 'saveReplay' | 'toggleRecording',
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
    void onSaveSettings((prev) => ({
      ...prev,
      hotkeys: {
        ...prev.hotkeys,
        [field]: parts.join('+'),
      },
    }));
  };

  const handlePickOutputFolder = async () => {
    const picked = await api.pickFolder();
    if (picked) {
      patch({ outputDirectory: picked, outputDirectoryIsCustom: true });
    }
  };

  const handleStartMoveOutputFolder = async () => {
    if (migratingFolder) return;
    setMigrationResult(null);
    const picked = await api.pickFolder();
    if (!picked) return;
    setPendingMoveTarget(picked);
    setDeleteOldFolderOnMove(true);
  };

  const handleConfirmMoveOutputFolder = async () => {
    if (!pendingMoveTarget || migratingFolder) return;
    const target = pendingMoveTarget;
    const deleteOld = deleteOldFolderOnMove;
    setMigratingFolder(true);
    setMigrationResult(null);
    setMigrationProgress({
      phase: 'Scanning',
      percent: 2,
      completedFiles: 0,
      totalFiles: 0,
      bytesCopied: 0,
      totalBytes: 0,
    });
    try {
      const res = await api.migrateOutputFolder(target, deleteOld);
      setMigrationResult(res);
      if (res.success) {
        setPendingMoveTarget(null);
        await onStorageMigrated?.();
        const toastMsg = res.oldFolderDeleted
          ? t('settings.moveSuccessDeleted', { moved: res.movedFiles, clips: res.updatedClipRecords })
          : res.oldFolderPreservedReason === 'NotEmpty'
            ? t('settings.moveSuccessKeptNotEmpty', { moved: res.movedFiles, clips: res.updatedClipRecords })
            : res.oldFolderPreservedReason === 'ProtectedFolder'
              ? t('settings.moveSuccessKeptProtected', { moved: res.movedFiles, clips: res.updatedClipRecords })
              : t('settings.moveSuccessKept', { moved: res.movedFiles, clips: res.updatedClipRecords });
        onNotify(toastMsg);
      }
    } catch {
      setMigrationResult({
        success: false,
        errorMessage: 'UnknownError',
        oldDirectory: settings.outputDirectory,
        newDirectory: target,
        movedFiles: 0,
        skippedFiles: 0,
        failedFiles: 0,
        updatedClipRecords: 0,
        updatedEditorSegments: 0,
        oldFolderDeleted: false,
        oldFolderPreservedReason: null,
      });
    } finally {
      setMigratingFolder(false);
      setMigrationProgress(null);
    }
  };

  const handlePickFfmpeg = async () => {
    const picked = await api.pickExe('ffmpeg.exe|ffmpeg.exe|All files (*.*)|*.*');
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
    if (section === 'about' || section === 'tft') return;
    setResetting(true);
    try {
      await onResetSettingsSection(section);
      setConfirmingReset(false);
      setFullResetWarningOpen(false);
      onNotify(section === 'system' ? t('settings.resetAllDone') : t('settings.resetSectionDone'));
    } finally {
      setResetting(false);
    }
  };

  const sectionHeader =
    section === 'general'
      ? { title: t('settings.general'), subtitle: '' }
      : section === 'recording'
      ? { title: t('settings.recording'), subtitle: t('settings.recording.sub') }
      : section === 'storage'
      ? { title: t('settings.storage'), subtitle: t('settings.storage.sub') }
      : section === 'tft'
      ? { title: t('nav.plugins'), subtitle: t('plugins.subtitle') }
      : section === 'about'
      ? { title: t('about.title'), subtitle: t('about.subtitle') }
      : { title: t('settings.system'), subtitle: t('settings.system.sub') };

  const maxBytes = settings.maxStorageGb * 1024 * 1024 * 1024;
  const usedPct = maxBytes > 0 ? Math.min(100, (usedStorageBytes / maxBytes) * 100) : 0;
  const activeMonitor = monitors.find((m) => m.index === settings.monitorIndex) ?? monitors[0];
  const videoCodec = settings.videoCodec ?? 'H264';
  const recommendedBitrateKbps = getRecommendedBitrateKbps(settings.resolution, settings.fps, videoCodec, activeMonitor);
  const latestChangelog = changelog.length > 0 ? changelog[0] : null;
  const fullReleasesUrl = `https://github.com/${settings.gitHubRepo || 'XiaoMo-1119/Owl.Rec'}/releases`;

  const notifyManualOn = settings.enableManualToastOverlay ?? settings.enableToastOverlay ?? true;
  const notifyDetectionOn = settings.enableDetectionToast ?? settings.enableAutoToastOverlay ?? true;
  const notifyAutoEventOn = settings.enableAutoEventToast ?? settings.enableAutoToastOverlay ?? true;

  const updateToastPrefs = (nextManual: boolean, nextDet: boolean, nextAutoEvt: boolean) => {
    const anyAuto = nextDet || nextAutoEvt;
    patch({
      enableManualToastOverlay: nextManual,
      enableDetectionToast: nextDet,
      enableAutoEventToast: nextAutoEvt,
      enableAutoToastOverlay: anyAuto,
      enableToastOverlay: nextManual || anyAuto,
    });
  };

  return (
    <div className="relative h-full overflow-hidden">
      {/* Floating top-right controls only (no full-width pinned header bar) */}
      {section === 'general' && (
        <div className="absolute top-4 right-7 z-30">
          <div className="lang-glow-frame bg-[#101524]/86 backdrop-blur-xl shadow-[0_6px_22px_rgba(0,0,0,0.55)] shrink-0 flex items-center gap-1.5">
            <span className="pl-2 pr-0.5 flex items-center gap-1 text-[11px] font-semibold text-[#DECCFB] whitespace-nowrap">
              <Globe className="w-3.5 h-3.5 text-[#82DBF7]" />
              {t('settings.language')}
            </span>
            <SelectDropdown
              className="w-32 text-xs"
              value={settings.language}
              options={LANGUAGE_OPTIONS}
              onChange={(lang) => patch({ language: lang })}
            />
          </div>
        </div>
      )}

      {section === 'recording' && (
        <div className="absolute top-4 right-7 z-30">
          <div className="rounded-xl p-1 bg-[#101524]/86 backdrop-blur-xl border border-white/[0.12] shadow-[0_6px_22px_rgba(0,0,0,0.55),0_0_16px_rgba(166,176,242,0.18)] inline-flex items-center gap-1 shrink-0">
            {(
              [
                ['video', Video, t('settings.subtab.video')],
                ['audio', Headphones, t('settings.subtab.audio')],
                ['hotkeys', Keyboard, t('settings.subtab.hotkeys')],
              ] as const
            ).map(([subKey, Icon, label]) => {
              const active = recordingSubTab === subKey;
              return (
                <button
                  key={subKey}
                  type="button"
                  onClick={() => setRecordingSubTab(subKey)}
                  className={`btn-press flex items-center gap-1.5 px-3 py-1.5 rounded-lg text-xs font-semibold cursor-pointer ${
                    active
                      ? 'bg-[#A6B0F2]/22 text-white border border-[#A6B0F2]/50 shadow-[0_0_12px_rgba(166,176,242,0.22)]'
                      : 'text-[#CDCECF] hover:text-white hover:bg-white/[0.06] border border-transparent'
                  }`}
                >
                  <Icon className={`w-3.5 h-3.5 ${active ? 'text-[#82DBF7]' : 'text-[#9B9C9E]'}`} />
                  <span>{label}</span>
                </button>
              );
            })}
          </div>
        </div>
      )}

      {/* Scrollable Settings Content */}
      <div ref={scrollContainerRef} className="h-full overflow-y-auto px-6 py-5 pb-14">
        <div className="settings-content max-w-4xl mx-auto space-y-6">
          <div className={section === 'general' ? 'md:pr-64' : section === 'recording' ? 'md:pr-80' : ''}>
            <h1 className="text-base font-bold text-white">{sectionHeader.title}</h1>
            {sectionHeader.subtitle && <p className="text-xs text-[#9B9C9E] mt-0.5">{sectionHeader.subtitle}</p>}
          </div>

      {/* SECTION 1: GENERAL */}
      {section === 'general' && (
        <div className="space-y-5">
          <section className="dpm-glass neon-edge-bottom neon-edge-bottom--indigo rounded-md p-5 space-y-4 text-xs overflow-visible">
            <h2 className="text-[11px] font-bold text-[#A6B0F2] uppercase tracking-[0.08em]">{t('settings.uiWindow')}</h2>

            <div className="settings-thirds gap-3.5">
              <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-1.5">
                <div className="flex items-center justify-between gap-2">
                  <span className="text-[#E8E8E8] font-semibold">{t('settings.notifyScale')}</span>
                  <button
                    type="button"
                    onClick={() => void api.previewToast(settings.notificationScalePercent ?? 100)}
                    className="btn-press px-2 py-0.5 rounded bg-white/[0.07] hover:bg-white/[0.13] border border-white/[0.12] text-[10.5px] font-semibold text-[#82DBF7] hover:text-white cursor-pointer"
                  >
                    {t('settings.notifyPreview')}
                  </button>
                </div>
                <SelectDropdown
                  value={settings.notificationScalePercent ?? 100}
                  options={NOTIFY_SCALE_OPTIONS}
                  mono
                  onChange={(val) => patch({ notificationScalePercent: val })}
                />
                <p className="text-[11px] text-[#686B6E]">{t('settings.notifyScaleHint')}</p>
              </div>

              <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-1.5">
                <span className="text-[#E8E8E8] font-semibold block">{t('settings.zoom')}</span>
                <SelectDropdown
                  value={settings.uiZoomPercent}
                  options={ZOOM_OPTIONS}
                  mono
                  onChange={(val) => patch({ uiZoomPercent: val })}
                />
              </div>

              <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-1.5">
                <span className="text-[#E8E8E8] font-semibold block">{t('settings.closeBehavior')}</span>
                <SelectDropdown
                  value={settings.closeBehavior}
                  options={[
                    { value: 'Ask' as CloseWindowBehavior, label: t('settings.close.ask') },
                    { value: 'HideToTray' as CloseWindowBehavior, label: t('settings.close.hide') },
                    { value: 'ExitApp' as CloseWindowBehavior, label: t('settings.close.exit') },
                  ]}
                  onChange={(val) => patch({ closeBehavior: val })}
                />
              </div>
            </div>
          </section>

          {/* Startup Section (keep only launch-at-startup toggles here) */}
          <section className="dpm-glass neon-edge-bottom neon-edge-bottom--cyan rounded-md p-5 space-y-4 text-xs">
            <h2 className="text-[11px] font-bold text-[#82DBF7] uppercase tracking-[0.08em]">{t('settings.startupSection')}</h2>

            <div data-testid="settings-startup-grid" className="settings-halves gap-3">
              <label className="card-hover-lift flex min-w-0 items-center justify-between gap-3 p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
                <div className="min-w-0">
                  <p className="font-semibold text-white">{t('settings.startWithWin')}</p>
                </div>
                <input
                  type="checkbox"
                  checked={settings.startWithWindows}
                  onChange={(e) => {
                    const checked = e.target.checked;
                    patch({ startWithWindows: checked });
                  }}
                  className="w-4 h-4 shrink-0 accent-[#A6B0F2] disabled:opacity-60"
                />
              </label>

              <label
                className={`card-hover-lift flex min-w-0 items-center justify-between gap-3 p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] ${
                  settings.startWithWindows ? 'cursor-pointer' : 'cursor-not-allowed'
                }`}
              >
                <div className={`min-w-0 ${settings.startWithWindows ? '' : 'opacity-60'}`}>
                  <p className="font-semibold text-white">{t('settings.startMin')}</p>
                </div>
                <input
                  type="checkbox"
                  disabled={!settings.startWithWindows}
                  checked={settings.startMinimizedToTray}
                  onChange={(e) => {
                    const checked = e.target.checked;
                    patch({ startMinimizedToTray: checked });
                  }}
                  className="w-4 h-4 shrink-0 accent-[#A6B0F2] disabled:opacity-60"
                />
              </label>
            </div>
          </section>

          {/* During Recording Section */}
          <section className="dpm-glass neon-edge-bottom neon-edge-bottom--indigo rounded-md p-5 space-y-4 text-xs overflow-visible">
            <h2 className="text-[11px] font-bold text-[#A6B0F2] uppercase tracking-[0.08em]">{t('settings.duringRecordingSection')}</h2>

            <div data-testid="settings-during-recording-grid" className="settings-halves gap-3">
              <label className="card-hover-lift flex min-w-0 items-center justify-between gap-3 p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
                <div className="min-w-0">
                  <p className="font-semibold text-white">{t('settings.autoHideToTrayOnRecording')}</p>
                  <p className="text-[11px] text-[#686B6E] mt-0.5">{t('settings.autoHideToTrayOnRecordingDesc')}</p>
                </div>
                <input
                  type="checkbox"
                  checked={settings.autoHideToTrayOnRecording ?? false}
                  onChange={(e) => {
                    const checked = e.target.checked;
                    patch({ autoHideToTrayOnRecording: checked });
                  }}
                  className="w-4 h-4 shrink-0 accent-[#A6B0F2] disabled:opacity-60"
                />
              </label>

              <label className="card-hover-lift flex min-w-0 items-center justify-between gap-3 p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
                <div className="min-w-0">
                  <p className="font-semibold text-white">{t('settings.releaseWebViewOnTray')}</p>
                  <p className="text-[11px] text-[#686B6E] mt-0.5">{t('settings.releaseWebViewOnTrayDesc')}</p>
                </div>
                <input
                  type="checkbox"
                  checked={settings.releaseWebViewOnTray ?? false}
                  onChange={(e) => {
                    const checked = e.target.checked;
                    patch({ releaseWebViewOnTray: checked });
                  }}
                  className="w-4 h-4 shrink-0 accent-[#A6B0F2] disabled:opacity-60"
                />
              </label>

              <label className="card-hover-lift flex min-w-0 items-center justify-between gap-3 p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
                <div className="min-w-0">
                  <p className="font-semibold text-white">{t('settings.autoRestoreMainOnGameEnd')}</p>
                  <p className="text-[11px] text-[#686B6E] mt-0.5">{t('settings.autoRestoreMainOnGameEndDesc')}</p>
                </div>
                <input
                  type="checkbox"
                  checked={settings.autoRestoreMainOnGameEnd ?? true}
                  onChange={(e) => {
                    const checked = e.target.checked;
                    patch({ autoRestoreMainOnGameEnd: checked });
                  }}
                  className="w-4 h-4 shrink-0 accent-[#A6B0F2] disabled:opacity-60"
                />
              </label>

              <label className="card-hover-lift flex min-w-0 items-center justify-between gap-3 p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
                <div className="min-w-0">
                  <p className="font-semibold text-white">{t('settings.enableMiniDashboard')}</p>
                  <p className="text-[11px] text-[#686B6E] mt-0.5">{t('settings.enableMiniDashboardDesc')}</p>
                </div>
                <input
                  type="checkbox"
                  checked={settings.enableMiniDashboard ?? true}
                  onChange={(e) => {
                    const checked = e.target.checked;
                    patch({ enableMiniDashboard: checked });
                  }}
                  className="w-4 h-4 shrink-0 accent-[#A6B0F2] disabled:opacity-60"
                />
              </label>

              <div className={`col-span-full card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-1.5 ${(settings.enableMiniDashboard ?? true) ? '' : 'opacity-60'}`}>
                <span className="text-[#9B9C9E] block">{t('settings.miniDashboardMonitor')}</span>
                <SelectDropdown
                  value={settings.miniDashboardMonitorIndex ?? -1}
                  disabled={!(settings.enableMiniDashboard ?? true)}
                  options={[
                    { value: -1, label: t('settings.miniDashboardMonitorAuto') },
                    ...monitors.map((m) => ({
                      value: m.index,
                      label: `#${m.index + 1} ${m.name}${m.isPrimary ? ` ${t('settings.primaryMonitor')}` : ''}`,
                    })),
                  ]}
                  onChange={(val) => patch({ miniDashboardMonitorIndex: val })}
                />
              </div>
            </div>
          </section>

          {/* Notifications & Sound Section */}
          <section className="dpm-glass neon-edge-bottom neon-edge-bottom--purple rounded-md p-5 space-y-4 text-xs">
            <h2 className="text-[11px] font-bold text-[#DECCFB] uppercase tracking-[0.08em]">{t('settings.notifySection')}</h2>

            <div className="settings-thirds gap-3">
              <label className="card-hover-lift flex items-center justify-between gap-3 p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
                <div className="min-w-0">
                  <p className="font-semibold text-white">{t('settings.manualToast')}</p>
                  <p className="text-[11px] text-[#686B6E] mt-0.5">{t('settings.manualToastDesc')}</p>
                </div>
                <input
                  type="checkbox"
                  checked={notifyManualOn}
                  onChange={(e) => updateToastPrefs(e.target.checked, notifyDetectionOn, notifyAutoEventOn)}
                  className="w-4 h-4 accent-[#A6B0F2] shrink-0"
                />
              </label>

              <label className="card-hover-lift flex items-center justify-between gap-3 p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
                <div className="min-w-0">
                  <p className="font-semibold text-white">{t('settings.detectionToast')}</p>
                  <p className="text-[11px] text-[#686B6E] mt-0.5">{t('settings.detectionToastDesc')}</p>
                </div>
                <input
                  type="checkbox"
                  checked={notifyDetectionOn}
                  onChange={(e) => updateToastPrefs(notifyManualOn, e.target.checked, notifyAutoEventOn)}
                  className="w-4 h-4 accent-[#82DBF7] shrink-0"
                />
              </label>

              <label className="card-hover-lift flex items-center justify-between gap-3 p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
                <div className="min-w-0">
                  <p className="font-semibold text-white">{t('settings.autoEventToast')}</p>
                  <p className="text-[11px] text-[#686B6E] mt-0.5">{t('settings.autoEventToastDesc')}</p>
                </div>
                <input
                  type="checkbox"
                  checked={notifyAutoEventOn}
                  onChange={(e) => updateToastPrefs(notifyManualOn, notifyDetectionOn, e.target.checked)}
                  className="w-4 h-4 accent-[#FFD47D] shrink-0"
                />
              </label>

              <div className="col-span-full card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-3">
                <label className="flex items-center justify-between gap-3 cursor-pointer">
                  <div className="min-w-0">
                    <p className="font-semibold text-white">{t('settings.soundFeedback')}</p>
                    <p className="text-[11px] text-[#686B6E] mt-0.5">{t('settings.soundFeedbackDesc')}</p>
                  </div>
                  <input
                    type="checkbox"
                    checked={settings.enableSoundFeedback}
                    onChange={(e) => patch({ enableSoundFeedback: e.target.checked })}
                    className="w-4 h-4 accent-[#A6B0F2] shrink-0"
                  />
                </label>

                <div
                  className={`pt-2.5 border-t border-white/[0.07] space-y-1.5 transition-opacity ${
                    settings.enableSoundFeedback ? 'opacity-100' : 'opacity-40 pointer-events-none'
                  }`}
                >
                  <div className="flex items-center justify-between gap-2 text-[11px]">
                    <label
                      htmlFor="sound-feedback-volume"
                      className="inline-flex items-center gap-1.5 text-[#9B9C9E]"
                    >
                      <Volume2 className="w-3.5 h-3.5 text-[#A6B0F2]" />
                      {t('settings.soundVolume')}
                    </label>
                    <div className="flex items-center gap-2">
                      <EditableNumberValue
                        value={soundVolDraft}
                        min={0}
                        max={100}
                        suffix="%"
                        disabled={!settings.enableSoundFeedback}
                        className="text-[#82DBF7] font-semibold"
                        inputClassName="w-11"
                        onCommit={(nextPct) => {
                          setSoundVolDraft(nextPct);
                          const nextVol = Math.max(0, Math.min(1, nextPct / 100));
                          patch({ soundFeedbackVolume: nextVol });
                          if (settings.enableSoundFeedback) {
                            void api.previewSound(nextVol);
                          }
                        }}
                      />
                      <button
                        type="button"
                        disabled={!settings.enableSoundFeedback}
                        onClick={() => void api.previewSound(soundVolDraft / 100)}
                        className="btn-press px-2 py-0.5 rounded bg-white/[0.07] hover:bg-white/[0.13] border border-white/[0.12] text-[10.5px] font-semibold text-white cursor-pointer"
                      >
                        {t('settings.soundTest')}
                      </button>
                    </div>
                  </div>
                  <input
                    id="sound-feedback-volume"
                    type="range"
                    min={0}
                    max={100}
                    step={5}
                    disabled={!settings.enableSoundFeedback}
                    value={soundVolDraft}
                    onChange={(e) => setSoundVolDraft(Number(e.target.value))}
                    onPointerUp={(e) => {
                      const nextPct = Number(e.currentTarget.value);
                      const nextVol = Math.max(0, Math.min(1, nextPct / 100));
                      patch({ soundFeedbackVolume: nextVol });
                      if (settings.enableSoundFeedback) {
                        void api.previewSound(nextVol);
                      }
                    }}
                    onKeyUp={(e) => {
                      if (e.key.startsWith('Arrow') || e.key === 'Home' || e.key === 'End' || e.key === 'PageUp' || e.key === 'PageDown') {
                        const nextPct = Number(e.currentTarget.value);
                        const nextVol = Math.max(0, Math.min(1, nextPct / 100));
                        patch({ soundFeedbackVolume: nextVol });
                      }
                    }}
                    onBlur={(e) => {
                      const nextVol = Math.max(0, Math.min(1, Number(e.currentTarget.value) / 100));
                      if (Math.abs(nextVol - (settings.soundFeedbackVolume ?? 0.8)) > 0.005) {
                        patch({ soundFeedbackVolume: nextVol });
                      }
                    }}
                    className="w-full accent-[#A6B0F2]"
                  />
                </div>
              </div>
            </div>
          </section>
        </div>
      )}

      {/* SECTION 2: RECORDING & AUDIO (Split into Video / Audio / Hotkeys sub-tabs) */}
      {section === 'recording' && (
        <div key={recordingSubTab} className="tab-fade space-y-5">
          {recordingSubTab === 'video' && (
            <section className="dpm-glass neon-edge-bottom neon-edge-bottom--indigo rounded-md p-5 space-y-4 overflow-visible">
              <h2 className="text-[11px] font-bold text-[#A6B0F2] uppercase tracking-[0.08em]">{t('settings.captureCodec')}</h2>

              <div className="settings-halves gap-3.5 text-xs">
                <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-1.5">
                  <span className="text-[#9B9C9E] block">{t('settings.captureSource')}</span>
                  <SelectDropdown
                    value={settings.captureSource}
                    options={[
                      { value: 'AutoGameMonitorDxgi' as CaptureSourceMode, label: t('settings.source.autoDxgi') },
                      { value: 'SpecificMonitorDxgi' as CaptureSourceMode, label: t('settings.source.specDxgi') },
                      { value: 'GameWindowWgc' as CaptureSourceMode, label: t('settings.source.wgc') },
                    ]}
                    onChange={(val) => patch({ captureSource: val })}
                  />
                </div>

                <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-1.5">
                  <span className="text-[#9B9C9E] block">{t('settings.monitor')}</span>
                  <SelectDropdown
                    value={settings.monitorIndex}
                    options={monitors.map((m) => ({
                      value: m.index,
                      label: `#${m.index + 1} ${m.name}${m.isPrimary ? ` ${t('settings.primaryMonitor')}` : ''}`,
                    }))}
                    onChange={(val) => patch({ monitorIndex: val })}
                  />
                </div>

                <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-1.5">
                  <span className="text-[#9B9C9E] block">{t('settings.resolution')}</span>
                  <SelectDropdown
                    value={settings.resolution}
                    options={[
                      { value: 'P720' as VideoResolutionPreset, label: '720p' },
                      { value: 'P1080' as VideoResolutionPreset, label: '1080p' },
                      { value: 'P1440' as VideoResolutionPreset, label: '1440p' },
                      { value: 'P2160' as VideoResolutionPreset, label: '2160p (4K)' },
                      { value: 'Native' as VideoResolutionPreset, label: t('sidebar.native') },
                    ]}
                    onChange={(val) => patch({ resolution: val })}
                  />
                </div>

                <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-1.5">
                  <span className="text-[#9B9C9E] block">{t('settings.fps')}</span>
                  <SelectDropdown
                    value={settings.fps}
                    mono
                    options={[
                      { value: 30, label: '30 FPS' },
                      { value: 60, label: '60 FPS' },
                      { value: 120, label: '120 FPS' },
                      { value: 144, label: '144 FPS' },
                    ]}
                    onChange={(val) => patch({ fps: val })}
                  />
                </div>

                <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-1.5">
                  <span className="text-[#9B9C9E] block">{t('settings.videoCodec')}</span>
                  <SelectDropdown
                    value={videoCodec}
                    options={[
                      { value: 'H264' as VideoCodec, label: t('settings.codec.h264') },
                      { value: 'H265' as VideoCodec, label: t('settings.codec.h265') },
                    ]}
                    onChange={(val) => patch({ videoCodec: val })}
                  />
                </div>

                <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-1.5">
                  <span className="text-[#9B9C9E] block">{t('settings.encoder')}</span>
                  <div className="flex gap-2">
                    <SelectDropdown
                      className="min-w-0 flex-1"
                      value={settings.encoderPreference}
                      options={[
                        { value: 'Auto' as EncoderPreference, label: t('settings.enc.auto') },
                        { value: 'Nvenc' as EncoderPreference, label: t('settings.enc.nvenc') },
                        { value: 'Amf' as EncoderPreference, label: t('settings.enc.amf') },
                        { value: 'Qsv' as EncoderPreference, label: t('settings.enc.qsv') },
                        { value: 'X264' as EncoderPreference, label: t('settings.enc.x264') },
                      ]}
                      onChange={(val) => patch({ encoderPreference: val })}
                    />
                    <button
                      onClick={handleReprobe}
                      className="btn-press px-2.5 rounded-md bg-white/[0.06] hover:bg-white/[0.11] border border-white/[0.1] text-white cursor-pointer"
                    >
                      <RefreshCw className={`w-3.5 h-3.5 ${probing ? 'animate-spin' : ''}`} />
                    </button>
                  </div>
                  <p className="text-[11px] font-mono-stats text-[#82DBF7] [overflow-wrap:anywhere]">
                    {status.availableEncoders.length > 0 ? status.availableEncoders.join(', ') : '—'}
                  </p>
                </div>

                <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-1.5 col-span-full">
                  <div className="flex justify-between">
                    <span className="text-[#9B9C9E]">{t('settings.bitrate')}</span>
                    <EditableNumberValue
                      value={settings.videoBitrateKbps / 1000}
                      min={4}
                      max={80}
                      decimals={1}
                      suffix=" Mbps"
                      className="text-[#FFD47D]"
                      inputClassName="w-12"
                      onCommit={(mbps) => patch({ videoBitrateKbps: Math.round(mbps * 1000) })}
                    />
                  </div>
                  <input
                    type="range"
                    min={4000}
                    max={80000}
                    step={1000}
                    value={settings.videoBitrateKbps}
                    onChange={(e) => patch({ videoBitrateKbps: Number(e.target.value) })}
                    className="w-full accent-[#A6B0F2]"
                  />
                  <div className="flex items-center justify-between gap-2 text-[11px]">
                    <span className="text-[#9B9C9E]">
                      {t('settings.bitrateRec', {
                        mbps: (recommendedBitrateKbps / 1000).toFixed(0),
                        codec: videoCodec === 'H265' ? 'H.265' : 'H.264',
                        fps: settings.fps,
                      })}
                    </span>
                    {Math.abs(settings.videoBitrateKbps - recommendedBitrateKbps) >= 1000 && (
                      <button
                        type="button"
                        onClick={() => patch({ videoBitrateKbps: recommendedBitrateKbps })}
                        className="btn-press px-2 py-0.5 rounded bg-[#A6B0F2]/16 hover:bg-[#A6B0F2]/26 border border-[#A6B0F2]/40 text-[#A6B0F2] font-semibold shrink-0 cursor-pointer"
                      >
                        {t('settings.applyRec')}
                      </button>
                    )}
                  </div>
                </div>
              </div>

              <div className="pt-3 border-t border-white/[0.07] space-y-3">
                <p className="text-xs font-semibold text-white">{t('settings.replayLen')}</p>
                <div className="settings-halves gap-3.5">
                  <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09]">
                    <div className="flex justify-between text-xs mb-1.5">
                      <span className="text-[#9B9C9E]">{t('settings.replayPre')}</span>
                      <EditableNumberValue
                        value={settings.replayBufferSeconds}
                        min={5}
                        max={300}
                        suffix={` ${t('settings.seconds')}`}
                        className="text-[#4AC97E] font-bold"
                        inputClassName="w-12"
                        onCommit={(val) => patch({ replayBufferSeconds: val })}
                      />
                    </div>
                    <input
                      type="range"
                      min={5}
                      max={300}
                      step={5}
                      value={settings.replayBufferSeconds}
                      onChange={(e) => patch({ replayBufferSeconds: Number(e.target.value) })}
                      className="w-full accent-[#4AC97E]"
                    />
                  </div>

                  <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09]">
                    <div className="flex justify-between text-xs mb-1.5">
                      <span className="text-[#9B9C9E]">{t('settings.replayPost')}</span>
                      <EditableNumberValue
                        value={settings.replayPostSeconds ?? 5}
                        min={0}
                        max={300}
                        suffix={` ${t('settings.seconds')}`}
                        className="text-[#82DBF7] font-bold"
                        inputClassName="w-12"
                        onCommit={(val) => patch({ replayPostSeconds: val })}
                      />
                    </div>
                    <input
                      type="range"
                      min={0}
                      max={300}
                      step={5}
                      value={settings.replayPostSeconds ?? 5}
                      onChange={(e) => patch({ replayPostSeconds: Number(e.target.value) })}
                      className="w-full accent-[#82DBF7]"
                    />
                  </div>
                </div>
              </div>
            </section>
          )}

          {recordingSubTab === 'audio' && (
            <section className="dpm-glass neon-edge-bottom neon-edge-bottom--violet rounded-md p-5 space-y-4 text-xs overflow-visible">
              <h2 className="text-[11px] font-bold text-[#DECCFB] uppercase tracking-[0.08em]">{t('settings.audioTitle')}</h2>

              <div className="settings-halves settings-audio-grid gap-4">
                <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-2.5">
                  <label className="flex items-center justify-between cursor-pointer">
                    <span className="font-semibold text-white">{t('settings.sysAudio')}</span>
                    <input
                      type="checkbox"
                      checked={settings.audio.captureSystemAudio}
                      onChange={(e) => {
                        const checked = e.target.checked;
                        patchAudio((audio) => ({ ...audio, captureSystemAudio: checked }));
                      }}
                      className="accent-[#A6B0F2]"
                    />
                  </label>

                  {(() => {
                    const sysEnabled = settings.audio.captureSystemAudio;
                    const gameOnlyOn = Boolean(settings.audio.captureGameAudioOnly);
                    const gameDiscordOn = Boolean(settings.audio.captureGameAndDiscordAudio);
                    return (
                      <>
                        <button
                          type="button"
                          role="switch"
                          aria-checked={gameOnlyOn}
                          disabled={!sysEnabled}
                          onClick={() => {
                            const nextChecked = !gameOnlyOn;
                            patchAudio((audio) => ({
                              ...audio,
                              captureGameAudioOnly: nextChecked,
                              captureGameAndDiscordAudio: nextChecked ? false : audio.captureGameAndDiscordAudio,
                            }));
                          }}
                          className={`group w-full flex items-center justify-between gap-3 px-3 py-2.5 rounded-lg border text-left transition-colors duration-150 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[#82DBF7]/60 ${
                            !sysEnabled
                              ? 'mode-card-unsupported border-white/[0.07] opacity-50 cursor-not-allowed'
                              : gameOnlyOn
                              ? 'btn-press bg-[#0F1B2B]/90 border-[#82DBF7]/70 shadow-[0_0_18px_rgba(130,219,247,0.24),inset_0_1px_0_rgba(130,219,247,0.26)] cursor-pointer'
                              : 'btn-press bg-[#080B14]/85 border-white/[0.08] hover:border-white/[0.18] hover:bg-[#0D1220]/90 cursor-pointer'
                          }`}
                        >
                          <div className="pr-2 min-w-0">
                            <span
                              className={`block text-xs ${
                                gameOnlyOn && sysEnabled
                                  ? 'text-white font-semibold'
                                  : 'text-[#8E929E] group-hover:text-[#D4D6DC] font-medium'
                              }`}
                            >
                              {t('settings.gameAudioOnly')}
                            </span>
                            <p
                              className={`text-[10.5px] mt-0.5 text-pretty ${
                                gameOnlyOn && sysEnabled ? 'text-[#B7D7E6]' : 'text-[#565A66]'
                              }`}
                            >
                              {t('settings.gameAudioOnlyDesc')}
                            </p>
                          </div>
                          <span
                            className={`size-2.5 rounded-full shrink-0 transition-opacity duration-150 ${
                              gameOnlyOn && sysEnabled
                                ? 'bg-[#82DBF7] shadow-[0_0_10px_rgba(130,219,247,0.95)] ring-4 ring-[#82DBF7]/20'
                                : 'bg-white/[0.1] border border-white/[0.12]'
                            }`}
                          />
                        </button>

                        <button
                          type="button"
                          role="switch"
                          aria-checked={gameDiscordOn}
                          disabled={!sysEnabled}
                          onClick={() => {
                            const nextChecked = !gameDiscordOn;
                            patchAudio((audio) => ({
                              ...audio,
                              captureGameAndDiscordAudio: nextChecked,
                              captureGameAudioOnly: nextChecked ? false : audio.captureGameAudioOnly,
                            }));
                          }}
                          className={`group w-full flex items-center justify-between gap-3 px-3 py-2.5 rounded-lg border text-left transition-colors duration-150 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[#82DBF7]/60 ${
                            !sysEnabled
                              ? 'mode-card-unsupported border-white/[0.07] opacity-50 cursor-not-allowed'
                              : gameDiscordOn
                              ? 'btn-press bg-[#14172E]/90 border-[#A6B0F2]/70 shadow-[0_0_18px_rgba(166,176,242,0.26),inset_0_1px_0_rgba(166,176,242,0.26)] cursor-pointer'
                              : 'btn-press bg-[#080B14]/85 border-white/[0.08] hover:border-white/[0.18] hover:bg-[#0D1220]/90 cursor-pointer'
                          }`}
                        >
                          <div className="pr-2 min-w-0">
                            <span
                              className={`block text-xs ${
                                gameDiscordOn && sysEnabled
                                  ? 'text-white font-semibold'
                                  : 'text-[#8E929E] group-hover:text-[#D4D6DC] font-medium'
                              }`}
                            >
                              {t('settings.gameDiscordAudio')}
                            </span>
                            <p
                              className={`text-[10.5px] mt-0.5 text-pretty ${
                                gameDiscordOn && sysEnabled ? 'text-[#C8CEF2]' : 'text-[#565A66]'
                              }`}
                            >
                              {t('settings.gameDiscordAudioDesc')}
                            </p>
                          </div>
                          <span
                            className={`size-2.5 rounded-full shrink-0 transition-opacity duration-150 ${
                              gameDiscordOn && sysEnabled
                                ? 'bg-[#A6B0F2] shadow-[0_0_10px_rgba(166,176,242,0.95)] ring-4 ring-[#A6B0F2]/20'
                                : 'bg-white/[0.1] border border-white/[0.12]'
                            }`}
                          />
                        </button>
                      </>
                    );
                  })()}

                  <SelectDropdown
                    value={settings.audio.systemDeviceId}
                    disabled={
                      !settings.audio.captureSystemAudio ||
                      settings.audio.captureGameAudioOnly ||
                      Boolean(settings.audio.captureGameAndDiscordAudio)
                    }
                    options={[
                      { value: '', label: t('settings.defaultPlayback') },
                      ...playbackDevices.map((d) => ({ value: d.id, label: d.name })),
                    ]}
                    onChange={(val) => patchAudio((audio) => ({ ...audio, systemDeviceId: val }))}
                  />

                  <div className="flex items-center gap-2">
                    <span className="text-[#9B9C9E]">{t('settings.gain')}</span>
                    <input
                      type="range"
                      min={0}
                      max={1.5}
                      step={0.05}
                      value={settings.audio.systemVolume}
                      onChange={(e) => {
                        const val = Number(e.target.value);
                        patchAudio((audio) => ({ ...audio, systemVolume: val }));
                      }}
                      className="min-w-0 flex-1 accent-[#A6B0F2]"
                    />
                    <EditableNumberValue
                      value={Math.round(settings.audio.systemVolume * 100)}
                      min={0}
                      max={150}
                      suffix="%"
                      className="w-11 text-right text-[#82DBF7]"
                      inputClassName="w-11"
                      onCommit={(pct) => patchAudio((audio) => ({ ...audio, systemVolume: pct / 100 }))}
                    />
                  </div>
                </div>

                <div className="min-w-0 flex flex-col gap-4">
                  <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-2.5">
                    <label className="flex items-center justify-between cursor-pointer">
                      <span className="font-semibold text-white">{t('settings.micInput')}</span>
                      <input
                        type="checkbox"
                        checked={settings.audio.captureMicrophone}
                        onChange={(e) => {
                          const checked = e.target.checked;
                          patchAudio((audio) => ({ ...audio, captureMicrophone: checked }));
                        }}
                        className="accent-[#A6B0F2]"
                      />
                    </label>

                    <SelectDropdown
                      value={settings.audio.microphoneDeviceId}
                      disabled={!settings.audio.captureMicrophone}
                      options={[
                        { value: '', label: t('settings.defaultMic') },
                        ...recordingDevices.map((d) => ({ value: d.id, label: d.name })),
                      ]}
                      onChange={(val) => patchAudio((audio) => ({ ...audio, microphoneDeviceId: val }))}
                    />

                    <div className="flex items-center gap-2">
                      <span className="text-[#9B9C9E]">{t('settings.gain')}</span>
                      <input
                        type="range"
                        min={0}
                        max={1.5}
                        step={0.05}
                        value={settings.audio.microphoneVolume}
                        onChange={(e) => {
                          const val = Number(e.target.value);
                          patchAudio((audio) => ({ ...audio, microphoneVolume: val }));
                        }}
                        className="min-w-0 flex-1 accent-[#A6B0F2]"
                      />
                      <EditableNumberValue
                        value={Math.round(settings.audio.microphoneVolume * 100)}
                        min={0}
                        max={150}
                        suffix="%"
                        className="w-11 text-right text-[#82DBF7]"
                        inputClassName="w-11"
                        onCommit={(pct) => patchAudio((audio) => ({ ...audio, microphoneVolume: pct / 100 }))}
                      />
                    </div>
                  </div>

                  <div data-testid="settings-audio-track" className="card-hover-lift flex flex-1 flex-col gap-1.5 p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09]">
                    <span className="text-[#9B9C9E] shrink-0">{t('settings.trackMode')}</span>
                    <SelectDropdown
                      className="w-full"
                      value={settings.audio.trackMode}
                      options={[
                        { value: 'SingleMixed' as AudioTrackMode, label: t('settings.track.single') },
                        { value: 'DualTrack' as AudioTrackMode, label: t('settings.track.dual') },
                      ]}
                      onChange={(val) => patchAudio((audio) => ({ ...audio, trackMode: val }))}
                    />
                  </div>
                </div>
              </div>
            </section>
          )}

          {recordingSubTab === 'hotkeys' && (
            <section className="dpm-glass neon-edge-bottom neon-edge-bottom--gold rounded-md p-5 space-y-3 text-xs">
              <h2 className="text-[11px] font-bold text-[#FFD47D] uppercase tracking-[0.08em]">{t('settings.hotkeys')}</h2>
              <div className="grid gap-3">
                {(
                  [
                    ['saveReplay', t('settings.hotkeySave'), t('settings.hotkeySaveHint')],
                    ['toggleRecording', t('settings.hotkeyToggle'), t('settings.hotkeyToggleHint')],
                  ] as const
                ).map(([field, label, hint]) => {
                  const listening = recordingHotkeyField === field;
                  return (
                    <div
                      key={field}
                      className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] settings-binding-row gap-3"
                    >
                      <div className="min-w-0 space-y-1">
                        <p className="text-white font-semibold">{label}</p>
                        <p className="text-[11px] text-[#686B6E] leading-relaxed">{hint}</p>
                      </div>
                      <button
                        aria-label={label}
                        data-hotkey-capture="true"
                        onClick={() => setRecordingHotkeyField(field)}
                        onKeyDown={(e) => listening && handleHotkeyKeyDown(field, e)}
                        onBlur={() => setRecordingHotkeyField(null)}
                        className={`btn-press w-full py-1.5 px-3 rounded font-mono-stats text-center border cursor-pointer ${
                          listening
                            ? 'bg-[#FFD47D] border-[#FFD47D] text-[#060708] font-bold'
                            : 'bg-[#101420] border-white/[0.1] text-white hover:border-[#A6B0F2]/50'
                        }`}
                      >
                        {listening ? t('settings.hotkeyPrompt') : settings.hotkeys[field]}
                      </button>
                    </div>
                  );
                })}
              </div>
            </section>
          )}
        </div>
      )}

      {/* SECTION 3: STORAGE */}
      {section === 'storage' && (
        <div className="space-y-5">
          <section className="dpm-glass neon-edge-bottom neon-edge-bottom--cyan rounded-md p-5 space-y-5 text-xs">
            <h2 className="text-[11px] font-bold text-[#82DBF7] uppercase tracking-[0.08em]">{t('settings.storageTitle')}</h2>

            <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-1.5">
              <span className="text-[#9B9C9E]">{t('settings.outputFolder')}</span>
              <div className="flex flex-wrap gap-2">
                <input
                  readOnly
                  value={settings.outputDirectory}
                  className="flex-1 min-w-[200px] px-3 py-2 rounded-md bg-[#0A0D16]/90 border border-white/[0.1] font-mono-stats text-[#E8E8E8]"
                />
                <button
                  type="button"
                  disabled={migratingFolder}
                  onClick={handlePickOutputFolder}
                  className="btn-press flex items-center gap-1.5 px-3 py-2 rounded-md bg-white/[0.06] hover:bg-white/[0.11] border border-white/[0.1] text-white font-semibold cursor-pointer disabled:opacity-45"
                >
                  <FolderOpen className="w-3.5 h-3.5" />
                  {t('settings.browse')}
                </button>
                <button
                  type="button"
                  disabled={migratingFolder}
                  onClick={() => void handleStartMoveOutputFolder()}
                  className="btn-press flex items-center gap-1.5 px-3 py-2 rounded-md bg-[#82DBF7]/15 hover:bg-[#82DBF7]/25 border border-[#82DBF7]/35 text-[#82DBF7] font-semibold cursor-pointer disabled:opacity-45"
                >
                  <FolderInput className="w-3.5 h-3.5" />
                  {t('settings.moveFolder')}
                </button>
              </div>

              {pendingMoveTarget && !migratingFolder && (
                <div className="mt-2.5 rounded-md border border-[#82DBF7]/35 bg-[#82DBF7]/[0.06] p-3 space-y-2.5">
                  <div className="space-y-1">
                    <p className="font-semibold text-[#82DBF7]">{t('settings.moveConfirmTitle')}</p>
                    <p className="text-[11px] text-[#CDCECF] leading-relaxed">{t('settings.moveConfirmDesc')}</p>
                    <div className="rounded bg-[#0A0D16]/80 border border-white/[0.08] px-2.5 py-1.5 font-mono-stats text-[11px] text-[#E8E8E8] space-y-0.5 break-all">
                      <div className="text-[#9B9C9E]">{settings.outputDirectory}</div>
                      <div className="text-[#82DBF7]">→ {pendingMoveTarget}</div>
                    </div>
                  </div>
                  <label className="flex items-center gap-2 text-[11px] text-[#E8E8E8] cursor-pointer select-none">
                    <input
                      type="checkbox"
                      checked={deleteOldFolderOnMove}
                      onChange={(e) => {
                        const checked = e.currentTarget.checked;
                        setDeleteOldFolderOnMove(checked);
                      }}
                      className="accent-[#82DBF7]"
                    />
                    <span>{t('settings.moveDeleteOld')}</span>
                  </label>
                  <div className="flex items-center justify-end gap-2">
                    <button
                      type="button"
                      onClick={() => setPendingMoveTarget(null)}
                      className="px-2.5 py-1 rounded border border-white/15 text-[11px] text-[#CDCECF] hover:bg-white/10 cursor-pointer"
                    >
                      {t('tftAugment.cancel')}
                    </button>
                    <button
                      type="button"
                      onClick={() => void handleConfirmMoveOutputFolder()}
                      className="px-3 py-1 rounded border border-[#82DBF7]/45 bg-[#82DBF7]/20 text-[11px] font-semibold text-white hover:bg-[#82DBF7]/30 cursor-pointer"
                    >
                      {t('settings.moveConfirmAction')}
                    </button>
                  </div>
                </div>
              )}

              {migratingFolder && migrationProgress && (
                <div className="mt-2.5 rounded-md border border-[#82DBF7]/30 bg-[#82DBF7]/[0.06] p-3 space-y-1.5">
                  <div className="flex items-center justify-between gap-2 text-[11px]">
                    <span className="truncate text-[#E8E8E8] font-medium">
                      {t('settings.movingProgress', {
                        done: migrationProgress.completedFiles,
                        total: migrationProgress.totalFiles,
                      })}
                      {migrationProgress.currentFile ? ` · ${migrationProgress.currentFile}` : ''}
                    </span>
                    <span className="shrink-0 font-mono-stats font-semibold text-[#82DBF7]">
                      {Math.round(migrationProgress.percent)}%
                    </span>
                  </div>
                  <div className="h-1.5 w-full overflow-hidden rounded-full bg-white/10">
                    <div
                      className="h-full rounded-full bg-gradient-to-r from-[#82DBF7] to-[#A6B0F2] transition-all duration-200"
                      style={{ width: `${Math.max(4, Math.min(100, migrationProgress.percent))}%` }}
                    />
                  </div>
                </div>
              )}

              {migrationResult && !migratingFolder && (
                <div
                  className={`mt-2.5 rounded-md border px-3 py-2 text-[11px] ${
                    migrationResult.success
                      ? 'border-emerald-400/35 bg-emerald-400/[0.08] text-emerald-200'
                      : 'border-rose-400/35 bg-rose-400/[0.08] text-rose-200'
                  }`}
                >
                  {migrationResult.success ? (
                    migrationResult.oldFolderDeleted
                      ? t('settings.moveSuccessDeleted', {
                          moved: migrationResult.movedFiles,
                          clips: migrationResult.updatedClipRecords,
                        })
                      : migrationResult.oldFolderPreservedReason === 'NotEmpty'
                        ? t('settings.moveSuccessKeptNotEmpty', {
                            moved: migrationResult.movedFiles,
                            clips: migrationResult.updatedClipRecords,
                          })
                        : migrationResult.oldFolderPreservedReason === 'ProtectedFolder'
                          ? t('settings.moveSuccessKeptProtected', {
                              moved: migrationResult.movedFiles,
                              clips: migrationResult.updatedClipRecords,
                            })
                          : t('settings.moveSuccessKept', {
                              moved: migrationResult.movedFiles,
                              clips: migrationResult.updatedClipRecords,
                            })
                  ) : (
                    migrationResult.errorMessage === 'RecordingActive'
                      ? t('settings.moveErrorRecording')
                      : migrationResult.errorMessage === 'SameDirectory'
                        ? t('settings.moveErrorSameDir')
                        : migrationResult.errorMessage === 'TargetInsideSource'
                          ? t('settings.moveErrorSubdir')
                          : migrationResult.errorMessage === 'TargetNotWritable'
                            ? t('settings.moveErrorNotWritable')
                            : t('settings.moveErrorGeneric')
                  )}
                </div>
              )}
            </div>

            <div className="settings-halves settings-storage-quota-grid gap-4 items-stretch">
              <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-2">
                <div className="flex justify-between items-center">
                  <span className="text-[#9B9C9E]">{t('settings.currentUsed')}</span>
                  <span className="font-mono-stats text-white font-semibold">
                    {formatBytes(usedStorageBytes)} / {settings.maxStorageGb} GB
                  </span>
                </div>
                <div className="h-2 rounded-full bg-white/[0.07] overflow-hidden">
                  <div
                    className={`h-full rounded-full transition-[width] duration-200 ${
                      usedPct > 90 ? 'bg-[#F03A38]' : usedPct > 70 ? 'bg-[#FFD47D]' : 'bg-[#82DBF7]'
                    }`}
                    style={{ width: `${usedPct}%` }}
                  />
                </div>
              </div>
              <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] flex flex-wrap items-center justify-between gap-2">
                <label htmlFor="storage-quota-gb" className="text-[#9B9C9E]">{t('settings.maxStorage')}</label>
                <StorageIntegerField id="storage-quota-gb" value={settings.maxStorageGb} min={5} max={500} unit="GB"
                  onCommit={(maxStorageGb) => patch({ maxStorageGb })} />
              </div>
            </div>

            <label className="card-hover-lift flex items-center justify-between p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer">
              <div>
                <p className="font-semibold text-white">{t('settings.autoClean')}</p>
                <p className="text-[11px] text-[#686B6E] mt-0.5">{t('settings.autoCleanDesc')}</p>
              </div>
              <input
                type="checkbox"
                checked={settings.autoCleanStorage}
                onChange={(e) => patch({ autoCleanStorage: e.target.checked })}
                className="w-4 h-4 accent-[#A6B0F2]"
              />
            </label>

            <div className="card-hover-lift p-3.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] flex flex-wrap items-center justify-between gap-4">
              <div>
                <label htmlFor="storage-retention-days" className="font-semibold text-white">{t('settings.trashRetention')}</label>
                <p className="text-[11px] text-[#686B6E] mt-0.5">{t('settings.trashRetentionDesc')}</p>
              </div>
              <StorageIntegerField id="storage-retention-days" value={settings.trashRetentionDays ?? 7} min={0} max={30}
                unit={t('settings.daysUnit')} onCommit={(trashRetentionDays) => patch({ trashRetentionDays })} />
            </div>
          </section>
        </div>
      )}

      {/* SECTION 4: SYSTEM, FFMPEG, UPDATES & CHANGELOG */}
      {section === 'tft' && (
        <TftPluginManager pluginStatus={tftPluginStatus} onRefreshPluginStatus={onRefreshTftPluginStatus} tftUpdates={tftUpdates}>
          <TftAugmentSettings
            enabled={settings.tftAugmentReviewEnabled === true}
            compSource={settings.tftCompSource === 'both' || settings.tftCompSource === 'tftacademy' ? settings.tftCompSource : 'chokomkp'}
            onCompSource={(tftCompSource) => onSaveSettings((prev) => ({ ...prev, tftCompSource }))}
            titleLanguage={settings.tftCompTitleLanguage === 'zh' || settings.tftCompTitleLanguage === 'en' ? settings.tftCompTitleLanguage : 'auto'}
            onTitleLanguage={(tftCompTitleLanguage) => onSaveSettings((prev) => ({ ...prev, tftCompTitleLanguage }))}
            rerollHotkey={settings.tftRerollHotkey ?? 'D'}
            buyXpHotkey={settings.tftBuyXpHotkey ?? 'F'}
            onEnable={(tftAugmentReviewEnabled) => onSaveSettings((prev) => ({ ...prev, tftAugmentReviewEnabled }))}
            onUpdateHotkeys={(tftRerollHotkey, tftBuyXpHotkey) =>
              onSaveSettings((prev) => ({ ...prev, tftRerollHotkey, tftBuyXpHotkey }))}
          />
          <TftDesktopCompanionSettings
            shortcut={settings.tftDesktopPlannerShortcut ?? 'F10'}
            onShortcut={(tftDesktopPlannerShortcut) => onSaveSettings((prev) => ({ ...prev, tftDesktopPlannerShortcut }))}
            position={settings.tftPlannerPosition ?? 'underOsd'}
            onPosition={(tftPlannerPosition) => onSaveSettings((prev) => ({ ...prev, tftPlannerPosition }))}
          />
          <label className="dpm-glass flex items-center justify-between gap-4 rounded-md p-5 text-xs cursor-pointer">
            <span>
              <strong className="text-[#91D8FF]">{t('tft.lens')}</strong>
              <span className="block mt-1 text-[#9B9C9E]">{t('tft.lensHint')}</span>
            </span>
            <input type="checkbox" className="accent-[#91D8FF]" checked={settings.tftOpponentLensEnabled === true}
              onChange={(event) => {
                const tftOpponentLensEnabled = event.currentTarget.checked;
                void onSaveSettings(prev => ({ ...prev, tftOpponentLensEnabled }));
              }} />
          </label>
          {settings.tftOpponentLensEnabled && (
            <label className="flex cursor-pointer items-center justify-between gap-4 px-5 py-2 text-xs">
              <span>{t('tft.lensPinned')}</span>
              <input type="checkbox" className="accent-[#91D8FF]" checked={settings.tftOpponentLensPinned === true}
                onChange={(event) => {
                  const tftOpponentLensPinned = event.currentTarget.checked;
                  void onSaveSettings(prev => ({ ...prev, tftOpponentLensPinned }));
                }} />
            </label>
          )}
          <TftAssistanceCredits />
        </TftPluginManager>
      )}

      {section === 'system' && (
        <div className="space-y-5">
          {/* Auto-Updater Card */}
          <section className="dpm-glass neon-edge-bottom neon-edge-bottom--win rounded-md p-5 space-y-4 text-xs">
            <div className="flex flex-wrap items-center justify-between gap-3">
              <div>
                <h2 className="text-[11px] font-bold text-[#4AC97E] uppercase tracking-[0.08em]">{t('settings.updateTitle')}</h2>
                <p className="text-[#9B9C9E] mt-1">
                  {t('settings.currentVer')}
                  <span className="font-mono-stats text-white font-bold">v{appVersion}</span>
                  <span className="ml-2 px-1.5 py-0.5 rounded bg-[#4AC97E]/12 border border-[#4AC97E]/30 text-[#4AC97E] text-[10px]">
                    {t('settings.deltaBadge')}
                  </span>
                </p>
              </div>

              <div className="flex items-center gap-2">
                <button
                  onClick={() => void onCheckUpdates()}
                  disabled={checkingUpdates || Boolean(updateDownloading)}
                  className="btn-press flex items-center gap-1.5 px-3 py-1.5 rounded-md bg-white/[0.06] hover:bg-white/[0.11] border border-white/[0.1] text-white font-semibold disabled:opacity-45 cursor-pointer"
                >
                  <RefreshCw className={`w-3.5 h-3.5 ${checkingUpdates ? 'animate-spin' : ''}`} />
                  {checkingUpdates ? t('settings.checking') : t('settings.checkUpdate')}
                </button>

                {updateInfo?.hasUpdate && updateInfo.downloadUrl && !pendingUpdateVersion && (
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
                        {t('settings.oneClickUpdate', { v: updateInfo.latestVersion })}
                      </>
                    )}
                  </button>
                )}
              </div>
            </div>

            {pendingUpdateVersion && (
              <div className="p-3.5 rounded-md bg-[#4AC97E]/12 border border-[#4AC97E]/45 flex flex-wrap items-center justify-between gap-3">
                <div>
                  <p className="font-bold text-white">{t('settings.pendingRestartTitle', { v: pendingUpdateVersion })}</p>
                  <p className="text-[11px] text-[#CDCECF] mt-0.5">{t('settings.pendingRestartDesc')}</p>
                </div>
                <button
                  onClick={() => void onApplyPendingRestart()}
                  className="btn-press dpm-gold-cta px-3 py-1.5 rounded-md font-bold cursor-pointer"
                >
                  {t('settings.applyRestartNow')}
                </button>
              </div>
            )}

            <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
              <div className="card-hover-lift p-3 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] space-y-1.5">
                <span className="text-[#9B9C9E]">{t('settings.updateSource')}</span>
                <div className="flex items-center gap-2 px-3 py-2 rounded-md bg-[#0A0D16]/60 border border-white/[0.08] font-mono-stats text-[#9B9C9E] select-none cursor-not-allowed">
                  <Lock className="w-3.5 h-3.5 text-[#686B6E] shrink-0" />
                  <span className="truncate">{settings.gitHubRepo || 'XiaoMo-1119/Owl.Rec'}</span>
                </div>
              </div>

              <label className="card-hover-lift flex items-center justify-between p-3 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] cursor-pointer self-end">
                <span>{t('settings.autoCheck')}</span>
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
                      ? updateInfo.error
                      : updateInfo.hasUpdate
                      ? `${t('settings.foundUpdateText', { v: updateInfo.latestVersion })} (${
                          updateInfo.isPatchAsset && (updateInfo.deltaChangedFileCount ?? 0) > 0
                            ? t('settings.deltaUpdateLabel', { n: updateInfo.deltaChangedFileCount ?? 0 })
                            : updateInfo.assetName ?? 'GitHub Release'
                        }${updateInfo.assetSizeBytes > 0 ? ` · ${formatBytes(updateInfo.assetSizeBytes)}` : ''})`
                      : t('settings.latestText', { v: updateInfo.currentVersion })}
                  </span>
                  <button
                    onClick={() => void api.openReleasePage(updateInfo.releaseUrl)}
                    className="btn-press inline-flex items-center gap-1 text-[#82DBF7] hover:underline cursor-pointer"
                  >
                    {t('settings.releasePage')}
                    <ExternalLink className="w-3 h-3" />
                  </button>
                </div>
              </div>
            )}
          </section>

          {/* Collapsible Release Changelog Card (Clean formatted Markdown, compact by default) */}
          <section className="dpm-glass card-hover-lift neon-edge-bottom neon-edge-bottom--violet rounded-md p-5 space-y-3 text-xs">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <button
                type="button"
                onClick={() => setChangelogExpanded((e) => !e)}
                className="flex items-center gap-2 text-left cursor-pointer group"
              >
                <History className="w-3.5 h-3.5 text-[#DECCFB]" />
                <span className="text-[11px] font-bold text-[#DECCFB] uppercase tracking-[0.08em] group-hover:text-white transition-colors">
                  {t('settings.changelogTitle')}
                </span>
                {latestChangelog && (
                  <span className="px-1.5 py-0.5 rounded bg-[#A6B0F2]/16 border border-[#A6B0F2]/35 font-mono-stats text-[10px] text-[#A6B0F2]">
                    v{latestChangelog.version}
                  </span>
                )}
                <span className="inline-flex items-center gap-1 px-2 py-0.5 rounded bg-white/[0.06] text-[11px] text-[#CDCECF] group-hover:text-white">
                  {changelogExpanded ? t('settings.changelogCollapse') : t('settings.changelogExpand')}
                  <ChevronDown
                    className={`w-3.5 h-3.5 transition-transform duration-150 ${changelogExpanded ? 'rotate-180' : ''}`}
                  />
                </span>
              </button>

              <div className="flex items-center gap-2">
                <button
                  onClick={() => void api.openReleasePage(fullReleasesUrl)}
                  className="btn-press inline-flex items-center gap-1.5 px-2.5 py-1 rounded bg-[#A6B0F2]/14 hover:bg-[#A6B0F2]/24 border border-[#A6B0F2]/35 text-[#A6B0F2] text-[11px] font-semibold cursor-pointer"
                >
                  {t('settings.changelogViewFull')}
                  <ExternalLink className="w-3 h-3" />
                </button>
                <button
                  onClick={() => void onRefreshChangelog()}
                  disabled={loadingChangelog}
                  className="btn-press inline-flex items-center gap-1.5 px-2.5 py-1 rounded bg-white/[0.05] hover:bg-white/[0.1] border border-white/[0.09] text-[#CDCECF] text-[11px] cursor-pointer"
                >
                  <RefreshCw className={`w-3 h-3 ${loadingChangelog ? 'animate-spin' : ''}`} />
                  {t('settings.changelogRefresh')}
                </button>
              </div>
            </div>

            {changelogExpanded && (
              <>
                {loadingChangelog && !latestChangelog ? (
                  <div className="py-6 flex items-center justify-center gap-2 text-[#9B9C9E]">
                    <Loader2 className="w-4 h-4 animate-spin" />
                  </div>
                ) : !latestChangelog ? (
                  <p className="text-[#686B6E] py-3">{t('settings.changelogEmpty')}</p>
                ) : (
                  <div className="space-y-3 pt-1">
                    <div className="p-4 rounded-md dpm-glass space-y-2 max-h-96 overflow-y-auto pr-2">
                      <div className="flex items-center justify-between gap-2 pb-2 border-b border-white/[0.08]">
                        <div className="flex items-center gap-2">
                          <span className="px-2 py-0.5 rounded bg-[#A6B0F2]/18 border border-[#A6B0F2]/40 text-[#A6B0F2] font-mono-stats font-bold text-[11px]">
                            v{latestChangelog.version}
                          </span>
                          <span className="font-bold text-white">{latestChangelog.name}</span>
                        </div>
                        <button
                          onClick={() => void api.openReleasePage(latestChangelog.htmlUrl)}
                          className="btn-press inline-flex items-center gap-1 text-[11px] text-[#82DBF7] hover:underline font-mono-stats cursor-pointer"
                        >
                          {new Date(latestChangelog.publishedAtUtc).toLocaleDateString()}
                          <ExternalLink className="w-3 h-3" />
                        </button>
                      </div>
                      {latestChangelog.body && <MarkdownRenderer content={latestChangelog.body} />}
                    </div>
                  </div>
                )}
              </>
            )}
          </section>

          {/* FFmpeg Card */}
          <section className="dpm-glass card-hover-lift neon-edge-bottom neon-edge-bottom--indigo rounded-md p-5 space-y-3 text-xs">
            <h2 className="text-[11px] font-bold text-[#A6B0F2] uppercase tracking-[0.08em]">{t('settings.ffmpegCore')}</h2>
            <div className="flex flex-wrap items-center justify-between gap-2">
              <span className="text-[#9B9C9E]">
                FFmpeg：
                {status.ffmpegReady ? (
                  <span className="text-[#4AC97E] ml-1 font-mono-stats">{status.ffmpegPath}</span>
                ) : (
                  <span className="text-[#F03A38] ml-1">{t('settings.ffmpegNotFound')}</span>
                )}
              </span>

              <div className="flex items-center gap-2">
                <button
                  onClick={handlePickFfmpeg}
                  className="btn-press px-2.5 py-1.5 rounded-md bg-white/[0.05] hover:bg-white/[0.1] border border-white/[0.1] text-[#E8E8E8] cursor-pointer"
                >
                  {t('settings.pickPath')}
                </button>
                <button
                  onClick={() => void onCheckFfmpeg()}
                  disabled={Boolean(ffmpegDownloading)}
                  className="btn-press dpm-cyan-cta flex items-center gap-1.5 px-3 py-1.5 rounded-md text-xs font-bold disabled:opacity-45 cursor-pointer"
                >
                  {ffmpegDownloading ? (
                    <>
                      <Loader2 className="w-3.5 h-3.5 animate-spin" />
                      {ffmpegDownloading.percent === 0 ? t('settings.ffmpegChecking') : t('settings.ffmpegCheckingProgress', { n: Math.round(ffmpegDownloading.percent) })}
                    </>
                  ) : (
                    <>
                      <RefreshCw className="w-3.5 h-3.5" />
                      {t('settings.checkFfmpeg')}
                    </>
                  )}
                </button>
              </div>
            </div>
          </section>
        </div>
      )}

      {/* SECTION 5: ABOUT */}
      {section === 'about' && (
        <div className="space-y-5">
          <section className="dpm-glass neon-edge-bottom neon-edge-bottom--indigo rounded-xl p-6 space-y-5">
            <div className="flex flex-wrap items-center gap-4">
              <div className="w-16 h-16 rounded-2xl bg-[#0D111E] border border-white/[0.14] flex items-center justify-center shadow-[0_8px_28px_rgba(129,140,248,0.3)] shrink-0">
                <img
                  src="./owlrec-logo.png"
                  alt="Owl.Rec"
                  draggable={false}
                  onDragStart={(e) => e.preventDefault()}
                  className="w-11 h-11 object-contain pointer-events-none select-none [-webkit-user-drag:none]"
                />
              </div>

              <div className="space-y-1.5 min-w-0 flex-1">
                <div className="flex flex-wrap items-center gap-2.5">
                  <h2 className="text-xl font-extrabold tracking-[0.03em] text-white">Owl.Rec</h2>
                  <span className="px-2 py-0.5 rounded bg-[#82DBF7]/15 border border-[#82DBF7]/35 font-mono-stats text-xs font-bold text-[#82DBF7]">
                    v{appVersion}
                  </span>
                </div>
                <div className="flex flex-wrap items-center gap-2 text-[11px]">
                  <span className="px-2 py-0.5 rounded bg-[#4AC97E]/12 border border-[#4AC97E]/30 text-[#4AC97E] font-semibold">
                    {t('about.badgeAntiCheat')}
                  </span>
                  <span className="px-2 py-0.5 rounded bg-[#A6B0F2]/12 border border-[#A6B0F2]/30 text-[#DECCFB] font-semibold">
                    {t('about.badgeLocal')}
                  </span>
                </div>
              </div>
            </div>

            <p className="card-hover-lift text-xs text-[#CDCECF] leading-relaxed bg-[#0A0D16]/75 border border-white/[0.08] rounded-lg p-4">
              {t('about.intro')}
            </p>

            <div className="flex flex-wrap items-center gap-3 pt-1">
              <button
                type="button"
                onClick={() => void api.openReleasePage('https://github.com/XiaoMo-1119/Owl.Rec')}
                className="btn-press inline-flex items-center gap-2 px-4 py-2 rounded-md bg-white/[0.08] hover:bg-white/[0.14] border border-white/[0.15] text-xs font-bold text-white cursor-pointer"
              >
                <Github className="w-4 h-4 text-[#A6B0F2]" />
                {t('about.githubBtn')}
                <ExternalLink className="w-3.5 h-3.5 text-[#82DBF7]" />
              </button>

              <button
                type="button"
                onClick={() => void api.openReleasePage('https://ko-fi.com/xiaomo1119')}
                className="btn-press inline-flex items-center gap-2 px-4 py-2 rounded-md bg-[#FF5E5B]/16 hover:bg-[#FF5E5B]/26 border border-[#FF5E5B]/45 text-xs font-bold text-[#FFD5D4] cursor-pointer"
              >
                <Coffee className="w-4 h-4 text-[#FF8A88]" />
                {t('about.kofiBtn')}
                <ExternalLink className="w-3.5 h-3.5 text-[#FFD47D]" />
              </button>

              <button
                type="button"
                onClick={onOpenDisclaimer}
                className="btn-press inline-flex items-center gap-2 px-4 py-2 rounded-md bg-[#A6B0F2]/16 hover:bg-[#A6B0F2]/26 border border-[#A6B0F2]/40 text-xs font-bold text-[#DECCFB] cursor-pointer"
              >
                <ShieldCheck className="w-4 h-4 text-[#A6B0F2]" />
                {t('about.disclaimerBtn')}
              </button>
            </div>

            <div className="pt-3 border-t border-white/[0.08] flex items-center justify-between text-xs">
              <span className="font-mono-stats font-semibold text-[#A6B0F2]">
                Made by XiaoMo-1119
              </span>
              <span className="text-[11px] text-[#686B6E] font-mono-stats">
                Owl.Rec v{appVersion}
              </span>
            </div>
          </section>
        </div>
      )}

      {/* Footer: Restore Default Settings (Scoped per-tab, Full-reset Warning Modal on System) */}
      {section !== 'about' && section !== 'tft' && (
        <div className="dpm-glass card-hover-lift rounded-md px-5 py-3.5 flex flex-wrap items-center justify-between gap-3 text-xs">
          <span className="text-[#9B9C9E]">
            {section === 'system'
              ? t('settings.resetDesc')
              : t('settings.resetSectionDesc')}
          </span>

          {section === 'system' ? (
            <button
              type="button"
              onClick={() => setFullResetWarningOpen(true)}
              className="btn-press flex items-center gap-1.5 px-3 py-1.5 rounded-md bg-white/[0.05] hover:bg-[#F03A38]/15 border border-white/[0.1] hover:border-[#F03A38]/40 text-[#E8E8E8] hover:text-[#FCA5A5] font-semibold cursor-pointer"
            >
              <RotateCcw className="w-3.5 h-3.5" />
              {t('settings.resetBtn')}
            </button>
          ) : !confirmingReset ? (
            <button
              type="button"
              onClick={() => setConfirmingReset(true)}
              className="btn-press flex items-center gap-1.5 px-3 py-1.5 rounded-md bg-white/[0.05] hover:bg-[#F03A38]/15 border border-white/[0.1] hover:border-[#F03A38]/40 text-[#E8E8E8] hover:text-[#FCA5A5] font-semibold cursor-pointer"
            >
              <RotateCcw className="w-3.5 h-3.5" />
              {t('settings.resetBtn')}
            </button>
          ) : (
            <div className="flex items-center gap-2">
              <span className="text-[#FFD47D] font-semibold">{t('settings.resetSectionConfirmAsk')}</span>
              <button
                type="button"
                onClick={() => setConfirmingReset(false)}
                className="btn-press px-2.5 py-1 rounded bg-white/[0.06] hover:bg-white/[0.1] text-[#CDCECF] cursor-pointer"
              >
                {t('library.cancel')}
              </button>
              <button
                type="button"
                onClick={() => void handleConfirmReset()}
                disabled={resetting}
                className="btn-press px-3 py-1 rounded bg-[#F03A38] hover:bg-[#DC2626] text-white font-bold disabled:opacity-50 cursor-pointer"
              >
                {resetting ? t('settings.resetting') : t('settings.resetConfirm')}
              </button>
            </div>
          )}
        </div>
      )}

      {fullResetWarningOpen &&
        createPortal(
          <div className="fixed inset-0 z-[9999] flex items-center justify-center bg-black/70 backdrop-blur-sm p-4">
            <div className="modal-enter dpm-glass-modal neon-edge-left neon-edge-left--loss rounded-xl w-full max-w-md p-5 space-y-4 text-xs">
              <div className="flex items-start justify-between gap-3">
                <div className="flex items-center gap-2.5">
                  <div className="w-8 h-8 rounded-lg bg-[#F03A38]/16 border border-[#F03A38]/40 flex items-center justify-center shrink-0">
                    <AlertTriangle className="w-4 h-4 text-[#FCA5A5]" />
                  </div>
                  <h3 className="text-sm font-bold text-white">{t('settings.resetAllTitle')}</h3>
                </div>
                <button
                  type="button"
                  onClick={() => setFullResetWarningOpen(false)}
                  className="text-[#9B9C9E] hover:text-white p-1 rounded cursor-pointer"
                >
                  <X className="w-4 h-4" />
                </button>
              </div>

              <p className="text-[#CDCECF] leading-relaxed bg-[#0A0D16]/75 border border-white/[0.08] rounded-lg p-3.5">
                {t('settings.resetAllWarning')}
              </p>

              <div className="flex items-center justify-end gap-2 pt-1">
                <button
                  type="button"
                  onClick={() => setFullResetWarningOpen(false)}
                  disabled={resetting}
                  className="btn-press px-3.5 py-1.5 rounded-md bg-white/[0.06] hover:bg-white/[0.12] border border-white/[0.1] text-[#E8E8E8] font-semibold cursor-pointer"
                >
                  {t('library.cancel')}
                </button>
                <button
                  type="button"
                  onClick={() => void handleConfirmReset()}
                  disabled={resetting}
                  className="btn-press px-4 py-1.5 rounded-md bg-[#F03A38] hover:bg-[#DC2626] text-white font-bold shadow-[0_0_16px_rgba(240,58,56,0.35)] disabled:opacity-50 cursor-pointer"
                >
                  {resetting ? t('settings.resetting') : t('settings.resetAllConfirm')}
                </button>
              </div>
            </div>
          </div>,
          document.body
        )}
        </div>
      </div>
    </div>
  );
}
