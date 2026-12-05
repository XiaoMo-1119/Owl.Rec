import { useEffect, useMemo, useRef, useState } from 'react';
import { Plus, Trash2, FileSearch, Terminal, Radio, ScanSearch, Search, Check, Loader2, X, ChevronDown, HardDrive } from 'lucide-react';
import { api } from '../api/bridge';
import { GameIcon } from '../components/GameIcon';
import { SelectDropdown } from '../components/SelectDropdown';
import { useI18n } from '../i18n';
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
  onSaveSettings: (next: AppSettings) => Promise<void>;
}

const MODE_OPTIONS: { value: RecordingMode; label: string; desc: string }[] = [
  { value: 'ReplayBufferAndHighlights', label: '緩衝 + 同場精華時間軸', desc: '將該場所有擊殺/書籤自動串接在同一條時間軸' },
  { value: 'FullMatch', label: '整場對局錄影', desc: '從開局錄至結算並標記事件點' },
  { value: 'Disabled', label: '停用', desc: '不自動開啟錄影' },
];

export function GamesPage({
  settings,
  status,
  darktideDiagnostics,
  darktideLogsDir,
  darktideActiveLog,
  onSaveSettings,
}: GamesPageProps) {
  const { t } = useI18n();
  const [testLogs, setTestLogs] = useState<{ file: string; entries: DarktideDiagnosticEntry[] } | null>(null);

  const [scanMenuOpen, setScanMenuOpen] = useState(false);
  const scanMenuRef = useRef<HTMLDivElement>(null);

  const [scanModalOpen, setScanModalOpen] = useState(false);
  const [scanPlatform, setScanPlatform] = useState<'Steam' | 'Riot'>('Steam');
  const [drives, setDrives] = useState<DriveOption[]>([]);
  const [selectedDrive, setSelectedDrive] = useState<string>('ALL');
  const [scanningLibrary, setScanningLibrary] = useState(false);
  const [discoveredGames, setDiscoveredGames] = useState<DiscoveredGame[]>([]);
  const [gameFilter, setGameFilter] = useState('');
  const [pickedGameIds, setPickedGameIds] = useState<Set<string>>(() => new Set());

  useEffect(() => {
    const onOutsideClick = (e: MouseEvent) => {
      if (scanMenuRef.current && !scanMenuRef.current.contains(e.target as Node)) {
        setScanMenuOpen(false);
      }
    };
    window.addEventListener('mousedown', onOutsideClick);
    return () => window.removeEventListener('mousedown', onOutsideClick);
  }, []);

  const updateProfile = (gameId: string, updater: (p: GameProfile) => GameProfile) => {
    const nextProfiles = settings.gameProfiles.map((p) => (p.gameId === gameId ? updater(p) : p));
    void onSaveSettings({ ...settings, gameProfiles: nextProfiles });
  };

  const handleAddCustomGame = async () => {
    const exePath = await api.pickExe();
    if (!exePath) return;

    const fileName = exePath.split(/[/\\]/).pop() ?? 'Game.exe';
    const baseName = fileName.replace(/\.exe$/i, '');
    const id = `custom_${baseName.toLowerCase().replace(/[^a-z0-9]/g, '_')}_${Date.now().toString(36)}`;

    const newProfile: GameProfile = {
      gameId: id,
      displayName: baseName,
      processNames: [baseName],
      recordingMode: 'ReplayBufferAndHighlights',
      isBuiltIn: false,
      eventFilter: {
        recordKills: true,
        recordDeaths: true,
        recordAssists: false,
        recordMultikills: true,
        recordObjectives: true,
      },
      preRollSeconds: 15,
      postRollSeconds: 8,
      executablePath: exePath,
    };

    await onSaveSettings({
      ...settings,
      gameProfiles: [...settings.gameProfiles, newProfile],
    });
  };

  const runLibraryScan = async (platform: 'Steam' | 'Riot', drive: string) => {
    setScanningLibrary(true);
    setPickedGameIds(new Set());
    try {
      const found = await api.scanGameLibrary(platform, drive === 'ALL' ? undefined : [drive]);
      setDiscoveredGames(found);
    } finally {
      setScanningLibrary(false);
    }
  };

  const handleOpenLibraryScan = async (platform: 'Steam' | 'Riot') => {
    setScanMenuOpen(false);
    setScanPlatform(platform);
    setSelectedDrive('ALL');
    setGameFilter('');
    setScanModalOpen(true);

    const driveList = await api.getDrives();
    setDrives(driveList);
    await runLibraryScan(platform, 'ALL');
  };

  const handlePlatformSwitch = (nextPlatform: 'Steam' | 'Riot') => {
    setScanPlatform(nextPlatform);
    void runLibraryScan(nextPlatform, selectedDrive);
  };

  const handleDriveChange = (nextDrive: string) => {
    setSelectedDrive(nextDrive);
    void runLibraryScan(scanPlatform, nextDrive);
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
      const isDarktide = g.gameId === 'darktide';
      return {
        gameId: g.gameId,
        displayName: isLol ? '英雄聯盟' : g.name,
        processNames: [g.processName],
        recordingMode: isDarktide ? 'FullMatch' : 'ReplayBufferAndHighlights',
        isBuiltIn: false,
        eventFilter: {
          recordKills: true,
          recordDeaths: true,
          recordAssists: isDarktide,
          recordMultikills: true,
          recordObjectives: true,
        },
        preRollSeconds: isDarktide ? 20 : 15,
        postRollSeconds: isDarktide ? 10 : 8,
        executablePath: g.executablePath,
      };
    });

    await onSaveSettings({
      ...settings,
      gameProfiles: [...settings.gameProfiles, ...addedProfiles],
    });
    setScanModalOpen(false);
  };

  const handleRemoveCustom = (gameId: string) => {
    void onSaveSettings({
      ...settings,
      gameProfiles: settings.gameProfiles.filter((g) => g.gameId !== gameId),
    });
  };

  const handleTestDarktideLog = async () => {
    const res = await api.testDarktideLog();
    if (res) {
      setTestLogs(res);
    }
  };

  return (
    <div className="h-full overflow-y-auto p-6 space-y-6 max-w-5xl mx-auto">
      <div className="flex flex-wrap items-center justify-between gap-3 border-b border-white/[0.08] pb-4">
        <div>
          <h1 className="text-base font-bold text-white">{t('games.title')}</h1>
          <p className="text-xs text-[#9B9C9E] mt-0.5">{t('games.subtitle')}</p>
        </div>

        <div className="flex items-center gap-2">
          <div ref={scanMenuRef} className="relative">
            <button
              onClick={() => setScanMenuOpen((o) => !o)}
              className="btn-press flex items-center gap-1.5 px-3 py-1.5 rounded-md bg-white/[0.06] hover:bg-white/[0.11] border border-[#82DBF7]/35 text-[#82DBF7] text-xs font-semibold cursor-pointer"
            >
              <ScanSearch className="w-3.5 h-3.5" />
              <span>{t('games.scanSteam')}</span>
              <ChevronDown className={`w-3.5 h-3.5 transition-transform duration-150 ${scanMenuOpen ? 'rotate-180' : ''}`} />
            </button>

            {scanMenuOpen && (
              <div
                style={{ transformOrigin: 'top right' }}
                className="modal-enter dpm-glass-popover absolute right-0 mt-1.5 w-44 rounded-md py-1 z-40"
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
                  <span className="text-[10px] font-mono-stats text-[#FFD47D]">LoL / VALORANT</span>
                </button>
              </div>
            )}
          </div>

          <button
            onClick={handleAddCustomGame}
            className="btn-press dpm-gold-cta flex items-center gap-1.5 px-3 py-1.5 rounded-md text-xs font-bold cursor-pointer"
          >
            <Plus className="w-3.5 h-3.5" />
            {t('games.addCustom')}
          </button>
        </div>
      </div>

      <label className="dpm-glass rounded-md px-4 py-3 flex items-center justify-between cursor-pointer">
        <div>
          <p className="text-xs font-semibold text-white">{t('games.autoFullscreen')}</p>
          <p className="text-[11px] text-[#9B9C9E]">{t('games.autoFullscreenDesc')}</p>
        </div>
        <input
          type="checkbox"
          checked={settings.autoDetectFullscreenGames}
          onChange={(e) => void onSaveSettings({ ...settings, autoDetectFullscreenGames: e.target.checked })}
          className="w-4 h-4 accent-[#A6B0F2] cursor-pointer"
        />
      </label>

      <div className="space-y-3">
        {settings.gameProfiles.map((profile) => {
          const neonEdge =
            profile.gameId === 'lol'
              ? 'neon-edge-left--gold'
              : profile.gameId === 'darktide'
              ? 'neon-edge-left--cyan'
              : 'neon-edge-left--purple';
          return (
            <div
              key={profile.gameId}
              className={`dpm-glass neon-edge-left ${neonEdge} rounded-md p-4 space-y-3.5`}
            >
              <div className="flex items-start justify-between gap-4">
                <div className="flex items-center gap-2.5 flex-wrap">
                  <GameIcon gameId={profile.gameId} size={18} />
                  <h2 className="text-sm font-bold text-white">{profile.displayName}</h2>
                  {profile.gameId === 'lol' && (
                    <span className="px-1.5 py-0.5 rounded bg-[#4AC97E]/15 text-[#4AC97E] border border-[#4AC97E]/30 text-[10px] font-mono-stats font-semibold">
                      Live Client API :2999
                    </span>
                  )}
                  {profile.gameId === 'darktide' && (
                    <span className="px-1.5 py-0.5 rounded bg-[#82DBF7]/15 text-[#82DBF7] border border-[#82DBF7]/30 text-[10px] font-mono-stats font-semibold">
                      console_logs
                    </span>
                  )}
                  <span className="text-[11px] font-mono-stats text-[#686B6E]">
                    {profile.processNames.length > 0 ? profile.processNames.join(', ') : 'Fullscreen Auto'}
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

              <div className="grid grid-cols-1 md:grid-cols-3 gap-2">
                {MODE_OPTIONS.map((opt) => {
                  const active = profile.recordingMode === opt.value;
                  return (
                    <button
                      key={opt.value}
                      onClick={() => updateProfile(profile.gameId, (p) => ({ ...p, recordingMode: opt.value }))}
                      className={`btn-press p-2.5 rounded-md border text-left cursor-pointer ${
                        active
                          ? 'bg-[#A6B0F2]/12 border-[#A6B0F2]/50 text-white'
                          : 'bg-[#0D0F10]/70 border-white/[0.08] text-[#9B9C9E] hover:border-white/[0.16]'
                      }`}
                    >
                      <p className="text-xs font-semibold">{opt.label}</p>
                      <p className="text-[11px] text-[#686B6E] mt-0.5">{opt.desc}</p>
                    </button>
                  );
                })}
              </div>

              {profile.gameId === 'lol' && profile.recordingMode !== 'Disabled' && (
                <div className="pt-3 border-t border-white/[0.07] space-y-3">
                  <div className="flex flex-wrap items-center gap-4 text-xs">
                    <span className="text-[#9B9C9E]">觸發事件：</span>
                    {(
                      [
                        ['recordKills', '擊殺'],
                        ['recordMultikills', '多殺 (雙殺~五殺)'],
                        ['recordObjectives', '飛龍 / 巴龍 / 預示者'],
                        ['recordDeaths', '陣亡'],
                        ['recordAssists', '助攻'],
                      ] as const
                    ).map(([key, label]) => (
                      <label key={key} className="flex items-center gap-1.5 text-[#E8E8E8] cursor-pointer">
                        <input
                          type="checkbox"
                          checked={profile.eventFilter[key]}
                          onChange={(e) =>
                            updateProfile(profile.gameId, (p) => ({
                              ...p,
                              eventFilter: { ...p.eventFilter, [key]: e.target.checked },
                            }))
                          }
                          className="accent-[#A6B0F2]"
                        />
                        {label}
                      </label>
                    ))}
                  </div>

                  {profile.recordingMode === 'ReplayBufferAndHighlights' && (
                    <div className="flex items-center gap-6 text-xs text-[#CDCECF]">
                      <label className="flex items-center gap-2">
                        前導秒數
                        <span className="font-mono-stats text-[#FFD47D]">{profile.preRollSeconds}s</span>
                        <input
                          type="range"
                          min={5}
                          max={45}
                          value={profile.preRollSeconds}
                          onChange={(e) =>
                            updateProfile(profile.gameId, (p) => ({ ...p, preRollSeconds: Number(e.target.value) }))
                          }
                          className="w-28 accent-[#A6B0F2]"
                        />
                      </label>
                      <label className="flex items-center gap-2">
                        延伸秒數
                        <span className="font-mono-stats text-[#FFD47D]">{profile.postRollSeconds}s</span>
                        <input
                          type="range"
                          min={3}
                          max={30}
                          value={profile.postRollSeconds}
                          onChange={(e) =>
                            updateProfile(profile.gameId, (p) => ({ ...p, postRollSeconds: Number(e.target.value) }))
                          }
                          className="w-28 accent-[#A6B0F2]"
                        />
                      </label>
                    </div>
                  )}
                </div>
              )}

              {profile.gameId === 'darktide' && (
                <div className="pt-3 border-t border-white/[0.07] space-y-2">
                  <div className="flex flex-wrap items-center justify-between gap-2 text-xs">
                    <div className="space-y-0.5">
                      <p className="text-[#E8E8E8] flex items-center gap-1.5">
                        <Terminal className="w-3.5 h-3.5 text-[#82DBF7]" />
                        <span className="font-mono-stats text-[#9B9C9E]">{darktideLogsDir}</span>
                      </p>
                      {darktideActiveLog && (
                        <p className="text-[11px] font-mono-stats text-[#4AC97E]">監看中：{darktideActiveLog}</p>
                      )}
                    </div>
                    <button
                      onClick={handleTestDarktideLog}
                      className="btn-press flex items-center gap-1.5 px-2.5 py-1 rounded bg-white/[0.05] hover:bg-white/[0.09] border border-white/[0.08] text-xs text-white cursor-pointer"
                    >
                      <FileSearch className="w-3.5 h-3.5" />
                      測試 Log 解析
                    </button>
                  </div>

                  {(testLogs?.entries ?? darktideDiagnostics).length > 0 && (
                    <div className="max-h-28 overflow-y-auto rounded bg-[#0D0F10] border border-white/[0.08] p-2 space-y-1 text-[11px] font-mono-stats">
                      {(testLogs?.entries ?? darktideDiagnostics).slice(-6).map((entry, idx) => (
                        <div key={idx} className="flex items-center gap-2 text-[#CDCECF]">
                          <span className="px-1.5 rounded bg-[#82DBF7]/15 text-[#82DBF7] shrink-0">
                            {entry.action}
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
        })}
      </div>

      <div className="dpm-glass rounded-md px-4 py-3 flex items-center justify-between gap-4">
        <div className="space-y-0.5">
          <p className="text-xs font-semibold text-[#E8E8E8] flex items-center gap-1.5">
            <Radio className="w-3.5 h-3.5 text-[#A6B0F2]" />
            本地事件 Webhook (自訂整合)
          </p>
          <p className="text-[11px] font-mono-stats text-[#9B9C9E]">
            POST http://127.0.0.1:{status.webhookPort}/api/events/external
          </p>
        </div>
      </div>

      {/* Multi-Platform & Multi-Drive Games Scanner Modal */}
      {scanModalOpen && (
        <div className="fixed inset-0 z-50 bg-black/65 backdrop-blur-sm flex items-center justify-center p-4">
          <div className="modal-enter dpm-glass-modal neon-edge-bottom neon-edge-bottom--cyan w-full max-w-2xl rounded-xl p-5 space-y-4">
            <div className="flex items-start justify-between gap-3">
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
            <div className="grid grid-cols-1 md:grid-cols-12 gap-2.5 items-center">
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

            {/* Select All Bar */}
            {!scanningLibrary && selectableGames.length > 0 && (
              <div className="flex items-center justify-between px-3 py-1.5 rounded-md bg-white/[0.04] border border-white/[0.08] text-xs">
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
              </div>
            )}

            <div className="max-h-72 overflow-y-auto space-y-1.5 pr-1">
              {scanningLibrary ? (
                <div className="py-12 flex items-center justify-center gap-2 text-xs text-[#82DBF7]">
                  <Loader2 className="w-4 h-4 animate-spin" />
                  {t('steam.scanning')}
                </div>
              ) : filteredDiscoveredGames.length === 0 ? (
                <p className="py-10 text-center text-xs text-[#686B6E]">{t('steam.none')}</p>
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

            <div className="flex items-center justify-end gap-2 pt-1 border-t border-white/[0.08]">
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
    </div>
  );
}
