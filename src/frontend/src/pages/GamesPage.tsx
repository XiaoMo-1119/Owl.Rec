import { useEffect, useMemo, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { Plus, Trash2, FileSearch, Terminal, Radio, ScanSearch, Search, Check, Loader2, X, ChevronDown, HardDrive, ChevronsRight, ChevronsDown, RefreshCw, ArrowUp, Sparkles, Clapperboard, Gamepad2, Keyboard, Ban, Lock } from 'lucide-react';
import { api } from '../api/bridge';
import { EditableNumberValue } from '../components/EditableNumberValue';
import { GameIcon } from '../components/GameIcon';
import { SelectDropdown } from '../components/SelectDropdown';
import { useI18n, type TranslationKey } from '../i18n';
import type {
  AppSettings,
  DarktideDiagnosticEntry,
  DiscoveredGame,
  DriveOption,
  GameProfile,
  RecordingMode,
  RecorderStatusSnapshot,
} from '../types/models';

interface GamesPageProps {
  settings: AppSettings;
  status: RecorderStatusSnapshot;
  darktideDiagnostics: DarktideDiagnosticEntry[];
  darktideLogsDir: string;
  darktideActiveLog?: string | null;
  tftFeaturesAvailable: boolean;
  onOpenTftSettings?: () => void;
  onSaveSettings: (next: AppSettings | ((prev: AppSettings) => AppSettings)) => Promise<void>;
}

const MODE_VISUALS: Record<
  RecordingMode,
  {
    icon: typeof Sparkles;
    activeCard: string;
    activeIcon: string;
    activeDot: string;
    activeDesc: string;
  }
> = {
  ReplayBufferAndHighlights: {
    icon: Sparkles,
    activeCard:
      'bg-[#FFD47D]/[0.11] border-[#FFD47D]/65 text-white shadow-[0_0_18px_rgba(255,212,125,0.2),inset_0_1px_0_rgba(255,212,125,0.28)]',
    activeIcon: 'text-[#FFD47D]',
    activeDot: 'bg-[#FFD47D] shadow-[0_0_8px_rgba(255,212,125,0.9)]',
    activeDesc: 'text-[#ECE2C8]/90',
  },
  FullMatch: {
    icon: Clapperboard,
    activeCard:
      'bg-[#82DBF7]/[0.11] border-[#82DBF7]/65 text-white shadow-[0_0_18px_rgba(130,219,247,0.2),inset_0_1px_0_rgba(130,219,247,0.28)]',
    activeIcon: 'text-[#82DBF7]',
    activeDot: 'bg-[#82DBF7] shadow-[0_0_8px_rgba(130,219,247,0.9)]',
    activeDesc: 'text-[#D0ECF6]/90',
  },
  FullGame: {
    icon: Gamepad2,
    activeCard:
      'bg-[#A6B0F2]/[0.14] border-[#A6B0F2]/70 text-white shadow-[0_0_18px_rgba(166,176,242,0.22),inset_0_1px_0_rgba(166,176,242,0.28)]',
    activeIcon: 'text-[#A6B0F2]',
    activeDot: 'bg-[#A6B0F2] shadow-[0_0_8px_rgba(166,176,242,0.9)]',
    activeDesc: 'text-[#DDE1FA]/90',
  },
  ManualOnly: {
    icon: Keyboard,
    activeCard:
      'bg-[#4AC97E]/[0.11] border-[#4AC97E]/65 text-white shadow-[0_0_18px_rgba(74,201,126,0.2),inset_0_1px_0_rgba(74,201,126,0.28)]',
    activeIcon: 'text-[#4AC97E]',
    activeDot: 'bg-[#4AC97E] shadow-[0_0_8px_rgba(74,201,126,0.9)]',
    activeDesc: 'text-[#CEEEDB]/90',
  },
  Disabled: {
    icon: Ban,
    activeCard:
      'bg-[#F03A38]/[0.11] border-[#F03A38]/55 text-[#FEE2E2] shadow-[0_0_16px_rgba(240,58,56,0.18),inset_0_1px_0_rgba(240,58,56,0.24)]',
    activeIcon: 'text-[#F87171]',
    activeDot: 'bg-[#F03A38] shadow-[0_0_8px_rgba(240,58,56,0.85)]',
    activeDesc: 'text-[#FCA5A5]/80',
  },
};

const EVENT_RULES: Record<string, readonly (readonly [keyof GameProfile['eventFilter'], TranslationKey])[] | undefined> = {
  lol: [
    ['recordKills', 'games.evt.kills'],
    ['recordDeaths', 'games.evt.deaths'],
    ['recordAssists', 'games.evt.assists'],
    ['recordVictory', 'games.evt.victory'],
    ['recordObjectives', 'games.evt.epicMonsters'],
  ],
  tft: [
    ['recordMultikills', 'games.tft.multikills'],
    ['recordAssists', 'games.tft.assists'],
    ['recordKills', 'games.tft.kills'],
    ['recordDeaths', 'games.tft.deaths'],
    ['recordObjectives', 'games.tft.objectives'],
  ],
  riot_valorant: [
    ['recordKills', 'games.val.kills'],
    ['recordDeaths', 'games.val.deaths'],
    ['recordObjectives', 'games.val.objectives'],
  ],
  riot_lor: [
    ['recordKills', 'games.lor.kills'],
    ['recordDeaths', 'games.lor.deaths'],
    ['recordMultikills', 'games.lor.multikills'],
    ['recordObjectives', 'games.lor.objectives'],
  ],
  apex_legends: [
    ['recordKills', 'games.apex.kills'],
    ['recordDeaths', 'games.apex.deaths'],
    ['recordAssists', 'games.apex.assists'],
    ['recordMultikills', 'games.apex.multikills'],
    ['recordObjectives', 'games.apex.objectives'],
  ],
  overwatch2: [
    ['recordKills', 'games.ow2.kills'],
    ['recordDeaths', 'games.ow2.deaths'],
    ['recordAssists', 'games.ow2.assists'],
    ['recordMultikills', 'games.ow2.multikills'],
    ['recordObjectives', 'games.ow2.objectives'],
  ],
  cs2: [
    ['recordKills', 'games.cs2.kills'],
    ['recordDeaths', 'games.cs2.deaths'],
    ['recordAssists', 'games.cs2.assists'],
    ['recordMultikills', 'games.cs2.multikills'],
    ['recordObjectives', 'games.cs2.objectives'],
  ],
  pubg: [
    ['recordKills', 'games.pubg.kills'],
    ['recordDeaths', 'games.pubg.deaths'],
    ['recordAssists', 'games.pubg.assists'],
    ['recordMultikills', 'games.pubg.multikills'],
    ['recordObjectives', 'games.pubg.objectives'],
  ],
  r6_siege: [
    ['recordKills', 'games.r6.kills'],
    ['recordDeaths', 'games.r6.deaths'],
    ['recordAssists', 'games.r6.assists'],
    ['recordMultikills', 'games.r6.multikills'],
    ['recordObjectives', 'games.r6.objectives'],
  ],
};

export function GamesPage({
  settings,
  status,
  darktideDiagnostics,
  darktideLogsDir,
  darktideActiveLog,
  tftFeaturesAvailable,
  onOpenTftSettings,
  onSaveSettings,
}: GamesPageProps) {
  const { t } = useI18n();
  const [testLogs, setTestLogs] = useState<{ file: string; entries: DarktideDiagnosticEntry[] } | null>(null);

  const modeOptions: { value: RecordingMode; label: string; desc: string }[] = [
    { value: 'ReplayBufferAndHighlights', label: t('games.mode.highlights'), desc: t('games.mode.highlightsDesc') },
    { value: 'FullMatch', label: t('games.mode.fullMatch'), desc: t('games.mode.fullMatchDesc') },
    { value: 'FullGame', label: t('games.mode.fullGame'), desc: t('games.mode.fullGameDesc') },
    { value: 'ManualOnly', label: t('games.mode.manualOnly'), desc: t('games.mode.manualOnlyDesc') },
    { value: 'Disabled', label: t('games.mode.disabled'), desc: t('games.mode.disabledDesc') },
  ];

  const [scanMenuOpen, setScanMenuOpen] = useState(false);
  const [scanMenuPos, setScanMenuPos] = useState<{ top: number; left: number }>({ top: 0, left: 0 });
  const scanBtnRef = useRef<HTMLButtonElement>(null);
  const scanMenuRef = useRef<HTMLDivElement>(null);

  const [profileSearch, setProfileSearch] = useState('');
  const [jumpBarCollapsed, setJumpBarCollapsed] = useState(true);
  const [highlightedGameId, setHighlightedGameId] = useState<string | null>(null);
  const [showScrollTop, setShowScrollTop] = useState(false);
  const scrollContainerRef = useRef<HTMLDivElement>(null);
  const cardRefs = useRef<Record<string, HTMLDivElement | null>>({});

  const [scanModalOpen, setScanModalOpen] = useState(false);
  const [scanPlatform, setScanPlatform] = useState<'Steam' | 'Riot'>('Steam');
  const [drives, setDrives] = useState<DriveOption[]>([]);
  const [selectedDrive, setSelectedDrive] = useState<string>('ALL');
  const [scanningLibrary, setScanningLibrary] = useState(false);
  const [discoveredGames, setDiscoveredGames] = useState<DiscoveredGame[]>([]);
  const [gameFilter, setGameFilter] = useState('');
  const [pickedGameIds, setPickedGameIds] = useState<Set<string>>(() => new Set());
  const scanSeqRef = useRef(0);

  useEffect(() => {
    if (!scanMenuOpen) return;
    const onOutsideClick = (e: MouseEvent) => {
      const target = e.target as Node;
      if (scanBtnRef.current?.contains(target) || scanMenuRef.current?.contains(target)) {
        return;
      }
      setScanMenuOpen(false);
    };
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setScanMenuOpen(false);
    };
    const onScrollOrResize = (e: Event) => {
      if (e.target instanceof Node && scanMenuRef.current?.contains(e.target)) {
        return;
      }
      setScanMenuOpen(false);
    };
    window.addEventListener('mousedown', onOutsideClick);
    window.addEventListener('keydown', onKeyDown);
    window.addEventListener('scroll', onScrollOrResize, true);
    window.addEventListener('resize', onScrollOrResize);
    return () => {
      window.removeEventListener('mousedown', onOutsideClick);
      window.removeEventListener('keydown', onKeyDown);
      window.removeEventListener('scroll', onScrollOrResize, true);
      window.removeEventListener('resize', onScrollOrResize);
    };
  }, [scanMenuOpen]);

  const updateProfile = (gameId: string, updater: (p: GameProfile) => GameProfile) => {
    void onSaveSettings((prev) => ({
      ...prev,
      gameProfiles: prev.gameProfiles.map((p) => (p.gameId === gameId ? updater(p) : p)),
    }));
  };

  const handleAddCustomGame = async () => {
    const exePath = await api.pickExe();
    if (!exePath) return;

    const fileName = exePath.split(/[/\\]/).pop() ?? 'Game.exe';
    const baseName = fileName.replace(/\.exe$/i, '');
    const lowerBase = baseName.toLowerCase();
    const canonical =
      lowerBase === 'league of legends'
        ? { id: 'lol', name: '英雄聯盟', procs: [baseName], supportsAuto: true }
        : lowerBase === 'tftclient-win64-shipping'
        ? { id: 'tft', name: '聯盟戰棋', procs: [baseName], supportsAuto: true }
        : lowerBase === 'valorant-win64-shipping'
        ? { id: 'riot_valorant', name: '特戰英豪 (VALORANT)', procs: [baseName], supportsAuto: true }
        : lowerBase === 'lor'
        ? { id: 'riot_lor', name: '符文大地傳說 (LoR)', procs: ['LoR'], supportsAuto: true }
        : lowerBase === 'r5apex' || lowerBase === 'r5apex_dx12'
        ? { id: 'apex_legends', name: 'Apex Legends', procs: ['r5apex', 'r5apex_dx12'], supportsAuto: true }
        : lowerBase === 'overwatch'
        ? { id: 'overwatch2', name: '鬥陣特攻 2 (Overwatch 2)', procs: ['Overwatch'], supportsAuto: true }
        : lowerBase === 'cs2'
        ? { id: 'cs2', name: 'Counter-Strike 2', procs: ['cs2'], supportsAuto: true }
        : lowerBase === 'tslgame'
        ? { id: 'pubg', name: 'PUBG: BATTLEGROUNDS', procs: ['TslGame'], supportsAuto: true }
        : lowerBase === 'rainbowsix' || lowerBase === 'rainbowsix_dx11' || lowerBase === 'rainbowsix_vulkan'
        ? { id: 'r6_siege', name: 'Rainbow Six Siege', procs: ['RainbowSix', 'RainbowSix_DX11', 'RainbowSix_Vulkan'], supportsAuto: true }
        : null;

    if (canonical) {
      const existing = settings.gameProfiles.find((g) => g.gameId.toLowerCase() === canonical.id);
      if (existing) {
        await onSaveSettings((prev) => ({
          ...prev,
          gameProfiles: prev.gameProfiles.map((g) =>
            g.gameId === existing.gameId
              ? {
                  ...g,
                  executablePath: exePath,
                  processNames: Array.from(new Set([...g.processNames, ...canonical.procs])),
                }
              : g
          ),
        }));
        return;
      }
    }

    const id = canonical ? canonical.id : `custom_${baseName.toLowerCase().replace(/[^a-z0-9]/g, '_')}_${Date.now().toString(36)}`;

    const newProfile: GameProfile = {
      gameId: id,
      displayName: canonical ? canonical.name : baseName,
      processNames: canonical ? canonical.procs : [baseName],
      recordingMode: canonical?.id === 'riot_valorant' ? 'FullMatch' : canonical?.supportsAuto ? 'ReplayBufferAndHighlights' : 'FullGame',
      isBuiltIn: false,
      modeConfirmed: false,
      eventFilter: {
        recordKills: true,
        recordDeaths: true,
        recordAssists: true,
        recordMultikills: true,
        recordVictory: true,
        recordObjectives: true,
      },
      preRollSeconds: 30,
      postRollSeconds: 8,
      executablePath: exePath,
    };

    await onSaveSettings((prev) => ({
      ...prev,
      gameProfiles: [...prev.gameProfiles, newProfile],
    }));
  };

  const runLibraryScan = async (platform: 'Steam' | 'Riot', drive: string, refreshDrives = false) => {
    const seq = ++scanSeqRef.current;
    setScanningLibrary(true);
    setPickedGameIds(new Set());
    try {
      let effectiveDrive = drive;
      if (refreshDrives) {
        const driveList = await api.getDrives();
        if (seq !== scanSeqRef.current) return;
        setDrives(driveList);
        if (effectiveDrive !== 'ALL' && !driveList.some((d) => d.root.toLowerCase() === effectiveDrive.toLowerCase())) {
          effectiveDrive = 'ALL';
          setSelectedDrive('ALL');
        }
      }
      const found = await api.scanGameLibrary(platform, effectiveDrive === 'ALL' ? undefined : [effectiveDrive]);
      if (seq !== scanSeqRef.current) return;
      setDiscoveredGames(found);
    } finally {
      if (seq === scanSeqRef.current) {
        setScanningLibrary(false);
      }
    }
  };

  const handleOpenLibraryScan = (platform: 'Steam' | 'Riot') => {
    setScanMenuOpen(false);
    setScanPlatform(platform);
    setSelectedDrive('ALL');
    setGameFilter('');
    setScanModalOpen(true);
    void runLibraryScan(platform, 'ALL', true);
  };

  const handlePlatformSwitch = (nextPlatform: 'Steam' | 'Riot') => {
    setScanPlatform(nextPlatform);
    void runLibraryScan(nextPlatform, selectedDrive);
  };

  const handleDriveChange = (nextDrive: string) => {
    setSelectedDrive(nextDrive);
    void runLibraryScan(scanPlatform, nextDrive);
  };

  const handleRefreshLibraryScan = () => {
    if (scanningLibrary) return;
    void runLibraryScan(scanPlatform, selectedDrive, true);
  };

  const filteredDiscoveredGames = useMemo(() => {
    const q = gameFilter.trim().toLowerCase();
    if (!q) return discoveredGames;
    return discoveredGames.filter(
      (g) => g.name.toLowerCase().includes(q) || g.processName.toLowerCase().includes(q)
    );
  }, [discoveredGames, gameFilter]);

  const selectableGames = useMemo(
    () => filteredDiscoveredGames.filter((g) => !g.alreadyAdded),
    [filteredDiscoveredGames]
  );

  const isAllSelectablePicked =
    selectableGames.length > 0 && selectableGames.every((g) => pickedGameIds.has(g.gameId));

  const handleTogglePickAll = () => {
    if (isAllSelectablePicked) {
      setPickedGameIds(new Set());
    } else {
      setPickedGameIds(new Set(selectableGames.map((g) => g.gameId)));
    }
  };

  const handleToggleGamePick = (gameId: string, alreadyAdded: boolean) => {
    if (alreadyAdded) return;
    setPickedGameIds((prev) => {
      const next = new Set(prev);
      if (next.has(gameId)) next.delete(gameId);
      else next.add(gameId);
      return next;
    });
  };

  const handleAddSelectedGames = async () => {
    const toAdd = discoveredGames.filter((g) => pickedGameIds.has(g.gameId) && !g.alreadyAdded);
    if (toAdd.length === 0) {
      setScanModalOpen(false);
      return;
    }

    const addedProfiles: GameProfile[] = toAdd.map((g) => {
      const isLol = g.gameId === 'lol';
      const isTft = g.gameId === 'tft';
      const isVal = g.gameId === 'riot_valorant';
      const isLor = g.gameId === 'riot_lor';
      const isApex = g.gameId === 'apex_legends';
      const isOw2 = g.gameId === 'overwatch2';
      const isCs2 = g.gameId === 'cs2';
      const isPubg = g.gameId === 'pubg';
      const isR6 = g.gameId === 'r6_siege';
      const isDarktide = g.gameId === 'darktide';
      const supportsAuto = isLol || isTft || isVal || isLor || isApex || isOw2 || isCs2 || isPubg || isR6;
      return {
        gameId: g.gameId,
        displayName: isLol
          ? '英雄聯盟'
          : isTft
          ? '聯盟戰棋'
          : isVal
          ? '特戰英豪 (VALORANT)'
          : isLor
          ? '符文大地傳說 (LoR)'
          : isApex
          ? 'Apex Legends'
          : isOw2
          ? '鬥陣特攻 2 (Overwatch 2)'
          : isCs2
          ? 'Counter-Strike 2'
          : isPubg
          ? 'PUBG: BATTLEGROUNDS'
          : isR6
          ? 'Rainbow Six Siege'
          : g.name,
        processNames: isApex
          ? ['r5apex', 'r5apex_dx12']
          : isR6
          ? ['RainbowSix', 'RainbowSix_DX11', 'RainbowSix_Vulkan']
          : [g.processName],
        recordingMode: isVal || isDarktide ? 'FullMatch' : supportsAuto ? 'ReplayBufferAndHighlights' : 'FullGame',
        isBuiltIn: false,
        modeConfirmed: false,
        eventFilter: {
          recordKills: true,
          recordDeaths: true,
          recordAssists: true,
          recordMultikills: true,
          recordVictory: true,
          recordObjectives: true,
        },
        preRollSeconds: 30,
        postRollSeconds: isDarktide ? 10 : 8,
        executablePath: g.executablePath,
      };
    });

    await onSaveSettings((prev) => {
      const existingIds = new Set(prev.gameProfiles.map((p) => p.gameId.toLowerCase()));
      return {
        ...prev,
        gameProfiles: [
          ...prev.gameProfiles,
          ...addedProfiles.filter((ap) => !existingIds.has(ap.gameId.toLowerCase())),
        ],
      };
    });
    setScanModalOpen(false);
  };

  const handleRemoveCustom = (gameId: string) => {
    void onSaveSettings((prev) => ({
      ...prev,
      gameProfiles: prev.gameProfiles.filter((g) => g.gameId !== gameId),
    }));
  };

  const handleTestDarktideLog = async () => {
    const res = await api.testDarktideLog();
    if (res) {
      setTestLogs(res);
    }
  };

  const filteredProfiles = useMemo(() => {
    const q = profileSearch.trim().toLowerCase();
    const matches = !q ? [...settings.gameProfiles] : settings.gameProfiles.filter(
      (p) =>
        p.displayName.toLowerCase().includes(q) ||
        p.gameId.toLowerCase().includes(q) ||
        p.processNames.some((proc) => proc.toLowerCase().includes(q))
    );
    const lastOpened = (profile: GameProfile) => Date.parse(profile.lastOpenedUtc ?? '') || 0;
    const isGeneric = (profile: GameProfile) => profile.gameId.toLowerCase() === 'generic';
    return matches.sort((a, b) =>
      Number(isGeneric(b)) - Number(isGeneric(a)) || lastOpened(b) - lastOpened(a)
    );
  }, [settings.gameProfiles, profileSearch]);

  const handleJumpToGame = (gameId: string) => {
    setHighlightedGameId(gameId);
    const el = cardRefs.current[gameId];
    if (el) {
      el.scrollIntoView({ behavior: 'smooth', block: 'start' });
    }
    window.setTimeout(() => {
      setHighlightedGameId((cur) => (cur === gameId ? null : cur));
    }, 1400);
  };

  return (
    <div className="relative h-full overflow-hidden">
      {/* Floating top-right action buttons only (matching bottom-right scroll-to-top aesthetic) */}
      <div className="absolute top-4 right-7 z-30 flex items-center gap-2 p-1.5 rounded-xl bg-[#101524]/82 backdrop-blur-xl border border-white/[0.12] shadow-[0_6px_22px_rgba(0,0,0,0.55),0_0_16px_rgba(130,219,247,0.16)]">
        <div className="relative">
          <button
            ref={scanBtnRef}
            onClick={() => {
              if (!scanMenuOpen && scanBtnRef.current) {
                const rect = scanBtnRef.current.getBoundingClientRect();
                const left = Math.max(8, Math.min(rect.right - 176, window.innerWidth - 184));
                setScanMenuPos({ top: rect.bottom + 6, left });
              }
              setScanMenuOpen((o) => !o);
            }}
            className="btn-press flex items-center gap-1.5 px-3 py-1.5 rounded-lg bg-white/[0.06] hover:bg-white/[0.11] border border-[#82DBF7]/35 text-[#82DBF7] text-xs font-semibold cursor-pointer"
          >
            <ScanSearch className="w-3.5 h-3.5" />
            <span>{t('games.scanSteam')}</span>
            <ChevronDown className={`w-3.5 h-3.5 transition-transform duration-150 ${scanMenuOpen ? 'rotate-180' : ''}`} />
          </button>

          {scanMenuOpen &&
            createPortal(
              <div
                ref={scanMenuRef}
                style={{
                  position: 'fixed',
                  top: scanMenuPos.top,
                  left: scanMenuPos.left,
                  zIndex: 9999,
                  transformOrigin: 'top right',
                }}
                className="modal-enter dpm-glass-popover w-44 rounded-md py-1"
              >
                <button
                  onClick={() => void handleOpenLibraryScan('Steam')}
                  className="w-full px-3 py-2 text-left text-xs text-[#E8E8E8] hover:bg-white/[0.08] hover:text-white flex items-center justify-between cursor-pointer"
                >
                  <span className="font-semibold">Steam</span>
                  <span className="text-[10px] font-mono-stats text-[#82DBF7]">SteamLibrary</span>
                </button>
                <button
                  onClick={() => void handleOpenLibraryScan('Riot')}
                  className="w-full px-3 py-2 text-left text-xs text-[#E8E8E8] hover:bg-white/[0.08] hover:text-white flex items-center justify-between cursor-pointer"
                >
                  <span className="font-semibold">Riot</span>
                  <span className="text-[10px] font-mono-stats text-[#FF727C]">{t('games.scanRiot')}</span>
                </button>
              </div>,
              document.body
            )}
        </div>

        <button
          onClick={handleAddCustomGame}
          className="btn-press dpm-gold-cta flex items-center gap-1.5 px-3 py-1.5 rounded-lg text-xs font-bold cursor-pointer"
        >
          <Plus className="w-3.5 h-3.5" />
          {t('games.addCustom')}
        </button>
      </div>

      {/* Scrollable Game Rules Body */}
      <div
        ref={scrollContainerRef}
        onScroll={(e) => setShowScrollTop(e.currentTarget.scrollTop > 140)}
        className="h-full overflow-y-auto px-6 py-5 pb-16"
      >
        <div className="max-w-5xl mx-auto space-y-5">
          <div className="sm:pr-64">
            <h1 className="text-base font-bold text-white">{t('games.title')}</h1>
          </div>

      <label className="dpm-glass card-hover-lift rounded-md px-4 py-3 flex items-center justify-between cursor-pointer">
        <div>
          <p className="text-xs font-semibold text-white">{t('games.autoFullscreen')}</p>
          <p className="text-[11px] text-[#9B9C9E]">{t('games.autoFullscreenDesc')}</p>
        </div>
        <input
          type="checkbox"
          checked={settings.autoDetectFullscreenGames}
          onChange={(e) => {
            const checked = e.target.checked;
            void onSaveSettings((prev) => ({ ...prev, autoDetectFullscreenGames: checked }));
          }}
          className="w-4 h-4 accent-[#A6B0F2] cursor-pointer"
        />
      </label>

      {/* Search Row Right-Aligned Above Quick-Jump Pill Bar */}
      <div className="flex justify-end">
        <div className="relative w-64">
          <Search className="w-3.5 h-3.5 text-[#686B6E] absolute left-2.5 top-1/2 -translate-y-1/2 pointer-events-none" />
          <input
            type="text"
            value={profileSearch}
            onChange={(e) => setProfileSearch(e.target.value)}
            placeholder={t('games.searchPlaceholder')}
            className="w-full h-8 pl-8 pr-7 rounded-md bg-[#0A0D16]/75 border border-white/[0.1] focus:border-[#A6B0F2]/60 focus:outline-none text-xs text-white placeholder:text-[#686B6E] transition-colors"
          />
          {profileSearch && (
            <button
              type="button"
              onClick={() => setProfileSearch('')}
              className="absolute right-2 top-1/2 -translate-y-1/2 text-[#9B9C9E] hover:text-white cursor-pointer"
            >
              <X className="w-3.5 h-3.5" />
            </button>
          )}
        </div>
      </div>

      {/* Settings-style Quick-Jump Game Pill Bar with Far-Right Collapse Toggle */}
      <div className="dpm-glass rounded-lg p-1.5 flex items-start gap-1.5">
        {/* Game Quick-Jump Pills (1-row horizontal scroll when collapsed, full wrap when expanded) */}
        <div
          className={`flex-1 min-w-0 flex items-center gap-1 ${
            jumpBarCollapsed ? 'flex-nowrap overflow-x-auto pb-0.5' : 'flex-wrap'
          }`}
        >
          {filteredProfiles.map((profile) => {
            const active = highlightedGameId === profile.gameId;
            return (
              <button
                key={`jump_${profile.gameId}`}
                type="button"
                onClick={() => handleJumpToGame(profile.gameId)}
                data-owl-tip={profile.displayName}
                aria-label={profile.displayName}
                className={`btn-press shrink-0 flex size-8 items-center justify-center rounded cursor-pointer ${
                  active
                    ? 'bg-[#A6B0F2]/22 text-white border border-[#A6B0F2]/50 shadow-[0_0_12px_rgba(166,176,242,0.25)]'
                    : 'text-[#CDCECF] hover:text-white hover:bg-white/[0.06] border border-transparent'
                }`}
              >
                <GameIcon gameId={profile.gameId} size={22} />
              </button>
            );
          })}
        </div>

        {/* Far-right Single-Row Collapse / Expand Toggle */}
        <button
          type="button"
          onClick={() => setJumpBarCollapsed((c) => !c)}
          data-owl-tip={jumpBarCollapsed ? t('games.expandBar') : t('games.collapseBar')} aria-label={jumpBarCollapsed ? t('games.expandBar') : t('games.collapseBar')}
          aria-expanded={!jumpBarCollapsed}
          className={`btn-press shrink-0 h-8 w-8 rounded flex items-center justify-center border cursor-pointer ${
            !jumpBarCollapsed
              ? 'bg-[#A6B0F2]/20 border-[#A6B0F2]/45 text-[#A6B0F2]'
              : 'bg-white/[0.04] hover:bg-white/[0.09] border-white/[0.09] text-[#9B9C9E] hover:text-white'
          }`}
        >
          {jumpBarCollapsed ? <ChevronsRight className="w-4 h-4" /> : <ChevronsDown className="w-4 h-4" />}
        </button>
      </div>

      <div className="space-y-3">
        {filteredProfiles.length === 0 ? (
          <div className="dpm-glass rounded-md p-8 text-center text-xs text-[#9B9C9E]">
            {t('games.noMatch')}
          </div>
        ) : (
        filteredProfiles.map((profile) => {
          const gid = profile.gameId.toLowerCase();
          const eventItems = Object.hasOwn(EVENT_RULES, gid) ? EVENT_RULES[gid] ?? [] : [];
          const hasRichEvents = eventItems.length > 0;
          const isHighlighted = highlightedGameId === profile.gameId;
          const neonEdge =
            gid === 'lol' || gid === 'tft' || gid === 'cs2' || gid === 'pubg'
              ? 'neon-edge-left--gold'
              : gid === 'riot_valorant' || gid === 'apex_legends'
              ? 'neon-edge-left--loss'
              : gid === 'darktide' || gid === 'riot_lor' || gid === 'r6_siege'
              ? 'neon-edge-left--cyan'
              : gid === 'overwatch2'
              ? 'neon-edge-left--gold'
              : 'neon-edge-left--purple';
          return (
            <div
              key={profile.gameId}
              ref={(el) => {
                cardRefs.current[profile.gameId] = el;
              }}
              className={`dpm-glass card-hover-lift neon-edge-left ${neonEdge} rounded-md p-4 space-y-3.5 transition-shadow duration-300 ${
                isHighlighted ? 'ring-1 ring-[#A6B0F2]/70 shadow-[0_0_24px_rgba(166,176,242,0.22)]' : ''
              }`}
            >
              <div className="flex items-start justify-between gap-4">
                <div className="flex items-center gap-2.5 flex-wrap">
                  <GameIcon gameId={profile.gameId} size={gid === 'generic' ? 26 : 20} />
                  <h2 className="text-sm font-bold text-white">{profile.displayName}</h2>
                  {gid === 'lol' && (
                    <span className="px-1.5 py-0.5 rounded bg-[#4AC97E]/15 text-[#4AC97E] border border-[#4AC97E]/30 text-[10px] font-mono-stats font-semibold">
                      Live Client API :2999
                    </span>
                  )}
                  {gid === 'tft' && (
                    <span className="px-1.5 py-0.5 rounded bg-[#FFD47D]/15 text-[#FFD47D] border border-[#FFD47D]/30 text-[10px] font-mono-stats font-semibold">
                      Live Client :2999 + HUD OCR
                    </span>
                  )}
                  {gid === 'riot_valorant' && (
                    <span className="px-1.5 py-0.5 rounded bg-[#F03A38]/15 text-[#FCA5A5] border border-[#F03A38]/30 text-[10px] font-mono-stats font-semibold">
                      Riot Lockfile + Presence
                    </span>
                  )}
                  {gid === 'riot_lor' && (
                    <span className="px-1.5 py-0.5 rounded bg-[#82DBF7]/15 text-[#82DBF7] border border-[#82DBF7]/30 text-[10px] font-mono-stats font-semibold">
                      Local Client API :21337
                    </span>
                  )}
                  {gid === 'apex_legends' && (
                    <span className="px-1.5 py-0.5 rounded bg-[#EF4444]/15 text-[#FCA5A5] border border-[#EF4444]/30 text-[10px] font-mono-stats font-semibold">
                      HUD OCR + Live API
                    </span>
                  )}
                  {gid === 'overwatch2' && (
                    <span className="px-1.5 py-0.5 rounded bg-[#FB923C]/15 text-[#FDBA74] border border-[#FB923C]/30 text-[10px] font-mono-stats font-semibold">
                      HUD OCR + Workshop
                    </span>
                  )}
                  {gid === 'cs2' && (
                    <span className="px-1.5 py-0.5 rounded bg-[#F59E0B]/15 text-[#FBBF24] border border-[#F59E0B]/30 text-[10px] font-mono-stats font-semibold">
                      Valve GSI + HUD OCR
                    </span>
                  )}
                  {gid === 'pubg' && (
                    <span className="px-1.5 py-0.5 rounded bg-[#FACC15]/15 text-[#FEF08A] border border-[#FACC15]/30 text-[10px] font-mono-stats font-semibold">
                      HUD OCR
                    </span>
                  )}
                  {gid === 'r6_siege' && (
                    <span className="px-1.5 py-0.5 rounded bg-[#38BDF8]/15 text-[#7DD3FC] border border-[#38BDF8]/30 text-[10px] font-mono-stats font-semibold">
                      HUD OCR
                    </span>
                  )}
                  {gid === 'darktide' && (
                    <span className="px-1.5 py-0.5 rounded bg-[#82DBF7]/15 text-[#82DBF7] border border-[#82DBF7]/30 text-[10px] font-mono-stats font-semibold">
                      console_logs
                    </span>
                  )}
                  <span className="text-[11px] font-mono-stats text-[#686B6E]">
                    {profile.processNames.length > 0 ? profile.processNames.join(', ') : t('games.fullscreenAuto')}
                  </span>
                </div>

                {!profile.isBuiltIn && (
                  <button
                    onClick={() => handleRemoveCustom(profile.gameId)}
                    className="btn-press p-1.5 rounded hover:bg-[#F03A38]/15 text-[#9B9C9E] hover:text-[#F03A38] cursor-pointer"
                  >
                    <Trash2 className="w-4 h-4" />
                  </button>
                )}
              </div>

              <div className="max-w-full min-w-0 overflow-x-auto p-0.5 -m-0.5" data-testid="recording-mode-scroll">
              <div className={gid === 'riot_valorant' ? "grid min-w-[32rem] grid-cols-4 gap-2" : "grid min-w-[40rem] grid-cols-5 gap-2"} data-testid="recording-mode-row">
                {modeOptions.filter(({ value }) => gid !== 'riot_valorant' || value !== 'ReplayBufferAndHighlights').map((opt) => {
                  const hasMatchBoundaries = (hasRichEvents || gid === 'darktide') && !['apex_legends', 'pubg', 'r6_siege'].includes(gid);
                  const tftFullGameUnsupported = gid === 'tft' && opt.value === 'FullGame';
                  const unsupported = tftFullGameUnsupported ||
                    (opt.value === 'ReplayBufferAndHighlights' && !hasRichEvents && gid !== 'tft') ||
                    (opt.value === 'FullMatch' && !hasMatchBoundaries);
                  const active = (profile.recordingMode === opt.value ||
                    (gid === 'riot_valorant' && opt.value === 'FullMatch' && profile.recordingMode === 'ReplayBufferAndHighlights')) && !unsupported;
                  const visual = MODE_VISUALS[opt.value];
                  const ModeIcon = unsupported ? Lock : visual.icon;
                  const unsupportedTip = tftFullGameUnsupported ? t('games.tft.fullGameUnsupported') :
                    opt.value === 'ReplayBufferAndHighlights'
                      ? t('games.mode.highlightsUnsupported')
                      : t('games.mode.fullMatchUnsupported');
                  return (
                    <button
                      key={opt.value}
                      type="button"
                      disabled={unsupported}
                      aria-pressed={active}
                      data-owl-tip={unsupported ? unsupportedTip : undefined} aria-description={unsupported ? unsupportedTip : undefined}
                      onClick={() =>
                        updateProfile(profile.gameId, (p) => ({
                          ...p,
                          recordingMode: opt.value,
                          modeConfirmed: true,
                        }))
                      }
                      className={`group p-2.5 rounded-lg border text-left flex flex-col justify-between gap-1.5 transition-colors duration-150 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[#82DBF7]/60 ${
                        unsupported
                          ? 'mode-card-unsupported border-white/[0.08] text-[#555863] cursor-not-allowed select-none'
                          : active
                          ? `btn-press ${visual.activeCard} cursor-pointer`
                          : 'btn-press bg-[#0A0D16]/75 border-white/[0.09] text-[#A9ABB3] hover:bg-[#121728]/85 hover:border-white/[0.2] hover:text-white cursor-pointer'
                      }`}
                    >
                      <div className="flex items-center justify-between gap-1.5">
                        <span className="flex items-center gap-1.5 min-w-0">
                          <ModeIcon
                            className={`size-3.5 shrink-0 ${
                              unsupported
                                ? 'text-[#555863]'
                                : active
                                ? visual.activeIcon
                                : 'text-[#686B6E] group-hover:text-[#CDCECF]'
                            }`}
                          />
                          <span className="min-w-0 break-words text-xs font-semibold">{opt.label}</span>
                        </span>
                        {active && <span className={`size-2 rounded-full shrink-0 ${visual.activeDot}`} />}
                      </div>
                      <p
                        className={`text-[11px] leading-snug text-pretty ${
                          unsupported
                            ? tftFullGameUnsupported ? 'text-[#9B9C9E]' : 'text-[#464954]'
                            : active
                            ? visual.activeDesc
                            : 'text-[#686B6E] group-hover:text-[#9B9C9E]'
                        }`}
                      >
                        {unsupported ? unsupportedTip : gid === 'tft' && opt.value === 'ReplayBufferAndHighlights' && !hasRichEvents
                          ? t('games.tft.manualReplayOnly') : opt.desc}
                      </p>
                    </button>
                  );
                })}
              </div>
              </div>

              {hasRichEvents && profile.recordingMode !== 'Disabled' && (
                <div className="pt-3 border-t border-white/[0.07] space-y-3">
                  <div className="flex flex-wrap items-center gap-2 text-xs">
                    <span className="text-[#9B9C9E] mr-1">{t('games.triggerEvents')}</span>
                    {eventItems.map(([key, labelKey]) => {
                      const enabled = Boolean(profile.eventFilter[key]);
                      return (
                        <button
                          key={key}
                          type="button"
                          role="switch"
                          aria-checked={enabled}
                          data-owl-tip={gid === 'lol' && key === 'recordKills' ? t('games.evt.killsHint') : undefined} aria-description={gid === 'lol' && key === 'recordKills' ? t('games.evt.killsHint') : undefined}
                          onClick={() => {
                            const nextChecked = !enabled;
                            updateProfile(profile.gameId, (p) => ({
                              ...p,
                              eventFilter: { ...p.eventFilter, [key]: nextChecked },
                            }));
                          }}
                          className={`btn-press inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg border font-medium cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[#82DBF7]/60 ${
                            enabled
                              ? 'bg-[#A6B0F2]/[0.16] border-[#A6B0F2]/65 text-white shadow-[0_0_14px_rgba(166,176,242,0.28),inset_0_1px_0_rgba(255,255,255,0.16)]'
                              : 'bg-[#0A0D16]/65 border-white/[0.07] text-[#686B6E] hover:border-white/[0.16] hover:text-[#B8BAC0]'
                          }`}
                        >
                          <span
                            className={`size-1.5 rounded-full shrink-0 transition-opacity duration-150 ${
                              enabled
                                ? 'bg-[#82DBF7] shadow-[0_0_8px_rgba(130,219,247,0.95)]'
                                : 'bg-white/[0.14]'
                            }`}
                          />
                          <span>{t(labelKey)}</span>
                        </button>
                      );
                    })}
                  </div>

                  {gid === 'riot_valorant' && (
                    <p className="text-[11px] text-[#9B9C9E]" data-testid="valorant-event-limit">
                      {t('games.val.eventLimit')}
                    </p>
                  )}

                  {profile.recordingMode === 'ReplayBufferAndHighlights' && (
                    <div className="flex flex-wrap items-center gap-6 text-xs text-[#CDCECF]">
                      <div className="flex items-center gap-2 shrink-0">
                        <span className="shrink-0">{t('games.preRoll')}</span>
                        <EditableNumberValue
                          value={profile.preRollSeconds}
                          min={5}
                          max={180}
                          suffix="s"
                          className="w-12 text-right text-[#FFD47D] shrink-0"
                          inputClassName="w-11"
                          onCommit={(val) => updateProfile(profile.gameId, (p) => ({ ...p, preRollSeconds: val }))}
                        />
                        <input
                          type="range"
                          min={5}
                          max={180}
                          value={profile.preRollSeconds}
                          onChange={(e) => {
                            const val = Number(e.target.value);
                            updateProfile(profile.gameId, (p) => ({ ...p, preRollSeconds: val }));
                          }}
                          className="w-28 shrink-0 accent-[#A6B0F2]"
                        />
                      </div>
                      <div className="flex items-center gap-2 shrink-0">
                        <span className="shrink-0">{t('games.postRoll')}</span>
                        <EditableNumberValue
                          value={profile.postRollSeconds}
                          min={3}
                          max={180}
                          suffix="s"
                          className="w-12 text-right text-[#FFD47D] shrink-0"
                          inputClassName="w-11"
                          onCommit={(val) => updateProfile(profile.gameId, (p) => ({ ...p, postRollSeconds: val }))}
                        />
                        <input
                          type="range"
                          min={3}
                          max={180}
                          value={profile.postRollSeconds}
                          onChange={(e) => {
                            const val = Number(e.target.value);
                            updateProfile(profile.gameId, (p) => ({ ...p, postRollSeconds: val }));
                          }}
                          className="w-28 shrink-0 accent-[#A6B0F2]"
                        />
                      </div>
                    </div>
                  )}
                </div>
              )}

              {(gid === 'tft' || gid === 'riot_lor' || gid === 'apex_legends' || gid === 'overwatch2' || gid === 'cs2' || gid === 'pubg' || gid === 'r6_siege') &&
                profile.recordingMode !== 'Disabled' && (
                  <p className="text-[11px] text-[#9B9C9E] flex items-center gap-1.5 pt-1 border-t border-white/[0.06]">
                    <Terminal className="w-3.5 h-3.5 text-[#82DBF7] shrink-0" />
                    <span>
                      {gid === 'tft'
                        ? t('games.tft.hint')
                        : gid === 'riot_lor'
                        ? t('games.lor.hint')
                        : gid === 'apex_legends'
                        ? t('games.apex.hint')
                        : gid === 'overwatch2'
                        ? t('games.ow2.hint')
                        : gid === 'cs2'
                        ? t('games.cs2.hint')
                        : gid === 'pubg'
                        ? t('games.pubg.hint')
                        : t('games.r6.hint')}
                    </span>
                  </p>
                )}

              {tftFeaturesAvailable && gid === 'tft' && onOpenTftSettings && (
                <button type="button" onClick={onOpenTftSettings}
                  className="btn-press inline-flex items-center gap-1.5 rounded-md border border-white/[0.1] bg-white/[0.04] px-2.5 py-1.5 text-[11px] font-semibold text-[#CDCECF] hover:bg-white/[0.09] hover:text-white cursor-pointer">
                  {t('settings.tft.openSettings')}
                </button>
              )}

              {gid === 'darktide' && (
                <div className="pt-3 border-t border-white/[0.07] space-y-2">
                  <div className="flex flex-wrap items-center justify-between gap-2 text-xs">
                    <div className="space-y-0.5">
                      <p className="text-[#E8E8E8] flex items-center gap-1.5">
                        <Terminal className="w-3.5 h-3.5 text-[#82DBF7]" />
                        <span className="font-mono-stats text-[#9B9C9E]">{darktideLogsDir}</span>
                      </p>
                      {darktideActiveLog && (
                        <p className="text-[11px] font-mono-stats text-[#4AC97E]">
                          {t('games.darktide.watching', { file: darktideActiveLog })}
                        </p>
                      )}
                    </div>
                    <button
                      onClick={handleTestDarktideLog}
                      className="btn-press flex items-center gap-1.5 px-2.5 py-1 rounded bg-white/[0.05] hover:bg-white/[0.09] border border-white/[0.08] text-xs text-white cursor-pointer"
                    >
                      <FileSearch className="w-3.5 h-3.5" />
                      {t('games.darktide.testLog')}
                    </button>
                  </div>

                  {(testLogs?.entries ?? darktideDiagnostics).length > 0 && (
                    <div className="max-h-28 overflow-y-auto rounded bg-[#0D0F10] border border-white/[0.08] p-2 space-y-1 text-[11px] font-mono-stats">
                      {(testLogs?.entries ?? darktideDiagnostics).slice(-6).map((entry, idx) => (
                        <div key={idx} className="flex items-center gap-2 text-[#CDCECF]">
                          <span className="px-1.5 rounded bg-[#82DBF7]/15 text-[#82DBF7] shrink-0">
                            {entry.action === '對局開始' ? t('clip.matchStart') : entry.action}
                          </span>
                          <span className="truncate text-[#686B6E]">{entry.line}</span>
                        </div>
                      ))}
                    </div>
                  )}
                </div>
              )}
            </div>
          );
        })
        )}
      </div>

      <div className="dpm-glass card-hover-lift rounded-md px-4 py-3 flex items-center justify-between gap-4">
        <div className="space-y-0.5">
          <p className="text-xs font-semibold text-[#E8E8E8] flex items-center gap-1.5">
            <Radio className="w-3.5 h-3.5 text-[#A6B0F2]" />
            {t('games.webhook.title')}
          </p>
          <p className="text-[11px] font-mono-stats text-[#9B9C9E]">
            POST http://127.0.0.1:{status.webhookPort}/api/events/external
          </p>
        </div>
      </div>
        </div>
      </div>

      {/* Multi-Platform & Multi-Drive Games Scanner Modal (Fixed Dimensions) */}
      {scanModalOpen && (
        <div className="fixed inset-0 z-50 bg-black/65 backdrop-blur-sm flex items-center justify-center p-4">
          <div className="modal-enter dpm-glass-modal neon-edge-bottom neon-edge-bottom--cyan w-full max-w-2xl h-[560px] max-h-[85vh] rounded-xl p-5 flex flex-col gap-3.5">
            <div className="shrink-0 flex items-start justify-between gap-3">
              <div>
                <h3 className="text-sm font-bold text-white flex items-center gap-2">
                  <ScanSearch className="w-4 h-4 text-[#82DBF7]" />
                  {t('steam.title')}
                </h3>
                <p className="text-xs text-[#9B9C9E] mt-0.5">{t('steam.subtitle')}</p>
              </div>
              <button
                onClick={() => setScanModalOpen(false)}
                className="btn-press p-1 rounded text-[#9B9C9E] hover:text-white hover:bg-white/[0.08] cursor-pointer"
              >
                <X className="w-4 h-4" />
              </button>
            </div>

            {/* Platform Switcher + Drive Selector + Search */}
            <div className="shrink-0 grid grid-cols-1 md:grid-cols-12 gap-2.5 items-center">
              <div className="md:col-span-4 flex items-center gap-1 p-1 rounded-md bg-[#0A0D16]/85 border border-white/[0.1]">
                {(['Steam', 'Riot'] as const).map((plat) => (
                  <button
                    key={plat}
                    type="button"
                    onClick={() => handlePlatformSwitch(plat)}
                    className={`btn-press flex-1 py-1.5 rounded text-xs font-bold cursor-pointer ${
                      scanPlatform === plat
                        ? plat === 'Riot'
                          ? 'bg-[#FFD47D]/20 text-[#FFD47D] border border-[#FFD47D]/45'
                          : 'bg-[#82DBF7]/20 text-[#82DBF7] border border-[#82DBF7]/45'
                        : 'text-[#9B9C9E] hover:text-white border border-transparent'
                    }`}
                  >
                    {plat}
                  </button>
                ))}
              </div>

              <div className="md:col-span-4 flex items-center gap-1.5">
                <HardDrive className="w-3.5 h-3.5 text-[#9B9C9E] shrink-0" />
                <SelectDropdown
                  className="flex-1"
                  value={selectedDrive}
                  mono
                  options={[
                    { value: 'ALL', label: t('steam.allDrives') },
                    ...drives.map((d) => ({ value: d.root, label: d.label })),
                  ]}
                  onChange={handleDriveChange}
                />
              </div>

              <div className="md:col-span-4 relative">
                <Search className="w-3.5 h-3.5 text-[#686B6E] absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none" />
                <input
                  type="text"
                  value={gameFilter}
                  onChange={(e) => setGameFilter(e.target.value)}
                  placeholder={t('steam.search')}
                  className="w-full h-8 pl-8 pr-3 rounded-md bg-[#0A0D16]/85 border border-white/[0.11] focus:border-[#82DBF7]/60 focus:outline-none text-xs text-white placeholder:text-[#686B6E]"
                />
              </div>
            </div>

            {/* Constant-height Select All / Status Bar */}
            <div className="shrink-0 h-9 flex items-center justify-between px-3 rounded-md bg-white/[0.04] border border-white/[0.08] text-xs">
              {!scanningLibrary && selectableGames.length > 0 ? (
                <>
                  <button
                    type="button"
                    onClick={handleTogglePickAll}
                    className="btn-press inline-flex items-center gap-2 font-semibold text-white hover:text-[#82DBF7] cursor-pointer"
                  >
                    <div
                      className={`w-4 h-4 rounded flex items-center justify-center border ${
                        isAllSelectablePicked
                          ? 'bg-[#82DBF7] border-[#82DBF7] text-[#060708]'
                          : 'border-white/30 text-transparent'
                      }`}
                    >
                      <Check className="w-3 h-3 stroke-[3]" />
                    </div>
                    {isAllSelectablePicked
                      ? t('steam.unselectAll')
                      : t('steam.selectAll', { n: selectableGames.length })}
                  </button>
                  <span className="font-mono-stats text-[11px] text-[#9B9C9E]">
                    {pickedGameIds.size} / {selectableGames.length}
                  </span>
                </>
              ) : (
                <span className="text-[11px] text-[#686B6E]">
                  {scanningLibrary
                    ? t('steam.scanning')
                    : `${scanPlatform} · ${filteredDiscoveredGames.length}`}
                </span>
              )}
            </div>

            <div className="flex-1 min-h-0 overflow-y-auto space-y-1.5 pr-1">
              {scanningLibrary ? (
                <div className="h-full flex items-center justify-center gap-2 text-xs text-[#82DBF7]">
                  <Loader2 className="w-4 h-4 animate-spin" />
                  {t('steam.scanning')}
                </div>
              ) : filteredDiscoveredGames.length === 0 ? (
                <div className="h-full flex items-center justify-center">
                  <p className="text-center text-xs text-[#686B6E]">{t('steam.none')}</p>
                </div>
              ) : (
                filteredDiscoveredGames.map((g) => {
                  const picked = pickedGameIds.has(g.gameId);
                  return (
                    <div
                      key={`${g.platform}:${g.gameId}`}
                      onClick={() => handleToggleGamePick(g.gameId, g.alreadyAdded)}
                      className={`p-2.5 rounded-md border flex items-center justify-between gap-3 text-xs ${
                        g.alreadyAdded
                          ? 'bg-white/[0.02] border-white/[0.06] opacity-55 cursor-not-allowed'
                          : picked
                          ? 'bg-[#82DBF7]/14 border-[#82DBF7]/50 text-white cursor-pointer'
                          : 'bg-[#0A0D16]/75 border-white/[0.09] hover:border-white/[0.18] text-[#E8E8E8] cursor-pointer'
                      }`}
                    >
                      <div className="flex items-center gap-2.5 min-w-0">
                        <div
                          className={`w-4 h-4 rounded flex items-center justify-center border shrink-0 ${
                            g.alreadyAdded || picked
                              ? 'bg-[#82DBF7] border-[#82DBF7] text-[#060708]'
                              : 'border-white/25 text-transparent'
                          }`}
                        >
                          <Check className="w-3 h-3 stroke-[3]" />
                        </div>
                        <div className="min-w-0">
                          <div className="flex items-center gap-2">
                            <p className="font-semibold truncate">{g.name}</p>
                            <span
                              className={`px-1.5 py-px rounded text-[10px] font-mono-stats font-semibold shrink-0 ${
                                g.platform === 'Riot'
                                  ? 'bg-[#FFD47D]/15 text-[#FFD47D]'
                                  : 'bg-[#82DBF7]/15 text-[#82DBF7]'
                              }`}
                            >
                              {g.platform}
                            </span>
                            {g.driveRoot && (
                              <span className="px-1.5 py-px rounded bg-white/[0.06] text-[10px] font-mono-stats text-[#CDCECF] shrink-0">
                                {g.driveRoot}\
                              </span>
                            )}
                          </div>
                          <p className="text-[10px] font-mono-stats text-[#686B6E] truncate">
                            {g.processName}.exe · {g.installDir}
                          </p>
                        </div>
                      </div>
                      {g.alreadyAdded && (
                        <span className="px-1.5 py-0.5 rounded bg-white/[0.08] text-[10px] text-[#9B9C9E] shrink-0">
                          {t('steam.added')}
                        </span>
                      )}
                    </div>
                  );
                })
              )}
            </div>

            <div className="shrink-0 flex items-center justify-end gap-2 pt-2 border-t border-white/[0.08]">
              <button
                type="button"
                onClick={() => void handleRefreshLibraryScan()}
                disabled={scanningLibrary}
                className="btn-press inline-flex items-center gap-1.5 px-3 py-1.5 rounded-md bg-[#38BDF8]/18 hover:bg-[#38BDF8]/28 border border-[#38BDF8]/50 text-[#7DD3FC] text-xs font-semibold disabled:opacity-45 cursor-pointer"
              >
                <RefreshCw className={`w-3.5 h-3.5 ${scanningLibrary ? 'animate-spin' : ''}`} />
                {t('steam.refresh')}
              </button>
              <button
                onClick={() => setScanModalOpen(false)}
                className="btn-press px-3 py-1.5 rounded-md bg-white/[0.05] hover:bg-white/[0.1] text-xs text-[#CDCECF] cursor-pointer"
              >
                {t('library.cancel')}
              </button>
              <button
                onClick={() => void handleAddSelectedGames()}
                disabled={pickedGameIds.size === 0}
                className="btn-press dpm-gold-cta px-3.5 py-1.5 rounded-md text-xs font-bold disabled:opacity-40 cursor-pointer"
              >
                {t('steam.addSelected', { n: pickedGameIds.size })}
              </button>
            </div>
          </div>
        </div>
      )}

      {/* Floating Circular Scroll-to-Top Button (appears only after scrolling down) */}
      <button
        type="button"
        onClick={() => scrollContainerRef.current?.scrollTo({ top: 0, behavior: 'smooth' })}
        data-owl-tip={t('games.scrollTop')}
        aria-label={t('games.scrollTop')}
        className={`btn-press absolute bottom-6 right-7 z-30 w-10 h-10 rounded-full flex items-center justify-center bg-[#141A2C]/90 hover:bg-[#1E2640] backdrop-blur-xl border border-[#82DBF7]/45 hover:border-[#A6B0F2] text-[#82DBF7] hover:text-white shadow-[0_6px_22px_rgba(0,0,0,0.6),0_0_16px_rgba(130,219,247,0.3)] transition-all duration-200 cursor-pointer ${
          showScrollTop ? 'opacity-100 translate-y-0 pointer-events-auto' : 'opacity-0 translate-y-3 pointer-events-none'
        }`}
      >
        <ArrowUp className="w-4 h-4" />
      </button>
    </div>
  );
}
