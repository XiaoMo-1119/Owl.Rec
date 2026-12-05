import { useEffect, useRef } from 'react';
import { Minus, Square, X, Search, Bookmark, Disc, Play, BookmarkPlus } from 'lucide-react';
import { api, formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import type { RecorderStatusSnapshot } from '../types/models';

interface TitleBarProps {
  status: RecorderStatusSnapshot;
  replayBufferSeconds: number;
  searchQuery: string;
  onSearchChange: (q: string) => void;
  onQuickSaveReplay: () => void;
  onStartBuffer: () => void;
  onAddBookmark: () => void;
  onRequestClose: () => void;
}

export function TitleBar({
  status,
  replayBufferSeconds,
  searchQuery,
  onSearchChange,
  onQuickSaveReplay,
  onStartBuffer,
  onAddBookmark,
  onRequestClose,
}: TitleBarProps) {
  const { t } = useI18n();
  const searchInputRef = useRef<HTMLInputElement>(null);
  const isBuffering = status.state === 'Buffering';
  const isRecording = status.state === 'RecordingMatch';

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        searchInputRef.current?.focus();
        searchInputRef.current?.select();
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, []);

  const handleMouseDown = (e: React.MouseEvent<HTMLElement>) => {
    if (e.button !== 0) return;
    if ((e.target as HTMLElement).closest('button, a, input, [data-no-drag]')) return;
    void api.startWindowDrag();
  };

  const handleDoubleClick = (e: React.MouseEvent<HTMLElement>) => {
    if ((e.target as HTMLElement).closest('button, a, input, [data-no-drag]')) return;
    void api.maximizeWindow();
  };

  return (
    <header
      onMouseDown={handleMouseDown}
      onDoubleClick={handleDoubleClick}
      className="h-[48px] shrink-0 bg-[#0B0E17]/65 backdrop-blur-xl border-b border-white/[0.09] flex items-center justify-between px-3.5 gap-4 select-none cursor-default"
    >
      {/* Left: Live Status Pill */}
      <div data-no-drag className="flex items-center gap-2 min-w-0">
        <div className="flex items-center gap-2 px-2.5 py-1 rounded-md bg-white/[0.04] border border-white/[0.08] text-[12px]">
          <span
            className={`w-2 h-2 rounded-full ${
              isRecording
                ? 'bg-[#F03A38] animate-pulse'
                : isBuffering
                ? 'bg-[#4AC97E] animate-pulse'
                : 'bg-[#686B6E]'
            }`}
          />
          {isRecording ? (
            <span className="text-white font-semibold flex items-center gap-1.5">
              <Disc className="w-3.5 h-3.5 text-[#F03A38]" />
              <span className="truncate max-w-[140px]">{status.activeGameName || t('title.manualRec')}</span>
              <span className="font-mono-stats text-[#F03A38]">{formatDuration(status.matchElapsedSeconds)}</span>
            </span>
          ) : isBuffering ? (
            <span className="text-[#E8E8E8] font-medium flex items-center gap-1.5">
              <span className="truncate max-w-[140px]">
                {t('title.buffering')} · {status.activeGameName || t('title.desktop')}
              </span>
              <span className="font-mono-stats text-[#4AC97E]">
                {Math.min(replayBufferSeconds, Math.floor(status.bufferDurationSeconds))}s/{replayBufferSeconds}s
              </span>
            </span>
          ) : (
            <span className="text-[#9B9C9E]">{t('title.idle')}</span>
          )}
        </div>
      </div>

      {/* Center: DPM-style Search Bar */}
      <div data-no-drag className="flex-1 max-w-md relative">
        <Search className="w-3.5 h-3.5 text-[#686B6E] absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none" />
        <input
          ref={searchInputRef}
          type="text"
          value={searchQuery}
          onChange={(e) => onSearchChange(e.target.value)}
          placeholder={t('title.searchPlaceholder')}
          className="w-full h-8 pl-8 pr-14 rounded-lg bg-white/[0.06] hover:bg-white/[0.09] focus:bg-white/[0.1] backdrop-blur-md border border-white/[0.11] focus:border-[#A6B0F2]/60 focus:outline-none text-xs text-white placeholder:text-[#9B9C9E] transition-colors shadow-[inset_0_1px_0_rgba(255,255,255,0.08)]"
        />
        <kbd className="font-mono-stats text-[10px] text-[#9B9C9E] bg-[#0D0F10] border border-white/[0.08] rounded px-1.5 py-0.5 absolute right-2 top-1/2 -translate-y-1/2 pointer-events-none">
          Ctrl+K
        </kbd>
      </div>

      {/* Right: DPM Legendary Gold CTA + Window Controls */}
      <div data-no-drag className="flex items-center gap-2 shrink-0">
        {isBuffering || isRecording ? (
          <>
            <button
              onClick={onAddBookmark}
              className="btn-press h-8 px-2.5 rounded-md bg-white/[0.06] hover:bg-white/[0.1] border border-white/[0.08] text-[#DECCFB] text-xs font-semibold flex items-center gap-1.5 cursor-pointer"
              title={t('title.bookmark')}
            >
              <BookmarkPlus className="w-3.5 h-3.5" />
              {t('title.bookmark')}
            </button>
            <button
              onClick={onQuickSaveReplay}
              className="btn-press dpm-gold-cta h-8 px-3 rounded-md text-xs font-bold flex items-center gap-1.5 cursor-pointer"
              title={t('title.saveLastN', { n: replayBufferSeconds })}
            >
              <Bookmark className="w-3.5 h-3.5 fill-current" />
              {t('title.saveLastN', { n: replayBufferSeconds })}
            </button>
          </>
        ) : (
          <button
            onClick={onStartBuffer}
            disabled={!status.ffmpegReady}
            className="btn-press dpm-gold-cta h-8 px-3 rounded-md text-xs font-bold flex items-center gap-1.5 disabled:opacity-40 cursor-pointer"
          >
            <Play className="w-3.5 h-3.5 fill-current" />
            {t('title.armLastN', { n: replayBufferSeconds })}
          </button>
        )}

        <div className="h-4 w-[1px] bg-white/[0.08] mx-0.5" />

        <div className="flex items-center gap-0.5">
          <button
            onClick={() => api.minimizeWindow()}
            className="btn-press w-7 h-7 rounded flex items-center justify-center text-[#9B9C9E] hover:text-white hover:bg-white/[0.06] cursor-pointer"
            title={t('title.minimize')}
          >
            <Minus className="w-3.5 h-3.5" />
          </button>
          <button
            onClick={() => api.maximizeWindow()}
            className="btn-press w-7 h-7 rounded flex items-center justify-center text-[#9B9C9E] hover:text-white hover:bg-white/[0.06] cursor-pointer"
            title={t('title.maximize')}
          >
            <Square className="w-3 h-3" />
          </button>
          <button
            onClick={onRequestClose}
            className="btn-press w-7 h-7 rounded flex items-center justify-center text-[#9B9C9E] hover:text-[#F03A38] hover:bg-[#F03A38]/15 cursor-pointer"
            title={t('title.close')}
          >
            <X className="w-3.5 h-3.5" />
          </button>
        </div>
      </div>
    </header>
  );
}
