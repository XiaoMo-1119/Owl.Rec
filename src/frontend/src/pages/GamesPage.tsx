import { useMemo, useState } from 'react';
import { Plus, Trash2, FileSearch, Terminal, Radio, ScanSearch, Search, Check, Loader2, X } from 'lucide-react';
import { api } from '../api/bridge';
import { GameIcon } from '../components/GameIcon';
import { useI18n } from '../i18n';
import type {
  AppSettings,
  DarktideDiagnosticEntry,
  DiscoveredSteamGame,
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

  const [steamModalOpen, setSteamModalOpen] = useState(false);
  const [scanningSteam, setScanningSteam] = useState(false);
  const [steamGames, setSteamGames] = useState<DiscoveredSteamGame[]>([]);
  const [steamFilter, setSteamFilter] = useState('');
  const [pickedAppIds, setPickedAppIds] = useState<Set<string>>(() => new Set());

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

  const handleOpenSteamScan = async () => {
    setSteamModalOpen(true);
    setScanningSteam(true);
    setSteamFilter('');
    setPickedAppIds(new Set());
    try {
      const found = await api.scanSteamGames();
      setSteamGames(found);
    } finally {
      setScanningSteam(false);
    }
  };

  const filteredSteamGames = useMemo(() => {
    const q = steamFilter.trim().toLowerCase();
    if (!q) return steamGames;
    return steamGames.filter(
      (g) => g.name.toLowerCase().includes(q) || g.processName.toLowerCase().includes(q)
    );
  }, [steamGames, steamFilter]);

  const handleToggleSteamPick = (appId: string, alreadyAdded: boolean) => {
    if (alreadyAdded) return;
    setPickedAppIds((prev) => {
      const next = new Set(prev);
      if (next.has(appId)) next.delete(appId);
      else next.add(appId);
      return next;
    });
  };

  const handleAddSelectedSteamGames = async () => {
    const toAdd = steamGames.filter((g) => pickedAppIds.has(g.appId) && !g.alreadyAdded);
    if (toAdd.length === 0) {
      setSteamModalOpen(false);
      return;
    }

    const addedProfiles: GameProfile[] = toAdd.map((g) => ({
      gameId: g.gameId,
      displayName: g.name,
      processNames: [g.processName],
      recordingMode: g.gameId === 'darktide' ? 'FullMatch' : 'ReplayBufferAndHighlights',
      isBuiltIn: false,
      eventFilter: {
        recordKills: true,
        recordDeaths: true,
        recordAssists: g.gameId === 'darktide',
        recordMultikills: true,
        recordObjectives: true,
      },
      preRollSeconds: 15,
      postRollSeconds: 8,
      executablePath: g.executablePath,
    }));

    await onSaveSettings({
      ...settings,
      gameProfiles: [...settings.gameProfiles, ...addedProfiles],
    });
    setSteamModalOpen(false);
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
          <button
            onClick={() => void handleOpenSteamScan()}
            className="btn-press flex items-center gap-1.5 px-3 py-1.5 rounded-md bg-white/[0.06] hover:bg-white/[0.11] border border-[#82DBF7]/35 text-[#82DBF7] text-xs font-semibold cursor-pointer"
          >
            <ScanSearch className="w-3.5 h-3.5" />
            {t('games.scanSteam')}
          </button>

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

      {/* Steam Games Scanner Modal */}
      {steamModalOpen && (
        <div className="fixed inset-0 z-50 bg-black/60 backdrop-blur-sm flex items-center justify-center p-4">
          <div className="modal-enter dpm-glass-modal neon-edge-bottom neon-edge-bottom--cyan w-full max-w-xl rounded-xl p-5 space-y-4">
            <div className="flex items-start justify-between gap-3">
              <div>
                <h3 className="text-sm font-bold text-white flex items-center gap-2">
                  <ScanSearch className="w-4 h-4 text-[#82DBF7]" />
                  {t('steam.title')}
                </h3>
                <p className="text-xs text-[#9B9C9E] mt-0.5">{t('steam.subtitle')}</p>
              </div>
              <button
                onClick={() => setSteamModalOpen(false)}
                className="btn-press p-1 rounded text-[#9B9C9E] hover:text-white hover:bg-white/[0.08] cursor-pointer"
              >
                <X className="w-4 h-4" />
              </button>
            </div>

            <div className="relative">
              <Search className="w-3.5 h-3.5 text-[#686B6E] absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none" />
              <input
                type="text"
                value={steamFilter}
                onChange={(e) => setSteamFilter(e.target.value)}
                placeholder={t('steam.search')}
                className="w-full h-8 pl-8 pr-3 rounded-md bg-[#0A0D16]/85 border border-white/[0.11] focus:border-[#82DBF7]/60 focus:outline-none text-xs text-white placeholder:text-[#686B6E]"
              />
            </div>

            <div className="max-h-72 overflow-y-auto space-y-1.5 pr-1">
              {scanningSteam ? (
                <div className="py-12 flex items-center justify-center gap-2 text-xs text-[#82DBF7]">
                  <Loader2 className="w-4 h-4 animate-spin" />
                  {t('steam.scanning')}
                </div>
              ) : filteredSteamGames.length === 0 ? (
                <p className="py-10 text-center text-xs text-[#686B6E]">{t('steam.none')}</p>
              ) : (
                filteredSteamGames.map((g) => {
                  const picked = pickedAppIds.has(g.appId);
                  return (
                    <div
                      key={g.appId}
                      onClick={() => handleToggleSteamPick(g.appId, g.alreadyAdded)}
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
                          <p className="font-semibold truncate">{g.name}</p>
                          <p className="text-[10px] font-mono-stats text-[#686B6E] truncate">
                            AppID {g.appId} · {g.processName}.exe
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
                onClick={() => setSteamModalOpen(false)}
                className="btn-press px-3 py-1.5 rounded-md bg-white/[0.05] hover:bg-white/[0.1] text-xs text-[#CDCECF] cursor-pointer"
              >
                {t('library.cancel')}
              </button>
              <button
                onClick={() => void handleAddSelectedSteamGames()}
                disabled={pickedAppIds.size === 0}
                className="btn-press dpm-gold-cta px-3.5 py-1.5 rounded-md text-xs font-bold disabled:opacity-40 cursor-pointer"
              >
                {t('steam.addSelected', { n: pickedAppIds.size })}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
