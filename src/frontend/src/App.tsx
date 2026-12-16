import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { AlertTriangle } from 'lucide-react';
import { version as buildVersion } from '../package.json';
import { useSelectionExports } from './utils/useSelectionExports';
import { withExportCounts } from './utils/eventLabels';
import { getCharacterDisplayName } from './utils/characterPortraits';
import { formatClipDisplayTitle } from './utils/clipDisplayTitle';
import { api, bridge } from './api/bridge';
import { CloseConfirmModal } from './components/CloseConfirmModal';
import { DisclaimerModal } from './components/DisclaimerModal';
import { bumpGameIconVersion, configureGameIconServer } from './components/GameIcon';
import { Sidebar, type NavTab } from './components/Sidebar';
import { TitleBar, type TitleBarTabItem } from './components/TitleBar';
import { canUseTftFeatures } from './utils/tftPluginAvailability';
import { useTftPluginStatus } from './utils/useTftPluginStatus';
import { useTftReviewToolUpdates } from './utils/useTftReviewToolUpdates';
import { UpdateReadyModal } from './components/UpdateReadyModal';
import { TftReviewToolUpdateNotice } from './components/TftReviewToolUpdateNotice';
import { I18nProvider, labelsFor, useI18n } from './i18n';
import { ClipDetailPage } from './pages/ClipDetailPage';
import { buildGameSessionTimeline, gameSessionKey, gameSessionRepresentative, sessionPlayback } from './utils/gameSessions';
import { selectionRanges } from './utils/matchTimeline';
import { EditorPage } from './pages/EditorPage';
import { GamesPage } from './pages/GamesPage';
import { LibraryPage, type LibraryFilterTab } from './pages/LibraryPage';
import { SettingsPage, type SettingsSection } from './pages/SettingsPage';
import type {
  AppSettings,
  AudioDeviceInfo,
  ClipRecord,
  DarktideDiagnosticEntry,
  DownloadProgress,
  MonitorInfo,
  RecorderStatusSnapshot,
  ReleaseChangelogEntry,
  UpdateCheckResult,
} from './types/models';

const TftAugmentReviewStandaloneView = lazy(() => import('./components/TftAugmentTools').then(m => ({ default: m.TftAugmentReviewStandaloneView })));

function SidebarDivider({ collapsed, onToggle }: { collapsed: boolean; onToggle: () => void }) {
  const { t } = useI18n();
  const label = collapsed ? t('sidebar.expand') : t('sidebar.collapse');
  return (
    <button
      type="button"
      onClick={onToggle}
      aria-label={label}
      data-owl-tip={label}
      className="group relative w-[7px] -mx-[3px] shrink-0 self-stretch z-20 cursor-pointer flex items-center justify-center focus:outline-none"
    >
      <span className="w-px h-full bg-white/[0.09] transition-all duration-200 group-hover:w-[2.5px] group-hover:bg-gradient-to-b group-hover:from-[#818CF8] group-hover:via-[#A6B0F2] group-hover:to-[#C084FC] group-hover:shadow-[0_0_10px_rgba(129,140,248,0.95),0_0_22px_rgba(192,132,252,0.75)]" />
    </button>
  );
}

export function App() {
  const searchParams = useMemo(() => new URLSearchParams(window.location.search), []);
  const standaloneView = searchParams.get('view');
  const standaloneClipId = searchParams.get('clipId') ?? '';

  if (standaloneView === 'tft-augment-review' && standaloneClipId) {
    return <StandaloneTftAugmentApp initialClipId={standaloneClipId} />;
  }

  return <MainApp />;
}

function StandaloneTftAugmentApp({ initialClipId }: { initialClipId: string }) {
  const { status: tftPluginStatus } = useTftPluginStatus();
  const [settings, setSettings] = useState<AppSettings | null>(null);
  const [mediaBaseUrl, setMediaBaseUrl] = useState('');

  useEffect(() => {
    let active = true;
    void api.getBootstrap().then((boot) => {
      if (!active) return;
      setSettings(boot.settings);
      setMediaBaseUrl(boot.mediaServerBaseUrl);
    });
    const offSettings = bridge.on<AppSettings>('settings:updated', (updated) => {
      setSettings(updated);
    });
    return () => {
      active = false;
      offSettings();
    };
  }, []);

  if (tftPluginStatus !== 'checking' && !canUseTftFeatures(tftPluginStatus)) {
    return settings ? <I18nProvider language={settings.language}>
      <TftStandaloneUnavailable updateRequired={tftPluginStatus === 'updateRequired'} statusUnknown={tftPluginStatus !== 'missing' && tftPluginStatus !== 'updateRequired'} />
    </I18nProvider> : null;
  }

  if (!settings || !canUseTftFeatures(tftPluginStatus)) {
    return (
      <div className="h-full dpm-ambient-bg flex items-center justify-center text-xs text-[#9B9C9E]">
        正在載入 Owl.Rec...
      </div>
    );
  }

  return (
    <I18nProvider language={settings.language}>
      <Suspense fallback={null}>
        <TftAugmentReviewStandaloneView initialClipId={initialClipId} mediaServerBaseUrl={mediaBaseUrl} />
      </Suspense>
    </I18nProvider>
  );
}

function TftStandaloneUnavailable({ updateRequired, statusUnknown }: { updateRequired: boolean; statusUnknown: boolean }) {
  const { t } = useI18n();
  return <p className="h-full dpm-ambient-bg flex items-center justify-center text-xs text-[#9B9C9E]" role="status">
    {t(updateRequired ? 'settings.tft.updateRequired' : statusUnknown ? 'settings.tft.statusError' : 'settings.tft.installRequired')}
  </p>;
}

function MainApp() {
  interface WorkspaceTabState {
    id: string;
    nav: NavTab;
    selectedClip: ClipRecord | null;
    selectedSessionKey?: string;
  }

  const nextWorkspaceTabSeq = useRef(2);
  const [workspaceTabs, setWorkspaceTabs] = useState<WorkspaceTabState[]>([
    { id: 'tab-1', nav: 'library', selectedClip: null, selectedSessionKey: undefined },
  ]);
  const [activeWorkspaceTabId, setActiveWorkspaceTabId] = useState('tab-1');
  const activeWorkspaceTabIdRef = useRef('tab-1');
  useEffect(() => {
    activeWorkspaceTabIdRef.current = activeWorkspaceTabId;
  }, [activeWorkspaceTabId]);

  const activeWorkspaceTab = useMemo(
    () => workspaceTabs.find((item) => item.id === activeWorkspaceTabId) ?? workspaceTabs[0],
    [workspaceTabs, activeWorkspaceTabId],
  );
  const tab = activeWorkspaceTab.nav;
  const selectedClip = activeWorkspaceTab.selectedClip;
  const selectedSessionKey = activeWorkspaceTab.selectedSessionKey;

  const updateActiveWorkspaceTab = useCallback(
    (updater: (current: WorkspaceTabState) => WorkspaceTabState) => {
      const currentId = activeWorkspaceTabIdRef.current;
      setWorkspaceTabs((prev) => prev.map((item) => (item.id === currentId ? updater(item) : item)));
    },
    [],
  );

  const setTab = useCallback(
    (nextNav: NavTab) => {
      updateActiveWorkspaceTab((cur) => ({ ...cur, nav: nextNav }));
    },
    [updateActiveWorkspaceTab],
  );

  const setSelectedClip = useCallback(
    (next: ClipRecord | null | ((prev: ClipRecord | null) => ClipRecord | null)) => {
      updateActiveWorkspaceTab((cur) => ({
        ...cur,
        selectedClip: typeof next === 'function' ? next(cur.selectedClip) : next,
      }));
    },
    [updateActiveWorkspaceTab],
  );

  const setSelectedSessionKey = useCallback(
    (nextKey?: string) => {
      updateActiveWorkspaceTab((cur) => ({ ...cur, selectedSessionKey: nextKey }));
    },
    [updateActiveWorkspaceTab],
  );

  const [appVersion, setAppVersion] = useState(buildVersion);
  const [isLocalTestBuild, setIsLocalTestBuild] = useState(false);
  const [settings, setSettings] = useState<AppSettings | null>(null);
  const [status, setStatus] = useState<RecorderStatusSnapshot | null>(null);
  const [mediaBaseUrl, setMediaBaseUrl] = useState('');
  const [monitors, setMonitors] = useState<MonitorInfo[]>([]);
  const [playbackDevices, setPlaybackDevices] = useState<AudioDeviceInfo[]>([]);
  const [recordingDevices, setRecordingDevices] = useState<AudioDeviceInfo[]>([]);
  const [usedStorageBytes, setUsedStorageBytes] = useState(0);

  const selectionExports = useSelectionExports();
  const [allKnownClips, setAllKnownClips] = useState<ClipRecord[]>([]);
  const [trashedClips, setTrashedClips] = useState<ClipRecord[]>([]);
  const [selectedGame, setSelectedGame] = useState('all');
  const [selectedType, setSelectedType] = useState<LibraryFilterTab>('ALL');
  const [searchQuery, setSearchQuery] = useState('');

  const [darktideDiagnostics, setDarktideDiagnostics] = useState<DarktideDiagnosticEntry[]>([]);
  const [darktideLogsDir, setDarktideLogsDir] = useState('');
  const [darktideActiveLog, setDarktideActiveLog] = useState<string | null>(null);

  const [ffmpegDownloading, setFfmpegDownloading] = useState<DownloadProgress | null>(null);
  const ffmpegCheckPending = useRef(false);
  const [updateInfo, setUpdateInfo] = useState<UpdateCheckResult | null>(null);
  const [updateDownloading, setUpdateDownloading] = useState<DownloadProgress | null>(null);
  const [checkingUpdates, setCheckingUpdates] = useState(false);
  const [pendingUpdateVersion, setPendingUpdateVersion] = useState<string | null>(null);
  const [updateReadyModalOpen, setUpdateReadyModalOpen] = useState(false);
  const [changelog, setChangelog] = useState<ReleaseChangelogEntry[]>([]);
  const [loadingChangelog, setLoadingChangelog] = useState(false);

  const [bannerNotice, setBannerNotice] = useState<string | null>(null);
  const [closeModalOpen, setCloseModalOpen] = useState(false);
  const { status: tftPluginStatus, refresh: refreshTftPluginStatus } = useTftPluginStatus();
  const tftUpdates = useTftReviewToolUpdates(tftPluginStatus);
  const tftFeaturesAvailable = canUseTftFeatures(tftPluginStatus);
  const [disclaimerViewOpen, setDisclaimerViewOpen] = useState(false);
  const [montageExportProgress, setMontageExportProgress] = useState<number | null>(null);
  const [focusSearchTick, setFocusSearchTick] = useState(0);
  const [recordingSubTabResetTick, setRecordingSubTabResetTick] = useState(0);
  const [sidebarCollapsed, setSidebarCollapsed] = useState<boolean>(() => {
    try {
      return window.localStorage.getItem('owlrec.sidebarCollapsed') === 'true';
    } catch {
      return false;
    }
  });
  const noticeTimerRef = useRef<number | null>(null);
  const settingsRef = useRef<AppSettings | null>(null);
  const acknowledgedSettingsRef = useRef<AppSettings | null>(null);
  const saveChainRef = useRef<Promise<void>>(Promise.resolve());
  const saveSeqRef = useRef(0);
  const inFlightSavesRef = useRef(0);

  useEffect(() => {
    settingsRef.current = settings;
  }, [settings]);

  const toggleSidebar = useCallback(() => {
    setSidebarCollapsed((prev) => {
      const next = !prev;
      try {
        window.localStorage.setItem('owlrec.sidebarCollapsed', String(next));
      } catch {
        // Ignore storage quota errors
      }
      return next;
    });
  }, []);

  const notify = useCallback((msg: string) => {
    setBannerNotice(msg);
    if (noticeTimerRef.current) {
      window.clearTimeout(noticeTimerRef.current);
    }
    noticeTimerRef.current = window.setTimeout(() => setBannerNotice(null), 3000);
  }, []);

  const reloadAllClips = useCallback(async () => {
    const [allRes, trashRes] = await Promise.all([
      api.listClips({}),
      api.listClips({ trashOnly: true }),
    ]);
    setAllKnownClips(allRes.clips.map(withExportCounts));
    setTrashedClips(trashRes.clips.map(withExportCounts));
    setUsedStorageBytes(allRes.usedStorageBytes);
  }, []);

  const loadChangelog = useCallback(async () => {
    setLoadingChangelog(true);
    try {
      const list = await api.getChangelog();
      setChangelog(list);
    } finally {
      setLoadingChangelog(false);
    }
  }, []);

  const tabRef = useRef<NavTab>('library');
  useEffect(() => {
    tabRef.current = tab;
  }, [tab]);

  const pauseAllMedia = useCallback(() => {
    for (const el of document.querySelectorAll('video, audio')) {
      const media = el as HTMLMediaElement;
      try {
        if (!media.paused) {
          media.pause();
        }
      } catch {
        // Ignore media elements already torn down.
      }
    }
  }, []);

  // Block all browser zoom & irrelevant browser shortcuts (Ctrl+F, Ctrl+R, F5, Ctrl+P, etc.)
  useEffect(() => {
    const onWheel = (e: WheelEvent) => {
      if (e.ctrlKey || e.metaKey) {
        e.preventDefault();
      }
    };
    const onKeyDown = (e: KeyboardEvent) => {
      const target = e.target as HTMLElement | null;
      if (target?.dataset?.hotkeyCapture === 'true') return;

      const key = e.key.toLowerCase();
      if (e.ctrlKey || e.metaKey) {
        // Preserve Ctrl+K for Library search without discarding active Video Editor session state
        if (key === 'k') {
          e.preventDefault();
          if (tabRef.current !== 'editor') {
            setTab('library');
            setSelectedClip(null);
            setSelectedSessionKey(undefined);
            setFocusSearchTick((n) => n + 1);
          }
          return;
        }
        const isEditingKey = ['c', 'v', 'x', 'a', 'z', 'y'].includes(key);
        if (isEditingKey && (target?.tagName === 'INPUT' || target?.tagName === 'TEXTAREA')) {
          return;
        }
        e.preventDefault();
        return;
      }

      if (e.altKey && (e.key === 'ArrowLeft' || e.key === 'ArrowRight')) {
        e.preventDefault();
        return;
      }

      if (/^F([1-9]|1[0-2])$/i.test(e.key)) {
        e.preventDefault();
      }
    };

    window.addEventListener('wheel', onWheel, { passive: false });
    window.addEventListener('keydown', onKeyDown, true);
    return () => {
      window.removeEventListener('wheel', onWheel);
      window.removeEventListener('keydown', onKeyDown, true);
    };
  }, []);

  // Bootstrap + event listeners run ONCE — never on search keystrokes!
  useEffect(() => {
    let active = true;

    void (async () => {
      const boot = await api.getBootstrap();
      if (!active) return;
      setAppVersion(boot.appVersion || buildVersion);
      setIsLocalTestBuild(boot.isLocalTestBuild === true);
      settingsRef.current = boot.settings;
      acknowledgedSettingsRef.current = boot.settings;
      setSettings(boot.settings);
      setStatus(boot.status);
      setMediaBaseUrl(boot.mediaServerBaseUrl);
      configureGameIconServer(boot.mediaServerBaseUrl);
      setMonitors(boot.monitors);
      setPlaybackDevices(boot.playbackDevices);
      setRecordingDevices(boot.recordingDevices);
      setUsedStorageBytes(boot.usedStorageBytes);
      setDarktideDiagnostics(boot.darktideDiagnostics);
      setDarktideLogsDir(boot.darktideLogsDir);
      setDarktideActiveLog(boot.darktideActiveLog ?? null);
      await reloadAllClips();
      void loadChangelog();
    })();

    const offStatus = bridge.on<RecorderStatusSnapshot>('status:updated', (s) => setStatus(s));
    const offCreated = bridge.on<ClipRecord>('clip:created', (created) => {
      setAllKnownClips((prev) => [created, ...prev.filter((c) => c.id !== created.id)]);
      void reloadAllClips();
    });
    const offUpdated = bridge.on<ClipRecord>('clip:updated', (record) => {
      const updated = withExportCounts(record);
      setAllKnownClips((prev) => prev.map((c) => (c.id === updated.id ? updated : c)));
      setWorkspaceTabs((prev) =>
        prev.map((item) => (item.selectedClip?.id === updated.id ? { ...item, selectedClip: updated } : item)),
      );
    });
    const offDeleted = bridge.on('clip:deleted', () => void reloadAllClips());
    const offDl = bridge.on<DownloadProgress>('ffmpeg:downloadProgress', (dp) => {
      if (ffmpegCheckPending.current) setFfmpegDownloading(dp);
    });
    const offExportProg = bridge.on<{ percent: number; mode: string }>('export:progress', (ep) => {
      if (ep?.mode === 'montage') {
        setMontageExportProgress(ep.percent >= 100 ? null : ep.percent);
      }
    });
    const offGameIcons = bridge.on('game-icons:updated', () => {
      bumpGameIconVersion();
    });
    const offUpdateAvail = bridge.on<UpdateCheckResult>('update:available', (res) => {
      setUpdateInfo(res);
      if (res.hasUpdate) {
        notify(`發現新版本 Owl.Rec v${res.latestVersion}`);
      }
    });
    const offUpdateDl = bridge.on<DownloadProgress>('update:downloadProgress', (dp) => {
      setUpdateDownloading(dp.percent >= 100 ? null : dp);
    });
    const offPendingReady = bridge.on<{ version: string }>('update:pendingReady', (p) => {
      setPendingUpdateVersion(p.version);
      setUpdateReadyModalOpen(true);
    });
    const offNavOpenTab = bridge.on<{ tab: NavTab }>('nav:openTab', (p) => {
      if (p?.tab) {
        setTab(p.tab);
        setSelectedClip(null);
        setSelectedSessionKey(undefined);
      }
    });
    const offSettingsUpdated = bridge.on<AppSettings>('settings:updated', (next) => {
      if (next) {
        acknowledgedSettingsRef.current = next;
        if (inFlightSavesRef.current === 0) {
          settingsRef.current = next;
          setSettings(next);
        }
      }
    });
    const offCloseReq = bridge.on('window:closeRequested', () => {
      setCloseModalOpen(true);
    });
    const offWindowHidden = bridge.on('window:hidden', pauseAllMedia);
    const offWindowResumed = bridge.on<{ refreshClips?: boolean }>('window:resumed', (p) => {
      if (p?.refreshClips) {
        void reloadAllClips();
      }
    });
    const onVisibilityChange = () => {
      if (document.hidden) {
        pauseAllMedia();
      }
    };
    document.addEventListener('visibilitychange', onVisibilityChange);

    return () => {
      active = false;
      offStatus();
      offCreated();
      offUpdated();
      offDeleted();
      offDl();
      offExportProg();
      offGameIcons();
      offUpdateAvail();
      offUpdateDl();
      offPendingReady();
      offNavOpenTab();
      offSettingsUpdated();
      offCloseReq();
      offWindowHidden();
      offWindowResumed();
      document.removeEventListener('visibilitychange', onVisibilityChange);
    };
  }, [loadChangelog, notify, pauseAllMedia, reloadAllClips]);

  // Synchronous zero-latency filtering for instant search & tab switching
  const selectedSessionClips = useMemo(() => selectedSessionKey
    ? allKnownClips.filter(clip => !clip.deletedAtUtc && gameSessionKey(clip) === selectedSessionKey)
    : [], [allKnownClips, selectedSessionKey]);
  const detailClip = selectedClip ?? gameSessionRepresentative(selectedSessionClips);

  const openLibraryClip = (clip: ClipRecord) => {
    const key = selectedType === 'TRASH' ? undefined : gameSessionKey(clip);
    if (key && allKnownClips.filter(record => !record.deletedAtUtc && gameSessionKey(record) === key).length > 1) {
      setSelectedClip(null);
      setSelectedSessionKey(key);
    } else {
      setSelectedSessionKey(undefined);
      setSelectedClip(clip);
    }
  };

  const clips = useMemo(() => {
    const q = searchQuery.trim().toLowerCase();
    const sourceList = selectedType === 'TRASH' ? trashedClips : allKnownClips;
    return sourceList.filter((clip) => {
      if (selectedGame !== 'all') {
        if (selectedGame === 'other') {
          if (clip.gameId === 'lol' || clip.gameId === 'darktide') return false;
        } else if (clip.gameId !== selectedGame) {
          return false;
        }
      }

      if (selectedType === 'FAVORITES') {
        if (!clip.isFavorite) return false;
      } else if (selectedType === 'RECORDINGS') {
        if (clip.clipType === 'TrimmedExport') return false;
      } else if (selectedType === 'TrimmedExport' && clip.clipType !== 'TrimmedExport') {
        return false;
      }

      if (q) {
        const haystacks = [
          clip.title,
          clip.gameName,
          clip.metadata?.championName ?? '',
          clip.metadata?.characterName ?? '',
          getCharacterDisplayName(clip.gameId, clip.metadata?.characterName, settings?.language ?? 'zh-TW') ?? '',
          clip.metadata?.missionName ?? '',
          clip.metadata?.gameMode ?? '',
          clip.metadata?.result ?? '',
          ...clip.events.map((ev) => ev.label),
        ];
        if (!haystacks.some((h) => h.toLowerCase().includes(q))) {
          return false;
        }
      }

      return true;
    });
  }, [allKnownClips, trashedClips, selectedGame, selectedType, searchQuery, settings?.language]);

  const handleSaveSettings = useCallback(
    async (nextOrUpdater: AppSettings | ((prev: AppSettings) => AppSettings)) => {
      const base = settingsRef.current;
      const target =
        typeof nextOrUpdater === 'function'
          ? base
            ? nextOrUpdater(base)
            : null
          : nextOrUpdater;
      if (!target) return;

      const seq = ++saveSeqRef.current;
      inFlightSavesRef.current++;
      settingsRef.current = target;
      setSettings(target);

      const run = saveChainRef.current.then(async () => {
        try {
          const saved = await api.saveSettings(target);
          acknowledgedSettingsRef.current = saved;
          if (saveSeqRef.current === seq) {
            settingsRef.current = saved;
            setSettings(saved);
          }
        } catch (err) {
          if (saveSeqRef.current === seq && acknowledgedSettingsRef.current) {
            settingsRef.current = acknowledgedSettingsRef.current;
            setSettings(acknowledgedSettingsRef.current);
          }
          notify(err instanceof Error ? err.message : String(err));
        } finally {
          inFlightSavesRef.current = Math.max(0, inFlightSavesRef.current - 1);
        }
      });
      saveChainRef.current = run.catch(() => {});
      await run;
    },
    [notify]
  );

  const handleResetSettingsSection = useCallback(
    async (section: 'general' | 'recording' | 'storage' | 'system') => {
      const seq = ++saveSeqRef.current;
      inFlightSavesRef.current++;
      const run = saveChainRef.current.then(async () => {
        try {
          const saved = await api.resetSettingsSection(section);
          acknowledgedSettingsRef.current = saved;
          if (saveSeqRef.current === seq) {
            settingsRef.current = saved;
            setSettings(saved);
          }
        } finally {
          inFlightSavesRef.current = Math.max(0, inFlightSavesRef.current - 1);
        }
      });
      saveChainRef.current = run.catch(() => {});
      await run;
    },
    []
  );

  const handleRequestClose = () => {
    if (!settings) {
      pauseAllMedia();
      void api.closeToTray();
      return;
    }
    if (settings.closeBehavior === 'HideToTray') {
      pauseAllMedia();
      void api.closeToTray();
    } else if (settings.closeBehavior === 'ExitApp') {
      pauseAllMedia();
      void api.exitApp();
    } else {
      setCloseModalOpen(true);
    }
  };

  const handleConfirmClose = async (action: 'HideToTray' | 'ExitApp', remember: boolean) => {
    setCloseModalOpen(false);
    if (remember && settings) {
      await handleSaveSettings({ ...settings, closeBehavior: action });
    }
    pauseAllMedia();
    if (action === 'HideToTray') {
      void api.closeToTray();
    } else {
      void api.exitApp();
    }
  };

  const handleCheckFfmpeg = async () => {
    if (ffmpegCheckPending.current) return;
    ffmpegCheckPending.current = true;
    const labels = labelsFor(settings?.language ?? 'zh-TW');
    setFfmpegDownloading({ percent: 0, bytesReceived: 0, statusText: labels['settings.ffmpegChecking'] });
    try {
      const result = await api.checkFfmpeg();
      const boot = await api.getBootstrap();
      setStatus(boot.status);
      const messages = {
        current: 'settings.ffmpegCurrent',
        updated: 'settings.ffmpegUpdated',
        versionUnknown: 'settings.ffmpegVersionUnknown',
        probeUnverified: 'settings.ffmpegProbeUnverified',
        customKept: 'settings.ffmpegCustomKept',
        customUnavailable: 'settings.ffmpegCustomUnavailable',
      } as const;
      notify(labels[messages[result.outcome]].replace('{version}', result.ffmpegVersion ?? ''));
    } catch (err) {
      console.warn('FFmpeg check failed', err);
      notify(labels['settings.ffmpegCheckFailed']);
    } finally {
      ffmpegCheckPending.current = false;
      setFfmpegDownloading(null);
    }
  };

  const handleCheckUpdates = async () => {
    setCheckingUpdates(true);
    try {
      const [res] = await Promise.all([api.checkForUpdates(), loadChangelog()]);
      setUpdateInfo(res);
      if (res.error) {
        notify(`檢查更新失敗：${res.error}`);
      } else if (res.hasUpdate) {
        notify(`發現新版本 v${res.latestVersion}`);
      } else {
        notify(`Owl.Rec v${res.currentVersion} 已是最新版本`);
      }
    } finally {
      setCheckingUpdates(false);
    }
  };

  const handleInstallUpdate = async (res: UpdateCheckResult) => {
    setUpdateDownloading({ percent: 1, bytesReceived: 0, statusText: '準備下載更新...' });
    try {
      const outcome = await api.downloadAndInstallUpdate(res);
      if (outcome.deferred) {
        const ver = outcome.version ?? res.latestVersion;
        setPendingUpdateVersion(ver);
        setUpdateReadyModalOpen(true);
      }
    } catch (err) {
      notify(err instanceof Error ? err.message : '自動更新失敗');
    } finally {
      setUpdateDownloading(null);
    }
  };

  const handleApplyPendingRestart = async () => {
    setUpdateReadyModalOpen(false);
    await api.applyPendingUpdateRestart();
  };

  const handleSetFavoriteBatch = async (clipIds: string[], isFavorite: boolean) => {
    await api.setFavoriteBatch(clipIds, isFavorite);
    const idSet = new Set(clipIds);
    setAllKnownClips((prev) => prev.map((c) => (idSet.has(c.id) ? { ...c, isFavorite } : c)));
    setWorkspaceTabs((prev) =>
      prev.map((item) =>
        item.selectedClip && idSet.has(item.selectedClip.id)
          ? { ...item, selectedClip: { ...item.selectedClip, isFavorite } }
          : item,
      ),
    );
    const labels = labelsFor(settings?.language ?? 'zh-TW');
    notify(labels[isFavorite ? 'library.favoriteAddedCount' : 'library.favoriteRemovedCount']
      .replace('{n}', String(clipIds.length)));
  };

  const handleToggleFavorite = async (clip: ClipRecord, members: ClipRecord[]) => {
    const nextFav = !clip.isFavorite;
    try {
      if (members.length > 1) {
        await handleSetFavoriteBatch(members.map(item => item.id), nextFav);
      } else {
        await api.toggleFavorite(clip.id, nextFav);
        setAllKnownClips(prev => prev.map(c => c.id === clip.id ? { ...c, isFavorite: nextFav } : c));
        setWorkspaceTabs((prev) =>
          prev.map((item) =>
            item.selectedClip?.id === clip.id
              ? { ...item, selectedClip: { ...item.selectedClip, isFavorite: nextFav } }
              : item,
          ),
        );
      }
    } catch {
      notify(labelsFor(settings?.language ?? 'zh-TW')['library.favoriteFailed']);
    }
  };

  const handleCopyFile = async (clip: ClipRecord, members: ClipRecord[]) => {
    const labels = labelsFor(settings?.language ?? 'zh-TW');
    const session = members.length > 1 ? buildGameSessionTimeline(members) : null;
    const playback = session ? sessionPlayback(session.timeline) : undefined;
    const ranges = playback ? selectionRanges(playback, 0, playback.duration) : [];
    const firstSource = ranges[0]?.sourceClipId;
    try {
      if (firstSource) {
        notify(labels['clip.background']);
        await selectionExports.enqueue(labels['clip.copySelection'], firstSource, ranges, true);
      } else {
        await api.copyToClipboard(clip.id);
      }
      notify(labels['clip.copiedToast']);
    } catch {
      notify(labels['clip.copyFailed']);
    }
  };

  const handleDeleteClip = async (clip: ClipRecord) => {
    const res = await api.deleteClip(clip.id);
    setAllKnownClips((prev) => prev.filter((c) => c.id !== clip.id));
    setUsedStorageBytes(res.usedStorageBytes);
    setWorkspaceTabs((prev) =>
      prev.map((item) => (item.selectedClip?.id === clip.id ? { ...item, selectedClip: null } : item)),
    );
    await reloadAllClips();
  };

  const handleDeleteClipsBatch = async (clipIds: string[]) => {
    const res = await api.deleteClipsBatch(clipIds);
    const idSet = new Set(clipIds);
    setAllKnownClips((prev) => prev.filter((c) => !idSet.has(c.id)));
    setUsedStorageBytes(res.usedStorageBytes);
    setWorkspaceTabs((prev) =>
      prev.map((item) => (item.selectedClip && idSet.has(item.selectedClip.id) ? { ...item, selectedClip: null } : item)),
    );
    await reloadAllClips();
    notify(`已將 ${res.deletedCount} 部影片移至最近刪除`);
  };

  const handleRestoreClip = async (clip: ClipRecord) => {
    const res = await api.restoreClip(clip.id);
    setUsedStorageBytes(res.usedStorageBytes);
    await reloadAllClips();
    notify(`已復原「${clip.title}」`);
  };

  const handleRestoreClipsBatch = async (clipIds: string[]) => {
    const res = await api.restoreClipsBatch(clipIds);
    setUsedStorageBytes(res.usedStorageBytes);
    await reloadAllClips();
    notify(`已復原 ${res.restoredCount} 部影片`);
  };

  const handlePermanentDeleteClip = async (clip: ClipRecord) => {
    const res = await api.permanentDeleteClip(clip.id);
    setUsedStorageBytes(res.usedStorageBytes);
    setWorkspaceTabs((prev) =>
      prev.map((item) => (item.selectedClip?.id === clip.id ? { ...item, selectedClip: null } : item)),
    );
    await reloadAllClips();
  };

  const handleNewWorkspaceTab = () => {
    if (workspaceTabs.length >= 8) {
      setActiveWorkspaceTabId(workspaceTabs[workspaceTabs.length - 1].id);
      return;
    }
    pauseAllMedia();
    const id = `tab-${nextWorkspaceTabSeq.current++}`;
    setWorkspaceTabs((prev) => [
      ...prev,
      { id, nav: 'library', selectedClip: null, selectedSessionKey: undefined },
    ]);
    setActiveWorkspaceTabId(id);
  };

  const handleOpenClipInNewTab = (clip: ClipRecord) => {
    pauseAllMedia();
    const existing = workspaceTabs.find((item) => item.nav === 'library' && item.selectedClip?.id === clip.id);
    if (existing) {
      setActiveWorkspaceTabId(existing.id);
      return;
    }
    const id = `tab-${nextWorkspaceTabSeq.current++}`;
    setWorkspaceTabs((prev) => [
      ...prev,
      { id, nav: 'library', selectedClip: clip, selectedSessionKey: undefined },
    ]);
    setActiveWorkspaceTabId(id);
  };

  const handleSelectWorkspaceTab = (id: string) => {
    if (id === activeWorkspaceTabId) return;
    pauseAllMedia();
    setActiveWorkspaceTabId(id);
  };

  const handleCloseWorkspaceTab = (id: string) => {
    if (id === activeWorkspaceTabId) {
      pauseAllMedia();
    }
    setWorkspaceTabs((prev) => {
      if (prev.length <= 1) {
        return [{ ...prev[0], nav: 'library', selectedClip: null, selectedSessionKey: undefined }];
      }
      const idx = prev.findIndex((item) => item.id === id);
      const nextTabs = prev.filter((item) => item.id !== id);
      if (activeWorkspaceTabId === id && nextTabs.length > 0) {
        const fallback = nextTabs[Math.min(idx, nextTabs.length - 1)];
        setActiveWorkspaceTabId(fallback.id);
      }
      return nextTabs;
    });
  };

  const handlePermanentDeleteClipsBatch = async (clipIds: string[]) => {
    const res = await api.permanentDeleteClipsBatch(clipIds);
    const idSet = new Set(clipIds);
    setWorkspaceTabs((prev) =>
      prev.map((item) => (item.selectedClip && idSet.has(item.selectedClip.id) ? { ...item, selectedClip: null } : item)),
    );
    setUsedStorageBytes(res.usedStorageBytes);
    await reloadAllClips();
    notify(`已永久刪除 ${res.deletedCount} 部影片`);
  };

  const handleEmptyTrash = async () => {
    const res = await api.emptyTrash();
    setUsedStorageBytes(res.usedStorageBytes);
    await reloadAllClips();
    notify(`已永久清空 ${res.deletedCount} 部最近刪除影片`);
  };

  if (!settings || !status) {
    return (
      <div className="h-full dpm-ambient-bg flex items-center justify-center text-xs text-[#9B9C9E]">
        正在載入 Owl.Rec...
      </div>
    );
  }

  const isSettingsTab =
    tab === 'settings-general' ||
    tab === 'settings-recording' ||
    tab === 'settings-storage' ||
    tab === 'settings-tft' ||
    tab === 'settings-system' ||
    tab === 'settings-about';
  const settingsSection: SettingsSection =
    tab === 'settings-recording'
      ? 'recording'
      : tab === 'settings-storage'
      ? 'storage'
      : tab === 'settings-tft'
      ? 'tft'
      : tab === 'settings-system'
      ? 'system'
      : tab === 'settings-about'
      ? 'about'
      : 'general';

  const titleBarLabels = labelsFor(settings.language);
  const titleBarTabs: TitleBarTabItem[] = workspaceTabs.map((item) => {
    if (item.nav === 'library') {
      if (item.selectedClip) {
        return {
          id: item.id,
          nav: item.nav,
          title: formatClipDisplayTitle(
            item.selectedClip,
            settings.language,
            titleBarLabels['library.victory'],
            titleBarLabels['library.defeat'],
          ),
          isClip: true,
        };
      }
      if (item.selectedSessionKey) {
        const rep = gameSessionRepresentative(
          allKnownClips.filter((clip) => !clip.deletedAtUtc && gameSessionKey(clip) === item.selectedSessionKey),
        );
        return {
          id: item.id,
          nav: item.nav,
          title: rep
            ? formatClipDisplayTitle(
                rep,
                settings.language,
                titleBarLabels['library.victory'],
                titleBarLabels['library.defeat'],
              )
            : titleBarLabels['nav.library'],
          isClip: true,
        };
      }
      return { id: item.id, nav: item.nav, title: titleBarLabels['nav.library'] };
    }
    const titleKey: Record<Exclude<NavTab, 'library'>, keyof typeof titleBarLabels> = {
      editor: 'nav.editor',
      games: 'nav.games',
      'settings-general': 'nav.general',
      'settings-recording': 'nav.recording',
      'settings-storage': 'nav.storage',
      'settings-tft': 'nav.plugins',
      'settings-system': 'nav.system',
      'settings-about': 'nav.about',
    };
    return { id: item.id, nav: item.nav, title: titleBarLabels[titleKey[item.nav]] };
  });

  return (
    <I18nProvider language={settings.language}>
      <div className="h-full flex flex-col dpm-ambient-bg text-[#E8E8E8] overflow-hidden relative">
        {/* Invisible 5px edge & corner resize zones (zero visible black border!) */}
        <div onMouseDown={() => void api.startWindowResize(10)} className="fixed left-0 top-2 bottom-2 w-1 cursor-ew-resize z-50" />
        <div onMouseDown={() => void api.startWindowResize(11)} className="fixed right-0 top-2 bottom-2 w-1 cursor-ew-resize z-50" />
        <div onMouseDown={() => void api.startWindowResize(12)} className="fixed top-0 left-2 right-2 h-1 cursor-ns-resize z-50" />
        <div onMouseDown={() => void api.startWindowResize(15)} className="fixed bottom-0 left-2 right-2 h-1 cursor-ns-resize z-50" />
        <div onMouseDown={() => void api.startWindowResize(13)} className="fixed top-0 left-0 w-2.5 h-2.5 cursor-nwse-resize z-50" />
        <div onMouseDown={() => void api.startWindowResize(14)} className="fixed top-0 right-0 w-2.5 h-2.5 cursor-nesw-resize z-50" />
        <div onMouseDown={() => void api.startWindowResize(16)} className="fixed bottom-0 left-0 w-2.5 h-2.5 cursor-nesw-resize z-50" />
        <div onMouseDown={() => void api.startWindowResize(17)} className="fixed bottom-0 right-0 w-2.5 h-2.5 cursor-nwse-resize z-50" />

        <TitleBar
          status={status}
          settings={settings}
          tabs={titleBarTabs}
          activeTabId={activeWorkspaceTabId}
          onSelectWorkspaceTab={handleSelectWorkspaceTab}
          onNewWorkspaceTab={handleNewWorkspaceTab}
          onCloseWorkspaceTab={handleCloseWorkspaceTab}
          onStartStandby={() => void api.startBuffer()}
          onStartScreenRec={() => void api.toggleRecording()}
          onTriggerReplayOrBookmark={() => void api.triggerReplayOrBookmark()}
          onStopRecorder={() => void api.stopRecorder()}
          onRequestClose={handleRequestClose}
          onOpenRecordingSettings={() => {
            setTab('settings-recording');
            setSelectedClip(null);
            setSelectedSessionKey(undefined);
            setRecordingSubTabResetTick((n) => n + 1);
          }}
        />

        <div className="flex-1 min-h-0 flex overflow-hidden">
          <Sidebar
            appVersion={appVersion}
            isLocalTestBuild={isLocalTestBuild}
            updateInfo={updateInfo}
            activeTab={tab}
            collapsed={sidebarCollapsed}
            onSelectTab={(t) => {
              if (t === 'settings-tft') refreshTftPluginStatus(false);
              setTab(t);
              setSelectedClip(null);
              setSelectedSessionKey(undefined);
            }}
            status={status}
            settings={settings}
            usedStorageBytes={usedStorageBytes}
          />

          {/* Interactive glowing divider to collapse/expand sidebar */}
          <SidebarDivider collapsed={sidebarCollapsed} onToggle={toggleSidebar} />

          <main className="flex-1 min-w-0 relative overflow-hidden flex flex-col">
            {status.lastError && (
              <div className="shrink-0 mx-6 mt-3 px-3.5 py-2 rounded-md dpm-glass neon-edge-left neon-edge-left--loss flex items-center gap-2 text-xs text-[#FCA5A5]">
                <AlertTriangle className="w-4 h-4 text-[#F03A38] shrink-0" />
                <span className="truncate">{status.lastError === 'WGC_WINDOW_UNAVAILABLE' || status.lastError === 'WGC_CAPTURE_FAILED'
                  || status.lastError === 'WGC_BORDERLESS_UNAVAILABLE'
                  ? labelsFor(settings.language)[status.lastError] : status.lastError}</span>
              </div>
            )}

            <div className="flex-1 min-h-0 overflow-hidden">
              <div
                key={`${activeWorkspaceTabId}:${tab === 'library' ? selectedClip ? `clip-${selectedClip.id}`
                  : selectedSessionClips.length ? `session-${selectedSessionKey}` : tab : tab}`}
                className="page-enter h-full w-full"
              >
                {tab === 'library' && detailClip ? (
                <ClipDetailPage
                  clip={detailClip}
                  tftFeaturesAvailable={tftFeaturesAvailable}
                  sessionClips={!selectedClip && selectedSessionClips.length > 1 ? selectedSessionClips : undefined}
                  selectionExports={selectionExports}
                  recentExports={allKnownClips.filter((item) =>
                    item.clipType === 'TrimmedExport' && !item.fileMissing && !item.deletedAtUtc)
                    .sort((a, b) => Date.parse(b.createdAtUtc) - Date.parse(a.createdAtUtc)).slice(0, 8)}
                  trashRetentionDays={settings.trashRetentionDays ?? 7}
                  mediaServerBaseUrl={mediaBaseUrl}
                  onBack={() => selectedClip ? setSelectedClip(null) : setSelectedSessionKey(undefined)}
                  onOpenClip={setSelectedClip}
                  onOpenClipInNewTab={handleOpenClipInNewTab}
                  onClipUpdated={(updated) => {
                    setSelectedClip((prev) => (prev && prev.id === updated.id ? updated : prev));
                    setAllKnownClips((prev) => prev.map((c) => (c.id === updated.id ? updated : c)));
                  }}
                  onDeleteClip={handleDeleteClip}
                  onDeleteClipsBatch={handleDeleteClipsBatch}
                  onSetFavoriteBatch={handleSetFavoriteBatch}
                  onNotify={notify}
                />
              ) : tab === 'library' ? (
                <LibraryPage
                  clips={clips}
                  tftSummariesEnabled={tftFeaturesAvailable && settings.tftAugmentReviewEnabled === true}
                  allKnownClips={allKnownClips}
                  trashedClipsCount={trashedClips.length}
                  trashRetentionDays={settings.trashRetentionDays ?? 7}
                  gameProfiles={settings.gameProfiles}
                  status={status}
                  mediaServerBaseUrl={mediaBaseUrl}
                  selectedGame={selectedGame}
                  selectedType={selectedType}
                  searchQuery={searchQuery}
                  focusSearchTick={focusSearchTick}
                  ffmpegDownloading={ffmpegDownloading}
                  onSelectGame={setSelectedGame}
                  onSelectType={setSelectedType}
                  onSearchChange={setSearchQuery}
                  onOpenClip={openLibraryClip}
                  onToggleFavorite={handleToggleFavorite}
                  onSetFavoriteBatch={handleSetFavoriteBatch}
                  onCopyFile={handleCopyFile}
                  onDeleteClip={handleDeleteClip}
                  onDeleteClipsBatch={handleDeleteClipsBatch}
                  onRestoreClip={(clip) => void handleRestoreClip(clip)}
                  onRestoreClipsBatch={handleRestoreClipsBatch}
                  onPermanentDeleteClip={(clip) => void handlePermanentDeleteClip(clip)}
                  onPermanentDeleteClipsBatch={handlePermanentDeleteClipsBatch}
                  onEmptyTrash={handleEmptyTrash}
                  onCheckFfmpeg={handleCheckFfmpeg}
                />
              ) : tab === 'editor' ? (
                <EditorPage
                  allClips={allKnownClips}
                  gameProfiles={settings.gameProfiles}
                  status={status}
                  mediaServerBaseUrl={mediaBaseUrl}
                  exportProgress={montageExportProgress}
                  onClipExported={(created) => {
                    setAllKnownClips((prev) => [created, ...prev.filter((c) => c.id !== created.id)]);
                    void reloadAllClips();
                  }}
                  onNotify={notify}
                />
              ) : tab === 'games' ? (
                <GamesPage
                  tftFeaturesAvailable={tftFeaturesAvailable}
                  onOpenTftSettings={tftFeaturesAvailable ? () => { refreshTftPluginStatus(false); setTab('settings-tft'); } : undefined}
                  settings={settings}
                  status={status}
                  darktideDiagnostics={darktideDiagnostics}
                  darktideLogsDir={darktideLogsDir}
                  darktideActiveLog={darktideActiveLog}
                  onSaveSettings={handleSaveSettings}
                />
              ) : isSettingsTab ? (
                <SettingsPage
                  section={settingsSection}
                  tftPluginStatus={tftPluginStatus}
                  onRefreshTftPluginStatus={refreshTftPluginStatus}
                  tftUpdates={tftUpdates}
                  recordingSubTabResetTick={recordingSubTabResetTick}
                  onOpenDisclaimer={() => setDisclaimerViewOpen(true)}
                  appVersion={appVersion}
                  settings={settings}
                  status={status}
                  monitors={monitors}
                  playbackDevices={playbackDevices}
                  recordingDevices={recordingDevices}
                  usedStorageBytes={usedStorageBytes}
                  ffmpegDownloading={ffmpegDownloading}
                  updateInfo={updateInfo}
                  checkingUpdates={checkingUpdates}
                  updateDownloading={updateDownloading}
                  pendingUpdateVersion={pendingUpdateVersion}
                  changelog={changelog}
                  loadingChangelog={loadingChangelog}
                  onSaveSettings={handleSaveSettings}
                  onResetSettingsSection={handleResetSettingsSection}
                  onNotify={notify}
                  onStorageMigrated={async () => {
                    const boot = await api.getBootstrap();
                    setSettings(boot.settings);
                    setUsedStorageBytes(boot.usedStorageBytes);
                    await reloadAllClips();
                  }}
                  onReprobeEncoders={async () => {
                    await api.reprobeEncoders();
                    const boot = await api.getBootstrap();
                    setStatus(boot.status);
                  }}
                  onCheckFfmpeg={handleCheckFfmpeg}
                  onCheckUpdates={handleCheckUpdates}
                  onInstallUpdate={handleInstallUpdate}
                  onApplyPendingRestart={handleApplyPendingRestart}
                  onRefreshChangelog={loadChangelog}
                />
              ) : null}
              </div>
            </div>
          </main>
        </div>

        <TftReviewToolUpdateNotice status={tftUpdates.status} pluginStatus={tftPluginStatus} onRestart={() => void tftUpdates.restart()} restartState={tftUpdates.restartState}
          showInstalled={settings.tftAugmentReviewEnabled === true && status?.state === 'Idle' && !status.activeGameId &&
            !status.activeGameName && !status.isManualRecording && !status.isSavingReplay && !selectedClip && !selectedSessionKey}
          visible={tab !== 'settings-tft' && settings.disclaimerAccepted && !disclaimerViewOpen && !closeModalOpen &&
            !updateReadyModalOpen}
          onOpen={() => {
            refreshTftPluginStatus(false);
            setTab('settings-tft');
            setSelectedClip(null);
            setSelectedSessionKey(undefined);
          }} />

        {bannerNotice && (
          <div className="modal-enter dpm-glass-modal fixed bottom-5 right-6 z-50 max-w-sm pointer-events-none px-4 py-2.5 rounded-lg border-l-[3px] border-l-[#C084FC] text-xs font-semibold text-white">
            {bannerNotice}
          </div>
        )}

        <CloseConfirmModal
          open={closeModalOpen}
          onCancel={() => setCloseModalOpen(false)}
          onConfirm={(action, remember) => void handleConfirmClose(action, remember)}
        />

        <UpdateReadyModal
          open={updateReadyModalOpen && Boolean(pendingUpdateVersion)}
          version={pendingUpdateVersion ?? ''}
          onLater={() => setUpdateReadyModalOpen(false)}
          onRestartNow={() => void handleApplyPendingRestart()}
        />

        <DisclaimerModal
          open={!settings.disclaimerAccepted}
          mode="accept"
          onAccept={() => {
            void handleSaveSettings({ ...settings, disclaimerAccepted: true });
          }}
          onDecline={() => void api.exitApp()}
        />

        <DisclaimerModal
          open={settings.disclaimerAccepted && disclaimerViewOpen}
          mode="view"
          onClose={() => setDisclaimerViewOpen(false)}
        />
      </div>
    </I18nProvider>
  );
}

export default App;
