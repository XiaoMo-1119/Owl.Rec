import { AlertTriangle, Star, Trash2, Copy, Play, Film, Check, RotateCcw } from 'lucide-react';
import { formatBytes, formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import type { ClipRecord, TimelineEvent } from '../types/models';
import { useChampionIconUrl } from '../utils/championIcons';
import { formatEventLabel } from '../utils/eventLabels';
import { EventIcon, getEventVisual } from './EventIcon';
import { GameIcon } from './GameIcon';

interface ClipCardProps {
  clip: ClipRecord;
  mediaServerBaseUrl: string;
  selectionMode: boolean;
  isSelected: boolean;
  isTrashMode?: boolean;
  trashRetentionDays?: number;
  onToggleSelect: (clipId: string) => void;
  onOpen: (clip: ClipRecord) => void;
  onToggleFavorite: (clip: ClipRecord) => void;
  onCopyFile: (clip: ClipRecord) => void;
  onDelete: (clip: ClipRecord) => void;
  onRestore?: (clip: ClipRecord) => void;
  onPermanentDelete?: (clip: ClipRecord) => void;
}

export function groupClipEvents(events: TimelineEvent[]) {
  return events.reduce<{ sample: TimelineEvent; count: number }[]>((acc, ev) => {
    const key = `${ev.eventType}:${ev.eventType === 'Objective' ? ev.label : ''}`;
    const existing = acc.find(
      (x) => `${x.sample.eventType}:${x.sample.eventType === 'Objective' ? x.sample.label : ''}` === key
    );
    if (existing) existing.count++;
    else acc.push({ sample: ev, count: 1 });
    return acc;
  }, []);
}

export function ClipCard({
  clip,
  mediaServerBaseUrl,
  selectionMode,
  isSelected,
  isTrashMode = false,
  trashRetentionDays = 7,
  onToggleSelect,
  onOpen,
  onToggleFavorite,
  onCopyFile,
  onDelete,
  onRestore,
  onPermanentDelete,
}: ClipCardProps) {
  const { t, language } = useI18n();
  const daysLeft = (() => {
    if (!isTrashMode || !clip.deletedAtUtc) return trashRetentionDays;
    const elapsedDays = (Date.now() - new Date(clip.deletedAtUtc).getTime()) / 86400000;
    return Math.max(0, Math.ceil(trashRetentionDays - elapsedDays));
  })();
  const result = clip.metadata?.result;
  const isWin = result === 'Win';
  const isLose = result === 'Lose';
  const hasKda = clip.metadata?.kills !== undefined && clip.metadata?.kills !== null;
  const chapterCount = clip.metadata?.chapters?.length ?? 0;

  const champIconUrl = useChampionIconUrl(clip.metadata?.championId, clip.metadata?.championName);

  const typeLabel =
    clip.clipType === 'FullMatch'
      ? t('library.tab.fullMatch')
      : clip.clipType === 'AutoHighlight'
      ? chapterCount > 1
        ? t('clip.chapterParts', { n: chapterCount })
        : t('library.tab.highlights')
      : clip.clipType === 'TrimmedExport'
      ? t('library.tab.trimmedExport')
      : t('library.tab.replay');

  const thumbUrl = clip.thumbnailPath ? `${mediaServerBaseUrl}/thumb/${clip.id}` : '';
  const locale = language === 'en' ? 'en-US' : language === 'zh-CN' ? 'zh-CN' : 'zh-TW';
  const dateStr = new Date(clip.createdAtUtc).toLocaleString(locale, {
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    hour12: false,
  });

  const groupedEvents = groupClipEvents(clip.events);
  const rowWash = isWin ? 'dpm-row-win' : isLose ? 'dpm-row-loss' : 'dpm-row-neutral';
  const neonBottomClass = isWin
    ? 'neon-edge-bottom--win'
    : isLose
    ? 'neon-edge-bottom--loss'
    : clip.isFavorite || clip.clipType === 'ManualReplay'
    ? 'neon-edge-bottom--gold'
    : clip.clipType === 'AutoHighlight'
    ? 'neon-edge-bottom--violet'
    : 'neon-edge-bottom--cyan';

  const handlePrimaryClick = () => {
    if (selectionMode) {
      onToggleSelect(clip.id);
    } else {
      onOpen(clip);
    }
  };

  return (
    <div
      onClick={selectionMode ? () => onToggleSelect(clip.id) : undefined}
      className={`clip-card neon-edge-bottom ${neonBottomClass} group relative rounded-md ${rowWash} flex flex-col ${
        isSelected
          ? 'ring-2 ring-[#A6B0F2] border-[#A6B0F2]/60'
          : 'border border-white/[0.09]'
      } ${selectionMode ? 'cursor-pointer' : ''}`}
    >
      {/* Thumbnail */}
      <div
        onClick={(e) => {
          e.stopPropagation();
          handlePrimaryClick();
        }}
        className="relative aspect-video bg-[#060708] overflow-hidden cursor-pointer"
      >
        {thumbUrl ? (
          <img
            src={thumbUrl}
            alt={clip.title}
            className={`clip-thumb-img w-full h-full object-cover ${clip.fileMissing ? 'opacity-40 grayscale' : ''}`}
            loading="lazy"
          />
        ) : (
          <div className="w-full h-full flex items-center justify-center text-[#363A3D]">
            <Film className="w-9 h-9" />
          </div>
        )}

        <div className="absolute inset-0 bg-gradient-to-t from-[#060708]/90 via-transparent to-[#060708]/25" />

        {clip.fileMissing && (
          <div className="absolute inset-0 flex items-center justify-center pointer-events-none">
            <span className="inline-flex items-center gap-1 px-2 py-1 rounded bg-[#180B0D]/90 border border-[#F03A38]/55 text-[11px] font-bold text-[#FCA5A5] shadow-lg">
              <AlertTriangle className="w-3.5 h-3.5 text-[#F03A38]" />
              {t('clip.fileMissingBadge')}
            </span>
          </div>
        )}

        {!selectionMode && !clip.fileMissing && (
          <div className="absolute inset-0 flex items-center justify-center opacity-0 group-hover:opacity-100 transition-opacity duration-150">
            <div className="w-10 h-10 rounded-full bg-gradient-to-br from-[#6366F1] via-[#7C6BF6] to-[#8B5CF6] border border-white/40 text-white flex items-center justify-center shadow-[0_6px_18px_rgba(99,102,241,0.55)]">
              <Play className="w-4 h-4 fill-white stroke-white ml-0.5" strokeWidth={1.5} />
            </div>
          </div>
        )}

        {/* Top badges & selection checkbox */}
        <div className="absolute top-2 left-2 right-2 flex items-center justify-between gap-2">
          <div className="flex items-center gap-1.5">
            {selectionMode && (
              <button
                type="button"
                onClick={(e) => {
                  e.stopPropagation();
                  onToggleSelect(clip.id);
                }}
                className={`w-5 h-5 rounded flex items-center justify-center border transition-colors ${
                  isSelected
                    ? 'bg-[#A6B0F2] border-[#A6B0F2] text-[#060708]'
                    : 'bg-[#060708]/80 border-white/30 text-transparent hover:border-[#A6B0F2]'
                }`}
              >
                <Check className="w-3.5 h-3.5 stroke-[3]" />
              </button>
            )}
            <span className="px-1.5 py-0.5 rounded bg-[#060708]/85 border border-white/10 text-[10px] font-semibold text-[#E8E8E8]">
              {typeLabel}
            </span>
          </div>

          {!selectionMode && !isTrashMode && (
            <button
              onClick={(e) => {
                e.stopPropagation();
                onToggleFavorite(clip);
              }}
              className={`btn-press p-1 rounded border cursor-pointer ${
                clip.isFavorite
                  ? 'bg-[#FFD47D]/20 border-[#FFD47D]/50 text-[#FFD47D]'
                  : 'bg-[#060708]/75 border-white/10 text-[#9B9C9E] opacity-0 group-hover:opacity-100 hover:text-[#FFD47D]'
              }`}
              title={clip.isFavorite ? t('clip.unfavorite') : t('clip.addFavorite')}
            >
              <Star className={`w-3.5 h-3.5 ${clip.isFavorite ? 'fill-current' : ''}`} />
            </button>
          )}

          {isTrashMode && (
            <span className="px-1.5 py-0.5 rounded bg-[#F03A38]/25 border border-[#F03A38]/50 text-[10px] font-mono-stats font-semibold text-[#FCA5A5]">
              {t('library.daysRemaining', { n: daysLeft })}
            </span>
          )}
        </div>

        {/* Bottom game + champion portrait + duration */}
        <div className="absolute bottom-2 left-2 right-2 flex items-end justify-between text-[11px]">
          <div className="flex items-center gap-2 min-w-0">
            {clip.gameId === 'lol' && champIconUrl && (
              <img
                src={champIconUrl}
                alt={clip.metadata?.championName ?? 'Champion'}
                className="w-10 h-10 rounded border border-[#C89B3C]/80 object-cover shadow-md shrink-0 bg-[#0D0F10]"
              />
            )}
            <span className="inline-flex items-center gap-1.5 px-1.5 py-0.5 rounded bg-[#060708]/85 text-[#E8E8E8] font-medium truncate max-w-[150px]">
              <GameIcon gameId={clip.gameId} size={13} />
              <span className="truncate">{clip.gameName}</span>
            </span>
          </div>

          <span className="px-1.5 py-0.5 rounded bg-[#060708]/90 text-white font-mono-stats shrink-0">
            {formatDuration(clip.durationSeconds)}
          </span>
        </div>
      </div>

      {/* Body */}
      <div className="p-3 flex-1 flex flex-col justify-between gap-2.5">
        <div className="space-y-1.5">
          <h3
            onClick={(e) => {
              e.stopPropagation();
              handlePrimaryClick();
            }}
            className="text-[13px] font-semibold text-white truncate cursor-pointer hover:text-[#A6B0F2]"
            title={clip.title}
          >
            {clip.title}
          </h3>

          <div className="flex flex-wrap items-center gap-1.5">
            {clip.metadata?.championName && (
              <span className="px-1.5 py-0.5 rounded bg-[#0D0F10] border border-white/[0.08] text-[11px] text-[#E8E8E8] font-medium">
                {clip.metadata.championName}
              </span>
            )}
            {hasKda && (
              <span className="px-1.5 py-0.5 rounded bg-[#0D0F10] border border-white/[0.08] text-[11px] font-mono-stats text-[#CDCECF]">
                {clip.metadata?.kills}/<span className="text-[#F03A38]">{clip.metadata?.deaths}</span>/{clip.metadata?.assists}
              </span>
            )}

            {groupedEvents.slice(0, 4).map(({ sample, count }) => {
              const visual = getEventVisual(sample.eventType, sample.label);
              return (
                <span
                  key={`${sample.id}_${sample.eventType}`}
                  className={`inline-flex items-center gap-1 px-1.5 py-0.5 rounded border text-[10px] font-mono-stats ${visual.bgClass} ${visual.textClass} ${visual.borderClass}`}
                  title={formatEventLabel(sample.label, language)}
                >
                  <EventIcon eventType={sample.eventType} label={sample.label} size={11} />
                  {count > 1 ? `x${count}` : visual.badgeText ?? ''}
                </span>
              );
            })}
          </div>
        </div>

        {/* Footer */}
        <div className="mt-auto flex min-h-8 shrink-0 items-center justify-between gap-1.5 whitespace-nowrap border-t border-white/[0.07] pt-2 text-[11px] text-[#9B9C9E]">
          <div className="flex min-w-0 items-center gap-1.5 font-mono-stats">
            <span className="truncate" title={dateStr}>{dateStr}</span>
            <span className="shrink-0">·</span>
            <span className="shrink-0 text-[#82DBF7]">{formatBytes(clip.fileSizeBytes)}</span>
          </div>

          {!selectionMode && !isTrashMode && (
            <div className="flex shrink-0 items-center gap-0.5">
              <button
                onClick={(e) => {
                  e.stopPropagation();
                  onCopyFile(clip);
                }}
                className="btn-press p-1 rounded hover:bg-white/[0.08] text-[#9B9C9E] hover:text-white cursor-pointer"
                title={t('clip.copyDiscord')}
              >
                <Copy className="w-3.5 h-3.5" />
              </button>
              <button
                onClick={(e) => {
                  e.stopPropagation();
                  onDelete(clip);
                }}
                className="btn-press p-1 rounded hover:bg-[#F03A38]/15 text-[#9B9C9E] hover:text-[#F03A38] cursor-pointer"
                title={t('clip.delete')}
              >
                <Trash2 className="w-3.5 h-3.5" />
              </button>
            </div>
          )}

          {!selectionMode && isTrashMode && (
            <div className="flex shrink-0 items-center gap-1">
              <button
                onClick={(e) => {
                  e.stopPropagation();
                  onRestore?.(clip);
                }}
                className="btn-press flex items-center gap-1 px-2 py-0.5 rounded bg-[#4AC97E]/15 hover:bg-[#4AC97E]/25 border border-[#4AC97E]/40 text-[#4AC97E] text-[10.5px] font-semibold cursor-pointer"
                title={t('library.restore')}
              >
                <RotateCcw className="w-3 h-3 shrink-0" />
                {t('library.restore')}
              </button>
              <button
                onClick={(e) => {
                  e.stopPropagation();
                  onPermanentDelete?.(clip);
                }}
                className="btn-press p-1 rounded bg-[#F03A38]/15 hover:bg-[#F03A38]/28 text-[#FCA5A5] hover:text-white cursor-pointer"
                title={t('library.permanentDelete')}
              >
                <Trash2 className="w-3.5 h-3.5" />
              </button>
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
