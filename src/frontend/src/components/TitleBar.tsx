import { Minus, Square, X, Disc, Play, Bookmark, LocateFixed } from 'lucide-react';
import { api, formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import type { AppSettings, RecorderStatusSnapshot } from '../types/models';
import { useWindowTitleBarGestures } from '../utils/useWindowTitleBarGestures';

interface TitleBarProps {
  status: RecorderStatusSnapshot;
  settings: AppSettings;
  onStartStandby: () => void;
  onStartScreenRec: () => void;
  onTriggerReplayOrBookmark: () => void;
  onStopRecorder: () => void;
  onRequestClose: () => void;
  onOpenRecordingSettings?: () => void;
}

export function TitleBar({
  status,
  settings,
  onStartStandby,
  onStartScreenRec,
  onTriggerReplayOrBookmark,
  onStopRecorder,
  onRequestClose,
  onOpenRecordingSettings,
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
      className="h-[48px] shrink-0 bg-[#0B0E17]/65 backdrop-blur-xl border-b border-white/[0.09] flex items-center justify-between px-3.5 gap-3 select-none cursor-default"
    >
      {/* Left: Live Status Pill */}
      <div data-no-drag className="flex items-center gap-2 min-w-0 shrink-0">
        <div className="flex items-center gap-2 px-2.5 py-1 rounded-md bg-white/[0.04] border border-white/[0.08] text-[12px]">
          <span
            className={`w-2 h-2 rounded-full transition-shadow duration-300 ${
              isRecording
                ? 'bg-[#F03A38] shadow-[0_0_8px_2px_rgba(240,58,56,0.85),0_0_16px_rgba(240,58,56,0.45)] animate-pulse'
                : isBuffering
                ? 'bg-[#4AC97E] shadow-[0_0_8px_2px_rgba(74,201,126,0.85),0_0_16px_rgba(74,201,126,0.45)] animate-pulse'
                : 'bg-[#686B6E]'
            }`}
          />
          {isRecording ? (
            <span className="text-white font-semibold flex items-center gap-1.5">
              <Disc className="w-3.5 h-3.5 text-[#F03A38]" />
              <span className="truncate max-w-[160px]">{status.activeGameName || t('title.manualRec')}</span>
              <span className="font-mono-stats text-[#F03A38]">{formatDuration(status.matchElapsedSeconds)}</span>
            </span>
          ) : isBuffering ? (
            <span className="text-[#E8E8E8] font-medium flex items-center gap-1.5">
              <span className="truncate max-w-[200px]">
                {t('title.buffering')} · {status.activeGameName || t('title.desktop')}
              </span>
            </span>
          ) : (
            <span className="text-[#9B9C9E]">{t('title.idle')}</span>
          )}
        </div>
      </div>

      {/* Center Drag Spacer */}
      <div className="h-full flex-1" />

      {/* Right: Glowing Cyan Resolution & FPS + Compact Quick Actions + Window Controls */}
      <div data-no-drag className="flex items-center gap-2 shrink-0">
        <button
          type="button"
          onClick={onOpenRecordingSettings}
          data-owl-tip={`${qualityTooltip} · ${t('title.clickToRecordingSettings')}`} aria-label={`${qualityTooltip} · ${t('title.clickToRecordingSettings')}`}
          className="btn-press px-2.5 py-1 rounded-md bg-[#82DBF7]/[0.08] hover:bg-[#82DBF7]/[0.16] border border-[#82DBF7]/35 hover:border-[#82DBF7]/70 shadow-[0_0_12px_rgba(130,219,247,0.22)] hover:shadow-[0_0_18px_rgba(130,219,247,0.42)] font-mono-stats text-[11.5px] font-bold text-[#82DBF7] [text-shadow:0_0_10px_rgba(130,219,247,0.85)] whitespace-nowrap cursor-pointer"
        >
          {qualityBadge}
        </button>

        {!isRunning ? (
          <div className="flex items-center gap-1.5">
            <button
              onClick={onStartStandby}
              disabled={!status.ffmpegReady}
              data-owl-tip={`${qualityTooltip} · ${settings.hotkeys.saveReplay}`} aria-description={`${qualityTooltip} · ${settings.hotkeys.saveReplay}`}
              className="btn-press dpm-cyan-cta h-7 px-2.5 rounded-md flex items-center gap-1.5 text-[11px] font-bold whitespace-nowrap disabled:opacity-40 cursor-pointer"
            >
              <Play className="w-3 h-3 fill-current shrink-0" />
              <span>{t('title.startStandby')}</span>
            </button>

            <button
              onClick={onStartScreenRec}
              disabled={!status.ffmpegReady}
              data-owl-tip={`${qualityTooltip} · ${settings.hotkeys.toggleRecording}`} aria-description={`${qualityTooltip} · ${settings.hotkeys.toggleRecording}`}
              className="btn-press h-7 px-2.5 rounded-md flex items-center gap-1.5 bg-[#F03A38]/14 hover:bg-[#F03A38]/24 border border-[#F03A38]/35 text-[#FCA5A5] text-[11px] font-semibold whitespace-nowrap disabled:opacity-40 cursor-pointer"
            >
              <Disc className="w-3 h-3 shrink-0" />
              <span>{t('title.startScreenRec')}</span>
            </button>
          </div>
        ) : (
          <div className="flex items-center gap-1.5">
            <button
              onClick={onTriggerReplayOrBookmark}
              disabled={!isRecording && status.isSavingReplay}
              data-owl-tip={`${t(isRecording ? 'title.bookmark' : 'sidebar.saveReplay')} (${settings.hotkeys.saveReplay})`} aria-description={`${t(isRecording ? 'title.bookmark' : 'sidebar.saveReplay')} (${settings.hotkeys.saveReplay})`}
              className="btn-press dpm-gold-cta h-7 px-2.5 rounded-md flex items-center gap-1.5 text-[11px] font-bold whitespace-nowrap cursor-pointer"
            >
              <Bookmark className="w-3 h-3 fill-current shrink-0" />
              <span>{isRecording ? t('title.bookmark') : status.isSavingReplay ? t('title.savingReplay') : t('sidebar.saveReplay')}</span>
              <kbd className="font-mono-stats text-[9.5px] px-1 py-px rounded bg-black/25 text-current/90">
                {settings.hotkeys.saveReplay}
              </kbd>
            </button>

            <button
              onClick={onStopRecorder}
              className="btn-press h-7 px-2.5 rounded-md flex items-center gap-1 bg-[#F03A38]/18 hover:bg-[#F03A38]/28 border border-[#F03A38]/40 text-[#FCA5A5] text-[11px] font-bold whitespace-nowrap cursor-pointer"
            >
              <Square className="w-2.5 h-2.5 fill-current shrink-0" />
              <span>{t('sidebar.stopRec')}</span>
            </button>
          </div>
        )}

        <div className="h-4 w-px bg-white/[0.12] mx-0.5" />

        <div className="flex items-center gap-0.5">
          <button
            type="button"
            onClick={() => void api.centerWindow()}
            className="btn-press w-7 h-7 rounded flex items-center justify-center text-[#9B9C9E] hover:text-white hover:bg-white/[0.06] cursor-pointer"
            aria-label={t('title.centerWindow')}
            data-owl-tip={t('title.centerWindow')}
          >
            <LocateFixed className="w-3.5 h-3.5" aria-hidden="true" />
          </button>
          <button
            onClick={() => api.minimizeWindow()}
            className="btn-press w-7 h-7 rounded flex items-center justify-center text-[#9B9C9E] hover:text-white hover:bg-white/[0.06] cursor-pointer"
            data-owl-tip={t('title.minimize')} aria-label={t('title.minimize')}
          >
            <Minus className="w-3.5 h-3.5" />
          </button>
          <button
            onClick={() => api.maximizeWindow()}
            className="btn-press w-7 h-7 rounded flex items-center justify-center text-[#9B9C9E] hover:text-white hover:bg-white/[0.06] cursor-pointer"
            data-owl-tip={t('title.maximize')} aria-label={t('title.maximize')}
          >
            <Square className="w-3 h-3" />
          </button>
          <button
            onClick={onRequestClose}
            className="btn-press w-7 h-7 rounded flex items-center justify-center text-[#9B9C9E] hover:text-[#F03A38] hover:bg-[#F03A38]/15 cursor-pointer"
            data-owl-tip={t('title.close')} aria-label={t('title.close')}
          >
            <X className="w-3.5 h-3.5" />
          </button>
        </div>
      </div>
    </header>
  );
}
