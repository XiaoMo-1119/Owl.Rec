import {
  Film,
  Gamepad2,
  HardDrive,
  ArrowUpCircle,
  SlidersHorizontal,
  Video,
  Cpu,
  Database,
  Scissors,
  Info,
  Puzzle,
} from 'lucide-react';
import { formatBytes } from '../api/bridge';
import { useI18n } from '../i18n';
import type { AppSettings, RecorderStatusSnapshot, UpdateCheckResult } from '../types/models';

export type NavTab =
  | 'library'
  | 'editor'
  | 'games'
  | 'settings-general'
  | 'settings-recording'
  | 'settings-storage'
  | 'settings-tft'
  | 'settings-system'
  | 'settings-about';

interface SidebarProps {
  appVersion: string;
  isLocalTestBuild: boolean;
  updateInfo: UpdateCheckResult | null;
  activeTab: NavTab;
  collapsed: boolean;
  onSelectTab: (tab: NavTab) => void;
  status: RecorderStatusSnapshot;
  settings: AppSettings;
  usedStorageBytes: number;
}

export function Sidebar({
  appVersion,
  isLocalTestBuild,
  updateInfo,
  activeTab,
  collapsed,
  onSelectTab,
  status,
  settings,
  usedStorageBytes,
}: SidebarProps) {
  const { t } = useI18n();
  const maxBytes = settings.maxStorageGb * 1024 * 1024 * 1024;
  const pct = maxBytes > 0 ? Math.min(100, (usedStorageBytes / maxBytes) * 100) : 0;
  const encoderName = status.activeEncoder || (status.availableEncoders[0] ?? t('sidebar.auto'));
  const pendingEncoderLabel = status.pendingEncoder && t('sidebar.encoderPending').replace('{encoder}', status.pendingEncoder);

  const navBtnClass = (isActive: boolean) =>
    `btn-press relative w-full flex items-center ${
      collapsed ? 'justify-center px-0 py-2.5' : 'gap-2.5 px-2.5 py-2'
    } rounded-md text-[13px] font-semibold cursor-pointer ${
      isActive
        ? 'bg-[#A6B0F2]/14 text-white border-l-2 border-[#A6B0F2] shadow-[inset_2px_0_12px_rgba(166,176,242,0.18)]'
        : 'text-[#9B9C9E] hover:text-white hover:bg-white/[0.05]'
    }`;

  return (
    <aside
      className={`${
        collapsed ? 'w-[68px] px-2 py-3' : 'w-[228px] p-3'
      } shrink-0 min-h-0 bg-[#0B0E17]/60 backdrop-blur-xl flex flex-col select-none transition-[width,padding] duration-200 ease-out`}
    >
      {/* Brand Header: full logo + title/version when expanded, logo-only when collapsed */}
      <div
        className={`shrink-0 flex items-center ${
          collapsed ? 'justify-center px-0 pt-1 pb-3 mb-2.5' : 'gap-3 px-2 pt-1.5 pb-3 mb-3'
        } border-b border-white/[0.08]`}
      >
        <img
          src="./owlrec-logo.png"
          alt="Owl.Rec"
          draggable={false}
          onDragStart={(e) => e.preventDefault()}
          className={`${
            collapsed ? 'w-10 h-10' : 'w-11 h-11'
          } object-contain shrink-0 pointer-events-none select-none [-webkit-user-drag:none] drop-shadow-[0_0_12px_rgba(166,176,242,0.5)] transition-all duration-200`}
        />
        {!collapsed && (
          <div className="min-w-0">
            <div className="flex items-center gap-1.5 pointer-events-none">
              <span className="text-[17px] font-extrabold tracking-[0.04em] text-white leading-none">Owl.Rec</span>
            </div>
            <div className="flex flex-wrap items-center gap-1.5 mt-1">
              <p className="text-xs font-mono-stats text-[#82DBF7] font-bold">v{appVersion}</p>
              {isLocalTestBuild && <span className="text-[10px] font-semibold text-[#FFD47D]">{t('sidebar.localTestBuild')}</span>}
              {updateInfo?.hasUpdate && (
                <button
                  onClick={() => onSelectTab('settings-system')}
                  className="btn-press inline-flex items-center gap-0.5 px-1.5 py-px rounded bg-[#FFD47D]/20 border border-[#FFD47D]/50 text-[#FFD47D] text-[10px] font-bold cursor-pointer"
                  data-owl-tip={`v${updateInfo.latestVersion}`} aria-label={`v${updateInfo.latestVersion}`}
                >
                  <ArrowUpCircle className="w-3 h-3" />
                  v{updateInfo.latestVersion}
                </button>
              )}
            </div>
          </div>
        )}
      </div>

      {/* Scrollable Body */}
      <div className="flex-1 min-h-0 overflow-y-auto overflow-x-hidden pr-0.5 flex flex-col justify-between gap-4">
        <div className={collapsed ? 'space-y-3' : 'space-y-4'}>
          {/* Core Navigation */}
          <div className="space-y-1">
            {!collapsed && (
              <p className="px-2.5 text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">
                OWL.REC CORE
              </p>
            )}
            <button
              onClick={() => onSelectTab('library')}
              data-owl-tip={collapsed ? t('nav.library') : undefined} aria-label={collapsed ? t('nav.library') : undefined}
              className={navBtnClass(activeTab === 'library')}
            >
              <Film className={`w-4 h-4 shrink-0 ${activeTab === 'library' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`} />
              {!collapsed && <span className="truncate">{t('nav.library')}</span>}
            </button>
            <button
              onClick={() => onSelectTab('editor')}
              data-owl-tip={collapsed ? t('nav.editor') : undefined} aria-label={collapsed ? t('nav.editor') : undefined}
              className={navBtnClass(activeTab === 'editor')}
            >
              <Scissors className={`w-4 h-4 shrink-0 ${activeTab === 'editor' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`} />
              {!collapsed && <span className="truncate">{t('nav.editor')}</span>}
            </button>
            <button
              onClick={() => onSelectTab('games')}
              data-owl-tip={collapsed ? t('nav.games') : undefined} aria-label={collapsed ? t('nav.games') : undefined}
              className={navBtnClass(activeTab === 'games')}
            >
              <Gamepad2 className={`w-4 h-4 shrink-0 ${activeTab === 'games' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`} />
              {!collapsed && <span className="truncate">{t('nav.games')}</span>}
            </button>
          </div>

          {collapsed && <div className="h-px mx-2 bg-white/[0.08]" />}

          {/* Add-on Navigation */}
          <div className="space-y-1" aria-label={t('nav.section.addons')} role="group">
            {!collapsed && (
              <p className="px-2.5 text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">
                {t('nav.section.addons')}
              </p>
            )}
            <button
              type="button"
              onClick={() => onSelectTab('settings-tft')}
              aria-current={activeTab === 'settings-tft' ? 'page' : undefined}
              aria-label={t('nav.plugins')}
              data-owl-tip={collapsed ? t('nav.plugins') : undefined}
              className={navBtnClass(activeTab === 'settings-tft')}
            >
              <Puzzle aria-hidden="true" className={`w-4 h-4 shrink-0 ${activeTab === 'settings-tft' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`} />
              {!collapsed && <span className="truncate">{t('nav.plugins')}</span>}
            </button>
          </div>

          {collapsed && <div className="h-px mx-2 bg-white/[0.08]" />}

          {/* SETTING Navigation */}
          <div className="space-y-1">
            {!collapsed && (
              <p className="px-2.5 text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">
                {t('nav.section.setting')}
              </p>
            )}
            <button
              onClick={() => onSelectTab('settings-general')}
              data-owl-tip={collapsed ? t('nav.general') : undefined} aria-label={collapsed ? t('nav.general') : undefined}
              className={navBtnClass(activeTab === 'settings-general')}
            >
              <SlidersHorizontal
                className={`w-4 h-4 shrink-0 ${activeTab === 'settings-general' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`}
              />
              {!collapsed && <span className="truncate">{t('nav.general')}</span>}
            </button>
            <button
              onClick={() => onSelectTab('settings-recording')}
              data-owl-tip={collapsed ? t('nav.recording') : undefined} aria-label={collapsed ? t('nav.recording') : undefined}
              className={navBtnClass(activeTab === 'settings-recording')}
            >
              <Video
                className={`w-4 h-4 shrink-0 ${activeTab === 'settings-recording' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`}
              />
              {!collapsed && <span className="truncate">{t('nav.recording')}</span>}
            </button>
            <button
              onClick={() => onSelectTab('settings-storage')}
              data-owl-tip={collapsed ? t('nav.storage') : undefined} aria-label={collapsed ? t('nav.storage') : undefined}
              className={navBtnClass(activeTab === 'settings-storage')}
            >
              <Database
                className={`w-4 h-4 shrink-0 ${activeTab === 'settings-storage' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`}
              />
              {!collapsed && <span className="truncate">{t('nav.storage')}</span>}
            </button>
            <button
              onClick={() => onSelectTab('settings-system')}
              data-owl-tip={collapsed ? t('nav.system') : undefined} aria-label={collapsed ? t('nav.system') : undefined}
              className={
                collapsed
                  ? navBtnClass(activeTab === 'settings-system')
                  : `btn-press w-full flex items-center justify-between px-2.5 py-2 rounded-md text-[13px] font-semibold cursor-pointer ${
                      activeTab === 'settings-system'
                        ? 'bg-[#A6B0F2]/14 text-white border-l-2 border-[#A6B0F2] shadow-[inset_2px_0_12px_rgba(166,176,242,0.18)]'
                        : 'text-[#9B9C9E] hover:text-white hover:bg-white/[0.05]'
                    }`
              }
            >
              {collapsed ? (
                <>
                  <Cpu className={`w-4 h-4 shrink-0 ${activeTab === 'settings-system' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`} />
                  {updateInfo?.hasUpdate && (
                    <span className="absolute top-1.5 right-2.5 w-2 h-2 rounded-full bg-[#FFD47D] shadow-[0_0_8px_#FFD47D]" />
                  )}
                </>
              ) : (
                <>
                  <span className="flex items-center gap-2.5 min-w-0">
                    <Cpu className={`w-4 h-4 shrink-0 ${activeTab === 'settings-system' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`} />
                    <span className="truncate">{t('nav.system')}</span>
                  </span>
                  {updateInfo?.hasUpdate && <span className="w-2 h-2 rounded-full bg-[#FFD47D] shadow-[0_0_8px_#FFD47D] shrink-0" />}
                </>
              )}
            </button>
            <button
              onClick={() => onSelectTab('settings-about')}
              data-owl-tip={collapsed ? t('nav.about') : undefined} aria-label={collapsed ? t('nav.about') : undefined}
              className={navBtnClass(activeTab === 'settings-about')}
            >
              <Info
                className={`w-4 h-4 shrink-0 ${activeTab === 'settings-about' ? 'text-[#A6B0F2]' : 'text-[#686B6E]'}`}
              />
              {!collapsed && <span className="truncate">{t('nav.about')}</span>}
            </button>
          </div>
        </div>

        {/* Engine + Storage Tile */}
        {collapsed ? (
          <div
            onClick={() => onSelectTab('settings-storage')}
            data-owl-tip={`${t('sidebar.quota')}: ${formatBytes(usedStorageBytes)} / ${settings.maxStorageGb}G · ${t('sidebar.encoder')}: ${encoderName}${pendingEncoderLabel ? ` · ${pendingEncoderLabel}` : ''}`}
            className="shrink-0 dpm-glass neon-edge-bottom neon-edge-bottom--cyan rounded-md p-2 flex flex-col items-center gap-1.5 cursor-pointer hover:bg-white/[0.06]"
          >
            <HardDrive className="w-4 h-4 text-[#A6B0F2]" />
            <div className="w-full h-1 rounded-full bg-white/[0.08] overflow-hidden">
              <div
                className={`h-full rounded-full transition-[width] duration-200 ${
                  pct > 90 ? 'bg-[#F03A38]' : pct > 70 ? 'bg-[#FFD47D]' : 'bg-[#82DBF7]'
                }`}
                style={{ width: `${pct}%` }}
              />
            </div>
          </div>
        ) : (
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
              <span className="font-mono-stats text-[#82DBF7]">{encoderName}</span>
            </div>
            {pendingEncoderLabel && <div className="text-right text-[10px] text-[#FFD47D]">{pendingEncoderLabel}</div>}
          </div>
        )}
      </div>
    </aside>
  );
}
