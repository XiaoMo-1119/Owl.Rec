import { lazy, Suspense, useEffect, useMemo, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import {
  AlertTriangle,
  CheckSquare,
  ChevronDown,
  ChevronRight,
  Copy,
  RefreshCw,
  Ellipsis,
  Film,
  Loader2,
  RotateCcw,
  Scissors,
  Search,
  Star,
  Trash2,
  Video,
  X,
} from 'lucide-react';
import { formatBytes } from '../api/bridge';
import { EventIcon, getEventVisual } from '../components/EventIcon';
import { leagueMultikillBadge, leagueMultikillCount } from '../utils/leagueMultikill';
import { LibraryThumbnail } from '../components/LibraryThumbnail';
import { LibraryCardTips } from '../components/LibraryCardTips';
import { ClipPortrait } from '../components/ClipPortrait';
import { FavoriteDeleteConfirmModal } from '../components/FavoriteDeleteConfirmModal';
import { GameIcon } from '../components/GameIcon';
import { useI18n } from '../i18n';
import { useTftLibraryTraits } from '../utils/useTftLibraryTraits';
import type { ClipRecord, DownloadProgress, GameProfile, RecorderStatusSnapshot, TftFinalTrait, TimelineEvent } from '../types/models';
import { getCharacterDisplayName } from '../utils/characterPortraits';
import { getClipTypeLabel } from '../utils/clipTypeLabel';
import { groupGameSessionClips, type LibraryEntry } from '../utils/gameSessions';
import { formatEventLabel } from '../utils/eventLabels';
import { getRecordingTitle } from '../utils/recordingTitle';
import { englishTftPlacement, getRecordedTftPlacement } from '../utils/tftRecordedPlacement';
import { getRecordedTftQueueMode } from '../utils/tftRecordedQueueMode';

const TftLibrarySummary = lazy(() => import('../components/TftLibrarySummary').then(m => ({ default: m.TftLibrarySummary })));

export type LibraryFilterTab = 'ALL' | 'RECORDINGS' | 'TrimmedExport' | 'FAVORITES' | 'TRASH';

interface LibraryPageProps {
  tftSummariesEnabled: boolean;
  clips: ClipRecord[];
  allKnownClips: ClipRecord[];
  trashedClipsCount: number;
  trashRetentionDays: number;
  gameProfiles: GameProfile[];
  status: RecorderStatusSnapshot;
  mediaServerBaseUrl: string;
  selectedGame: string;
  selectedType: LibraryFilterTab;
  searchQuery: string;
  focusSearchTick?: number;
  ffmpegDownloading: DownloadProgress | null;
  onSelectGame: (gameId: string) => void;
  onSelectType: (t: LibraryFilterTab) => void;
  onSearchChange: (q: string) => void;
  onOpenClip: (clip: ClipRecord) => void;
  onToggleFavorite: (clip: ClipRecord, members: ClipRecord[]) => Promise<void>;
  onSetFavoriteBatch: (clipIds: string[], isFavorite: boolean) => Promise<void>;
  onCopyFile: (clip: ClipRecord, members: ClipRecord[]) => Promise<void>;
  onDeleteClip: (clip: ClipRecord) => void;
  onDeleteClipsBatch: (clipIds: string[]) => Promise<void>;
  onRestoreClip: (clip: ClipRecord) => void;
  onRestoreClipsBatch: (clipIds: string[]) => Promise<void>;
  onPermanentDeleteClip: (clip: ClipRecord) => void;
  onPermanentDeleteClipsBatch: (clipIds: string[]) => Promise<void>;
  onEmptyTrash: () => Promise<void>;
  onCheckFfmpeg: () => void;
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

const typeTextColor = {
  AutoHighlight: 'text-[#FFD47D]',
  TrimmedExport: 'text-emerald-300',
  FullMatch: 'text-[#82DBF7]',
  ManualReplay: 'text-violet-300',
};

function getMatchResult(clip: ClipRecord): 'Win' | 'Lose' | undefined {
  const result = clip.metadata?.result?.trim().toLowerCase();
  if (result === 'win' || result === 'victory') return 'Win';
  if (result === 'lose' || result === 'loss' || result === 'defeat') return 'Lose';
  if (!result && clip.events.some(event => event.eventType === 'Victory')) return 'Win';
  return undefined;
}

function groupClipEvents(events: TimelineEvent[], gameId: string) {
  const groups = new Map<string, { sample: TimelineEvent; count: number }>();
  for (const event of events) {
    const detail = event.eventType === 'Objective' ? event.label
      : gameId === 'lol' && event.eventType === 'Multikill' ? leagueMultikillCount(event.label) : '';
    const key = `${event.eventType}:${detail}`;
    const group = groups.get(key);
    if (group) group.count++;
    else groups.set(key, { sample: event, count: 1 });
  }
  const ordered = Array.from(groups.values());
  if (gameId !== 'lol') return ordered;
  const firstMultikill = ordered.findIndex(({ sample }) => sample.eventType === 'Multikill');
  if (firstMultikill < 0) return ordered;
  // Keep the strongest multikills first within the group so narrow cards show them.
  const multikills = ordered.filter(({ sample }) => sample.eventType === 'Multikill')
    .sort((left, right) => leagueMultikillCount(right.sample.label) - leagueMultikillCount(left.sample.label));
  return [
    ...ordered.slice(0, firstMultikill), ...multikills,
    ...ordered.slice(firstMultikill).filter(({ sample }) => sample.eventType !== 'Multikill'),
  ];
}

// The event rail keeps at most this many groups at desktop width. Narrower
// containers use a shorter preview and preserve the full labels on overflow.
const maxEventPreview = 12;

function MatchRow({
  clip,
  tftSummariesEnabled,
  tftTraitsByClip,
  mediaServerBaseUrl,
  selectionMode,
  isSelected,
  members,
  isTrashMode = false,
  trashRetentionDays = 7,
  onToggleSelect,
  onOpenClip,
  onToggleFavorite,
  onCopyFile,
  onDeleteClip,
  onRestoreClip,
  onPermanentDeleteClip,
}: {
  clip: ClipRecord;
  tftSummariesEnabled: boolean;
  tftTraitsByClip: Record<string, TftFinalTrait[]>;
  mediaServerBaseUrl: string;
  selectionMode: boolean;
  isSelected: boolean;
  members: ClipRecord[];
  isTrashMode?: boolean;
  trashRetentionDays?: number;
  onToggleSelect: () => void;
  onOpenClip: (clip: ClipRecord) => void;
  onToggleFavorite: () => Promise<void>;
  onCopyFile: () => Promise<void>;
  onDeleteClip: () => void;
  onRestoreClip?: (clip: ClipRecord) => void;
  onPermanentDeleteClip?: (clip: ClipRecord) => void;
}) {
  const { t, language } = useI18n();
  const [copying, setCopying] = useState(false);
  const [updatingFavorite, setUpdatingFavorite] = useState(false);
  const daysLeft = (() => {
    if (!isTrashMode || !clip.deletedAtUtc) return trashRetentionDays;
    const elapsedDays = (Date.now() - new Date(clip.deletedAtUtc).getTime()) / 86400000;
    return Math.max(0, Math.ceil(trashRetentionDays - elapsedDays));
  })();
  const result = getMatchResult(clip);
  const isWin = result === 'Win';
  const resultText = result ? t(isWin ? 'library.victory' : 'library.defeat') : '';
  const characterLabel = (clip.gameId === 'lol' ? clip.metadata?.championName?.trim() : undefined)
    || getCharacterDisplayName(clip.gameId, clip.metadata?.characterName, language)?.trim()
    || '';
  const displayTitle = getRecordingTitle(clip, characterLabel, resultText);
  // Older VALORANT recordings stored team round scores in the K/D fields, without assists.
  const hasKda = clip.metadata?.kills != null && (clip.gameId !== 'riot_valorant' || clip.metadata?.assists != null);
  const isTft = clip.gameId.toLowerCase() === 'tft';
  const showTft = isTft && tftSummariesEnabled;
  // Group members are scoped to the same TFT match by gameSessionKey. Read
  // their records so one highlight cannot hide the saved final result.
  const tftPlacement = isTft ? getRecordedTftPlacement(members.length ? members : [clip]) : undefined;
  const tftQueueMode = isTft ? getRecordedTftQueueMode(members.length ? members : [clip]) : undefined;
  const placementText = tftPlacement == null ? null : language === 'en' ? englishTftPlacement(tftPlacement)
    : t('library.tftPlacement', { n: tftPlacement });
  const groupedEvents = isTft ? [] : groupClipEvents(clip.events, clip.gameId);
  const eventLabels = groupedEvents.map(({ sample, count }) =>
    clip.gameId === 'lol' && sample.eventType === 'Multikill'
      ? leagueMultikillBadge(sample.label, language, count)
      : formatEventLabel(sample.label, language, clip.gameId) + (count > 1 ? ' x' + count : ''));
  const hasLeagueMultikills = clip.gameId === 'lol' && groupedEvents.some(({ sample }) => sample.eventType === 'Multikill');
  const hasWideLeagueMultikill = hasLeagueMultikills && groupedEvents.some(({ sample }, index) =>
    sample.eventType === 'Multikill' && eventLabels[index].length > 6);
  const eventSummary = eventLabels.join('\n');
  const fileSize = formatBytes(clip.fileSizeBytes);
  // Grouped TFT entries represent one recorded match. Use one saved trait
  // observation and one actual final report from that same recorded match.
  const finalBoardSource = showTft
    ? (clip.metadata?.tftFinalBoard?.units?.length ? clip
      : members.find(member => member.metadata?.tftFinalBoard?.units?.length))
    : null;
  const finalBoard = finalBoardSource?.metadata?.tftFinalBoard;
  // A verified terminal result wins over an earlier clip's sidebar within
  // this match. An explicit empty array says there are no active traits.
  const terminalTraits = finalBoardSource ? tftTraitsByClip[finalBoardSource.id] : undefined;
  const preferTerminalTraits = terminalTraits !== undefined &&
    (terminalTraits.length === 0 || terminalTraits.some(trait => trait.source === 'final_board'));
  const traitClip = showTft
    ? (preferTerminalTraits ? finalBoardSource
      : tftTraitsByClip[clip.id]?.length ? clip : members.find(member => tftTraitsByClip[member.id]?.length))
    : undefined;
  const tftTraits = traitClip ? tftTraitsByClip[traitClip.id] ?? [] : [];
  const hasTftSummary = tftTraits.length > 0 || Boolean(finalBoard?.units?.length);

  const typeText = getClipTypeLabel(clip, t, members);

  const diffMin = Math.max(0, Math.floor((Date.now() - new Date(clip.createdAtUtc).getTime()) / 60000));
  const relTime =
    diffMin < 1
      ? t('library.justNow')
      : diffMin < 60
      ? t('library.minsAgo', { n: diffMin })
      : diffMin < 1440
      ? t('library.hoursAgo', { n: Math.floor(diffMin / 60) })
      : t('library.daysAgo', { n: Math.floor(diffMin / 1440) });
  const resultBadge = !isTft && result && (
    <span className={`mt-0.5 max-w-full shrink-0 truncate rounded px-1.5 py-px text-[10px] leading-3 font-bold uppercase tracking-wider ${
      isWin ? 'bg-[#82DBF7]/15 text-[#82DBF7]' : 'bg-[#F03A38]/15 text-[#F03A38]'
    }`}>{resultText}</span>
  );

  const row = (
    <div
      onClick={() => (selectionMode ? onToggleSelect() : onOpenClip(clip))}
      data-clip-type={clip.clipType}
      data-result={result}
      className={`clip-card match-row ${showTft ? 'match-row--tft' : ''} neon-edge-left group h-[80px] rounded-md border flex items-stretch cursor-pointer ${
        isSelected ? 'ring-2 ring-[#A6B0F2] border-[#A6B0F2]/60' : 'border-white/[0.09]'
      }`}
    >
      <div className="match-content flex-1 min-w-0 px-3 py-2 flex items-center">
        {selectionMode && <input type="checkbox" checked={isSelected}
          className="shrink-0 accent-[#A6B0F2]" aria-label={t('library.selectClip', { title: displayTitle })}
          onClick={e => e.stopPropagation()} onChange={onToggleSelect} />}

        <LibraryThumbnail key={JSON.stringify([clip.id, clip.filePath, clip.thumbnailPath, !!clip.fileMissing])}
          clip={clip} base={mediaServerBaseUrl} disabled={selectionMode || isTrashMode} />

        <div className="match-character flex flex-col items-center justify-center gap-0.5 min-w-0 shrink-0">
          <ClipPortrait clip={clip} className="match-portrait" gameIconSize={34} />
          {characterLabel && <span data-testid="library-character-label" data-tip-clipped="true" data-library-tip={characterLabel}
            className="max-w-full truncate rounded bg-[#0D0F10] px-1 py-px text-[10px] leading-3 font-semibold text-white">
            {characterLabel}
          </span>}
        </div>

        {/* All games share the same three-line metadata column. */}
        <div className="match-info grid min-w-0 content-center gap-y-0.5">
          <div className="match-title flex min-w-0 items-center gap-1 leading-[18px]">
            <span className="min-w-0 truncate text-[13px] font-bold text-white" data-tip-clipped="true" data-library-tip={displayTitle}>{displayTitle}</span>
            {clip.isFavorite && <Star className="w-3.5 h-3.5 text-[#FFD47D] fill-current shrink-0" />}
            {clip.fileMissing && (
              <span className="inline-flex min-w-0 items-center gap-1 rounded bg-[#F03A38]/20 border border-[#F03A38]/45 px-1 py-px text-[10px] font-semibold leading-3 text-[#FCA5A5]">
                <AlertTriangle className="w-3 h-3 shrink-0 text-[#F03A38]" />
                <span className="truncate">{t('clip.fileMissingBadge')}</span>
              </span>
            )}
          </div>
          <div className="match-game flex min-w-0 items-center gap-1 text-[11px] leading-4 text-[#CDCECF] font-medium">
            <GameIcon gameId={clip.gameId} size={13} />
            <span className="min-w-0 truncate" data-tip-clipped="true" data-library-tip={clip.gameName}>{clip.gameName}</span>
            {tftQueueMode && <span data-testid="tft-library-queue-mode"
              className="shrink-0 whitespace-nowrap rounded bg-white/[0.065] px-1 text-[10px] leading-[13px] text-[#B6C1D2]"
              data-library-tip={t(`library.tftQueue.${tftQueueMode}.full`)}>{t(`library.tftQueue.${tftQueueMode}`)}</span>}
          </div>
          <div className="match-recording flex min-w-0 items-center gap-1.5 text-[10px] leading-[14px]">
            <span data-tip-clipped="true" data-library-tip={typeText} className={'match-type min-w-0 truncate rounded bg-white/[0.06] px-1.5 font-semibold ' + typeTextColor[clip.clipType]}>
              {typeText}
            </span>
            <span aria-hidden="true" className="shrink-0 text-[#9B9C9E]">·</span>
            <time dateTime={clip.createdAtUtc} data-library-tip={new Date(clip.createdAtUtc).toLocaleString(language)} data-testid={isTft ? 'tft-library-recorded-time' : undefined}
              className="match-time shrink-0 whitespace-nowrap text-[#9B9C9E] font-mono-stats">
              {relTime}
            </time>
          </div>
        </div>


        {/* The same stats lane holds TFT placement or the other game's KDA/result. */}
        <div className="match-stats flex min-w-0 flex-col items-center justify-center whitespace-nowrap">
          {isTft ? placementText && (
            <span data-testid="tft-library-placement" data-library-tip={language === 'en' ? t('library.tftPlacement', { n: placementText }) : undefined}
              className="match-score max-w-full truncate text-sm font-bold font-mono-stats text-white">{placementText}</span>
          ) : <>
          {hasKda && (
            <span className="match-score max-w-full truncate text-sm font-bold font-mono-stats text-white">
              {clip.metadata?.kills}
              <span className="text-[#686B6E] mx-0.5">/</span>
              <span className="text-[#F03A38]">{clip.metadata?.deaths ?? '–'}</span>
              <span className="text-[#686B6E] mx-0.5">/</span>
              {clip.metadata?.assists ?? '–'}
            </span>
          )}
          {resultBadge}
          </>}
        </div>

        <div className={isTft ? 'match-details' : 'match-details match-details--events'}>
          {isTft ? (hasTftSummary && (
            <Suspense fallback={null}>
              <TftLibrarySummary units={finalBoard?.units ?? []} traits={tftTraits} traitSetNumber={traitClip?.metadata?.tftFinalBoard?.setNumber} setNumber={finalBoard?.setNumber}
                traitGamePatch={traitClip?.metadata?.tftFinalBoard?.gamePatch} gamePatch={finalBoard?.gamePatch}
                mediaServerBaseUrl={mediaServerBaseUrl} boardClipId={finalBoardSource?.id} />
            </Suspense>
          )) : <div className={'match-events' + (hasLeagueMultikills ? ' match-events--league' : '') + (hasWideLeagueMultikill ? ' match-events--league-wide' : '')}>
          {groupedEvents.slice(0, maxEventPreview).map(({ sample, count }, index) => {
            const visual = getEventVisual(sample.eventType, sample.label, clip.gameId);
            if (clip.gameId === 'lol' && sample.eventType === 'Multikill') {
              return <span key={sample.id} data-testid="league-library-multikill"
                className="match-event league-multikill-label inline-flex h-[21px] items-center whitespace-nowrap rounded border border-[#FFD47D]/55 bg-[#17140E] px-[3px] text-[9px] font-bold text-[#FFD47D]">
                {eventLabels[index]}
              </span>;
            }
            return (
              <span
                key={`${sample.id}_${sample.eventType}`}
                className={`match-event inline-flex items-center justify-center gap-0.5 rounded border text-[10px] font-mono-stats ${visual.bgClass} ${visual.textClass} ${visual.borderClass}`}
                data-library-tip={eventLabels[index]}
              >
                <EventIcon eventType={sample.eventType} label={sample.label} size={11} gameId={clip.gameId} />
                {count > 99 ? '99+' : count > 1 ? `x${count}` : visual.badgeText ?? ''}
              </span>
            );
          })}
          <span className={`match-more items-center justify-center rounded border border-white/10 bg-white/5 text-[#CDCECF] ${groupedEvents.length > maxEventPreview ? 'has-overflow' : ''}`}
            role="img" aria-label={eventSummary || t('clip.timelineEvents')} data-library-tip={eventSummary}>
            <Ellipsis size={15} />
          </span>
          </div>}
        </div>

        {/* The size stays below the discrete actions, including on compact cards. */}
        <div className={`match-tail${isTrashMode ? ' match-tail--trash' : ''}`}>
          {!selectionMode && !isTrashMode && (
            <div className="match-actions">
              <button
                type="button"
                data-library-tip={t('clip.favorite')}
                aria-label={t('clip.favorite')}
                aria-pressed={clip.isFavorite}
                disabled={updatingFavorite}
                onClick={async (e) => {
                  e.stopPropagation();
                  setUpdatingFavorite(true);
                  try {
                    await onToggleFavorite();
                  } finally {
                    setUpdatingFavorite(false);
                  }
                }}
                className={`btn-press p-1.5 rounded hover:bg-white/[0.08] cursor-pointer ${
                  clip.isFavorite ? 'text-[#FFD47D]' : 'text-[#9B9C9E] hover:text-[#FFD47D]'
                }`}
              >
                <Star className={`w-3.5 h-3.5 ${clip.isFavorite ? 'fill-current' : ''}`} />
              </button>
              <button
                type="button"
                data-library-tip={t('clip.copyNamed', { title: displayTitle })}
                aria-label={t('clip.copyNamed', { title: displayTitle })}
                disabled={clip.fileMissing || copying}
                onClick={async (e) => {
                  e.stopPropagation();
                  setCopying(true);
                  try {
                    await onCopyFile();
                  } finally {
                    setCopying(false);
                  }
                }}
                className="btn-press p-1.5 rounded hover:bg-white/[0.08] text-[#9B9C9E] hover:text-white cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
              >
                {copying ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : <Copy className="w-3.5 h-3.5" />}
              </button>
              <button
                type="button"
                data-library-tip={t('clip.delete')}
                aria-label={t('clip.delete')}
                onClick={(e) => {
                  e.stopPropagation();
                  onDeleteClip();
                }}
                className="btn-press p-1.5 rounded hover:bg-[#F03A38]/15 text-[#9B9C9E] hover:text-[#F03A38] cursor-pointer"
              >
                <Trash2 className="w-3.5 h-3.5" />
              </button>
            </div>
          )}

          {!selectionMode && isTrashMode && (
            <div className="match-actions">
              <button
                type="button"
                onClick={(e) => {
                  e.stopPropagation();
                  onRestoreClip?.(clip);
                }}
                className="btn-press p-1.5 rounded bg-[#4AC97E]/15 hover:bg-[#4AC97E]/25 text-[#4AC97E] cursor-pointer"
                data-library-tip={t('library.restore')}
                aria-label={t('library.restore')}
              >
                <RotateCcw className="w-3.5 h-3.5" />
              </button>
              <button
                type="button"
                onClick={(e) => {
                  e.stopPropagation();
                  onPermanentDeleteClip?.(clip);
                }}
                className="btn-press p-1.5 rounded bg-[#F03A38]/15 hover:bg-[#F03A38]/28 text-[#FCA5A5] hover:text-white cursor-pointer"
                data-library-tip={t('library.permanentDelete')}
                aria-label={t('library.permanentDelete')}
              >
                <Trash2 className="w-3.5 h-3.5" />
              </button>
            </div>
          )}
          <span className="match-size truncate text-[11px] font-mono-stats text-[#82DBF7]">
            {fileSize}
          </span>
          {isTrashMode && (
            <span className="match-expiry truncate rounded border border-[#F03A38]/40 bg-[#F03A38]/16 px-1 text-[10px] leading-3 font-semibold text-[#FCA5A5]"
              data-tip-clipped="true" data-library-tip={t('library.daysRemaining', { n: daysLeft })}>
              {t('library.daysRemaining', { n: daysLeft })}
            </span>
          )}
        </div>
      </div>

      {!selectionMode && (
        <div aria-hidden="true" className="match-arrow w-8 shrink-0 border-l border-white/[0.08] bg-white/[0.02] group-hover:bg-white/[0.06] flex items-center justify-center text-[#9B9C9E] group-hover:text-white transition-colors">
          <ChevronRight className="w-4 h-4" />
        </div>
      )}
    </div>
  );

  return row;
}

export function LibraryPage({
  clips,
  tftSummariesEnabled,
  allKnownClips,
  trashedClipsCount,
  trashRetentionDays,
  gameProfiles,
  status,
  mediaServerBaseUrl,
  selectedGame,
  selectedType,
  searchQuery,
  focusSearchTick = 0,
  ffmpegDownloading,
  onSelectGame,
  onSelectType,
  onSearchChange,
  onOpenClip,
  onToggleFavorite,
  onSetFavoriteBatch,
  onCopyFile,
  onDeleteClip,
  onDeleteClipsBatch,
  onRestoreClip,
  onRestoreClipsBatch,
  onPermanentDeleteClip,
  onPermanentDeleteClipsBatch,
  onEmptyTrash,
  onCheckFfmpeg,
}: LibraryPageProps) {
  const { t, language } = useI18n();
  const [selectionMode, setSelectionMode] = useState(false);
  const [selectedIds, setSelectedIds] = useState<Set<string>>(() => new Set());
  const [batchBusy, setBatchBusy] = useState(false);
  const [confirmingEmptyTrash, setConfirmingEmptyTrash] = useState(false);
  const [pendingFavDelete, setPendingFavDelete] = useState<
    | { mode: 'single'; clip: ClipRecord }
    | { mode: 'batch'; ids: string[]; favCount: number; permanent: boolean }
    | null
  >(null);
  const [dropdownOpen, setDropdownOpen] = useState(false);
  const [gameDropdownSearch, setGameDropdownSearch] = useState('');
  const [dropdownPos, setDropdownPos] = useState<{ top: number; left: number }>({ top: 0, left: 0 });
  const [lastPickedGameId, setLastPickedGameId] = useState<string>('');
  const dropdownBtnRef = useRef<HTMLButtonElement>(null);
  const dropdownMenuRef = useRef<HTMLDivElement>(null);
  const dropdownSearchRef = useRef<HTMLInputElement>(null);
  const searchInputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (focusSearchTick > 0) {
      window.setTimeout(() => {
        searchInputRef.current?.focus();
        searchInputRef.current?.select();
      }, 20);
    }
  }, [focusSearchTick]);

  const isTrashMode = selectedType === 'TRASH';

  useEffect(() => {
    setPendingFavDelete(null);
  }, [isTrashMode]);

  const typeTabs: { id: LibraryFilterTab; label: string }[] = [
    { id: 'ALL', label: t('library.tab.all') },
    { id: 'RECORDINGS', label: t('library.tab.recordings') },
    { id: 'TrimmedExport', label: t('library.tab.trimmedExport') },
    { id: 'FAVORITES', label: t('library.tab.favorites') },
    { id: 'TRASH', label: t('library.tab.trash') },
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

  const recordingEntries = useMemo(() => groupGameSessionClips(allKnownClips, true), [allKnownClips]);
  const libraryEntries = useMemo(() => {
    if (isTrashMode) return groupGameSessionClips(clips, false);
    const matchedIds = new Set(clips.map(clip => clip.id));
    return recordingEntries.filter(entry => entry.members.some(clip => matchedIds.has(clip.id)));
  }, [clips, isTrashMode, recordingEntries]);
  const visibleClips = useMemo(() => libraryEntries.flatMap(entry => entry.members), [libraryEntries]);
  const tftClipIds = useMemo(
    () => Array.from(new Set(visibleClips.filter(clip => clip.gameId.toLowerCase() === 'tft').map(clip => clip.id))),
    [visibleClips],
  );
  const tftTraitsByClip = useTftLibraryTraits(tftClipIds, tftSummariesEnabled);
  const visibleIdSet = useMemo(() => new Set(visibleClips.map(c => c.id)), [visibleClips]);
  const activeSelectedIds = useMemo(
    () => Array.from(selectedIds).filter((id) => visibleIdSet.has(id)),
    [selectedIds, visibleIdSet]
  );

  // Select All excludes favorited clips UNLESS currently viewing FAVORITES or TRASH tab
  const selectAllCandidates = useMemo(
    () => (selectedType === 'FAVORITES' || selectedType === 'TRASH' ? visibleClips : visibleClips.filter(c => !c.isFavorite)),
    [visibleClips, selectedType]
  );

  const isAllCandidatesSelected =
    selectAllCandidates.length > 0 && selectAllCandidates.every((c) => selectedIds.has(c.id));

  const selectedClips = useMemo(
    () => visibleClips.filter(c => activeSelectedIds.includes(c.id)),
    [visibleClips, activeSelectedIds]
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
      entries: LibraryEntry[];
      wins: number;
      losses: number;
      totalBytes: number;
    }[] = [];

    for (const entry of libraryEntries) {
      const { clip } = entry;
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
          entries: [],
          wins: 0,
          losses: 0,
          totalBytes: 0,
        };
        groups.push(g);
      }
      g.entries.push(entry);
      g.totalBytes += clip.fileSizeBytes;
      const result = getMatchResult(clip);
      if (result === 'Win') g.wins++;
      if (result === 'Lose') g.losses++;
    }
    return groups;
  }, [libraryEntries, language, t]);

  const toggleSelect = (members: ClipRecord[]) => {
    setSelectedIds((prev) => {
      const next = new Set(prev);
      const deselect = members.every(clip => prev.has(clip.id));
      for (const clip of members) {
        if (deselect) next.delete(clip.id);
        else next.add(clip.id);
      }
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

  const handleRequestDeleteClip = (clip: ClipRecord, members: ClipRecord[]) => {
    if (members.length > 1) {
      const ids = members.map(member => member.id);
      const favCount = members.filter(member => member.isFavorite).length;
      if (favCount) setPendingFavDelete({ mode: 'batch', ids, favCount, permanent: false });
      else void executeBatchDelete(ids, false);
    } else if (clip.isFavorite) {
      setPendingFavDelete({ mode: 'single', clip });
    } else {
      onDeleteClip(clip);
    }
  };

  const executeBatchDelete = async (ids: string[], permanent: boolean) => {
    if (ids.length === 0 || batchBusy) return;
    setBatchBusy(true);
    try {
      if (permanent) {
        await onPermanentDeleteClipsBatch(ids);
      } else {
        await onDeleteClipsBatch(ids);
      }
      exitSelectionMode();
    } finally {
      setBatchBusy(false);
    }
  };

  const handleBatchDelete = () => {
    if (activeSelectedIds.length === 0 || batchBusy) return;
    if (!isTrashMode) {
      const favCount = selectedClips.filter((c) => c.isFavorite).length;
      if (favCount > 0) {
        setPendingFavDelete({ mode: 'batch', ids: activeSelectedIds, favCount, permanent: false });
        return;
      }
    }
    void executeBatchDelete(activeSelectedIds, isTrashMode);
  };

  const handleBatchRestore = async () => {
    if (activeSelectedIds.length === 0 || batchBusy) return;
    setBatchBusy(true);
    try {
      await onRestoreClipsBatch(activeSelectedIds);
      exitSelectionMode();
    } finally {
      setBatchBusy(false);
    }
  };

  const handleConfirmEmptyTrash = async () => {
    if (batchBusy) return;
    setBatchBusy(true);
    try {
      await onEmptyTrash();
      setConfirmingEmptyTrash(false);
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
    <div className={`library-page h-full flex flex-col overflow-hidden ${tftSummariesEnabled && tftClipIds.length ? 'library-page--tft' : ''}`}>
      <LibraryCardTips />
      {/* Top Game Filter & Controls Bar */}
      <div className="library-pane library-toolbar relative z-30 shrink-0 overflow-y-auto pt-4 pb-3 border-b border-white/[0.09] space-y-3 bg-[#0B0E17]/52 backdrop-blur-xl">
        {!status.ffmpegReady && (
          <div className="dpm-glass rounded-md p-3 flex items-center justify-between gap-4 border-l-2 border-l-[#FFD47D]">
            <div>
              <p className="text-xs font-bold text-white">{t('library.ffmpegMissingTitle')}</p>
              <p className="text-[11px] text-[#9B9C9E]">
                {t('library.ffmpegMissingDesc')}
              </p>
            </div>
            {ffmpegDownloading ? (
              <div className="flex items-center gap-2 text-xs font-mono-stats text-[#FFD47D] shrink-0">
                <Loader2 className="w-4 h-4 animate-spin" />
                {ffmpegDownloading.percent === 0 ? t('settings.ffmpegChecking') : t('settings.ffmpegCheckingProgress', { n: Math.round(ffmpegDownloading.percent) })}
              </div>
            ) : (
              <button
                onClick={onCheckFfmpeg}
                className="btn-press dpm-gold-cta flex items-center gap-1.5 px-3 py-1.5 rounded-md text-xs font-bold shrink-0 cursor-pointer"
              >
                <RefreshCw className="w-3.5 h-3.5" />
                {t('settings.checkFfmpeg')}
              </button>
            )}
          </div>
        )}

        <div className="library-controls">
          {/* Game scope stays together; search and the selection action share the right side. */}
          <div className="library-game-scope flex min-w-0 items-center gap-2">
            <button
              onClick={() => {
                onSelectGame('all');
                setDropdownOpen(false);
              }}
              className={`btn-press flex items-center gap-2 px-3 py-1.5 rounded-md text-xs font-semibold border cursor-pointer shrink-0 ${
                selectedGame === 'all'
                  ? 'bg-[#A6B0F2] border-[#A6B0F2] text-[#060708]'
                  : 'bg-white/[0.04] hover:bg-white/[0.08] border-white/[0.08] text-[#E8E8E8]'
              }`}
            >
              <GameIcon gameId="all" size={14} className={selectedGame === 'all' ? '!text-[#060708]' : ''} />
              {t('library.allGames')}
            </button>

            {availableGames.length > 0 && activeDropdownGame && (
              <div className="relative min-w-0">
                <button
                  ref={dropdownBtnRef}
                  aria-expanded={dropdownOpen}
                  onClick={() => {
                    if (!dropdownOpen && dropdownBtnRef.current) {
                      const rect = dropdownBtnRef.current.getBoundingClientRect();
                      const left = Math.max(8, Math.min(rect.left, window.innerWidth - 252));
                      setDropdownPos({ top: rect.bottom + 6, left });
                    }
                    setDropdownOpen((o) => !o);
                  }}
                  className={`btn-press flex max-w-full items-center gap-2 px-3 py-1.5 rounded-md text-xs font-semibold border cursor-pointer ${
                    selectedGame !== 'all'
                      ? 'bg-[#A6B0F2]/18 border-[#A6B0F2]/60 text-white'
                      : 'bg-white/[0.04] hover:bg-white/[0.08] border-white/[0.08] text-[#CDCECF]'
                  }`}
                >
                  <GameIcon gameId={activeDropdownGame.id} size={15} className="shrink-0" />
                  <span className="min-w-0 truncate" data-tip-clipped="true" data-library-tip={activeDropdownGame.label}>{activeDropdownGame.label}</span>
                  {activeDropdownGame.count > 0 && (
                    <span className="shrink-0 font-mono-stats text-[10px] px-1.5 py-px rounded bg-black/40 text-[#82DBF7]">
                      {activeDropdownGame.count}
                    </span>
                  )}
                  <ChevronDown className={`w-3.5 h-3.5 shrink-0 text-[#9B9C9E] transition-transform duration-150 ${dropdownOpen ? 'rotate-180' : ''}`} />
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
          <div className="library-search relative min-w-0">
            <Search className="w-3.5 h-3.5 text-[#686B6E] absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none" />
            <input
              ref={searchInputRef}
              type="text"
              value={searchQuery}
              onChange={(e) => onSearchChange(e.target.value)}
              placeholder={t('title.searchPlaceholder')}
              aria-label={t('title.searchPlaceholder')}
              className="w-full h-8 pl-8 pr-16 rounded-md bg-white/[0.05] hover:bg-white/[0.08] focus:bg-white/[0.1] backdrop-blur-md border border-white/[0.1] focus:border-[#A6B0F2]/60 focus:outline-none text-xs text-white placeholder:text-[#9B9C9E] transition-colors"
            />
            {searchQuery ? (
              <button
                type="button"
                onClick={() => onSearchChange('')}
                className="absolute right-2 top-1/2 -translate-y-1/2 text-[#9B9C9E] hover:text-white cursor-pointer"
              >
                <X className="w-3.5 h-3.5" />
              </button>
            ) : (
              <kbd className="font-mono-stats text-[10px] text-[#9B9C9E] bg-[#0D0F10] border border-white/[0.08] rounded px-1.5 py-0.5 absolute right-2 top-1/2 -translate-y-1/2 pointer-events-none">
                Ctrl+K
              </kbd>
            )}
          </div>
          {/* Selection Mode */}
          <div className="library-select justify-self-end">
            {clips.length > 0 && (
              <button
                onClick={() => (selectionMode ? exitSelectionMode() : setSelectionMode(true))}
                className={`btn-press flex h-8 items-center gap-1.5 px-2.5 rounded-md whitespace-nowrap text-xs font-semibold border cursor-pointer ${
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
        <div className="flex items-center justify-between gap-2">
          <div className="library-type-tabs flex flex-wrap items-center gap-1">
            {typeTabs.map((tab) => {
              const active = selectedType === tab.id;
              if (tab.id === 'TRASH') {
                return (
                  <button
                    key={tab.id}
                    onClick={() => {
                      setConfirmingEmptyTrash(false);
                      onSelectType('TRASH');
                    }}
                    className={`btn-press flex items-center gap-1.5 px-2.5 py-1 rounded text-xs font-semibold cursor-pointer ${
                      active
                        ? 'bg-[#F03A38]/20 text-[#FCA5A5] border border-[#F03A38]/50'
                        : 'text-[#F87171] hover:text-[#FCA5A5] hover:bg-[#F03A38]/12 border border-transparent'
                    }`}
                  >
                    <Trash2 className="w-3.5 h-3.5" />
                    <span>{tab.label}</span>
                    {trashedClipsCount > 0 && (
                      <span className="font-mono-stats text-[10px] px-1.5 py-px rounded bg-[#F03A38]/20 text-[#FCA5A5]">
                        {trashedClipsCount}
                      </span>
                    )}
                  </button>
                );
              }
              return (
                <button
                  key={tab.id}
                  onClick={() => {
                    setConfirmingEmptyTrash(false);
                    onSelectType(tab.id);
                  }}
                  className={`btn-press flex items-center gap-1 px-2.5 py-1 rounded text-xs font-medium cursor-pointer ${
                    active
                      ? 'bg-white/[0.09] text-white font-semibold border border-white/[0.1]'
                      : 'text-[#9B9C9E] hover:text-white hover:bg-white/[0.04] border border-transparent'
                  }`}
                >
                  {tab.id === 'ALL' && <Film className="w-3 h-3 text-[#A6B0F2]" />}
                  {tab.id === 'RECORDINGS' && <Video className="w-3 h-3 text-[var(--dpm-cyan)]" />}
                  {tab.id === 'TrimmedExport' && <Scissors className="w-3 h-3 text-emerald-300" />}
                  {tab.id === 'FAVORITES' && <Star className="w-3 h-3 text-[#FFD47D]" />}
                  {tab.label}
                </button>
              );
            })}
          </div>

          <span className="text-[11px] font-mono-stats text-[#9B9C9E] shrink-0">
            {t('library.totalRecords', { n: libraryEntries.length })}
          </span>
        </div>

        {/* Trash Info & Empty Trash Banner */}
        {isTrashMode && (
          <div className="rounded-md px-3.5 py-2 bg-[#F03A38]/[0.08] border border-[#F03A38]/28 flex flex-wrap items-center justify-between gap-3 text-xs">
            <span className="text-[#FCA5A5]">{t('library.trashBanner', { n: trashRetentionDays })}</span>
            {trashedClipsCount > 0 && (
              !confirmingEmptyTrash ? (
                <button
                  onClick={() => setConfirmingEmptyTrash(true)}
                  className="btn-press flex items-center gap-1.5 px-2.5 py-1 rounded bg-[#F03A38]/20 hover:bg-[#F03A38]/35 border border-[#F03A38]/45 text-[#FCA5A5] hover:text-white font-semibold cursor-pointer"
                >
                  <Trash2 className="w-3.5 h-3.5" />
                  {t('library.emptyTrash')}
                </button>
              ) : (
                <div className="flex items-center gap-2">
                  <span className="text-[#FFD47D] font-semibold">{t('library.emptyTrashConfirm')}</span>
                  <button
                    onClick={() => setConfirmingEmptyTrash(false)}
                    className="btn-press px-2 py-0.5 rounded bg-white/[0.08] hover:bg-white/[0.14] text-[#E8E8E8] cursor-pointer"
                  >
                    {t('library.cancel')}
                  </button>
                  <button
                    onClick={() => void handleConfirmEmptyTrash()}
                    disabled={batchBusy}
                    className="btn-press px-2.5 py-0.5 rounded bg-[#F03A38] hover:bg-[#DC2626] text-white font-bold cursor-pointer"
                  >
                    {t('library.permanentDelete')}
                  </button>
                </div>
              )
            )}
          </div>
        )}

        {/* Selection Mode Batch Action Bar */}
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

              {isTrashMode ? (
                <button
                  onClick={() => void handleBatchRestore()}
                  disabled={activeSelectedIds.length === 0 || batchBusy}
                  className="btn-press flex items-center gap-1.5 px-3 py-1 rounded bg-[#4AC97E]/18 hover:bg-[#4AC97E]/28 border border-[#4AC97E]/45 disabled:opacity-35 text-[#4AC97E] text-xs font-bold cursor-pointer"
                >
                  <RotateCcw className="w-3.5 h-3.5" />
                  {t('library.restoreSelected')} ({activeSelectedIds.length})
                </button>
              ) : (
                <button
                  onClick={() => void handleBatchFavorite(!allSelectedAreFavorites)}
                  disabled={activeSelectedIds.length === 0 || batchBusy}
                  className="btn-press flex items-center gap-1.5 px-3 py-1 rounded bg-[#FFD47D]/18 hover:bg-[#FFD47D]/28 border border-[#FFD47D]/45 disabled:opacity-35 text-[#FFD47D] text-xs font-bold cursor-pointer"
                >
                  <Star className={`w-3.5 h-3.5 ${!allSelectedAreFavorites ? 'fill-current' : ''}`} />
                  {allSelectedAreFavorites ? t('library.unfavSelected') : t('library.favSelected')} ({activeSelectedIds.length})
                </button>
              )}

              <button
                onClick={handleBatchDelete}
                disabled={activeSelectedIds.length === 0 || batchBusy}
                className="btn-press flex items-center gap-1.5 px-3 py-1 rounded bg-[#F03A38] hover:bg-[#DC2626] disabled:opacity-35 text-white text-xs font-bold cursor-pointer"
              >
                {batchBusy ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : <Trash2 className="w-3.5 h-3.5" />}
                {isTrashMode ? t('library.permanentDeleteSelected') : t('library.deleteSelected')} ({activeSelectedIds.length})
              </button>
            </div>
          </div>
        )}
      </div>

      {/* Main Content */}
      <div className="library-pane flex-1 overflow-y-auto py-5">
        {clips.length === 0 ? (
          <div key={`${selectedType}-${selectedGame}-empty`} className="tab-fade h-full flex flex-col items-center justify-center text-center max-w-sm mx-auto space-y-2.5">
            <div className="w-12 h-12 rounded-lg dpm-glass flex items-center justify-center text-[#686B6E]">
              {isTrashMode ? <Trash2 className="w-5 h-5 text-[#F87171]" /> : <Film className="w-5 h-5" />}
            </div>
            <h2 className="text-sm font-semibold text-white">
              {isTrashMode ? t('library.trashEmptyTitle') : t('library.emptyTitle')}
            </h2>
            <p className="text-xs text-[#9B9C9E]">
              {isTrashMode ? t('library.trashEmptyDesc') : t('library.emptyDesc')}
            </p>
          </div>
        ) : (
          <div key={`${selectedType}-${selectedGame}`} className="library-frame tab-fade space-y-6">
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
                      {group.entries.length}
                    </span>
                    {group.wins > 0 && (
                      <span className="px-2 py-0.5 rounded bg-[#82DBF7]/15 text-[#82DBF7] font-semibold">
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

                <div className="space-y-1.5">
                  {group.entries.map(({ key, clip, members }) => (
                    <MatchRow
                      tftSummariesEnabled={tftSummariesEnabled}
                      tftTraitsByClip={tftTraitsByClip}
                      key={key}
                      clip={clip}
                      members={members}
                      mediaServerBaseUrl={mediaServerBaseUrl}
                      selectionMode={selectionMode}
                      isSelected={members.every(member => selectedIds.has(member.id))}
                      isTrashMode={isTrashMode}
                      trashRetentionDays={trashRetentionDays}
                      onToggleSelect={() => toggleSelect(members)}
                      onOpenClip={onOpenClip}
                      onToggleFavorite={() => onToggleFavorite(clip, members)}
                      onCopyFile={() => onCopyFile(clip, members)}
                      onDeleteClip={() => handleRequestDeleteClip(clip, members)}
                      onRestoreClip={onRestoreClip}
                      onPermanentDeleteClip={onPermanentDeleteClip}
                    />
                  ))}
                </div>
              </section>
            ))}
          </div>
        )}
      </div>

      <FavoriteDeleteConfirmModal
        open={Boolean(pendingFavDelete)}
        title={t('library.favDeleteTitle')}
        message={
          pendingFavDelete?.mode === 'single'
            ? t(trashRetentionDays === 0 ? 'library.favDeleteSinglePerm' : 'library.favDeleteSingle', {
                title: pendingFavDelete.clip.title,
              })
            : pendingFavDelete?.mode === 'batch'
            ? t(trashRetentionDays === 0 ? 'library.favDeleteBatchPerm' : 'library.favDeleteBatch', {
                favCount: pendingFavDelete.favCount,
                total: pendingFavDelete.ids.length,
              })
            : ''
        }
        confirmLabel={t('library.favDeleteConfirm')}
        cancelLabel={t('library.cancel')}
        busy={batchBusy}
        onCancel={() => setPendingFavDelete(null)}
        onConfirm={() => {
          const target = pendingFavDelete;
          setPendingFavDelete(null);
          if (!target) return;
          if (target.mode === 'single') {
            onDeleteClip(target.clip);
          } else {
            void executeBatchDelete(target.ids, target.permanent);
          }
        }}
      />
    </div>
  );
}
