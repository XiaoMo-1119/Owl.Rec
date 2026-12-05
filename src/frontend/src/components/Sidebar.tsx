import {
  Film,
  Gamepad2,
  Play,
  Square,
  HardDrive,
  Disc,
  ArrowUpCircle,
  SlidersHorizontal,
  Video,
  Cpu,
  Database,
} from 'lucide-react';
import { formatBytes } from '../api/bridge';
import { useI18n } from '../i18n';
import type { AppSettings, RecorderStatusSnapshot, UpdateCheckResult } from '../types/models';

export type NavTab =
  | 'library'
  | 'games'
  | 'settings-general'
  | 'settings-recording'
  | 'settings-storage'
  | 'settings-system';

interface SidebarProps {
  appVersion: string;
  updateInfo: UpdateCheckResult | null;
  activeTab: NavTab;
  onSelectTab: (tab: NavTab) => void;
  status: RecorderStatusSnapshot;
  settings: AppSettings;
  usedStorageBytes: number;
  onStartBuffer: () => void;
  onStopRecorder: () => void;
  onToggleManualRecording: () => void;
}

export function Sidebar({
  appVersion,
  updateInfo,
  activeTab,
  onSelectTab,
  status,
  settings,
  usedStorageBytes,
  onStartBuffer,
  onStopRecorder,
  onToggleManualRecording,
}: SidebarProps) {
  const { t } = useI18n();
  const isRunning = status.state === 'Buffering' || status.state === 'RecordingMatch';
  const maxBytes = settings.maxStorageGb * 1024 * 1024 * 1024;
  const pct = maxBytes > 0 ? Math.min(100, (usedStorageBytes / maxBytes) * 100) : 0;

  return (
    <aside className="w-[220px] shrink-0 min-h-0 bg-[#0B0E17]/60 backdrop-blur-xl border-r border-white/[0.09] flex flex-col p-3 select-none">
      {/* Pinned OWLREC Brand Header */}
      <div className="shrink-0 flex items-center gap-2.5 px-2 pt-1 pb-2.5 mb-3 border-b border-white/[0.08]">
        <img
          src="./owlrec-logo.png"
          alt="OWLREC"
          className="w-8 h-8 object-contain shrink-0 drop-shadow-[0_0_10px_rgba(166,176,242,0.45)]"
        />
        <div className="min-w-0">
          <div className="flex items-center gap-1.5">
            <span className="text-sm font-extrabold tracking-[0.06em] text-white">OWLREC</span>
            <span className="text-[9px] font-bold px-1 py-px rounded bg-[#A6B0F2] text-[#060708]">APP</span>
          </div>
          <div className="flex items-center gap-1.5 mt-0.5">
            <p className="text-[10px] font-mono-stats text-[#82DBF7]/90 font-semibold">v{appVersion}</p>
            {updateInfo?.hasUpdate && (
              <button
                onClick={() => onSelectTab('settings-system')}
                className="btn-press inline-flex items-center gap-0.5 px-1.5 py-px rounded bg-[#FFD47D]/20 border border-[#FFD47D]/50 text-[#FFD47D] text-[9px] font-bold cursor-pointer"
                title={`v${updateInfo.latestVersion}`}
              >
                <ArrowUpCircle className="w-2.5 h-2.5" />
                v{updateInfo.latestVersion}
              </button>
            )}
          </div>
        </div>
      </div>

      {/* Scrollable Body (keeps all items reachable on small windows / high zoom) */}
      <div className="flex-1 min-h-0 overflow-y-auto pr-0.5 flex flex-col justify-between gap-4">
        <div className="space-y-4">
          {/* Core Navigation */}
          <div className="space-y-1">
            <p className="px-2.5 text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">
              OWLREC CORE
            </p>
            <button
              onClick={() => onSelectTab('library')}
              className={`btn-press w-full flex items-center gap-2.5 px-2.5 py-2 rounded-md text-[13px] font-semibold cursor-pointer ${
                activeTab === 'library'
                  ? 'bg-[#A6B0F2]/14 text-white border-l-2 border-[#A6B0F2] shadow-[inset_2px_0_12px_rgba(166,176,242,0.18)]'
                  : 'text-[#9B9C9E] hover:text-white hover:bg-white/[0.05]'
              }`}
            >
              <Film className={`w-4 h-4 shrink-0 ${activeTab === 'library' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`} />
              <span className="truncate">{t('nav.library')}</span>
            </button>
            <button
              onClick={() => onSelectTab('games')}
              className={`btn-press w-full flex items-center gap-2.5 px-2.5 py-2 rounded-md text-[13px] font-semibold cursor-pointer ${
                activeTab === 'games'
                  ? 'bg-[#A6B0F2]/14 text-white border-l-2 border-[#A6B0F2] shadow-[inset_2px_0_12px_rgba(166,176,242,0.18)]'
                  : 'text-[#9B9C9E] hover:text-white hover:bg-white/[0.05]'
              }`}
            >
              <Gamepad2 className={`w-4 h-4 shrink-0 ${activeTab === 'games' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`} />
              <span className="truncate">{t('nav.games')}</span>
            </button>
          </div>

          {/* SETTING Navigation */}
          <div className="space-y-1">
            <p className="px-2.5 text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">
              {t('nav.section.setting')}
            </p>
            <button
              onClick={() => onSelectTab('settings-general')}
              className={`btn-press w-full flex items-center gap-2.5 px-2.5 py-2 rounded-md text-[13px] font-semibold cursor-pointer ${
                activeTab === 'settings-general'
                  ? 'bg-[#A6B0F2]/14 text-white border-l-2 border-[#A6B0F2] shadow-[inset_2px_0_12px_rgba(166,176,242,0.18)]'
                  : 'text-[#9B9C9E] hover:text-white hover:bg-white/[0.05]'
              }`}
            >
              <SlidersHorizontal
                className={`w-4 h-4 shrink-0 ${activeTab === 'settings-general' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`}
              />
              <span className="truncate">{t('nav.general')}</span>
            </button>
            <button
              onClick={() => onSelectTab('settings-recording')}
              className={`btn-press w-full flex items-center gap-2.5 px-2.5 py-2 rounded-md text-[13px] font-semibold cursor-pointer ${
                activeTab === 'settings-recording'
                  ? 'bg-[#A6B0F2]/14 text-white border-l-2 border-[#A6B0F2] shadow-[inset_2px_0_12px_rgba(166,176,242,0.18)]'
                  : 'text-[#9B9C9E] hover:text-white hover:bg-white/[0.05]'
              }`}
            >
              <Video
                className={`w-4 h-4 shrink-0 ${activeTab === 'settings-recording' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`}
              />
              <span className="truncate">{t('nav.recording')}</span>
            </button>
            <button
              onClick={() => onSelectTab('settings-storage')}
              className={`btn-press w-full flex items-center gap-2.5 px-2.5 py-2 rounded-md text-[13px] font-semibold cursor-pointer ${
                activeTab === 'settings-storage'
                  ? 'bg-[#A6B0F2]/14 text-white border-l-2 border-[#A6B0F2] shadow-[inset_2px_0_12px_rgba(166,176,242,0.18)]'
                  : 'text-[#9B9C9E] hover:text-white hover:bg-white/[0.05]'
              }`}
            >
              <Database
                className={`w-4 h-4 shrink-0 ${activeTab === 'settings-storage' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`}
              />
              <span className="truncate">{t('nav.storage')}</span>
            </button>
            <button
              onClick={() => onSelectTab('settings-system')}
              className={`btn-press w-full flex items-center justify-between px-2.5 py-2 rounded-md text-[13px] font-semibold cursor-pointer ${
                activeTab === 'settings-system'
                  ? 'bg-[#A6B0F2]/14 text-white border-l-2 border-[#A6B0F2] shadow-[inset_2px_0_12px_rgba(166,176,242,0.18)]'
                  : 'text-[#9B9C9E] hover:text-white hover:bg-white/[0.05]'
              }`}
            >
              <span className="flex items-center gap-2.5 min-w-0">
                <Cpu className={`w-4 h-4 shrink-0 ${activeTab === 'settings-system' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`} />
                <span className="truncate">{t('nav.system')}</span>
              </span>
              {updateInfo?.hasUpdate && <span className="w-2 h-2 rounded-full bg-[#FFD47D] shadow-[0_0_8px_#FFD47D] shrink-0" />}
            </button>
          </div>

          {/* Quick Operations & Hotkeys Card */}
          <div className="dpm-glass neon-edge-bottom neon-edge-bottom--indigo rounded-md p-3 space-y-2.5">
            <div className="flex items-center justify-between text-[11px]">
              <span className="font-bold text-[#9B9C9E]">{t('sidebar.quickOps')}</span>
              <span className="font-mono-stats text-[#82DBF7]">
                {settings.resolution === 'Native'
                  ? t('sidebar.native')
                  : settings.resolution.replace('P', '') + 'p'}{' '}
                {settings.fps}
              </span>
            </div>

            {!isRunning ? (
              <div className="space-y-1.5">
                <button
                  onClick={onStartBuffer}
                  disabled={!status.ffmpegReady}
                  className="btn-press w-full flex items-center justify-center gap-1.5 py-1.5 px-2.5 rounded-md bg-white/[0.06] hover:bg-white/[0.11] border border-white/[0.09] disabled:opacity-40 text-white text-xs font-semibold cursor-pointer"
                >
                  <Play className="w-3.5 h-3.5 text-[#4AC97E] fill-current shrink-0" />
                  <span className="truncate">{t('sidebar.startBuffer')}</span>
                </button>
                <button
                  onClick={onToggleManualRecording}
                  disabled={!status.ffmpegReady}
                  className="btn-press w-full flex items-center justify-center gap-1.5 py-1.5 px-2.5 rounded-md bg-[#F03A38]/14 hover:bg-[#F03A38]/22 border border-[#F03A38]/30 disabled:opacity-40 text-[#FCA5A5] text-xs font-semibold cursor-pointer"
                >
                  <Disc className="w-3.5 h-3.5 shrink-0" />
                  <span className="truncate">{t('sidebar.startManual')}</span>
                </button>
              </div>
            ) : (
              <button
                onClick={onStopRecorder}
                className="btn-press w-full flex items-center justify-center gap-1.5 py-1.5 px-2.5 rounded-md bg-[#F03A38]/16 hover:bg-[#F03A38]/26 border border-[#F03A38]/40 text-[#F03A38] text-xs font-bold cursor-pointer"
              >
                <Square className="w-3 h-3 fill-current shrink-0" />
                <span className="truncate">{t('sidebar.stopRec')}</span>
              </button>
            )}

            <div className="pt-2 border-t border-white/[0.07] space-y-1 text-[11px] text-[#9B9C9E]">
              <div className="flex justify-between items-center gap-1">
                <span className="truncate">{t('sidebar.saveReplay')}</span>
                <kbd className="font-mono-stats px-1.5 py-0.5 rounded bg-[#090B12]/80 border border-white/[0.09] text-[#E8E8E8] text-[10px] shrink-0">
                  {settings.hotkeys.saveReplay}
                </kbd>
              </div>
              <div className="flex justify-between items-center gap-1">
                <span className="truncate">{t('sidebar.toggleRec')}</span>
                <kbd className="font-mono-stats px-1.5 py-0.5 rounded bg-[#090B12]/80 border border-white/[0.09] text-[#E8E8E8] text-[10px] shrink-0">
                  {settings.hotkeys.toggleRecording}
                </kbd>
              </div>
              <div className="flex justify-between items-center gap-1">
                <span className="truncate">{t('sidebar.bookmark')}</span>
                <kbd className="font-mono-stats px-1.5 py-0.5 rounded bg-[#090B12]/80 border border-white/[0.09] text-[#E8E8E8] text-[10px] shrink-0">
                  {settings.hotkeys.addBookmark}
                </kbd>
              </div>
            </div>
          </div>
        </div>

        {/* Engine + Storage Tile (scrolls cleanly with sidebar on small heights) */}
        <div className="shrink-0 dpm-glass neon-edge-bottom neon-edge-bottom--cyan rounded-md p-3 space-y-2">
          <div className="flex items-center justify-between text-[11px]">
            <span className="flex items-center gap-1.5 text-[#9B9C9E]">
              <HardDrive className="w-3.5 h-3.5 text-[#A6B0F2]" />
              {t('sidebar.quota')}
            </span>
            <span className="font-mono-stats text-white font-semibold">
              {formatBytes(usedStorageBytes)} / {settings.maxStorageGb}G
            </span>
          </div>
          <div className="h-1.5 rounded-full bg-white/[0.07] overflow-hidden">
            <div
              className={`h-full rounded-full transition-[width] duration-200 ${
                pct > 90 ? 'bg-[#F03A38]' : pct > 70 ? 'bg-[#FFD47D]' : 'bg-[#82DBF7]'
              }`}
              style={{ width: `${pct}%` }}
            />
          </div>
          <div className="flex items-center justify-between text-[10px]">
            <span className="text-[#686B6E]">{t('sidebar.encoder')}</span>
            <span className="font-mono-stats text-[#82DBF7]">
              {status.activeEncoder || (status.availableEncoders[0] ?? 'AUTO')}
            </span>
          </div>
        </div>
      </div>
    </aside>
  );
}
