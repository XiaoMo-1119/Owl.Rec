import {
  Bookmark,
  Cpu,
  Database,
  Disc,
  Film,
  Gamepad2,
  Info,
  Minus,
  Play,
  Plus,
  Puzzle,
  Scissors,
  SlidersHorizontal,
  Square,
  Video,
  X,
} from 'lucide-react';
import { api } from '../api/bridge';
import { useI18n } from '../i18n';
import type { AppSettings, RecorderStatusSnapshot } from '../types/models';
import { useWindowTitleBarGestures } from '../utils/useWindowTitleBarGestures';
import type { NavTab } from './Sidebar';

export interface TitleBarTabItem {
  id: string;
  title: string;
  nav: NavTab;
  isClip?: boolean;
}

interface TitleBarProps {
  status: RecorderStatusSnapshot;
  settings: AppSettings;
  tabs?: TitleBarTabItem[];
  activeTabId?: string;
  onSelectWorkspaceTab?: (id: string) => void;
  onNewWorkspaceTab?: () => void;
  onCloseWorkspaceTab?: (id: string) => void;
  onStartStandby: () => void;
  onStartScreenRec: () => void;
  onTriggerReplayOrBookmark: () => void;
  onStopRecorder: () => void;
  onRequestClose: () => void;
  onOpenRecordingSettings?: () => void;
}

function TabIcon({ nav, isClip }: { nav: NavTab; isClip?: boolean }) {
  const cls = 'w-3 h-3 shrink-0';
  if (isClip || nav === 'library') return <Film className={cls} />;
  if (nav === 'editor') return <Scissors className={cls} />;
  if (nav === 'games') return <Gamepad2 className={cls} />;
  if (nav === 'settings-tft') return <Puzzle className={cls} />;
  if (nav === 'settings-recording') return <Video className={cls} />;
  if (nav === 'settings-storage') return <Database className={cls} />;
  if (nav === 'settings-system') return <Cpu className={cls} />;
  if (nav === 'settings-about') return <Info className={cls} />;
  return <SlidersHorizontal className={cls} />;
}

export function TitleBar({
  status,
  settings,
  tabs = [],
  activeTabId,
  onSelectWorkspaceTab,
  onNewWorkspaceTab,
  onCloseWorkspaceTab,
  onStartStandby,
  onStartScreenRec,
  onTriggerReplayOrBookmark,
  onStopRecorder,
  onRequestClose,
}: TitleBarProps) {
  const { t } = useI18n();
  const gestures = useWindowTitleBarGestures();
  const isBuffering = status.state === 'Buffering';
  const isRecording = status.state === 'RecordingMatch';
  const isRunning = isBuffering || isRecording;
  const replayPre = settings.replayBufferSeconds;

  const resolutionLabel =
    settings.resolution === 'Native'
      ? t('sidebar.native')
      : `${settings.resolution.replace('P', '')}p`;
  const qualityBadge = `${resolutionLabel} ${settings.fps}FPS`;
  const qualityTooltip = `${qualityBadge} · ${replayPre}s+${settings.replayPostSeconds}s`;

  return (
    <header
      {...gestures}
      className="h-[36px] shrink-0 bg-[#0B0E17]/72 backdrop-blur-xl border-b border-white/[0.08] flex items-center justify-between px-2 gap-1.5 select-none cursor-default"
    >
      {/* Left: Browser-Style Shrinkable Tab Strip + Draggable Header Gap */}
      <div className="flex items-center gap-1 min-w-0 flex-1 overflow-hidden">
        {tabs.length > 0 && (
          <div data-no-drag className="flex items-center gap-1 min-w-0 flex-[0_1_auto] max-w-[calc(100%-24px)] py-0.5 overflow-hidden">
            <div role="tablist" className="flex items-center gap-1 min-w-0 overflow-hidden">
              {tabs.map((item) => {
                const isActive = item.id === activeTabId;
                return (
                  <div
                    key={item.id}
                    role="tab"
                    aria-selected={isActive}
                    onClick={() => onSelectWorkspaceTab?.(item.id)}
                    onAuxClick={(e) => {
                      if (e.button === 1) {
                        e.preventDefault();
                        onCloseWorkspaceTab?.(item.id);
                      }
                    }}
                    title={item.title}
                    className={`group/tab relative h-6 w-[156px] min-w-[40px] flex-initial shrink pl-2 pr-2 rounded-md border flex items-center gap-1.5 text-[11px] cursor-pointer transition-colors overflow-hidden ${
                      isActive
                        ? 'bg-[#171E31]/95 border-[#A6B0F2]/40 text-white shadow-[inset_0_1px_0_rgba(255,255,255,0.08)]'
                        : 'bg-white/[0.03] border-white/[0.06] text-[#9B9C9E] hover:bg-white/[0.07] hover:text-white'
                    }`}
                  >
                    <span className={isActive ? 'text-[#82DBF7] shrink-0' : 'text-[#686B6E] group-hover/tab:text-[#CDCECF] shrink-0'}>
                      <TabIcon nav={item.nav} isClip={item.isClip} />
                    </span>
                    <span className="truncate flex-1 min-w-0 font-medium">{item.title}</span>
                    <button
                      type="button"
                      aria-label={`${t('title.closeTab')}: ${item.title}`}
                      data-owl-tip={t('title.closeTab')}
                      onClick={(e) => {
                        e.stopPropagation();
                        onCloseWorkspaceTab?.(item.id);
                      }}
                      className="absolute right-1 top-1/2 -translate-y-1/2 w-4 h-4 rounded flex items-center justify-center bg-[#171E31]/90 text-[#9B9C9E] hover:text-white hover:bg-white/[0.18] opacity-0 pointer-events-none group-hover/tab:opacity-100 group-hover/tab:pointer-events-auto focus-visible:opacity-100 focus-visible:pointer-events-auto transition-opacity duration-150 cursor-pointer"
                    >
                      <X className="w-2.5 h-2.5" />
                    </button>
                  </div>
                );
              })}
            </div>

            {onNewWorkspaceTab && (
              <button
                type="button"
                onClick={onNewWorkspaceTab}
                aria-label={t('title.newTab')}
                data-owl-tip={t('title.newTab')}
                className="btn-press w-6 h-6 rounded-md flex items-center justify-center shrink-0 text-[#9B9C9E] hover:text-white hover:bg-white/[0.08] border border-transparent hover:border-white/[0.08] cursor-pointer"
              >
                <Plus className="w-3.5 h-3.5" />
              </button>
            )}
          </div>
        )}

        {/* Drag gap inside header */}
        <div className="h-full flex-1 min-w-[20px]" />
      </div>

      {/* Right: Slim Icon Action Buttons & Window Controls */}
      <div data-no-drag className="flex items-center gap-1.5 shrink-0">
        {!isRunning ? (
          <div className="flex items-center gap-1">
            <button
              type="button"
              onClick={onStartStandby}
              disabled={!status.ffmpegReady}
              aria-label={t('title.startStandby')}
              data-owl-tip={`${t('title.startStandby')} · ${qualityTooltip} · ${settings.hotkeys.saveReplay}`}
              aria-description={`${qualityTooltip} · ${settings.hotkeys.saveReplay}`}
              className="btn-press dpm-cyan-cta w-7 h-6 rounded-md flex items-center justify-center disabled:opacity-40 cursor-pointer"
            >
              <Play className="w-3 h-3 fill-current shrink-0" />
            </button>

            <button
              type="button"
              onClick={onStartScreenRec}
              disabled={!status.ffmpegReady}
              aria-label={t('title.startScreenRec')}
              data-owl-tip={`${t('title.startScreenRec')} · ${qualityTooltip} · ${settings.hotkeys.toggleRecording}`}
              aria-description={`${qualityTooltip} · ${settings.hotkeys.toggleRecording}`}
              className="btn-press w-7 h-6 rounded-md flex items-center justify-center bg-[#F03A38]/14 hover:bg-[#F03A38]/24 border border-[#F03A38]/35 text-[#FCA5A5] disabled:opacity-40 cursor-pointer"
            >
              <Disc className="w-3 h-3 shrink-0" />
            </button>
          </div>
        ) : (
          <div className="flex items-center gap-1">
            <button
              onClick={onTriggerReplayOrBookmark}
              disabled={!isRecording && status.isSavingReplay}
              data-owl-tip={`${t(isRecording ? 'title.bookmark' : 'sidebar.saveReplay')} (${settings.hotkeys.saveReplay})`}
              aria-description={`${t(isRecording ? 'title.bookmark' : 'sidebar.saveReplay')} (${settings.hotkeys.saveReplay})`}
              className="btn-press dpm-gold-cta h-6 px-2 rounded-md flex items-center gap-1 text-[11px] font-bold whitespace-nowrap cursor-pointer"
            >
              <Bookmark className="w-2.5 h-2.5 fill-current shrink-0" />
              <span>{isRecording ? t('title.bookmark') : status.isSavingReplay ? t('title.savingReplay') : t('sidebar.saveReplay')}</span>
              <kbd className="font-mono-stats text-[9px] px-1 py-px rounded bg-black/25 text-current/90">
                {settings.hotkeys.saveReplay}
              </kbd>
            </button>

            <button
              onClick={onStopRecorder}
              className="btn-press h-6 px-2 rounded-md flex items-center gap-1 bg-[#F03A38]/18 hover:bg-[#F03A38]/28 border border-[#F03A38]/40 text-[#FCA5A5] text-[11px] font-bold whitespace-nowrap cursor-pointer"
            >
              <Square className="w-2 h-2 fill-current shrink-0" />
              <span>{t('sidebar.stopRec')}</span>
            </button>
          </div>
        )}

        <div className="h-3.5 w-px bg-white/[0.12] mx-0.5" />

        <div className="flex items-center gap-0.5">
          <button
            onClick={() => api.minimizeWindow()}
            className="btn-press w-6 h-6 rounded flex items-center justify-center text-[#9B9C9E] hover:text-white hover:bg-white/[0.06] cursor-pointer"
            data-owl-tip={t('title.minimize')}
            aria-label={t('title.minimize')}
          >
            <Minus className="w-3 h-3" />
          </button>
          <button
            onClick={() => api.maximizeWindow()}
            className="btn-press w-6 h-6 rounded flex items-center justify-center text-[#9B9C9E] hover:text-white hover:bg-white/[0.06] cursor-pointer"
            data-owl-tip={t('title.maximize')}
            aria-label={t('title.maximize')}
          >
            <Square className="w-2.5 h-2.5" />
          </button>
          <button
            onClick={onRequestClose}
            className="btn-press w-6 h-6 rounded flex items-center justify-center text-[#9B9C9E] hover:text-[#F03A38] hover:bg-[#F03A38]/15 cursor-pointer"
            data-owl-tip={t('title.close')}
            aria-label={t('title.close')}
          >
            <X className="w-3 h-3" />
          </button>
        </div>
      </div>
    </header>
  );
}
