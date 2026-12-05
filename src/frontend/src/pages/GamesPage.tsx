import { useState } from 'react';
import { Plus, Trash2, FileSearch, Terminal, Radio } from 'lucide-react';
import { api } from '../api/bridge';
import { GameIcon } from '../components/GameIcon';
import type {
  AppSettings,
  DarktideDiagnosticEntry,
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
  const [testLogs, setTestLogs] = useState<{ file: string; entries: DarktideDiagnosticEntry[] } | null>(null);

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
      <div className="flex items-center justify-between border-b border-white/[0.08] pb-4">
        <div>
          <h1 className="text-base font-bold text-white">遊戲整合與自動錄製</h1>
          <p className="text-xs text-[#9B9C9E] mt-0.5">純外部偵測與官方 API，無 DLL 注入，完整相容 Vanguard 與 EAC。</p>
        </div>

        <button
          onClick={handleAddCustomGame}
          className="btn-press dpm-gold-cta flex items-center gap-1.5 px-3 py-1.5 rounded-md text-xs font-bold cursor-pointer"
        >
          <Plus className="w-3.5 h-3.5" />
          新增遊戲 (.exe)
        </button>
      </div>

      <label className="dpm-glass rounded-md px-4 py-3 flex items-center justify-between cursor-pointer">
        <div>
          <p className="text-xs font-semibold text-white">自動偵測全螢幕前景遊戲</p>
          <p className="text-[11px] text-[#9B9C9E]">未列出的全螢幕遊戲自動套用「通用遊戲」規則</p>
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
            本地事件 Webhook (預留 DMF Mod / 自訂整合)
          </p>
          <p className="text-[11px] font-mono-stats text-[#9B9C9E]">
            POST http://127.0.0.1:{status.webhookPort}/api/events/external
          </p>
        </div>
      </div>
    </div>
  );
}
