import { useEffect, useMemo, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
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
  Search,
  Star,
  Trash2,
  X,
} from 'lucide-react';
import { formatBytes, formatDuration } from '../api/bridge';
import { ClipCard, groupClipEvents } from '../components/ClipCard';
import { EventIcon, getEventVisual } from '../components/EventIcon';
import { GameIcon } from '../components/GameIcon';
import { useI18n } from '../i18n';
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
  viewMode: 'rows' | 'grid';
  ffmpegDownloading: DownloadProgress | null;
  onSelectGame: (gameId: string) => void;
  onSelectType: (t: ClipType | 'ALL' | 'FAVORITES') => void;
  onChangeViewMode: (mode: 'rows' | 'grid') => void;
  onOpenClip: (clip: ClipRecord) => void;
  onToggleFavorite: (clip: ClipRecord) => void;
  onSetFavoriteBatch: (clipIds: string[], isFavorite: boolean) => Promise<void>;
  onCopyFile: (clip: ClipRecord) => void;
  onDeleteClip: (clip: ClipRecord) => void;
  onDeleteClipsBatch: (clipIds: string[]) => Promise<void>;
  onDownloadFfmpeg: () => void;
}

function formatDateHeading(
  iso: string,
  todayLabel: string,
  yesterdayLabel: string,
  language: string
): string {
  const d = new Date(iso);
  const now = new Date();
  const sameDay = (a: Date, b: Date) =>
    a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate();

  if (sameDay(d, now)) return todayLabel;
  const yesterday = new Date(now);
  yesterday.setDate(now.getDate() - 1);
  if (sameDay(d, yesterday)) return yesterdayLabel;

  const locale = language === 'en' ? 'en-US' : language === 'zh-CN' ? 'zh-CN' : 'zh-TW';
  return d.toLocaleDateString(locale, { month: 'short', day: 'numeric' });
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
  const { t } = useI18n();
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
      ? t('library.tab.fullMatch')
      : clip.clipType === 'AutoHighlight'
      ? chapterCount > 1
        ? `${t('library.tab.highlights')} · ${chapterCount}`
        : t('library.tab.highlights')
      : clip.clipType === 'TrimmedExport'
      ? t('library.tab.trimmedExport')
      : t('library.tab.replay');

  const diffMin = Math.max(0, Math.floor((Date.now() - new Date(clip.createdAtUtc).getTime()) / 60000));
  const relTime =
    diffMin < 1
      ? t('library.justNow')
      : diffMin < 60
      ? t('library.minsAgo', { n: diffMin })
      : diffMin < 1440
      ? t('library.hoursAgo', { n: Math.floor(diffMin / 60) })
      : t('library.daysAgo', { n: Math.floor(diffMin / 1440) });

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
              <div className="w-8 h-8 rounded-full bg-gradient-to-br from-[#6366F1] via-[#7C6BF6] to-[#8B5CF6] border border-white/40 text-white flex items-center justify-center shadow-[0_4px_14px_rgba(99,102,241,0.55)]">
                <Play className="w-3.5 h-3.5 fill-white stroke-white ml-0.5" strokeWidth={1.5} />
              </div>
            </div>
          )}
        </div>

        {/* LoL Champion Portrait Square */}
        {clip.gameId === 'lol' && champIconUrl && (
          <img
            src={champIconUrl}
            alt={clip.metadata?.championName ?? 'Champion'}
            className="w-[46px] h-[46px] shrink-0 rounded border border-[#C89B3C]/70 object-cover bg-[#0D0F10] shadow"
          />
        )}

        {/* Match Info */}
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
            <span className="text-[#686B6E] font-mono-stats">{relTime}</span>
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
                {isWin ? t('library.victory') : t('library.defeat')}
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
              >
                <Star className={`w-3.5 h-3.5 ${clip.isFavorite ? 'fill-current' : ''}`} />
              </button>
              <button
                onClick={(e) => {
                  e.stopPropagation();
                  onCopyFile(clip);
                }}
                className="btn-press p-1.5 rounded hover:bg-white/[0.08] text-[#9B9C9E] hover:text-white cursor-pointer"
              >
                <Copy className="w-3.5 h-3.5" />
              </button>
              <button
                onClick={(e) => {
                  e.stopPropagation();
                  onDeleteClip(clip);
                }}
                className="btn-press p-1.5 rounded hover:bg-[#F03A38]/15 text-[#9B9C9E] hover:text-[#F03A38] cursor-pointer"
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
  viewMode,
  ffmpegDownloading,
  onSelectGame,
  onSelectType,
  onChangeViewMode,
  onOpenClip,
  onToggleFavorite,
  onSetFavoriteBatch,
  onCopyFile,
  onDeleteClip,
  onDeleteClipsBatch,
  onDownloadFfmpeg,
}: LibraryPageProps) {
  const { t, language } = useI18n();
  const [selectionMode, setSelectionMode] = useState(false);
  const [selectedIds, setSelectedIds] = useState<Set<string>>(() => new Set());
  const [batchBusy, setBatchBusy] = useState(false);
  const [dropdownOpen, setDropdownOpen] = useState(false);
  const [gameDropdownSearch, setGameDropdownSearch] = useState('');
  const [dropdownPos, setDropdownPos] = useState<{ top: number; left: number }>({ top: 0, left: 0 });
  const [lastPickedGameId, setLastPickedGameId] = useState<string>('');
  const dropdownBtnRef = useRef<HTMLButtonElement>(null);
  const dropdownMenuRef = useRef<HTMLDivElement>(null);
  const dropdownSearchRef = useRef<HTMLInputElement>(null);

  const typeTabs: { id: ClipType | 'ALL' | 'FAVORITES'; label: string }[] = [
    { id: 'ALL', label: t('library.tab.all') },
    { id: 'AutoHighlight', label: t('library.tab.highlights') },
    { id: 'ManualReplay', label: t('library.tab.replay') },
    { id: 'FullMatch', label: t('library.tab.fullMatch') },
    { id: 'FAVORITES', label: t('library.tab.favorites') },
  ];

  useEffect(() => {
    if (!dropdownOpen) {
      setGameDropdownSearch('');
      return;
    }
    window.setTimeout(() => dropdownSearchRef.current?.focus(), 20);
    const onOutsideClick = (e: MouseEvent) => {
      const target = e.target as Node;
      if (dropdownBtnRef.current?.contains(target) || dropdownMenuRef.current?.contains(target)) {
        return;
      }
      setDropdownOpen(false);
    };
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setDropdownOpen(false);
    };
    const onScrollOrResize = (e: Event) => {
      if (e.target instanceof Node && dropdownMenuRef.current?.contains(e.target)) {
        return;
      }
      setDropdownOpen(false);
    };
    window.addEventListener('mousedown', onOutsideClick);
    window.addEventListener('keydown', onKeyDown);
    window.addEventListener('scroll', onScrollOrResize, true);
    window.addEventListener('resize', onScrollOrResize);
    return () => {
      window.removeEventListener('mousedown', onOutsideClick);
      window.removeEventListener('keydown', onKeyDown);
      window.removeEventListener('scroll', onScrollOrResize, true);
      window.removeEventListener('resize', onScrollOrResize);
    };
  }, [dropdownOpen]);

  // Build available games dynamically from recorded clips + configured non-generic profiles
  const availableGames = useMemo(() => {
    const countMap = new Map<string, { id: string; label: string; count: number }>();

    for (const clip of allKnownClips) {
      const existing = countMap.get(clip.gameId);
      if (existing) existing.count++;
      else countMap.set(clip.gameId, { id: clip.gameId, label: clip.gameName, count: 1 });
    }

    for (const prof of gameProfiles) {
      if (prof.gameId === 'generic') continue;
      if (!countMap.has(prof.gameId)) {
        countMap.set(prof.gameId, { id: prof.gameId, label: prof.displayName, count: 0 });
      }
    }

    const list = Array.from(countMap.values());
    list.sort((a, b) => b.count - a.count);
    return list;
  }, [allKnownClips, gameProfiles]);

  const filteredAvailableGames = useMemo(() => {
    const q = gameDropdownSearch.trim().toLowerCase();
    if (!q) return availableGames;
    return availableGames.filter(
      (g) => g.label.toLowerCase().includes(q) || g.id.toLowerCase().includes(q)
    );
  }, [availableGames, gameDropdownSearch]);

  const activeDropdownGame = useMemo(() => {
    if (selectedGame !== 'all') {
      return availableGames.find((g) => g.id === selectedGame) ?? availableGames[0] ?? null;
    }
    return availableGames.find((g) => g.id === lastPickedGameId) ?? availableGames[0] ?? null;
  }, [selectedGame, lastPickedGameId, availableGames]);

  const visibleIdSet = useMemo(() => new Set(clips.map((c) => c.id)), [clips]);
  const activeSelectedIds = useMemo(
    () => Array.from(selectedIds).filter((id) => visibleIdSet.has(id)),
    [selectedIds, visibleIdSet]
  );

  // Select All excludes favorited clips UNLESS currently viewing FAVORITES tab
  const selectAllCandidates = useMemo(
    () => (selectedType === 'FAVORITES' ? clips : clips.filter((c) => !c.isFavorite)),
    [clips, selectedType]
  );

  const isAllCandidatesSelected =
    selectAllCandidates.length > 0 && selectAllCandidates.every((c) => selectedIds.has(c.id));

  const selectedClips = useMemo(
    () => clips.filter((c) => activeSelectedIds.includes(c.id)),
    [clips, activeSelectedIds]
  );

  const selectedTotalBytes = useMemo(
    () => selectedClips.reduce((sum, c) => sum + c.fileSizeBytes, 0),
    [selectedClips]
  );

  const allSelectedAreFavorites =
    selectedClips.length > 0 && selectedClips.every((c) => c.isFavorite);

  const sessionGroups = useMemo(() => {
    const groups: {
      key: string;
      gameId: string;
      gameName: string;
      dateLabel: string;
      clips: ClipRecord[];
      wins: number;
      losses: number;
      totalBytes: number;
    }[] = [];

    for (const clip of clips) {
      const d = new Date(clip.createdAtUtc);
      const dayKey = `${d.getFullYear()}-${d.getMonth() + 1}-${d.getDate()}`;
      const key = `${dayKey}::${clip.gameId}`;
      let g = groups.find((x) => x.key === key);
      if (!g) {
        g = {
          key,
          gameId: clip.gameId,
          gameName: clip.gameName,
          dateLabel: formatDateHeading(clip.createdAtUtc, t('library.today'), t('library.yesterday'), language),
          clips: [],
          wins: 0,
          losses: 0,
          totalBytes: 0,
        };
        groups.push(g);
      }
      g.clips.push(clip);
      g.totalBytes += clip.fileSizeBytes;
      if (clip.metadata?.result === 'Win') g.wins++;
      if (clip.metadata?.result === 'Lose') g.losses++;
    }
    return groups;
  }, [clips, language, t]);

  const toggleSelect = (clipId: string) => {
    setSelectedIds((prev) => {
      const next = new Set(prev);
      if (next.has(clipId)) next.delete(clipId);
      else next.add(clipId);
      return next;
    });
  };

  const toggleSelectAll = () => {
    if (isAllCandidatesSelected) {
      setSelectedIds(new Set());
    } else {
      setSelectedIds(new Set(selectAllCandidates.map((c) => c.id)));
    }
  };

  const exitSelectionMode = () => {
    setSelectionMode(false);
    setSelectedIds(new Set());
  };

  const handleBatchDelete = async () => {
    if (activeSelectedIds.length === 0 || batchBusy) return;
    setBatchBusy(true);
    try {
      await onDeleteClipsBatch(activeSelectedIds);
      exitSelectionMode();
    } finally {
      setBatchBusy(false);
    }
  };

  const handleBatchFavorite = async (makeFavorite: boolean) => {
    if (activeSelectedIds.length === 0 || batchBusy) return;
    setBatchBusy(true);
    try {
      await onSetFavoriteBatch(activeSelectedIds, makeFavorite);
      exitSelectionMode();
    } finally {
      setBatchBusy(false);
    }
  };

  return (
    <div className="h-full flex flex-col overflow-hidden">
      {/* Top Game Filter & Controls Bar */}
      <div className="relative z-30 shrink-0 px-6 pt-4 pb-3 border-b border-white/[0.09] space-y-3 bg-[#0B0E17]/52 backdrop-blur-xl">
        {!status.ffmpegReady && (
          <div className="dpm-glass rounded-md p-3 flex items-center justify-between gap-4 border-l-2 border-l-[#FFD47D]">
            <div>
              <p className="text-xs font-bold text-white">{t('library.ffmpegMissingTitle')}</p>
              <p className="text-[11px] text-[#9B9C9E]">
                {ffmpegDownloading ? ffmpegDownloading.statusText : t('library.ffmpegMissingDesc')}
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
                {t('library.ffmpegDownloadAuto')}
              </button>
            )}
          </div>
        )}

        <div className="flex flex-wrap items-center justify-between gap-3">
          {/* Outplayed-style: "All Games" + Single Game Dropdown */}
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
              {t('library.allGames')}
            </button>

            {availableGames.length > 0 && activeDropdownGame && (
              <div className="relative">
                <button
                  ref={dropdownBtnRef}
                  onClick={() => {
                    if (!dropdownOpen && dropdownBtnRef.current) {
                      const rect = dropdownBtnRef.current.getBoundingClientRect();
                      const left = Math.max(8, Math.min(rect.left, window.innerWidth - 252));
                      setDropdownPos({ top: rect.bottom + 6, left });
                    }
                    setDropdownOpen((o) => !o);
                  }}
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

                {dropdownOpen &&
                  createPortal(
                    <div
                      ref={dropdownMenuRef}
                      style={{
                        position: 'fixed',
                        top: dropdownPos.top,
                        left: dropdownPos.left,
                        zIndex: 9999,
                        transformOrigin: 'top left',
                      }}
                      className="modal-enter dpm-glass-popover w-64 max-h-80 rounded-md flex flex-col overflow-hidden"
                    >
                      <div className="shrink-0 p-1.5 border-b border-white/[0.08] bg-[#090C14]/70">
                        <div className="relative">
                          <Search className="w-3 h-3 text-[#686B6E] absolute left-2.5 top-1/2 -translate-y-1/2 pointer-events-none" />
                          <input
                            ref={dropdownSearchRef}
                            type="text"
                            value={gameDropdownSearch}
                            onChange={(e) => setGameDropdownSearch(e.target.value)}
                            placeholder={t('library.searchGamesPlaceholder')}
                            className="w-full h-7 pl-7 pr-6 rounded bg-white/[0.05] border border-white/[0.09] focus:border-[#A6B0F2]/60 focus:outline-none text-[11px] text-white placeholder:text-[#686B6E]"
                          />
                          {gameDropdownSearch && (
                            <button
                              type="button"
                              onClick={() => setGameDropdownSearch('')}
                              className="absolute right-1.5 top-1/2 -translate-y-1/2 text-[#9B9C9E] hover:text-white cursor-pointer"
                            >
                              <X className="w-3 h-3" />
                            </button>
                          )}
                        </div>
                      </div>

                      <div className="flex-1 overflow-y-auto py-1">
                        {filteredAvailableGames.length === 0 ? (
                          <p className="px-3 py-4 text-center text-[11px] text-[#686B6E]">
                            {t('common.noResults')}
                          </p>
                        ) : (
                          filteredAvailableGames.map((game) => {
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
                                    ? 'bg-[#A6B0F2]/18 text-white font-semibold'
                                    : 'text-[#CDCECF] hover:bg-white/[0.07] hover:text-white'
                                }`}
                              >
                                <span className="flex items-center gap-2 min-w-0">
                                  <GameIcon gameId={game.id} size={16} />
                                  <span className="truncate">{game.label}</span>
                                </span>
                                <span className="font-mono-stats text-[11px] text-[#82DBF7] shrink-0">{game.count}</span>
                              </button>
                            );
                          })
                        )}
                      </div>
                    </div>,
                    document.body
                  )}
              </div>
            )}
          </div>

          {/* Right Controls: View Switch + Selection Mode */}
          <div className="flex items-center gap-2">
            <div className="flex items-center bg-white/[0.03] p-0.5 rounded-md border border-white/[0.08]">
              <button
                onClick={() => onChangeViewMode('rows')}
                className={`btn-press p-1.5 rounded cursor-pointer ${
                  viewMode === 'rows' ? 'bg-white/[0.1] text-white' : 'text-[#686B6E] hover:text-white'
                }`}
              >
                <List className="w-3.5 h-3.5" />
              </button>
              <button
                onClick={() => onChangeViewMode('grid')}
                className={`btn-press p-1.5 rounded cursor-pointer ${
                  viewMode === 'grid' ? 'bg-white/[0.1] text-white' : 'text-[#686B6E] hover:text-white'
                }`}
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
                {selectionMode ? t('library.exitSelect') : t('library.selectMode')}
              </button>
            )}
          </div>
        </div>

        {/* Type Tabs + Count */}
        <div className="flex items-center justify-between">
          <div className="flex items-center gap-1">
            {typeTabs.map((tab) => (
              <button
                key={tab.id}
                onClick={() => onSelectType(tab.id)}
                className={`btn-press flex items-center gap-1 px-2.5 py-1 rounded text-xs font-medium cursor-pointer ${
                  selectedType === tab.id
                    ? 'bg-white/[0.09] text-white font-semibold border border-white/[0.1]'
                    : 'text-[#9B9C9E] hover:text-white hover:bg-white/[0.04] border border-transparent'
                }`}
              >
                {tab.id === 'FAVORITES' && <Star className="w-3 h-3 text-[#FFD47D]" />}
                {tab.label}
              </button>
            ))}
          </div>

          <span className="text-[11px] font-mono-stats text-[#9B9C9E]">
            {t('library.totalRecords', { n: clips.length })}
          </span>
        </div>

        {/* Selection Mode Batch Action Bar (Favorite + Delete + Smart Select All) */}
        {selectionMode && (
          <div className="modal-enter dpm-glass rounded-md px-3.5 py-2 flex flex-wrap items-center justify-between gap-3 border-[#A6B0F2]/35 bg-[#A6B0F2]/[0.07]">
            <div className="flex items-center gap-3 text-xs">
              <button
                onClick={toggleSelectAll}
                disabled={selectAllCandidates.length === 0}
                className="btn-press px-2.5 py-1 rounded bg-white/[0.07] hover:bg-white/[0.12] border border-white/[0.1] text-white font-semibold disabled:opacity-40 cursor-pointer"
              >
                {isAllCandidatesSelected
                  ? t('library.unselectAll')
                  : `${t('library.selectAll')} (${selectAllCandidates.length})`}
              </button>
              <span className="text-[#E8E8E8] font-medium">
                {t('library.selectedCount')}{' '}
                <span className="font-mono-stats text-[#A6B0F2] font-bold">{activeSelectedIds.length}</span>{' '}
                {t('library.selectedItemsUnit')}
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
                {t('library.cancel')}
              </button>

              <button
                onClick={() => void handleBatchFavorite(!allSelectedAreFavorites)}
                disabled={activeSelectedIds.length === 0 || batchBusy}
                className="btn-press flex items-center gap-1.5 px-3 py-1 rounded bg-[#FFD47D]/18 hover:bg-[#FFD47D]/28 border border-[#FFD47D]/45 disabled:opacity-35 text-[#FFD47D] text-xs font-bold cursor-pointer"
              >
                <Star className={`w-3.5 h-3.5 ${!allSelectedAreFavorites ? 'fill-current' : ''}`} />
                {allSelectedAreFavorites ? t('library.unfavSelected') : t('library.favSelected')} ({activeSelectedIds.length})
              </button>

              <button
                onClick={handleBatchDelete}
                disabled={activeSelectedIds.length === 0 || batchBusy}
                className="btn-press flex items-center gap-1.5 px-3 py-1 rounded bg-[#F03A38] hover:bg-[#DC2626] disabled:opacity-35 text-white text-xs font-bold cursor-pointer"
              >
                {batchBusy ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : <Trash2 className="w-3.5 h-3.5" />}
                {t('library.deleteSelected')} ({activeSelectedIds.length})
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
            <h2 className="text-sm font-semibold text-white">{t('library.emptyTitle')}</h2>
            <p className="text-xs text-[#9B9C9E]">{t('library.emptyDesc')}</p>
          </div>
        ) : (
          <div className="space-y-6 max-w-6xl mx-auto">
            {sessionGroups.map((group) => (
              <section key={group.key} className="space-y-2.5">
                <div className="flex items-center justify-between gap-3 px-0.5 pb-1.5 border-b border-white/[0.07]">
                  <div className="flex items-center gap-2 text-sm min-w-0">
                    <GameIcon gameId={group.gameId} size={16} />
                    <span className="font-bold text-white truncate">{group.gameName}</span>
                    <span className="text-[#686B6E]">|</span>
                    <span className="text-xs font-semibold text-[#9B9C9E]">{group.dateLabel}</span>
                  </div>
                  <div className="flex items-center gap-1.5 text-[11px] font-mono-stats shrink-0">
                    <span className="px-2 py-0.5 rounded bg-white/[0.04] border border-white/[0.08] text-[#CDCECF]">
                      {group.clips.length}
                    </span>
                    {group.wins > 0 && (
                      <span className="px-2 py-0.5 rounded bg-[#4AC97E]/15 text-[#4AC97E] font-semibold">
                        {group.wins}W
                      </span>
                    )}
                    {group.losses > 0 && (
                      <span className="px-2 py-0.5 rounded bg-[#F03A38]/15 text-[#F03A38] font-semibold">
                        {group.losses}L
                      </span>
                    )}
                    <span className="px-2 py-0.5 rounded bg-[#82DBF7]/10 text-[#82DBF7]">
                      {formatBytes(group.totalBytes)}
                    </span>
                  </div>
                </div>

                {viewMode === 'grid' ? (
                  <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4 gap-4">
                    {group.clips.map((clip) => (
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
                )}
              </section>
            ))}
          </div>
        )}
      </div>
    </div>
  );
}
