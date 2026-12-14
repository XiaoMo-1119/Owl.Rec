import { version as buildVersion } from '../../package.json';
import type {
  AppSettings,
  BootstrapPayload,
  ClipQueryFilter,
  ClipRecord,
  DarktideDiagnosticEntry,
  DiscoveredGame,
  DriveOption,
  EditorProject,
  MontageExportRequest,
  RecorderStatusSnapshot,
  ReleaseChangelogEntry,
  TftWaveGoal,
  TftAugmentReview,
  TftAugmentReviewProgress,
  TftLibraryTraits,
  TftReviewToolUpdateStatus,
  StorageMigrationResult,
  UpdateCheckResult,
} from '../types/models';

interface PendingCall {
  resolve: (value: unknown) => void;
  reject: (err: Error) => void;
}

type EventListener = (payload: unknown) => void;

declare global {
  interface Window {
    chrome?: {
      webview?: {
        postMessage: (message: unknown) => void;
        addEventListener: (type: 'message', listener: (ev: { data: unknown }) => void) => void;
      };
    };
  }
}

class OwlRecBridge {
  private pending = new Map<string, PendingCall>();
  private listeners = new Map<string, Set<EventListener>>();
  private initialized = false;

  private ensureInit() {
    if (this.initialized) return;
    this.initialized = true;

    window.chrome?.webview?.addEventListener('message', (ev) => {
      let msg: { id?: string; result?: unknown; error?: string; event?: string; payload?: unknown };
      if (typeof ev.data === 'string') {
        msg = JSON.parse(ev.data);
      } else {
        msg = ev.data as typeof msg;
      }

      if (msg.id && this.pending.has(msg.id)) {
        const call = this.pending.get(msg.id)!;
        this.pending.delete(msg.id);
        if (msg.error) {
          call.reject(new Error(msg.error));
        } else {
          call.resolve(msg.result);
        }
        return;
      }

      if (msg.event) {
        const set = this.listeners.get(msg.event);
        if (set) {
          for (const fn of set) {
            fn(msg.payload);
          }
        }
      }
    });
  }

  public get isHostAvailable(): boolean {
    return Boolean(window.chrome?.webview);
  }

  public on<T = unknown>(eventName: string, handler: (payload: T) => void): () => void {
    this.ensureInit();
    let set = this.listeners.get(eventName);
    if (!set) {
      set = new Set();
      this.listeners.set(eventName, set);
    }
    const wrapped = handler as EventListener;
    set.add(wrapped);
    return () => {
      set?.delete(wrapped);
    };
  }

  public invoke<T = unknown>(method: string, params?: unknown): Promise<T> {
    this.ensureInit();
    if (!window.chrome?.webview) {
      return this.handleMock<T>(method, params);
    }

    const id = crypto.randomUUID();
    return new Promise<T>((resolve, reject) => {
      this.pending.set(id, {
        resolve: resolve as (v: unknown) => void,
        reject,
      });
      window.chrome!.webview!.postMessage({ id, method, params });
    });
  }

  private async handleMock<T>(method: string, _params?: unknown): Promise<T> {
    if (method === 'app:getBootstrap') {
      const mock: BootstrapPayload = {
        appVersion: buildVersion,
        mediaServerBaseUrl: 'http://127.0.0.1:0',
        usedStorageBytes: 2.4 * 1024 * 1024 * 1024,
        monitors: [{ index: 0, name: 'ROG PG279Q (2560x1440)', width: 2560, height: 1440, isPrimary: true, deviceName: '\\\\.\\DISPLAY1', modelName: 'ROG PG279Q' }],
        playbackDevices: [{ id: '', name: '預設播放裝置 (揚聲器)', isDefault: true }],
        recordingDevices: [{ id: '', name: '預設麥克風', isDefault: true }],
        darktideLogsDir: '%APPDATA%\\Fatshark\\Darktide\\console_logs',
        darktideActiveLog: null,
        darktideDiagnostics: [],
        status: {
          state: 'Idle',
          activeGameId: '',
          activeGameName: '',
          recordingMode: 'ReplayBufferAndHighlights',
          activeEncoder: 'h264_nvenc',
          bufferDurationSeconds: 0,
          matchElapsedSeconds: 0,
          isManualRecording: false,
          ffmpegReady: true,
          ffmpegPath: 'tools/ffmpeg/ffmpeg.exe',
          availableEncoders: ['h264_nvenc', 'libx264'],
          webhookPort: 54321,
        },
        settings: {
          language: 'zh-TW',
          captureSource: 'GameWindowWgc',
          monitorIndex: 0,
          resolution: 'P1080',
          fps: 60,
          videoBitrateKbps: 12000,
          replayBufferSeconds: 30,
          replayPostSeconds: 5,
          videoCodec: 'H264',
          encoderPreference: 'Auto',
          audio: {
            captureSystemAudio: true,
            captureGameAudioOnly: false,
            captureGameAndDiscordAudio: false,
            systemDeviceId: '',
            systemVolume: 1,
            captureMicrophone: true,
            microphoneDeviceId: '',
            microphoneVolume: 1,
            trackMode: 'DualTrack',
          },
          hotkeys: {
            saveReplay: 'F8',
            toggleRecording: 'Ctrl+F4',
            addBookmark: 'F9',
          },
          outputDirectory: 'C:\\Program Files (x86)\\Owl.Rec\\Videos',
          outputDirectoryIsCustom: false,
          maxStorageGb: 30,
          trashRetentionDays: 7,
          autoCleanStorage: true,
          startWithWindows: false,
          startMinimizedToTray: true,
          autoHideToTrayOnRecording: false,
          enableMiniDashboard: true,
          releaseWebViewOnTray: false,
          enableSoundFeedback: true,
          soundFeedbackVolume: 0.8,
          enableToastOverlay: true,
          enableManualToastOverlay: true,
          enableAutoToastOverlay: true,
          enableDetectionToast: true,
          enableAutoEventToast: true,
          notificationScalePercent: 100,
          autoDetectFullscreenGames: true,
          customFfmpegPath: '',
          gitHubRepo: 'XiaoMo-1119/Owl.Rec',
          autoCheckUpdates: true,
          uiZoomPercent: 100,
          disclaimerAccepted: true,
          closeBehavior: 'Ask',
          gameProfiles: [
            {
              gameId: 'generic',
              displayName: '通用遊戲',
              processNames: [],
              recordingMode: 'FullMatch',
              isBuiltIn: true,
              modeConfirmed: true,
              eventFilter: {
                recordKills: true,
                recordDeaths: true,
                recordAssists: true,
                recordMultikills: true,
                recordVictory: true,
                recordObjectives: true,
              },
              preRollSeconds: 30,
              postRollSeconds: 5,
            },
          ],
        },
      };
      return mock as T;
    }

    if (method === 'clips:list') {
      return { clips: [], usedStorageBytes: 0 } as T;
    }

    if (method === 'editor:listProjects') {
      return [] as T;
    }

    if (method === 'editor:saveProject') {
      return (_params ?? {}) as T;
    }

    if (method === 'editor:deleteProject') {
      return { ok: true } as T;
    }

    if (method === 'update:check') {
      return {
        currentVersion: buildVersion,
        latestVersion: buildVersion,
        hasUpdate: false,
        releaseName: `v${buildVersion}`,
        releaseNotes: '',
        releaseUrl: 'https://github.com/XiaoMo-1119/Owl.Rec/releases',
        assetSizeBytes: 0,
        isInstallerAsset: false,
        checkedAtUtc: new Date().toISOString(),
      } as T;
    }

    return { ok: true } as T;
  }
}

export const bridge = new OwlRecBridge();

export const api = {
  getBootstrap: () => bridge.invoke<BootstrapPayload>('app:getBootstrap'),
  listClips: (filter?: ClipQueryFilter) =>
    bridge.invoke<{ clips: ClipRecord[]; usedStorageBytes: number }>('clips:list', filter ?? {}),
  getClip: (clipId: string) => bridge.invoke<ClipRecord | null>('clips:get', { clipId }),
  getTftDesktopPlannerStatus: () => bridge.invoke<{ label: string; hint: string; shortcutConflict: boolean; canRegisterPlan?: boolean } | null>('tft-augments:desktopPlannerStatus'),
  openTftDesktopPlanner: () => bridge.invoke<boolean>('tft-augments:openDesktopPlanner'),
  registerTftDesktopPlannerCode: () => bridge.invoke<boolean>('tft-augments:registerDesktopPlannerCode'),
  setTftDesktopPlannerShortcutCapture: (begin: boolean) => bridge.invoke<boolean | null>('tft-augments:desktopPlannerShortcutCapture', { begin }),
  validateTftDesktopPlannerShortcut: (shortcut: string) => bridge.invoke<
    { outcome: 'accepted'; shortcut: string } | { outcome: 'invalid' | 'conflict' | 'unavailable' } | null
  >('tft-augments:validateDesktopPlannerShortcut', { shortcut }),
  getTftAugmentStatus: () => bridge.invoke<boolean>('tft-augments:status'),
  getTftOptionalUiStatus: () => bridge.invoke<boolean>('tft-augments:uiStatus'),
  getTftReviewToolUpdateStatus: () => bridge.invoke<TftReviewToolUpdateStatus>('tft-augments:update-status'),
  getTftReferenceDataStatus: () => bridge.invoke('tft-content:update-status'),
  checkTftReviewToolUpdate: () => bridge.invoke<TftReviewToolUpdateStatus>('tft-augments:check-update'),
  applyTftReviewToolUpdate: () => bridge.invoke<TftReviewToolUpdateStatus>('tft-augments:apply-update'),
  restartForTftHelper: () => bridge.invoke<unknown>('tft-augments:restart-app'),
  getTftFeatureIntro: () => bridge.invoke<string | null>('tft-augments:featureIntro'),
  installTftAugmentCatalog: () => bridge.invoke<boolean>('tft-augments:install'),
  removeTftAugmentCatalog: () => bridge.invoke<boolean>('tft-augments:remove'),
  waveGoals: (clipId: string) => bridge.invoke<Record<string, TftWaveGoal[]>>('tft-augments:waveGoals', { clipId }),
  saveWaveGoals: (clipId: string, startMs: number, goals: TftWaveGoal[]) =>
    bridge.invoke<boolean>('tft-augments:saveWaveGoals', { clipId, startMs, goals }),
  refineWave: (clipId: string, start: number, end: number) =>
    bridge.invoke<boolean>('tft-augments:refineWave', { clipId, start, end }),
  getTftAugmentReview: (clipId: string) => bridge.invoke<TftAugmentReview | null>('tft-augments:review', { clipId }),
  requestTftBoardArt: (clipId: string) => bridge.invoke<boolean>('tft-augments:requestBoardArt', { clipId }),
  getTftLibraryTraits: (clipIds: string[]) => bridge.invoke<TftLibraryTraits | null>('tft-augments:libraryTraits', { clipIds }),
  reanalyzeTftComps: (clipId: string) =>
    bridge.invoke<'ready' | 'noEvidence' | 'busy' | 'pluginUpdateRequired' | 'featureDisabled' | 'duringMatch'>('tft-augments:reanalyzeComps', { clipId }),
  reanalyzeTftAugmentReview: (
    clipId: string,
    scope?: { includeAugments: boolean; includeShop: boolean; includeTraits: boolean },
  ) =>
    bridge.invoke<boolean>('tft-augments:reanalyze', {
      clipId,
      includeAugments: scope?.includeAugments ?? true,
      includeShop: scope?.includeShop ?? true,
      includeTraits: scope?.includeTraits ?? true,
    }),
  getTftAugmentReviewProgress: (clipId: string) => bridge.invoke<TftAugmentReviewProgress | null>('tft-augments:progress', { clipId }),
  openTftAugmentWindow: (clipId: string) => bridge.invoke<{ ok: boolean }>('tft-augments:openWindow', { clipId }),
  seekTftAugmentClip: (clipId: string, offsetSeconds: number) =>
    bridge.invoke<{ ok: boolean }>('tft-augments:seek', { clipId, offsetSeconds }),
  renameClip: (clipId: string, title: string) => bridge.invoke<ClipRecord>('clips:rename', { clipId, title }),
  toggleFavorite: (clipId: string, isFavorite: boolean) =>
    bridge.invoke('clips:toggleFavorite', { clipId, isFavorite }),
  setFavoriteBatch: (clipIds: string[], isFavorite: boolean) =>
    bridge.invoke<{ updatedCount: number }>('clips:setFavoriteBatch', { clipIds, isFavorite }),
  deleteClip: (clipId: string) =>
    bridge.invoke<{ ok: boolean; usedStorageBytes: number }>('clips:delete', { clipId }),
  deleteClipsBatch: (clipIds: string[]) =>
    bridge.invoke<{ deletedCount: number; usedStorageBytes: number }>('clips:deleteBatch', { clipIds }),
  restoreClip: (clipId: string) =>
    bridge.invoke<{ ok: boolean; usedStorageBytes: number }>('clips:restore', { clipId }),
  restoreClipsBatch: (clipIds: string[]) =>
    bridge.invoke<{ restoredCount: number; usedStorageBytes: number }>('clips:restoreBatch', { clipIds }),
  permanentDeleteClip: (clipId: string) =>
    bridge.invoke<{ ok: boolean; usedStorageBytes: number }>('clips:permanentDelete', { clipId }),
  permanentDeleteClipsBatch: (clipIds: string[]) =>
    bridge.invoke<{ deletedCount: number; usedStorageBytes: number }>('clips:permanentDeleteBatch', { clipIds }),
  emptyTrash: () =>
    bridge.invoke<{ deletedCount: number; usedStorageBytes: number }>('clips:emptyTrash'),
  exportSelection: (jobId: string, clipId: string, ranges: import('../utils/matchTimeline').VideoRange[],
    clipboardOnly: boolean, targetSizeMb?: number, names?: import('../utils/eventLabels').SelectionNames) =>
    bridge.invoke<ClipRecord>('clips:exportSelection', { jobId, clipId, ranges, clipboardOnly, targetSizeMb, names }),

  listEditorProjects: () => bridge.invoke<EditorProject[]>('editor:listProjects'),
  saveEditorProject: (project: EditorProject) => bridge.invoke<EditorProject>('editor:saveProject', project),
  deleteEditorProject: (projectId: string) => bridge.invoke<{ ok: boolean }>('editor:deleteProject', { projectId }),
  exportMontage: (request: MontageExportRequest) => bridge.invoke<ClipRecord>('editor:exportMontage', request),
  copyToClipboard: (clipId: string) => bridge.invoke('clips:copyToClipboard', { clipId }),
  openInExplorer: (clipId: string) => bridge.invoke('clips:openInExplorer', { clipId }),

  saveReplay: () => bridge.invoke<ClipRecord | null>('recorder:triggerReplayOrBookmark'),
  triggerReplayOrBookmark: () => bridge.invoke<ClipRecord | null>('recorder:triggerReplayOrBookmark'),
  toggleRecording: () => bridge.invoke<RecorderStatusSnapshot>('recorder:toggleRecording'),
  startBuffer: () => bridge.invoke<RecorderStatusSnapshot>('recorder:startBuffer'),
  stopRecorder: () => bridge.invoke<RecorderStatusSnapshot>('recorder:stop'),
  addBookmark: (label?: string) => bridge.invoke('recorder:addBookmark', { label }),

  saveSettings: (settings: AppSettings) => bridge.invoke<AppSettings>('settings:save', settings),
  resetSettings: () => bridge.invoke<AppSettings>('settings:resetDefaults'),
  resetSettingsSection: (section: 'general' | 'recording' | 'storage' | 'system') =>
    bridge.invoke<AppSettings>('settings:resetSection', { section }),
  reprobeEncoders: () => bridge.invoke<string[]>('settings:reprobeEncoders'),
  previewSound: (volume: number) => bridge.invoke('settings:previewSound', { volume }),
  previewToast: (scalePercent: number) => bridge.invoke('settings:previewToast', { scalePercent }),
  checkFfmpeg: () => bridge.invoke<{
    outcome: 'current' | 'updated' | 'versionUnknown' | 'probeUnverified' | 'customKept' | 'customUnavailable';
    ffmpegVersion: string | null;
    ffprobeVersion: string | null;
  }>('settings:checkFfmpeg'),
  pickFolder: () => bridge.invoke<string | null>('settings:pickFolder'),
  migrateOutputFolder: (targetDirectory: string, deleteOldFolder: boolean) =>
    bridge.invoke<StorageMigrationResult>('storage:migrateFolder', { targetDirectory, deleteOldFolder }),
  pickExe: (filter?: string) => bridge.invoke<string | null>('settings:pickExe', { filter }),

  getDrives: () => bridge.invoke<DriveOption[]>('games:getDrives'),
  scanGameLibrary: (platform: 'Steam' | 'Riot' | 'All', drives?: string[]) =>
    bridge.invoke<DiscoveredGame[]>('games:scanLibrary', { platform, drives }),
  scanSteamGames: () => bridge.invoke<DiscoveredGame[]>('games:scanSteam'),
  getDarktideDiagnostics: () =>
    bridge.invoke<{ entries: DarktideDiagnosticEntry[]; logsDir: string; activeLog?: string | null }>(
      'games:getDarktideDiagnostics'
    ),
  testDarktideLog: () =>
    bridge.invoke<{ file: string; entries: DarktideDiagnosticEntry[] } | null>('games:testDarktideLog'),

  checkForUpdates: () => bridge.invoke<UpdateCheckResult>('update:check'),
  downloadAndInstallUpdate: (update: UpdateCheckResult) =>
    bridge.invoke<{ ok: boolean; deferred?: boolean; version?: string }>('update:downloadAndInstall', update),
  applyPendingUpdateRestart: () => bridge.invoke<{ ok: boolean }>('update:applyPendingRestart'),
  getChangelog: () => bridge.invoke<ReleaseChangelogEntry[]>('update:getChangelog'),
  openReleasePage: (url: string) => bridge.invoke('update:openReleasePage', { url }),

  startWindowDrag: () => bridge.invoke('window:startDrag'),
  startWindowResize: (hitTest: number) => bridge.invoke('window:startResize', { hitTest }),
  minimizeWindow: () => bridge.invoke('window:minimize'),
  maximizeWindow: () => bridge.invoke('window:maximize'),
  centerWindow: () => bridge.invoke<{ ok: boolean }>('window:center'),
  closeWindow: () => bridge.invoke('window:close'),
  closeToTray: () => bridge.invoke('window:hideToTray'),
  exitApp: () => bridge.invoke('window:exitApp'),
};

export function formatDuration(seconds: number): string {
  const s = Math.max(0, Math.floor(seconds));
  const hrs = Math.floor(s / 3600);
  const mins = Math.floor((s % 3600) / 60);
  const secs = s % 60;
  if (hrs > 0) {
    return `${hrs}:${String(mins).padStart(2, '0')}:${String(secs).padStart(2, '0')}`;
  }
  return `${String(mins).padStart(2, '0')}:${String(secs).padStart(2, '0')}`;
}

export function formatBytes(bytes: number): string {
  if (bytes <= 0) return '0 MB';
  const mb = bytes / (1024 * 1024);
  if (mb < 1024) return `${mb.toFixed(1)} MB`;
  return `${(mb / 1024).toFixed(2)} GB`;
}
