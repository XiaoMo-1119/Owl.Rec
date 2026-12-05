import { useEffect, useMemo, useRef, useState } from 'react';
import {
  Check,
  CheckSquare,
  ChevronDown,
  ChevronRight,
  Copy,
  Download,
  Film,
  LayoutGrid,
  List,
  Loader2,
  Play,
  Star,
  Trash2,
  X,
} from 'lucide-react';
import { formatBytes, formatDuration } from '../api/bridge';
import { ClipCard, groupClipEvents } from '../components/ClipCard';
import { EventIcon, getEventVisual } from '../components/EventIcon';
import { GameIcon } from '../components/GameIcon';
import type { ClipRecord, ClipType, DownloadProgress, GameProfile, RecorderStatusSnapshot } from '../types/models';
import { useChampionIconUrl } from '../utils/championIcons';

interface LibraryPageProps {
  clips: ClipRecord[];
  allKnownClips: ClipRecord[];
  gameProfiles: GameProfile[];
  status: RecorderStatusSnapshot;
  mediaServerBaseUrl: string;
  selectedGame: string;
  selectedType: ClipType | 'ALL' | 'FAVORITES';
  ffmpegDownloading: DownloadProgress | null;
  onSelectGame: (gameId: string) => void;
  onSelectType: (t: ClipType | 'ALL' | 'FAVORITES') => void;
  onOpenClip: (clip: ClipRecord) => void;
  onToggleFavorite: (clip: ClipRecord) => void;
  onCopyFile: (clip: ClipRecord) => void;
  onDeleteClip: (clip: ClipRecord) => void;
  onDeleteClipsBatch: (clipIds: string[]) => Promise<void>;
  onDownloadFfmpeg: () => void;
}

const TYPE_TABS: { id: ClipType | 'ALL' | 'FAVORITES'; label: string }[] = [
  { id: 'ALL', label: '全部' },
  { id: 'AutoHighlight', label: '對局精華' },
  { id: 'ManualReplay', label: '即時重播' },
  { id: 'FullMatch', label: '完整對局' },
  { id: 'FAVORITES', label: '已收藏' },
];

function formatDateHeading(iso: string): string {
  const d = new Date(iso);
  const now = new Date();
  const sameDay = (a: Date, b: Date) =>
    a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate();

  if (sameDay(d, now)) return '今天';
  const yesterday = new Date(now);
  yesterday.setDate(now.getDate() - 1);
  if (sameDay(d, yesterday)) return '昨天';

  return d.toLocaleDateString('zh-TW', { month: 'short', day: 'numeric' });
}

function formatRelativeTime(iso: string): string {
  const diffMin = Math.max(0, Math.floor((Date.now() - new Date(iso).getTime()) / 60000));
  if (diffMin < 1) return '剛剛';
  if (diffMin < 60) return `${diffMin} 分鐘前`;
  const diffHr = Math.floor(diffMin / 60);
  if (diffHr < 24) return `${diffHr} 小時前`;
  return `${Math.floor(diffHr / 24)} 天前`;
}

function MatchRow({
  clip,
  mediaServerBaseUrl,
  selectionMode,
  isSelected,
  onToggleSelect,
  onOpenClip,
  onToggleFavorite,
  onCopyFile,
  onDeleteClip,
}: {
  clip: ClipRecord;
  mediaServerBaseUrl: string;
  selectionMode: boolean;
  isSelected: boolean;
  onToggleSelect: (id: string) => void;
  onOpenClip: (clip: ClipRecord) => void;
  onToggleFavorite: (clip: ClipRecord) => void;
  onCopyFile: (clip: ClipRecord) => void;
  onDeleteClip: (clip: ClipRecord) => void;
}) {
  const result = clip.metadata?.result;
  const isWin = result === 'Win';
  const isLose = result === 'Lose';
  const rowClass = isWin ? 'dpm-row-win' : isLose ? 'dpm-row-loss' : 'dpm-row-neutral';
  const neonLeftClass = isWin
    ? 'neon-edge-left--win'
    : isLose
    ? 'neon-edge-left--loss'
    : clip.isFavorite || clip.clipType === 'ManualReplay'
    ? 'neon-edge-left--gold'
    : clip.clipType === 'AutoHighlight'
    ? 'neon-edge-left--purple'
    : 'neon-edge-left--cyan';
  const hasKda = clip.metadata?.kills !== undefined && clip.metadata?.kills !== null;
  const chapterCount = clip.metadata?.chapters?.length ?? 0;
  const groupedEvents = groupClipEvents(clip.events);
  const thumbUrl = clip.thumbnailPath ? `${mediaServerBaseUrl}/thumb/${clip.id}` : '';
  const champIconUrl = useChampionIconUrl(clip.metadata?.championId, clip.metadata?.championName);

  const typeText =
    clip.clipType === 'FullMatch'
      ? '完整對局'
      : clip.clipType === 'AutoHighlight'
      ? chapterCount > 1
        ? `對局精華 · ${chapterCount} 段`
        : '自動精華'
      : clip.clipType === 'TrimmedExport'
      ? '剪輯匯出'
      : '即時重播';

  return (
    <div
      onClick={() => (selectionMode ? onToggleSelect(clip.id) : onOpenClip(clip))}
      className={`clip-card neon-edge-left ${neonLeftClass} group min-h-[76px] rounded-md ${rowClass} border flex items-stretch cursor-pointer ${
        isSelected ? 'ring-2 ring-[#A6B0F2] border-[#A6B0F2]/60' : 'border-white/[0.09]'
      }`}
    >
      <div className="flex-1 min-w-0 px-3 py-2 flex items-center gap-3.5">
        {selectionMode && (
          <button
            type="button"
            onClick={(e) => {
              e.stopPropagation();
              onToggleSelect(clip.id);
            }}
            className={`w-5 h-5 shrink-0 rounded flex items-center justify-center border transition-colors ${
              isSelected
                ? 'bg-[#A6B0F2] border-[#A6B0F2] text-[#060708]'
                : 'bg-[#060708]/70 border-white/25 text-transparent hover:border-[#A6B0F2]'
            }`}
          >
            <Check className="w-3.5 h-3.5 stroke-[3]" />
          </button>
        )}

        {/* Mini Video Thumbnail */}
        <div className="relative w-[112px] h-[62px] shrink-0 rounded bg-[#060708] overflow-hidden border border-white/[0.08]">
          {thumbUrl ? (
            <img
              src={thumbUrl}
              alt={clip.title}
              className="clip-thumb-img w-full h-full object-cover"
              loading="lazy"
            />
          ) : (
            <div className="w-full h-full flex items-center justify-center text-[#363A3D]">
              <Film className="w-5 h-5" />
            </div>
          )}
          <span className="absolute bottom-1 right-1 px-1 py-px rounded bg-[#060708]/90 text-[10px] font-mono-stats text-white">
            {formatDuration(clip.durationSeconds)}
          </span>
          {!selectionMode && (
            <div className="absolute inset-0 bg-black/30 opacity-0 group-hover:opacity-100 flex items-center justify-center transition-opacity">
              <Play className="w-4 h-4 text-[#FFD47D] fill-current" />
            </div>
          )}
        </div>

        {/* LoL Champion Portrait Square (Outplayed + DPM style) */}
        {clip.gameId === 'lol' && champIconUrl && (
          <img
            src={champIconUrl}
            alt={clip.metadata?.championName ?? 'Champion'}
            className="w-[46px] h-[46px] shrink-0 rounded border border-[#C89B3C]/70 object-cover bg-[#0D0F10] shadow"
          />
        )}

        {/* Left Match Info */}
        <div className="min-w-0 flex-1 space-y-1">
          <div className="flex items-center gap-2">
            <span className="text-[13px] font-bold text-white truncate">{clip.title}</span>
            {clip.isFavorite && <Star className="w-3.5 h-3.5 text-[#FFD47D] fill-current shrink-0" />}
          </div>
          <div className="flex flex-wrap items-center gap-1.5 text-[11px]">
            <span className="inline-flex items-center gap-1 text-[#CDCECF] font-medium">
              <GameIcon gameId={clip.gameId} size={13} />
              {clip.gameName}
            </span>
            <span className="text-[#686B6E]">·</span>
            <span className="px-1.5 py-px rounded bg-white/[0.06] text-[#A6B0F2] text-[10px] font-semibold">
              {typeText}
            </span>
            {clip.metadata?.championName && (
              <span className="px-1.5 py-px rounded bg-[#0D0F10]/80 border border-white/[0.08] text-[#E8E8E8] text-[10px] font-semibold">
                {clip.metadata.championName}
              </span>
            )}
            <span className="text-[#686B6E] font-mono-stats">{formatRelativeTime(clip.createdAtUtc)}</span>
          </div>
        </div>

        {/* Center KDA / Result */}
        {(hasKda || result) && (
          <div className="hidden md:flex flex-col items-center justify-center w-28 shrink-0">
            {hasKda && (
              <span className="text-sm font-bold font-mono-stats text-white">
                {clip.metadata?.kills}
                <span className="text-[#686B6E] mx-0.5">/</span>
                <span className="text-[#F03A38]">{clip.metadata?.deaths}</span>
                <span className="text-[#686B6E] mx-0.5">/</span>
                {clip.metadata?.assists}
              </span>
            )}
            {result && (
              <span
                className={`text-[10px] font-bold uppercase tracking-wider px-1.5 py-px rounded mt-0.5 ${
                  isWin ? 'bg-[#4AC97E]/15 text-[#4AC97E]' : 'bg-[#F03A38]/15 text-[#F03A38]'
                }`}
              >
                {isWin ? 'VICTORY' : 'DEFEAT'}
              </span>
            )}
          </div>
        )}

        {/* Event Icons Cluster */}
        <div className="hidden lg:flex items-center gap-1.5 max-w-[230px] flex-wrap justify-end">
          {groupedEvents.slice(0, 5).map(({ sample, count }) => {
            const visual = getEventVisual(sample.eventType, sample.label);
            return (
              <span
                key={`${sample.id}_${sample.eventType}`}
                className={`inline-flex items-center gap-1 px-1.5 py-0.5 rounded border text-[10px] font-mono-stats ${visual.bgClass} ${visual.textClass} ${visual.borderClass}`}
                title={sample.label}
              >
                <EventIcon eventType={sample.eventType} label={sample.label} size={11} />
                {count > 1 ? `x${count}` : visual.badgeText ?? ''}
              </span>
            );
          })}
        </div>

        {/* Size + Quick Actions */}
        <div className="flex items-center gap-1.5 shrink-0">
          <span className="text-[11px] font-mono-stats text-[#82DBF7] w-16 text-right">
            {formatBytes(clip.fileSizeBytes)}
          </span>

          {!selectionMode && (
            <div className="flex items-center gap-0.5">
              <button
                onClick={(e) => {
                  e.stopPropagation();
                  onToggleFavorite(clip);
                }}
                className={`btn-press p-1.5 rounded hover:bg-white/[0.08] cursor-pointer ${
                  clip.isFavorite ? 'text-[#FFD47D]' : 'text-[#9B9C9E] hover:text-[#FFD47D]'
                }`}
                title="收藏"
              >
                <Star className={`w-3.5 h-3.5 ${clip.isFavorite ? 'fill-current' : ''}`} />
              </button>
              <button
                onClick={(e) => {
                  e.stopPropagation();
                  onCopyFile(clip);
                }}
                className="btn-press p-1.5 rounded hover:bg-white/[0.08] text-[#9B9C9E] hover:text-white cursor-pointer"
                title="複製影片檔案（直接貼上 Discord）"
              >
                <Copy className="w-3.5 h-3.5" />
              </button>
              <button
                onClick={(e) => {
                  e.stopPropagation();
                  onDeleteClip(clip);
                }}
                className="btn-press p-1.5 rounded hover:bg-[#F03A38]/15 text-[#9B9C9E] hover:text-[#F03A38] cursor-pointer"
                title="刪除"
              >
                <Trash2 className="w-3.5 h-3.5" />
              </button>
            </div>
          )}
        </div>
      </div>

      {!selectionMode && (
        <div className="w-9 shrink-0 border-l border-white/[0.08] bg-white/[0.02] group-hover:bg-white/[0.06] flex items-center justify-center text-[#9B9C9E] group-hover:text-white transition-colors">
          <ChevronRight className="w-4 h-4" />
        </div>
      )}
    </div>
  );
}

export function LibraryPage({
  clips,
  allKnownClips,
  gameProfiles,
  status,
  mediaServerBaseUrl,
  selectedGame,
  selectedType,
  ffmpegDownloading,
  onSelectGame,
  onSelectType,
  onOpenClip,
  onToggleFavorite,
  onCopyFile,
  onDeleteClip,
  onDeleteClipsBatch,
  onDownloadFfmpeg,
}: LibraryPageProps) {
  const [viewMode, setViewMode] = useState<'rows' | 'grid'>('rows');
  const [selectionMode, setSelectionMode] = useState(false);
  const [selectedIds, setSelectedIds] = useState<Set<string>>(() => new Set());
  const [batchDeleting, setBatchDeleting] = useState(false);
  const [dropdownOpen, setDropdownOpen] = useState(false);
  const [lastPickedGameId, setLastPickedGameId] = useState<string>('lol');
  const dropdownRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const onOutsideClick = (e: MouseEvent) => {
      if (dropdownRef.current && !dropdownRef.current.contains(e.target as Node)) {
        setDropdownOpen(false);
      }
    };
    window.addEventListener('mousedown', onOutsideClick);
    return () => window.removeEventListener('mousedown', onOutsideClick);
  }, []);

  // Build available games for the Outplayed-style single dropdown
  const availableGames = useMemo(() => {
    const countMap = new Map<string, { id: string; label: string; count: number }>();

    for (const clip of allKnownClips) {
      const existing = countMap.get(clip.gameId);
      if (existing) existing.count++;
      else countMap.set(clip.gameId, { id: clip.gameId, label: clip.gameName, count: 1 });
    }

    for (const prof of gameProfiles) {
      if (prof.gameId === 'generic') continue;
      if (!countMap.has(prof.gameId) && (prof.gameId === 'lol' || prof.gameId === 'darktide')) {
        countMap.set(prof.gameId, { id: prof.gameId, label: prof.displayName, count: 0 });
      }
    }

    if (!countMap.has('generic') && allKnownClips.some((c) => c.gameId !== 'lol' && c.gameId !== 'darktide')) {
      countMap.set('generic', { id: 'generic', label: '其他遊戲', count: 0 });
    }

    const list = Array.from(countMap.values());
    list.sort((a, b) => b.count - a.count);
    return list;
  }, [allKnownClips, gameProfiles]);

  const activeDropdownGame = useMemo(() => {
    if (selectedGame !== 'all') {
      return availableGames.find((g) => g.id === selectedGame) ?? availableGames[0] ?? { id: 'lol', label: '英雄聯盟', count: 0 };
    }
    return availableGames.find((g) => g.id === lastPickedGameId) ?? availableGames[0] ?? { id: 'lol', label: '英雄聯盟', count: 0 };
  }, [selectedGame, lastPickedGameId, availableGames]);

  const visibleIdSet = useMemo(() => new Set(clips.map((c) => c.id)), [clips]);
  const activeSelectedIds = useMemo(
    () => Array.from(selectedIds).filter((id) => visibleIdSet.has(id)),
    [selectedIds, visibleIdSet]
  );

  const selectedTotalBytes = useMemo(
    () =>
      clips
        .filter((c) => activeSelectedIds.includes(c.id))
        .reduce((sum, c) => sum + c.fileSizeBytes, 0),
    [clips, activeSelectedIds]
  );

  const dateGroups = useMemo(() => {
    const groups: { key: string; label: string; clips: ClipRecord[]; wins: number; losses: number; totalBytes: number }[] = [];
    for (const clip of clips) {
      const d = new Date(clip.createdAtUtc);
      const key = `${d.getFullYear()}-${d.getMonth() + 1}-${d.getDate()}`;
      let g = groups.find((x) => x.key === key);
      if (!g) {
        g = { key, label: formatDateHeading(clip.createdAtUtc), clips: [], wins: 0, losses: 0, totalBytes: 0 };
        groups.push(g);
      }
      g.clips.push(clip);
      g.totalBytes += clip.fileSizeBytes;
      if (clip.metadata?.result === 'Win') g.wins++;
      if (clip.metadata?.result === 'Lose') g.losses++;
    }
    return groups;
  }, [clips]);

  const toggleSelect = (clipId: string) => {
    setSelectedIds((prev) => {
      const next = new Set(prev);
      if (next.has(clipId)) next.delete(clipId);
      else next.add(clipId);
      return next;
    });
  };

  const toggleSelectAll = () => {
    if (activeSelectedIds.length === clips.length) {
      setSelectedIds(new Set());
    } else {
      setSelectedIds(new Set(clips.map((c) => c.id)));
    }
  };

  const exitSelectionMode = () => {
    setSelectionMode(false);
    setSelectedIds(new Set());
  };

  const handleBatchDelete = async () => {
    if (activeSelectedIds.length === 0 || batchDeleting) return;
    setBatchDeleting(true);
    try {
      await onDeleteClipsBatch(activeSelectedIds);
      exitSelectionMode();
    } finally {
      setBatchDeleting(false);
    }
  };

  return (
    <div className="h-full flex flex-col overflow-hidden">
      {/* DPM + Outplayed Compact Game Selector Bar */}
      <div className="shrink-0 px-6 pt-4 pb-3 border-b border-white/[0.09] space-y-3 bg-[#0B0E17]/52 backdrop-blur-xl">
        {!status.ffmpegReady && (
          <div className="dpm-glass rounded-md p-3 flex items-center justify-between gap-4 border-l-2 border-l-[#FFD47D]">
            <div>
              <p className="text-xs font-bold text-white">尚未偵測到 FFmpeg 錄影核心</p>
              <p className="text-[11px] text-[#9B9C9E]">
                {ffmpegDownloading ? ffmpegDownloading.statusText : '下載官方免安裝版 ffmpeg.exe 至本地即可開始錄影'}
              </p>
            </div>
            {ffmpegDownloading ? (
              <div className="flex items-center gap-2 text-xs font-mono-stats text-[#FFD47D] shrink-0">
                <Loader2 className="w-4 h-4 animate-spin" />
                {Math.round(ffmpegDownloading.percent)}%
              </div>
            ) : (
              <button
                onClick={onDownloadFfmpeg}
                className="btn-press dpm-gold-cta flex items-center gap-1.5 px-3 py-1.5 rounded-md text-xs font-bold shrink-0 cursor-pointer"
              >
                <Download className="w-3.5 h-3.5" />
                自動下載 FFmpeg
              </button>
            )}
          </div>
        )}

        <div className="flex flex-wrap items-center justify-between gap-3">
          {/* Outplayed-style: ONLY "全部遊戲" + Single Game Dropdown */}
          <div className="flex items-center gap-1.5">
            <button
              onClick={() => {
                onSelectGame('all');
                setDropdownOpen(false);
              }}
              className={`btn-press flex items-center gap-2 px-3 py-1.5 rounded-md text-xs font-semibold border cursor-pointer ${
                selectedGame === 'all'
                  ? 'bg-[#A6B0F2] border-[#A6B0F2] text-[#060708]'
                  : 'bg-white/[0.04] hover:bg-white/[0.08] border-white/[0.08] text-[#E8E8E8]'
              }`}
            >
              <GameIcon gameId="all" size={14} className={selectedGame === 'all' ? '!text-[#060708]' : ''} />
              全部遊戲
            </button>

            <div ref={dropdownRef} className="relative">
              <button
                onClick={() => setDropdownOpen((o) => !o)}
                className={`btn-press flex items-center gap-2 px-3 py-1.5 rounded-md text-xs font-semibold border cursor-pointer ${
                  selectedGame !== 'all'
                    ? 'bg-[#A6B0F2]/18 border-[#A6B0F2]/60 text-white'
                    : 'bg-white/[0.04] hover:bg-white/[0.08] border-white/[0.08] text-[#CDCECF]'
                }`}
              >
                <GameIcon gameId={activeDropdownGame.id} size={15} />
                <span>{activeDropdownGame.label}</span>
                {activeDropdownGame.count > 0 && (
                  <span className="font-mono-stats text-[10px] px-1.5 py-px rounded bg-black/40 text-[#82DBF7]">
                    {activeDropdownGame.count}
                  </span>
                )}
                <ChevronDown className={`w-3.5 h-3.5 text-[#9B9C9E] transition-transform duration-150 ${dropdownOpen ? 'rotate-180' : ''}`} />
              </button>

              {dropdownOpen && (
                <div
                  style={{ transformOrigin: 'top left' }}
                  className="modal-enter absolute left-0 mt-1.5 w-60 rounded-md bg-[#101420]/90 backdrop-blur-xl border border-white/[0.15] shadow-2xl py-1 z-40"
                >
                  {availableGames.map((game) => {
                    const isCurrent = selectedGame === game.id;
                    return (
                      <button
                        key={game.id}
                        onClick={() => {
                          setLastPickedGameId(game.id);
                          onSelectGame(game.id);
                          setDropdownOpen(false);
                        }}
                        className={`w-full flex items-center justify-between gap-2 px-3 py-2 text-xs text-left transition-colors cursor-pointer ${
                          isCurrent
                            ? 'bg-[#A6B0F2]/15 text-white font-semibold'
                            : 'text-[#CDCECF] hover:bg-white/[0.06] hover:text-white'
                        }`}
                      >
                        <span className="flex items-center gap-2 min-w-0">
                          <GameIcon gameId={game.id} size={16} />
                          <span className="truncate">{game.label}</span>
                        </span>
                        <span className="font-mono-stats text-[11px] text-[#82DBF7] shrink-0">{game.count}</span>
                      </button>
                    );
                  })}
                </div>
              )}
            </div>
          </div>

          {/* Right Controls: View Switch + Multi-Select Bulk Delete */}
          <div className="flex items-center gap-2">
            <div className="flex items-center bg-white/[0.03] p-0.5 rounded-md border border-white/[0.08]">
              <button
                onClick={() => setViewMode('rows')}
                className={`btn-press p-1.5 rounded cursor-pointer ${
                  viewMode === 'rows' ? 'bg-white/[0.1] text-white' : 'text-[#686B6E] hover:text-white'
                }`}
                title="對局時間軸列表 (DPM 風格)"
              >
                <List className="w-3.5 h-3.5" />
              </button>
              <button
                onClick={() => setViewMode('grid')}
                className={`btn-press p-1.5 rounded cursor-pointer ${
                  viewMode === 'grid' ? 'bg-white/[0.1] text-white' : 'text-[#686B6E] hover:text-white'
                }`}
                title="縮圖格狀檢視"
              >
                <LayoutGrid className="w-3.5 h-3.5" />
              </button>
            </div>

            {clips.length > 0 && (
              <button
                onClick={() => (selectionMode ? exitSelectionMode() : setSelectionMode(true))}
                className={`btn-press flex items-center gap-1.5 px-2.5 py-1.5 rounded-md text-xs font-semibold border cursor-pointer ${
                  selectionMode
                    ? 'bg-[#A6B0F2]/15 border-[#A6B0F2]/50 text-[#A6B0F2]'
                    : 'bg-white/[0.04] hover:bg-white/[0.08] border-white/[0.08] text-[#E8E8E8]'
                }`}
              >
                <CheckSquare className="w-3.5 h-3.5" />
                {selectionMode ? '退出勾選' : '勾選刪除'}
              </button>
            )}
          </div>
        </div>

        {/* Type Tabs + Count */}
        <div className="flex items-center justify-between">
          <div className="flex items-center gap-1">
            {TYPE_TABS.map((t) => (
              <button
                key={t.id}
                onClick={() => onSelectType(t.id)}
                className={`btn-press flex items-center gap-1 px-2.5 py-1 rounded text-xs font-medium cursor-pointer ${
                  selectedType === t.id
                    ? 'bg-white/[0.09] text-white font-semibold border border-white/[0.1]'
                    : 'text-[#9B9C9E] hover:text-white hover:bg-white/[0.04] border border-transparent'
                }`}
              >
                {t.id === 'FAVORITES' && <Star className="w-3 h-3 text-[#FFD47D]" />}
                {t.label}
              </button>
            ))}
          </div>

          <span className="text-[11px] font-mono-stats text-[#9B9C9E]">共 {clips.length} 筆紀錄</span>
        </div>

        {/* Multi-Select Batch Action Bar */}
        {selectionMode && (
          <div className="modal-enter dpm-glass rounded-md px-3.5 py-2 flex flex-wrap items-center justify-between gap-3 border-[#A6B0F2]/35 bg-[#A6B0F2]/[0.07]">
            <div className="flex items-center gap-3 text-xs">
              <button
                onClick={toggleSelectAll}
                className="btn-press px-2.5 py-1 rounded bg-white/[0.07] hover:bg-white/[0.12] border border-white/[0.1] text-white font-semibold cursor-pointer"
              >
                {activeSelectedIds.length === clips.length ? '取消全選' : `全選 (${clips.length})`}
              </button>
              <span className="text-[#E8E8E8] font-medium">
                已選取 <span className="font-mono-stats text-[#A6B0F2] font-bold">{activeSelectedIds.length}</span> 項
                {activeSelectedIds.length > 0 && (
                  <span className="text-[#82DBF7] font-mono-stats ml-2">· {formatBytes(selectedTotalBytes)}</span>
                )}
              </span>
            </div>

            <div className="flex items-center gap-2">
              <button
                onClick={exitSelectionMode}
                className="btn-press flex items-center gap-1 px-2.5 py-1 rounded bg-white/[0.05] hover:bg-white/[0.1] text-[#CDCECF] text-xs font-medium cursor-pointer"
              >
                <X className="w-3.5 h-3.5" />
                取消
              </button>
              <button
                onClick={handleBatchDelete}
                disabled={activeSelectedIds.length === 0 || batchDeleting}
                className="btn-press flex items-center gap-1.5 px-3 py-1 rounded bg-[#F03A38] hover:bg-[#DC2626] disabled:opacity-35 text-white text-xs font-bold cursor-pointer"
              >
                {batchDeleting ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : <Trash2 className="w-3.5 h-3.5" />}
                刪除已選 ({activeSelectedIds.length})
              </button>
            </div>
          </div>
        )}
      </div>

      {/* Main Content */}
      <div className="flex-1 overflow-y-auto px-6 py-5">
        {clips.length === 0 ? (
          <div className="h-full flex flex-col items-center justify-center text-center max-w-sm mx-auto space-y-2.5">
            <div className="w-12 h-12 rounded-lg dpm-glass flex items-center justify-center text-[#686B6E]">
              <Film className="w-5 h-5" />
            </div>
            <h2 className="text-sm font-semibold text-white">尚無錄影片段</h2>
            <p className="text-xs text-[#9B9C9E]">
              進入英雄聯盟、戰鎚 40K：黑潮或開啟緩衝後，精彩時刻與對局將在此依日期呈現。
            </p>
          </div>
        ) : viewMode === 'grid' ? (
          <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4 gap-4">
            {clips.map((clip) => (
              <ClipCard
                key={clip.id}
                clip={clip}
                mediaServerBaseUrl={mediaServerBaseUrl}
                selectionMode={selectionMode}
                isSelected={selectedIds.has(clip.id)}
                onToggleSelect={toggleSelect}
                onOpen={onOpenClip}
                onToggleFavorite={onToggleFavorite}
                onCopyFile={onCopyFile}
                onDelete={onDeleteClip}
              />
            ))}
          </div>
        ) : (
          <div className="space-y-6 max-w-6xl mx-auto">
            {dateGroups.map((group) => (
              <section key={group.key} className="space-y-2">
                <div className="flex items-center justify-between px-1">
                  <h2 className="text-sm font-bold text-white tracking-tight">{group.label}</h2>
                  <div className="flex items-center gap-1.5 text-[11px] font-mono-stats">
                    <span className="px-2 py-0.5 rounded bg-white/[0.04] border border-white/[0.08] text-[#CDCECF]">
                      {group.clips.length} 筆
                    </span>
                    {group.wins > 0 && (
                      <span className="px-2 py-0.5 rounded bg-[#4AC97E]/15 text-[#4AC97E] font-semibold">
                        {group.wins} 勝
                      </span>
                    )}
                    {group.losses > 0 && (
                      <span className="px-2 py-0.5 rounded bg-[#F03A38]/15 text-[#F03A38] font-semibold">
                        {group.losses} 敗
                      </span>
                    )}
                    <span className="px-2 py-0.5 rounded bg-[#82DBF7]/10 text-[#82DBF7]">
                      {formatBytes(group.totalBytes)}
                    </span>
                  </div>
                </div>

                <div className="space-y-1.5">
                  {group.clips.map((clip) => (
                    <MatchRow
                      key={clip.id}
                      clip={clip}
                      mediaServerBaseUrl={mediaServerBaseUrl}
                      selectionMode={selectionMode}
                      isSelected={selectedIds.has(clip.id)}
                      onToggleSelect={toggleSelect}
                      onOpenClip={onOpenClip}
                      onToggleFavorite={onToggleFavorite}
                      onCopyFile={onCopyFile}
                      onDeleteClip={onDeleteClip}
                    />
                  ))}
                </div>
              </section>
            ))}
          </div>
        )}
      </div>
    </div>
  );
}
