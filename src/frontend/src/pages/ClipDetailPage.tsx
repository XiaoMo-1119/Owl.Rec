import { useEffect, useRef, useState } from 'react';
import {
  ArrowLeft,
  Check,
  Copy,
  Edit3,
  FolderOpen,
  Scissors,
  Send,
  Star,
  Trash2,
} from 'lucide-react';
import { api, bridge, formatBytes, formatDuration } from '../api/bridge';
import { EventIcon, getEventVisual } from '../components/EventIcon';
import { EventTimeline } from '../components/EventTimeline';
import { ExportModal } from '../components/ExportModal';
import { GameIcon } from '../components/GameIcon';
import type { ClipRecord } from '../types/models';
import { useChampionIconUrl } from '../utils/championIcons';

interface ClipDetailPageProps {
  clip: ClipRecord;
  mediaServerBaseUrl: string;
  onBack: () => void;
  onClipUpdated: (clip: ClipRecord) => void;
  onClipDeleted: (clipId: string) => void;
  onNotify: (msg: string) => void;
}

export function ClipDetailPage({
  clip,
  mediaServerBaseUrl,
  onBack,
  onClipUpdated,
  onClipDeleted,
  onNotify,
}: ClipDetailPageProps) {
  const videoRef = useRef<HTMLVideoElement>(null);
  const [duration, setDuration] = useState(Math.max(1, clip.durationSeconds));
  const [currentTime, setCurrentTime] = useState(0);
  const [trimStart, setTrimStart] = useState(0);
  const [trimEnd, setTrimEnd] = useState(Math.max(1, clip.durationSeconds));

  const [editingTitle, setEditingTitle] = useState(false);
  const [titleDraft, setTitleDraft] = useState(clip.title);

  const [exportOpen, setExportOpen] = useState(false);
  const [exportTitle, setExportTitle] = useState('');
  const [exportProgress, setExportProgress] = useState(0);
  const [exportedClip, setExportedClip] = useState<ClipRecord | null>(null);
  const [exportError, setExportError] = useState<string | null>(null);

  useEffect(() => {
    setTitleDraft(clip.title);
    const dur = Math.max(1, clip.durationSeconds);
    setDuration(dur);
    setTrimStart(0);
    setTrimEnd(dur);
  }, [clip.id, clip.durationSeconds, clip.title]);

  useEffect(() => {
    return bridge.on<{ percent: number }>('export:progress', (p) => {
      setExportProgress(p.percent);
    });
  }, []);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if ((e.target as HTMLElement)?.tagName === 'INPUT') return;
      const vid = videoRef.current;
      if (!vid) return;

      if (e.code === 'Space') {
        e.preventDefault();
        if (vid.paused) vid.play();
        else vid.pause();
      } else if (e.code === 'ArrowLeft') {
        e.preventDefault();
        vid.currentTime = Math.max(0, vid.currentTime - 5);
      } else if (e.code === 'ArrowRight') {
        e.preventDefault();
        vid.currentTime = Math.min(duration, vid.currentTime + 5);
      } else if (e.key.toLowerCase() === 'i') {
        setTrimStart(Math.min(vid.currentTime, trimEnd - 0.5));
      } else if (e.key.toLowerCase() === 'o') {
        setTrimEnd(Math.max(vid.currentTime, trimStart + 0.5));
      }
    };

    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [duration, trimStart, trimEnd]);

  const seekTo = (t: number) => {
    if (videoRef.current) {
      videoRef.current.currentTime = t;
      setCurrentTime(t);
    }
  };

  const handleSaveTitle = async () => {
    setEditingTitle(false);
    if (!titleDraft.trim() || titleDraft.trim() === clip.title) return;
    const updated = await api.renameClip(clip.id, titleDraft.trim());
    onClipUpdated(updated);
  };

  const handleToggleFavorite = async () => {
    const next = !clip.isFavorite;
    await api.toggleFavorite(clip.id, next);
    onClipUpdated({ ...clip, isFavorite: next });
  };

  const handleCopyFile = async (targetClipId: string) => {
    await api.copyToClipboard(targetClipId);
    onNotify('已複製影片檔案，可直接在 Discord 貼上傳送');
  };

  const handleTrim = async (lossless: boolean) => {
    setExportOpen(true);
    setExportTitle(lossless ? '極速無損裁切匯出' : '精準重編碼裁切匯出');
    setExportProgress(0);
    setExportedClip(null);
    setExportError(null);

    try {
      const res = await api.trimClip(clip.id, trimStart, trimEnd, lossless);
      setExportedClip(res);
      setExportProgress(100);
    } catch (err) {
      setExportError(err instanceof Error ? err.message : String(err));
    }
  };

  const handleDiscordExport = async (targetMb: number) => {
    setExportOpen(true);
    setExportTitle(`Discord ${targetMb}MB 壓縮匯出`);
    setExportProgress(0);
    setExportedClip(null);
    setExportError(null);

    try {
      const res = await api.exportDiscord(clip.id, trimStart, trimEnd, targetMb);
      setExportedClip(res);
      setExportProgress(100);
    } catch (err) {
      setExportError(err instanceof Error ? err.message : String(err));
    }
  };

  const handleDelete = async () => {
    await api.deleteClip(clip.id);
    onClipDeleted(clip.id);
  };

  const chapters = clip.metadata?.chapters ?? [];
  const champIconUrl = useChampionIconUrl(clip.metadata?.championId, clip.metadata?.championName);
  const videoSrc = `${mediaServerBaseUrl}/media/${clip.id}?v=${encodeURIComponent(clip.filePath)}_${Math.round(clip.fileSizeBytes)}`;

  return (
    <div className="h-full flex flex-col overflow-hidden">
      {/* Top Bar */}
      <div className="shrink-0 px-6 py-3 border-b border-white/[0.09] bg-[#0B0E17]/58 backdrop-blur-xl flex items-center justify-between gap-4">
        <div className="flex items-center gap-3 min-w-0">
          <button
            onClick={onBack}
            className="btn-press flex items-center gap-1.5 px-2.5 py-1.5 rounded-md bg-white/[0.05] hover:bg-white/[0.09] border border-white/[0.08] text-xs font-semibold text-[#E8E8E8] cursor-pointer"
          >
            <ArrowLeft className="w-3.5 h-3.5" />
            返回
          </button>

          {clip.gameId === 'lol' && champIconUrl && (
            <img
              src={champIconUrl}
              alt={clip.metadata?.championName ?? 'Champion'}
              className="w-8 h-8 rounded border border-[#C89B3C]/80 object-cover shrink-0 bg-[#0D0F10]"
            />
          )}

          {editingTitle ? (
            <div className="flex items-center gap-1.5">
              <input
                value={titleDraft}
                onChange={(e) => setTitleDraft(e.target.value)}
                onKeyDown={(e) => e.key === 'Enter' && handleSaveTitle()}
                autoFocus
                className="px-2.5 py-1 rounded-md bg-[#131619] border border-[#A6B0F2]/50 text-sm text-white focus:outline-none w-80"
              />
              <button
                onClick={handleSaveTitle}
                className="btn-press dpm-gold-cta p-1.5 rounded cursor-pointer"
              >
                <Check className="w-3.5 h-3.5" />
              </button>
            </div>
          ) : (
            <button
              onClick={() => setEditingTitle(true)}
              className="flex items-center gap-2 text-sm font-bold text-white hover:text-[#A6B0F2] truncate cursor-pointer"
              title="重新命名"
            >
              <span className="truncate">{clip.title}</span>
              <Edit3 className="w-3.5 h-3.5 text-[#686B6E] shrink-0" />
            </button>
          )}
        </div>

        <div className="flex items-center gap-2 shrink-0">
          <button
            onClick={handleToggleFavorite}
            className={`btn-press flex items-center gap-1.5 px-2.5 py-1.5 rounded-md border text-xs font-semibold cursor-pointer ${
              clip.isFavorite
                ? 'bg-[#FFD47D]/15 border-[#FFD47D]/45 text-[#FFD47D]'
                : 'bg-white/[0.04] border-white/[0.08] text-[#E8E8E8] hover:bg-white/[0.08]'
            }`}
          >
            <Star className={`w-3.5 h-3.5 ${clip.isFavorite ? 'fill-current' : ''}`} />
            {clip.isFavorite ? '已收藏' : '收藏'}
          </button>

          <button
            onClick={() => api.openInExplorer(clip.id)}
            className="btn-press flex items-center gap-1.5 px-2.5 py-1.5 rounded-md bg-white/[0.04] hover:bg-white/[0.08] border border-white/[0.08] text-xs font-semibold text-[#E8E8E8] cursor-pointer"
          >
            <FolderOpen className="w-3.5 h-3.5" />
            資料夾
          </button>

          <button
            onClick={handleDelete}
            className="btn-press flex items-center gap-1.5 px-2.5 py-1.5 rounded-md bg-[#F03A38]/12 hover:bg-[#F03A38]/20 border border-[#F03A38]/30 text-xs font-semibold text-[#F03A38] cursor-pointer"
          >
            <Trash2 className="w-3.5 h-3.5" />
            刪除
          </button>
        </div>
      </div>

      {/* Main Split Content */}
      <div className="flex-1 min-h-0 flex overflow-hidden">
        {/* Left Player + Timeline */}
        <div className="flex-1 min-w-0 p-5 flex flex-col gap-3.5 overflow-y-auto">
          <div className="flex-1 min-h-[280px] rounded-md bg-[#060708] border border-white/[0.08] overflow-hidden flex items-center justify-center shadow-lg">
            <video
              ref={videoRef}
              src={videoSrc}
              controls
              className="w-full h-full max-h-[560px] object-contain"
              onLoadedMetadata={(e) => {
                const d = e.currentTarget.duration;
                if (Number.isFinite(d) && d > 0) {
                  setDuration(d);
                  setTrimEnd(d);
                }
              }}
              onTimeUpdate={(e) => setCurrentTime(e.currentTarget.currentTime)}
            />
          </div>

          <EventTimeline
            duration={duration}
            currentTime={currentTime}
            trimStart={trimStart}
            trimEnd={trimEnd}
            events={clip.events}
            chapters={chapters}
            matchDurationSeconds={clip.metadata?.matchDurationSeconds}
            onSeek={seekTo}
            onTrimChange={(s, e) => {
              setTrimStart(s);
              setTrimEnd(e);
            }}
          />

          <div className="flex items-center gap-4 text-[11px] text-[#9B9C9E]">
            <span><kbd className="font-mono-stats text-white">Space</kbd> 播放/暫停</span>
            <span><kbd className="font-mono-stats text-white">← / →</kbd> ±5s</span>
            <span><kbd className="font-mono-stats text-white">I / O</kbd> 設定裁切起迄</span>
          </div>
        </div>

        {/* Right Inspector & Export Panel */}
        <aside className="w-[316px] shrink-0 border-l border-white/[0.09] bg-[#0B0E17]/58 backdrop-blur-xl p-4 overflow-y-auto space-y-5">
          {/* Export */}
          <div className="space-y-2">
            <h4 className="text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">匯出與分享</h4>
            <button
              onClick={() => handleCopyFile(clip.id)}
              className="btn-press dpm-gold-cta w-full flex items-center justify-center gap-2 py-2 px-3 rounded-md text-xs font-bold cursor-pointer"
            >
              <Copy className="w-3.5 h-3.5" />
              複製檔案（貼上 Discord）
            </button>

            <div className="grid grid-cols-2 gap-1.5">
              <button
                onClick={() => handleDiscordExport(10)}
                className="btn-press dpm-glass flex items-center justify-center gap-1.5 py-2 px-2 rounded-md hover:bg-white/[0.08] text-xs font-semibold text-white cursor-pointer"
              >
                <Send className="w-3.5 h-3.5 text-[#82DBF7]" />
                Discord 10MB
              </button>
              <button
                onClick={() => handleDiscordExport(25)}
                className="btn-press dpm-glass flex items-center justify-center gap-1.5 py-2 px-2 rounded-md hover:bg-white/[0.08] text-xs font-semibold text-white cursor-pointer"
              >
                <Send className="w-3.5 h-3.5 text-[#A6B0F2]" />
                Discord 25MB
              </button>
            </div>

            <button
              onClick={() => handleTrim(true)}
              className="btn-press dpm-glass w-full flex items-center justify-center gap-1.5 py-2 px-3 rounded-md hover:bg-white/[0.08] text-xs font-semibold text-[#E8E8E8] cursor-pointer"
            >
              <Scissors className="w-3.5 h-3.5 text-[#4AC97E]" />
              無損裁切所選區間
            </button>
          </div>

          {/* Match / Technical Metadata */}
          <div className="border-t border-white/[0.08] pt-4 space-y-2">
            <h4 className="text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">影片資訊</h4>
            <div className="dpm-glass rounded-md p-3 grid grid-cols-2 gap-y-1.5 text-xs">
              <span className="text-[#9B9C9E]">遊戲</span>
              <span className="text-white font-semibold text-right inline-flex items-center justify-end gap-1.5 truncate">
                <GameIcon gameId={clip.gameId} size={13} />
                <span className="truncate">{clip.gameName}</span>
              </span>
              <span className="text-[#9B9C9E]">檔案大小</span>
              <span className="text-[#82DBF7] text-right font-mono-stats">{formatBytes(clip.fileSizeBytes)}</span>
              <span className="text-[#9B9C9E]">時長</span>
              <span className="text-white text-right font-mono-stats">{formatDuration(duration)}</span>
              {clip.metadata?.encoderUsed && (
                <>
                  <span className="text-[#9B9C9E]">編碼器</span>
                  <span className="text-[#A6B0F2] text-right font-mono-stats">{clip.metadata.encoderUsed}</span>
                </>
              )}
              {clip.metadata?.championName && (
                <>
                  <span className="text-[#9B9C9E]">英雄 / KDA</span>
                  <span className="text-white text-right font-mono-stats">
                    {clip.metadata.championName} ({clip.metadata.kills ?? 0}/{clip.metadata.deaths ?? 0}/
                    {clip.metadata.assists ?? 0})
                  </span>
                </>
              )}
            </div>
          </div>

          {/* Stitched Match Highlight Chapters */}
          {chapters.length > 1 && (
            <div className="border-t border-white/[0.08] pt-4 space-y-2">
              <div className="flex items-center justify-between">
                <h4 className="text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">同場精華段落</h4>
                <span className="text-[11px] font-mono-stats text-[#A6B0F2]">{chapters.length}</span>
              </div>
              <div className="space-y-1.5">
                {chapters.map((ch, idx) => (
                  <div
                    key={ch.id}
                    className="dpm-glass flex items-center justify-between gap-2 px-2.5 py-2 rounded-md"
                  >
                    <button
                      onClick={() => seekTo(ch.startSeconds)}
                      className="text-left min-w-0 flex-1 cursor-pointer"
                    >
                      <p className="text-xs font-semibold text-white truncate hover:text-[#A6B0F2]">
                        #{idx + 1} {ch.label}
                      </p>
                      <p className="text-[10px] font-mono-stats text-[#9B9C9E]">
                        {formatDuration(ch.gameStartSeconds ?? ch.startSeconds)} - {formatDuration(ch.gameEndSeconds ?? ch.endSeconds)}
                      </p>
                    </button>
                    <button
                      onClick={() => {
                        setTrimStart(ch.startSeconds);
                        setTrimEnd(Math.min(duration, ch.endSeconds));
                        seekTo(ch.startSeconds);
                      }}
                      className="btn-press shrink-0 px-2 py-1 rounded bg-[#A6B0F2]/15 hover:bg-[#A6B0F2]/25 border border-[#A6B0F2]/30 text-[10px] font-semibold text-[#A6B0F2] cursor-pointer"
                    >
                      選取此段
                    </button>
                  </div>
                ))}
              </div>
            </div>
          )}

          {/* Events Jump List */}
          <div className="border-t border-white/[0.08] pt-4 space-y-2">
            <div className="flex items-center justify-between">
              <h4 className="text-[10px] font-bold uppercase tracking-[0.08em] text-[#686B6E]">時間軸事件</h4>
              <span className="text-[11px] font-mono-stats text-[#9B9C9E]">{clip.events.length}</span>
            </div>

            {clip.events.length === 0 ? (
              <p className="text-xs text-[#686B6E] py-2">尚無標記事件</p>
            ) : (
              <div className="space-y-1.5">
                {clip.events.map((ev) => {
                  const visual = getEventVisual(ev.eventType, ev.label);
                  return (
                    <button
                      key={ev.id}
                      onClick={() => seekTo(Math.max(0, ev.offsetSeconds - 3))}
                      className="btn-press dpm-glass w-full flex items-center justify-between gap-2 px-2.5 py-2 rounded-md hover:bg-white/[0.07] text-left cursor-pointer"
                    >
                      <span className={`inline-flex items-center gap-1.5 text-xs font-medium ${visual.textClass}`}>
                        <EventIcon eventType={ev.eventType} label={ev.label} size={13} />
                        <span className="text-white">{ev.label}</span>
                      </span>
                      <span className="text-[11px] font-mono-stats text-[#82DBF7]">
                        {formatDuration(ev.gameTimeSeconds ?? ev.offsetSeconds)}
                      </span>
                    </button>
                  );
                })}
              </div>
            )}
          </div>
        </aside>
      </div>

      <ExportModal
        open={exportOpen}
        title={exportTitle}
        progress={exportProgress}
        exportedClip={exportedClip}
        error={exportError}
        onCopyExported={(id) => handleCopyFile(id)}
        onClose={() => setExportOpen(false)}
      />
    </div>
  );
}
