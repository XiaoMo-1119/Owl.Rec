import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import {
  ChevronLeft,
  ChevronRight,
  Copy,
  Download,
  Film,
  Loader2,
  Maximize2,
  Minimize2,
  Pause,
  Play,
  Plus,
  Redo2,
  RotateCcw,
  RotateCw,
  Scissors,
  Search,
  Sparkles,
  Trash2,
  Undo2,
  Volume2,
  VolumeX,
  X,
  ZoomIn,
  ZoomOut,
} from 'lucide-react';
import { api, formatDuration } from '../api/bridge';
import { EditableNumberValue } from '../components/EditableNumberValue';
import { GameIcon } from '../components/GameIcon';
import { SelectDropdown } from '../components/SelectDropdown';
import { useVideoFullscreenControls } from '../components/useVideoFullscreenControls';
import { useDesktopPlaybackAudio } from '../components/useDesktopPlaybackAudio';
import { useI18n } from '../i18n';
import { formatClipDisplayTitle } from '../utils/clipDisplayTitle';
import type {
  ClipRecord,
  EditorProject,
  EditorSegment,
  GameProfile,
  RecorderStatusSnapshot,
} from '../types/models';

interface EditorPageProps {
  allClips: ClipRecord[];
  gameProfiles: GameProfile[];
  status: RecorderStatusSnapshot;
  mediaServerBaseUrl: string;
  exportProgress: number | null;
  onClipExported: (clip: ClipRecord) => void;
  onNotify: (msg: string) => void;
}

type ExportPresetId = 'standard1080' | 'standard1440' | 'standard2160' | 'discord25' | 'discord10';

interface MappedSegment {
  segment: EditorSegment;
  index: number;
  globalStart: number;
  globalEnd: number;
  duration: number;
}

function makeSegmentFromClip(
  clip: ClipRecord,
  trimStart = 0,
  trimEnd?: number,
  labelOverride?: string,
  displayTitle?: string
): EditorSegment {
  const sourceDur = Math.max(0.5, clip.durationSeconds || 10);
  const s = Math.max(0, Math.min(trimStart, sourceDur - 0.2));
  const e = Math.min(sourceDur, Math.max(s + 0.2, trimEnd ?? sourceDur));
  const resolvedTitle = displayTitle ?? clip.title;
  return {
    id: `${clip.id}_${Date.now().toString(36)}_${Math.random().toString(36).slice(2, 6)}`,
    clipId: clip.id,
    clipTitle: labelOverride ? `${resolvedTitle} · ${labelOverride}` : resolvedTitle,
    gameId: clip.gameId,
    gameName: clip.gameName,
    filePath: clip.filePath ?? '',
    thumbnailPath: clip.thumbnailPath ?? '',
    sourceDurationSeconds: sourceDur,
    trimStartSeconds: Number(s.toFixed(2)),
    trimEndSeconds: Number(e.toFixed(2)),
    volume: 1.0,
  };
}

export function EditorPage({
  allClips,
  gameProfiles,
  status,
  mediaServerBaseUrl,
  exportProgress,
  onClipExported,
  onNotify,
}: EditorPageProps) {
  const { t, language } = useI18n();
  const [projects, setProjects] = useState<EditorProject[]>([]);
  const [loadingProjects, setLoadingProjects] = useState(true);
  const [activeProject, setActiveProject] = useState<EditorProject | null>(null);

  const [undoStack, setUndoStack] = useState<EditorSegment[][]>([]);
  const [redoStack, setRedoStack] = useState<EditorSegment[][]>([]);

  const [selectedSegId, setSelectedSegId] = useState<string | null>(null);
  const [globalTime, setGlobalTime] = useState(0);
  const [playing, setPlaying] = useState(false);
  const [muted, setMuted] = useState(false);
  const [volume, setVolume] = useState(1);
  const [pxPerSec, setPxPerSec] = useState(18);

  const [exportPreset, setExportPreset] = useState<ExportPresetId>('standard1080');
  const [exporting, setExporting] = useState(false);

  const [importModalOpen, setImportModalOpen] = useState(false);
  const [importSearch, setImportSearch] = useState('');
  const [importGameFilter, setImportGameFilter] = useState('all');

  const videoRef = useRef<HTMLVideoElement>(null);
  // The dashboard has no player. Bind the fullscreen hook again when an
  // editor workspace mounts (including after closing and reopening it).
  const [playerElement, setPlayerElement] = useState<HTMLDivElement | null>(null);
  const playerContainerRef = useMemo(() => ({ current: playerElement }), [playerElement]);
  const playerControlsRef = useRef<HTMLDivElement>(null);
  const timelineRef = useRef<HTMLDivElement>(null);
  const pendingSeekRef = useRef<{ segId: string; localTime: number; shouldPlay: boolean } | null>(null);

  useEffect(() => {
    let mounted = true;
    void (async () => {
      try {
        const list = await api.listEditorProjects();
        if (mounted) setProjects(list ?? []);
      } finally {
        if (mounted) setLoadingProjects(false);
      }
    })();
    return () => {
      mounted = false;
    };
  }, []);

  const timelineMap = useMemo<MappedSegment[]>(() => {
    const segs = activeProject?.segments ?? [];
    let cursor = 0;
    return segs.map((segment, index) => {
      const duration = Math.max(0.2, segment.trimEndSeconds - segment.trimStartSeconds);
      const item: MappedSegment = {
        segment,
        index,
        globalStart: cursor,
        globalEnd: cursor + duration,
        duration,
      };
      cursor += duration;
      return item;
    });
  }, [activeProject]);

  const totalDuration = timelineMap.length > 0 ? timelineMap[timelineMap.length - 1].globalEnd : 0;

  const activeMapped = useMemo(() => {
    if (timelineMap.length === 0) return null;
    const found = timelineMap.find((m) => globalTime >= m.globalStart && globalTime < m.globalEnd - 0.01);
    return found ?? timelineMap[timelineMap.length - 1];
  }, [timelineMap, globalTime]);

  const selectedMapped = useMemo(
    () => timelineMap.find((m) => m.segment.id === selectedSegId) ?? null,
    [timelineMap, selectedSegId]
  );

  const persistProject = useCallback(
    async (nextProj: EditorProject) => {
      setActiveProject(nextProj);
      try {
        const saved = await api.saveEditorProject(nextProj);
        setProjects((prev) => {
          const idx = prev.findIndex((p) => p.id === saved.id);
          if (idx >= 0) {
            const copy = [...prev];
            copy[idx] = saved;
            return copy;
          }
          return [saved, ...prev];
        });
      } catch (err) {
        onNotify(err instanceof Error ? err.message : '專案儲存失敗');
      }
    },
    [onNotify]
  );

  const commitSegments = useCallback(
    (nextSegments: EditorSegment[], recordHistory = true) => {
      if (!activeProject) return;
      if (recordHistory) {
        setUndoStack((u) => [...u.slice(-24), activeProject.segments]);
        setRedoStack([]);
      }
      void persistProject({
        ...activeProject,
        segments: nextSegments,
        updatedAtUtc: new Date().toISOString(),
      });
    },
    [activeProject, persistProject]
  );

  const handleUndo = () => {
    if (!activeProject || undoStack.length === 0) return;
    const previous = undoStack[undoStack.length - 1];
    setUndoStack((u) => u.slice(0, -1));
    setRedoStack((r) => [...r, activeProject.segments]);
    commitSegments(previous, false);
  };

  const handleRedo = () => {
    if (!activeProject || redoStack.length === 0) return;
    const next = redoStack[redoStack.length - 1];
    setRedoStack((r) => r.slice(0, -1));
    setUndoStack((u) => [...u, activeProject.segments]);
    commitSegments(next, false);
  };

  const handleCreateProject = async () => {
    const nextNum = projects.length + 1;
    const proj: EditorProject = {
      id: `proj_${Date.now().toString(36)}`,
      name: `${t('editor.projectPrefix')} ${String(nextNum).padStart(2, '0')}`,
      createdAtUtc: new Date().toISOString(),
      updatedAtUtc: new Date().toISOString(),
      segments: [],
    };
    const saved = await api.saveEditorProject(proj);
    setProjects((prev) => [saved, ...prev]);
    setActiveProject(saved);
    setUndoStack([]);
    setRedoStack([]);
    setSelectedSegId(null);
    setGlobalTime(0);
    setPlaying(false);
  };

  const handleOpenProject = (proj: EditorProject) => {
    setActiveProject(proj);
    setUndoStack([]);
    setRedoStack([]);
    setSelectedSegId(proj.segments[0]?.id ?? null);
    setGlobalTime(0);
    setPlaying(false);
  };

  const handleDeleteProject = async (projId: string, e: React.MouseEvent) => {
    e.stopPropagation();
    await api.deleteEditorProject(projId);
    setProjects((prev) => prev.filter((p) => p.id !== projId));
    if (activeProject?.id === projId) {
      setActiveProject(null);
    }
  };

  const seekGlobal = useCallback(
    (targetGlobal: number, keepPlaying?: boolean) => {
      if (timelineMap.length === 0) return;
      const clamped = Math.max(0, Math.min(totalDuration, targetGlobal));
      const targetSeg =
        timelineMap.find((m) => clamped >= m.globalStart && clamped < m.globalEnd - 0.01) ??
        timelineMap[timelineMap.length - 1];

      const localTarget =
        targetSeg.segment.trimStartSeconds + Math.max(0, clamped - targetSeg.globalStart);

      const shouldPlay = keepPlaying ?? playing;
      setGlobalTime(clamped);

      const video = videoRef.current;
      if (!video) return;

      // Apply seek immediately when the loaded <video> source already matches the target clipId (e.g. split/duplicated segments)
      if (activeMapped?.segment.clipId === targetSeg.segment.clipId && video.readyState >= 1) {
        pendingSeekRef.current = null;
        video.currentTime = localTarget;
        if (shouldPlay && video.paused) void video.play();
      } else {
        pendingSeekRef.current = {
          segId: targetSeg.segment.id,
          localTime: localTarget,
          shouldPlay,
        };
      }
    },
    [timelineMap, totalDuration, playing, activeMapped]
  );

  // Sync <video> source when activeMapped segment changes
  const activeVideoSrc = activeMapped
    ? `${mediaServerBaseUrl}/media/${activeMapped.segment.clipId}`
    : '';
  useDesktopPlaybackAudio(videoRef, activeVideoSrc, { volume, muted });
  const { fullscreen: isFullscreen, controlsHidden } = useVideoFullscreenControls(
    playerContainerRef, playerControlsRef, videoRef, !playing || !activeVideoSrc, activeVideoSrc,
  );

  useEffect(() => {
    const video = videoRef.current;
    if (!video || !activeMapped) return;
    const localTarget =
      activeMapped.segment.trimStartSeconds + Math.max(0, globalTime - activeMapped.globalStart);

    // If the URL didn't change (consecutive segment from the same clipId), seek right away
    if (video.currentSrc === activeVideoSrc && video.readyState >= 1) {
      pendingSeekRef.current = null;
      if (Math.abs(video.currentTime - localTarget) > 0.08) {
        video.currentTime = localTarget;
      }
      if (playing && video.paused) void video.play();
      return;
    }

    const pending = pendingSeekRef.current;
    if (pending && pending.segId === activeMapped.segment.id) return;
    pendingSeekRef.current = {
      segId: activeMapped.segment.id,
      localTime: localTarget,
      shouldPlay: playing,
    };
  }, [activeMapped?.segment.id]);

  const handleVideoLoadedMetadata = () => {
    const video = videoRef.current;
    if (!video || !activeMapped) return;
    const pending = pendingSeekRef.current;
    if (pending && pending.segId === activeMapped.segment.id) {
      video.currentTime = pending.localTime;
      const playAfter = pending.shouldPlay;
      pendingSeekRef.current = null;
      if (playAfter) void video.play();
    } else {
      video.currentTime = activeMapped.segment.trimStartSeconds;
      if (playing) void video.play();
    }
  };

  const handleVideoTimeUpdate = () => {
    const video = videoRef.current;
    if (!video || !activeMapped || pendingSeekRef.current) return;
    const cur = video.currentTime;
    const seg = activeMapped.segment;

    if (cur >= seg.trimEndSeconds - 0.04) {
      const nextSeg = timelineMap[activeMapped.index + 1];
      if (nextSeg) {
        seekGlobal(nextSeg.globalStart, playing);
      } else {
        video.pause();
        setPlaying(false);
        seekGlobal(0, false);
      }
      return;
    }

    const offsetInSeg = Math.max(0, cur - seg.trimStartSeconds);
    setGlobalTime(activeMapped.globalStart + offsetInSeg);
  };

  const togglePlay = () => {
    const video = videoRef.current;
    if (!video || timelineMap.length === 0) return;
    if (video.paused) {
      if (globalTime >= totalDuration - 0.1) {
        seekGlobal(0, true);
      } else {
        setPlaying(true);
        void video.play();
      }
    } else {
      setPlaying(false);
      video.pause();
    }
  };

  const toggleFullscreen = async () => {
    if (!playerElement) return;
    try {
      if (document.fullscreenElement === playerElement) await document.exitFullscreen();
      else if (!document.fullscreenElement) await playerElement.requestFullscreen();
    } catch { /* A denied request leaves the editor and its transport intact. */ }
  };

  const handleImportSegment = (clip: ClipRecord, startSec = 0, endSec?: number, label?: string) => {
    if (!activeProject) return;
    const displayTitle = formatClipDisplayTitle(clip, language, t('library.victory'), t('library.defeat'));
    const seg = makeSegmentFromClip(clip, startSec, endSec, label, displayTitle);
    commitSegments([...activeProject.segments, seg]);
    setSelectedSegId(seg.id);
  };

  const handleSplitSelected = () => {
    if (!activeProject || !activeMapped) return;
    const seg = activeMapped.segment;
    const localSplit = seg.trimStartSeconds + (globalTime - activeMapped.globalStart);
    if (localSplit <= seg.trimStartSeconds + 0.25 || localSplit >= seg.trimEndSeconds - 0.25) {
      return;
    }

    const left: EditorSegment = {
      ...seg,
      id: `${seg.clipId}_${Date.now().toString(36)}_a`,
      trimEndSeconds: Number(localSplit.toFixed(2)),
    };
    const right: EditorSegment = {
      ...seg,
      id: `${seg.clipId}_${Date.now().toString(36)}_b`,
      trimStartSeconds: Number(localSplit.toFixed(2)),
    };

    const next = [...activeProject.segments];
    next.splice(activeMapped.index, 1, left, right);
    commitSegments(next);
    setSelectedSegId(right.id);
  };

  const handleDuplicateSelected = () => {
    if (!activeProject || !selectedMapped) return;
    const copy: EditorSegment = {
      ...selectedMapped.segment,
      id: `${selectedMapped.segment.clipId}_${Date.now().toString(36)}_dup`,
    };
    const next = [...activeProject.segments];
    next.splice(selectedMapped.index + 1, 0, copy);
    commitSegments(next);
    setSelectedSegId(copy.id);
  };

  const handleMoveSelected = (delta: -1 | 1) => {
    if (!activeProject || !selectedMapped) return;
    const idx = selectedMapped.index;
    const targetIdx = idx + delta;
    if (targetIdx < 0 || targetIdx >= activeProject.segments.length) return;
    const next = [...activeProject.segments];
    const [removed] = next.splice(idx, 1);
    next.splice(targetIdx, 0, removed);
    commitSegments(next);
  };

  const handleDeleteSelected = () => {
    if (!activeProject || !selectedMapped) return;
    const next = activeProject.segments.filter((s) => s.id !== selectedMapped.segment.id);
    commitSegments(next);
    setSelectedSegId(next[Math.min(selectedMapped.index, next.length - 1)]?.id ?? null);
    setGlobalTime((gt) => Math.min(gt, Math.max(0, totalDuration - selectedMapped.duration)));
  };

  const handleStartTrimDrag = (
    seg: EditorSegment,
    edge: 'start' | 'end',
    e: React.MouseEvent
  ) => {
    e.stopPropagation();
    setSelectedSegId(seg.id);
    const startX = e.clientX;
    const initStart = seg.trimStartSeconds;
    const initEnd = seg.trimEndSeconds;
    let latestSegments = activeProject?.segments ?? [];

    const onMove = (ev: MouseEvent) => {
      if (!activeProject) return;
      const deltaSec = (ev.clientX - startX) / pxPerSec;
      let nextStart = initStart;
      let nextEnd = initEnd;
      if (edge === 'start') {
        nextStart = Math.max(0, Math.min(initEnd - 0.3, initStart + deltaSec));
      } else {
        nextEnd = Math.min(seg.sourceDurationSeconds, Math.max(initStart + 0.3, initEnd + deltaSec));
      }

      latestSegments = activeProject.segments.map((s) =>
        s.id === seg.id
          ? {
              ...s,
              trimStartSeconds: Number(nextStart.toFixed(2)),
              trimEndSeconds: Number(nextEnd.toFixed(2)),
            }
          : s
      );
      setActiveProject((prev) => (prev ? { ...prev, segments: latestSegments } : prev));
    };

    const onUp = () => {
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
      if (activeProject) {
        commitSegments(latestSegments, true);
      }
    };

    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  const handleExportMontage = async () => {
    if (!activeProject || activeProject.segments.length === 0 || exporting) return;
    if (!status.ffmpegReady) {
      onNotify(t('library.ffmpegMissingTitle'));
      return;
    }

    setExporting(true);
    try {
      const targetMb =
        exportPreset === 'discord10' ? 10 : exportPreset === 'discord25' ? 25 : undefined;
      const created = await api.exportMontage({
        projectId: activeProject.id,
        outputTitle: activeProject.name,
        segments: activeProject.segments,
        resolution: exportPreset === 'standard2160' ? '2160p' : exportPreset === 'standard1440' ? '1440p' : '1080p',
        fps: 60,
        targetSizeMb: targetMb,
      });
      onClipExported(created);
      onNotify(t('editor.exportDone'));
    } catch (err) {
      onNotify(err instanceof Error ? err.message : 'Export failed');
    } finally {
      setExporting(false);
    }
  };

  // Unique media items in project bin
  const projectMediaSummary = useMemo(() => {
    const map = new Map<string, EditorSegment>();
    for (const seg of activeProject?.segments ?? []) {
      if (!map.has(seg.clipId)) map.set(seg.clipId, seg);
    }
    return Array.from(map.values());
  }, [activeProject]);

  // Filtered library clips inside Import Modal
  const importGameOptions = useMemo(() => {
    const seen = new Map<string, string>();
    for (const c of allClips) {
      if (!seen.has(c.gameId)) seen.set(c.gameId, c.gameName);
    }
    for (const g of gameProfiles) {
      if (g.gameId !== 'generic' && !seen.has(g.gameId)) seen.set(g.gameId, g.displayName);
    }
    return [
      { value: 'all', label: t('library.allGames') },
      ...Array.from(seen.entries()).map(([value, label]) => ({ value, label })),
    ];
  }, [allClips, gameProfiles, t]);

  const filteredImportClips = useMemo(() => {
    const q = importSearch.trim().toLowerCase();
    return allClips.filter((c) => {
      if (importGameFilter !== 'all' && c.gameId !== importGameFilter) return false;
      if (!q) return true;
      return (
        c.title.toLowerCase().includes(q) ||
        c.gameName.toLowerCase().includes(q) ||
        (c.metadata?.championName?.toLowerCase().includes(q) ?? false)
      );
    });
  }, [allClips, importSearch, importGameFilter]);

  const locale = language === 'en' ? 'en-US' : language === 'zh-CN' ? 'zh-CN' : 'zh-TW';

  // ==================== VIEW 1: PROJECTS DASHBOARD ====================
  if (!activeProject) {
    return (
      <div className="h-full overflow-y-auto p-6 space-y-6 max-w-6xl mx-auto">
        <div className="flex flex-wrap items-center justify-between gap-3 border-b border-white/[0.08] pb-4">
          <div>
            <h1 className="text-base font-bold text-white flex items-center gap-2">
              <Scissors className="w-4 h-4 text-[#A6B0F2]" />
              {t('editor.title')}
            </h1>
            <p className="text-xs text-[#9B9C9E] mt-0.5">{t('editor.subtitle')}</p>
          </div>

          <button
            type="button"
            onClick={() => void handleCreateProject()}
            className="btn-press inline-flex items-center gap-1.5 px-3.5 py-2 rounded-md bg-gradient-to-r from-[#6366F1] to-[#8B5CF6] hover:brightness-110 text-xs font-bold text-white shadow-[0_6px_18px_rgba(99,102,241,0.4)] cursor-pointer"
          >
            <Plus className="w-3.5 h-3.5" />
            {t('editor.newProject')}
          </button>
        </div>

        {loadingProjects ? (
          <div className="py-16 flex items-center justify-center text-xs text-[#9B9C9E] gap-2">
            <Loader2 className="w-4 h-4 animate-spin text-[#A6B0F2]" />
          </div>
        ) : projects.length === 0 ? (
          <div className="dpm-glass rounded-xl p-12 flex flex-col items-center justify-center text-center space-y-3">
            <div className="w-12 h-12 rounded-xl bg-[#A6B0F2]/14 border border-[#A6B0F2]/35 flex items-center justify-center text-[#A6B0F2]">
              <Scissors className="w-5 h-5" />
            </div>
            <h2 className="text-sm font-bold text-white">{t('editor.emptyProjects')}</h2>
            <p className="text-xs text-[#9B9C9E] max-w-md">{t('editor.emptyProjectsDesc')}</p>
            <button
              type="button"
              onClick={() => void handleCreateProject()}
              className="btn-press inline-flex items-center gap-1.5 px-4 py-2 rounded-md bg-[#A6B0F2]/20 hover:bg-[#A6B0F2]/30 border border-[#A6B0F2]/50 text-xs font-bold text-white cursor-pointer"
            >
              <Plus className="w-3.5 h-3.5" />
              {t('editor.newProject')}
            </button>
          </div>
        ) : (
          <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4 gap-4">
            {projects.map((proj) => {
              const firstThumbClipId = proj.segments[0]?.clipId;
              const thumbUrl = firstThumbClipId ? `${mediaServerBaseUrl}/thumb/${firstThumbClipId}` : '';
              const totalSec = proj.segments.reduce(
                (s, seg) => s + Math.max(0.2, seg.trimEndSeconds - seg.trimStartSeconds),
                0
              );
              const dateText = new Date(proj.updatedAtUtc || proj.createdAtUtc).toLocaleDateString(
                locale,
                { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit', hour12: false }
              );

              return (
                <div
                  key={proj.id}
                  onClick={() => handleOpenProject(proj)}
                  className="clip-card dpm-glass neon-edge-bottom neon-edge-bottom--indigo group rounded-lg overflow-hidden cursor-pointer flex flex-col"
                >
                  <div className="relative aspect-video bg-[#080B12] flex items-center justify-center overflow-hidden">
                    {thumbUrl ? (
                      <img
                        src={thumbUrl}
                        alt={proj.name}
                        className="w-full h-full object-cover"
                        loading="lazy"
                      />
                    ) : (
                      <div className="flex flex-col items-center justify-center gap-1.5 text-[#3F4554]">
                        <Film className="w-9 h-9" />
                      </div>
                    )}
                    <div className="absolute inset-0 bg-gradient-to-t from-[#060708]/85 via-transparent to-transparent" />
                    <span className="absolute bottom-2 left-2 px-1.5 py-0.5 rounded bg-[#060708]/85 border border-white/10 font-mono-stats text-[10px] text-[#82DBF7]">
                      {t('editor.segmentsCount', { n: proj.segments.length })}
                    </span>
                    <span className="absolute bottom-2 right-2 px-1.5 py-0.5 rounded bg-[#060708]/85 font-mono-stats text-[10px] text-white">
                      {formatDuration(totalSec)}
                    </span>
                    <button
                      type="button"
                      onClick={(e) => void handleDeleteProject(proj.id, e)}
                      data-owl-tip={t('editor.deleteProject')} aria-label={t('editor.deleteProject')}
                      className="btn-press absolute top-2 right-2 p-1.5 rounded bg-[#060708]/75 hover:bg-[#F03A38] text-[#9B9C9E] hover:text-white opacity-0 group-hover:opacity-100 transition-opacity cursor-pointer"
                    >
                      <Trash2 className="w-3.5 h-3.5" />
                    </button>
                  </div>

                  <div className="p-3 space-y-1">
                    <p className="text-[13px] font-bold text-white truncate">{proj.name}</p>
                    <p className="text-[11px] font-mono-stats text-[#686B6E]">{dateText}</p>
                  </div>
                </div>
              );
            })}
          </div>
        )}
      </div>
    );
  }

  // ==================== VIEW 2: WORKSPACE EDITOR ====================
  return (
    <div className="h-full flex flex-col overflow-hidden">
      {/* Workspace Top Bar */}
      <div className="shrink-0 px-5 py-2.5 border-b border-white/[0.08] bg-[#0B0E17]/65 backdrop-blur-xl flex flex-wrap items-center justify-between gap-3">
        <div className="flex items-center gap-2 min-w-0">
          <button
            type="button"
            onClick={() => {
              setPlaying(false);
              setActiveProject(null);
            }}
            className="btn-press inline-flex items-center gap-1 px-2.5 py-1 rounded bg-white/[0.05] hover:bg-white/[0.1] border border-white/[0.08] text-xs font-semibold text-[#CDCECF] hover:text-white cursor-pointer"
          >
            <ChevronLeft className="w-3.5 h-3.5" />
            {t('editor.backToProjects')}
          </button>
          <span className="text-[#686B6E]">/</span>
          <input
            type="text"
            value={activeProject.name}
            onChange={(e) => {
              const name = e.target.value;
              setActiveProject((prev) => (prev ? { ...prev, name } : prev));
            }}
            onBlur={() => {
              if (activeProject) void persistProject(activeProject);
            }}
            className="bg-transparent border-b border-transparent hover:border-white/20 focus:border-[#A6B0F2] focus:outline-none text-sm font-bold text-white px-1 py-0.5 min-w-[140px] max-w-[240px]"
          />
        </div>

        <div className="flex items-center gap-2">
          <button
            type="button"
            disabled={undoStack.length === 0}
            onClick={handleUndo}
            data-owl-tip={t('editor.undo')} aria-label={t('editor.undo')}
            className="btn-press p-1.5 rounded bg-white/[0.04] hover:bg-white/[0.1] border border-white/[0.08] text-[#CDCECF] disabled:opacity-35 cursor-pointer"
          >
            <Undo2 className="w-3.5 h-3.5" />
          </button>
          <button
            type="button"
            disabled={redoStack.length === 0}
            onClick={handleRedo}
            data-owl-tip={t('editor.redo')} aria-label={t('editor.redo')}
            className="btn-press p-1.5 rounded bg-white/[0.04] hover:bg-white/[0.1] border border-white/[0.08] text-[#CDCECF] disabled:opacity-35 cursor-pointer"
          >
            <Redo2 className="w-3.5 h-3.5" />
          </button>

          <SelectDropdown
            className="w-44"
            value={exportPreset}
            searchable={false}
            options={[
              { value: 'standard1080' as ExportPresetId, label: t('editor.presetStandard') },
              { value: 'standard1440' as ExportPresetId, label: t('editor.preset1440') },
              { value: 'standard2160' as ExportPresetId, label: t('editor.preset2160') },
              { value: 'discord25' as ExportPresetId, label: t('editor.presetDiscord25') },
              { value: 'discord10' as ExportPresetId, label: t('editor.presetDiscord10') },
            ]}
            onChange={setExportPreset}
          />

          <button
            type="button"
            disabled={activeProject.segments.length === 0 || exporting}
            onClick={() => void handleExportMontage()}
            className="btn-press inline-flex items-center gap-1.5 px-3.5 py-1.5 rounded-md bg-gradient-to-r from-[#6366F1] to-[#8B5CF6] hover:brightness-110 disabled:opacity-40 text-xs font-bold text-white shadow-[0_6px_18px_rgba(99,102,241,0.45)] cursor-pointer"
          >
            {exporting ? (
              <>
                <Loader2 className="w-3.5 h-3.5 animate-spin" />
                {t('editor.exporting', { pct: Math.round(exportProgress ?? 0) })}
              </>
            ) : (
              <>
                <Download className="w-3.5 h-3.5" />
                {t('editor.exportVideo')}
              </>
            )}
          </button>
        </div>
      </div>

      {/* Main Split Area: Left Media Bin + Center Preview Player */}
      <div className="flex-1 min-h-0 flex overflow-hidden">
        {/* Left Project Media Bin */}
        <aside className="w-60 shrink-0 border-r border-white/[0.08] bg-[#090C14]/70 flex flex-col p-3 gap-2.5 overflow-hidden">
          <div className="flex items-center justify-between text-xs">
            <span className="font-bold text-[#CDCECF]">{t('editor.projectMedia')}</span>
            <span className="font-mono-stats text-[11px] text-[#82DBF7]">
              {projectMediaSummary.length}
            </span>
          </div>

          <button
            type="button"
            onClick={() => setImportModalOpen(true)}
            className="btn-press shrink-0 w-full py-2 px-3 rounded-md bg-[#A6B0F2]/16 hover:bg-[#A6B0F2]/26 border border-[#A6B0F2]/45 text-xs font-bold text-white flex items-center justify-center gap-1.5 cursor-pointer"
          >
            <Plus className="w-3.5 h-3.5" />
            {t('editor.importClips')}
          </button>

          <div className="flex-1 min-h-0 overflow-y-auto space-y-2 pr-0.5">
            {projectMediaSummary.map((item) => {
              const sourceClip = allClips.find((c) => c.id === item.clipId);
              const thumbUrl = `${mediaServerBaseUrl}/thumb/${item.clipId}`;
              return (
                <div
                  key={item.clipId}
                  className="dpm-glass rounded-md overflow-hidden border border-white/[0.08] group"
                >
                  <div className="relative aspect-video bg-[#060708]">
                    <img src={thumbUrl} alt={item.clipTitle} className="w-full h-full object-cover" />
                    <span className="absolute bottom-1 right-1 px-1 py-px rounded bg-black/80 font-mono-stats text-[10px] text-white">
                      {formatDuration(item.sourceDurationSeconds)}
                    </span>
                    {sourceClip && (
                      <button
                        type="button"
                        onClick={() => handleImportSegment(sourceClip)}
                        data-owl-tip={t('editor.addFullClip')} aria-label={t('editor.addFullClip')}
                        className="btn-press absolute top-1 right-1 p-1 rounded bg-[#6366F1]/90 hover:bg-[#6366F1] text-white opacity-0 group-hover:opacity-100 transition-opacity cursor-pointer"
                      >
                        <Plus className="w-3 h-3" />
                      </button>
                    )}
                  </div>
                  <div className="px-2 py-1.5 flex items-center gap-1.5 text-[11px]">
                    <GameIcon gameId={item.gameId} size={13} />
                    <span className="truncate text-[#E8E8E8]">{item.clipTitle}</span>
                  </div>
                </div>
              );
            })}
          </div>
        </aside>

        {/* Center Video Preview Stage */}
        <div ref={setPlayerElement} data-testid="editor-video-player"
          className={`relative flex-1 min-w-0 flex flex-col overflow-hidden ${isFullscreen ? 'bg-[#04050A]' : 'p-4 gap-3 bg-[#06080F]/45'}`}>
          <div
            className={`flex-1 min-h-0 relative bg-[#04050A] flex items-center justify-center overflow-hidden ${isFullscreen
              ? '' : 'rounded-lg border border-white/[0.09] shadow-2xl'}`}
          >
            {activeMapped ? (
              <>
                <video
                  ref={videoRef}
                  crossOrigin="anonymous"
                  src={activeVideoSrc}
                  onClick={togglePlay}
                  onLoadedMetadata={handleVideoLoadedMetadata}
                  onTimeUpdate={handleVideoTimeUpdate}
                  onPlay={() => setPlaying(true)}
                  onPause={() => setPlaying(false)}
                  className="w-full h-full object-contain cursor-pointer"
                />
                {!playing && (
                  <button
                    type="button"
                    onClick={togglePlay}
                    data-owl-tip={t('player.play')} aria-label={t('player.play')}
                    className="absolute w-14 h-14 rounded-full bg-gradient-to-br from-[#6366F1] via-[#7C6BF6] to-[#8B5CF6] border border-white/40 flex items-center justify-center text-white shadow-[0_10px_30px_rgba(99,102,241,0.55)] hover:brightness-110 transition-[filter] cursor-pointer"
                  >
                    <Play className="w-6 h-6 fill-white stroke-white ml-0.5" strokeWidth={1.5} />
                  </button>
                )}
              </>
            ) : (
              <div className="text-center space-y-2 p-6">
                <Film className="w-9 h-9 text-[#3F4554] mx-auto" />
                <p className="text-xs text-[#9B9C9E]">{t('editor.emptyTimeline')}</p>
              </div>
            )}
          </div>

          {/* Transport Bar + Selected Segment Precision Trim */}
          <div ref={playerControlsRef} data-testid="editor-video-controls"
            className={`shrink-0 rounded-md px-3.5 py-2 flex flex-wrap items-center justify-between gap-3 text-xs ${isFullscreen
              ? `absolute inset-x-3 bottom-3 z-10 mx-auto max-w-3xl video-control-surface transition-opacity duration-200 motion-reduce:transition-none ${controlsHidden
                ? 'opacity-0 pointer-events-none focus-within:opacity-100 focus-within:pointer-events-auto' : 'opacity-100'}`
              : 'dpm-glass'}`}>
            <div className="flex items-center gap-2">
              <button
                type="button"
                onClick={togglePlay}
                data-owl-tip={t(playing ? 'player.pause' : 'player.play')} aria-label={t(playing ? 'player.pause' : 'player.play')}
                disabled={timelineMap.length === 0}
                className="btn-press w-8 h-8 rounded-full bg-gradient-to-br from-[#6366F1] to-[#8B5CF6] text-white flex items-center justify-center disabled:opacity-35 cursor-pointer"
              >
                {playing ? (
                  <Pause className="w-3.5 h-3.5 fill-current" />
                ) : (
                  <Play className="w-3.5 h-3.5 fill-current ml-0.5" />
                )}
              </button>
              <button
                type="button"
                onClick={() => seekGlobal(globalTime - 5)}
                data-owl-tip={t('player.back5s')} aria-label={t('player.back5s')}
                className="btn-press p-1.5 rounded hover:bg-white/[0.08] text-[#CDCECF] cursor-pointer"
              >
                <RotateCcw className="w-3.5 h-3.5" />
              </button>
              <button
                type="button"
                onClick={() => seekGlobal(globalTime + 5)}
                data-owl-tip={t('player.fwd5s')} aria-label={t('player.fwd5s')}
                className="btn-press p-1.5 rounded hover:bg-white/[0.08] text-[#CDCECF] cursor-pointer"
              >
                <RotateCw className="w-3.5 h-3.5" />
              </button>
              <span className="font-mono-stats text-[11px] text-white ml-1">
                {formatDuration(globalTime)} <span className="text-[#686B6E]">/</span>{' '}
                <span className="text-[#9B9C9E]">{formatDuration(totalDuration)}</span>
              </span>
            </div>

            {selectedMapped && (
              <div className="flex items-center gap-2 text-[11px]">
                <span className="text-[#9B9C9E]">{t('editor.selectedTrim')}:</span>
                <label className="flex items-center gap-1 font-mono-stats text-[#82DBF7]">
                  {t('editor.startSec')}
                  <input
                    type="number"
                    step={0.5}
                    min={0}
                    max={Math.max(0, selectedMapped.segment.trimEndSeconds - 0.3)}
                    value={selectedMapped.segment.trimStartSeconds}
                    onChange={(e) => {
                      const val = Math.max(
                        0,
                        Math.min(selectedMapped.segment.trimEndSeconds - 0.3, Number(e.target.value))
                      );
                      commitSegments(
                        activeProject.segments.map((s) =>
                          s.id === selectedMapped.segment.id ? { ...s, trimStartSeconds: val } : s
                        )
                      );
                    }}
                    className="w-14 px-1.5 py-0.5 rounded bg-[#0A0D16] border border-white/[0.12] text-white"
                  />
                </label>
                <label className="flex items-center gap-1 font-mono-stats text-[#FFD47D]">
                  {t('editor.endSec')}
                  <input
                    type="number"
                    step={0.5}
                    min={selectedMapped.segment.trimStartSeconds + 0.3}
                    max={selectedMapped.segment.sourceDurationSeconds}
                    value={selectedMapped.segment.trimEndSeconds}
                    onChange={(e) => {
                      const val = Math.min(
                        selectedMapped.segment.sourceDurationSeconds,
                        Math.max(selectedMapped.segment.trimStartSeconds + 0.3, Number(e.target.value))
                      );
                      commitSegments(
                        activeProject.segments.map((s) =>
                          s.id === selectedMapped.segment.id ? { ...s, trimEndSeconds: val } : s
                        )
                      );
                    }}
                    className="w-14 px-1.5 py-0.5 rounded bg-[#0A0D16] border border-white/[0.12] text-white"
                  />
                </label>
              </div>
            )}

            <div className="flex items-center gap-2">
              <button
                type="button"
                onClick={() => setMuted((m) => !m)}
                data-owl-tip={t(muted ? 'player.unmute' : 'player.mute')} aria-label={t(muted ? 'player.unmute' : 'player.mute')}
                className="btn-press p-1.5 rounded hover:bg-white/[0.08] text-[#CDCECF] cursor-pointer"
              >
                {muted ? <VolumeX className="w-3.5 h-3.5 text-[#F03A38]" /> : <Volume2 className="w-3.5 h-3.5 text-[#82DBF7]" />}
              </button>
              <input
                type="range"
                min={0}
                max={1}
                step={0.05}
                value={muted ? 0 : volume}
                onChange={(e) => {
                  const v = Number(e.target.value);
                  setVolume(v);
                  setMuted(v === 0);
                }}
                className="w-16 accent-[#A6B0F2] cursor-pointer"
              />
              <EditableNumberValue
                value={Math.round((muted ? 0 : volume) * 100)}
                min={0}
                max={100}
                suffix="%"
                className="text-[11px] text-[#82DBF7] w-10 text-right"
                inputClassName="w-10"
                onCommit={(pct) => {
                  const v = pct / 100;
                  setVolume(v);
                  setMuted(v === 0);
                }}
              />
              <button
                type="button"
                onClick={() => void toggleFullscreen()}
                data-owl-tip={t(isFullscreen ? 'player.exitFullscreen' : 'player.fullscreen')} aria-label={t(isFullscreen ? 'player.exitFullscreen' : 'player.fullscreen')}
                className="btn-press p-1.5 rounded hover:bg-white/[0.08] text-[#CDCECF] cursor-pointer"
              >
                {isFullscreen ? <Minimize2 className="w-3.5 h-3.5 text-[#FFD47D]" /> : <Maximize2 className="w-3.5 h-3.5" />}
              </button>
            </div>
          </div>
        </div>
      </div>

      {/* Bottom Timeline Track */}
      <div className="shrink-0 h-44 border-t border-white/[0.09] bg-[#080B12]/90 flex flex-col">
        {/* Timeline Action Toolbar */}
        <div className="shrink-0 px-4 py-1.5 border-b border-white/[0.07] flex items-center justify-between gap-3 text-xs">
          <div className="flex items-center gap-1.5">
            <button
              type="button"
              onClick={handleSplitSelected}
              disabled={!activeMapped}
              className="btn-press inline-flex items-center gap-1 px-2 py-1 rounded bg-white/[0.05] hover:bg-white/[0.1] text-[#E8E8E8] disabled:opacity-35 cursor-pointer"
            >
              <Scissors className="w-3.5 h-3.5 text-[#A6B0F2]" />
              {t('editor.splitAtPlayhead')}
            </button>
            <button
              type="button"
              onClick={handleDuplicateSelected}
              disabled={!selectedMapped}
              className="btn-press inline-flex items-center gap-1 px-2 py-1 rounded bg-white/[0.05] hover:bg-white/[0.1] text-[#E8E8E8] disabled:opacity-35 cursor-pointer"
            >
              <Copy className="w-3.5 h-3.5" />
              {t('editor.duplicateSeg')}
            </button>
            <button
              type="button"
              onClick={() => handleMoveSelected(-1)}
              disabled={!selectedMapped || selectedMapped.index === 0}
              className="btn-press inline-flex items-center gap-1 px-2 py-1 rounded bg-white/[0.05] hover:bg-white/[0.1] text-[#E8E8E8] disabled:opacity-35 cursor-pointer"
              data-owl-tip={t('editor.moveLeft')} aria-label={t('editor.moveLeft')}
            >
              <ChevronLeft className="w-3.5 h-3.5" />
            </button>
            <button
              type="button"
              onClick={() => handleMoveSelected(1)}
              disabled={!selectedMapped || selectedMapped.index >= activeProject.segments.length - 1}
              className="btn-press inline-flex items-center gap-1 px-2 py-1 rounded bg-white/[0.05] hover:bg-white/[0.1] text-[#E8E8E8] disabled:opacity-35 cursor-pointer"
              data-owl-tip={t('editor.moveRight')} aria-label={t('editor.moveRight')}
            >
              <ChevronRight className="w-3.5 h-3.5" />
            </button>
            <button
              type="button"
              onClick={handleDeleteSelected}
              disabled={!selectedMapped}
              className="btn-press inline-flex items-center gap-1 px-2 py-1 rounded bg-white/[0.05] hover:bg-[#F03A38]/20 text-[#FCA5A5] disabled:opacity-35 cursor-pointer"
            >
              <Trash2 className="w-3.5 h-3.5" />
              {t('editor.deleteSeg')}
            </button>
          </div>

          <div className="flex items-center gap-1.5">
            <button
              type="button"
              onClick={() => setPxPerSec((p) => Math.max(8, p - 4))}
              className="btn-press p-1 rounded hover:bg-white/[0.08] text-[#9B9C9E] hover:text-white cursor-pointer"
            >
              <ZoomOut className="w-3.5 h-3.5" />
            </button>
            <input
              type="range"
              min={8}
              max={48}
              value={pxPerSec}
              onChange={(e) => setPxPerSec(Number(e.target.value))}
              className="w-20 accent-[#A6B0F2] cursor-pointer"
            />
            <EditableNumberValue
              value={pxPerSec}
              min={8}
              max={48}
              suffix="px"
              className="text-[11px] text-[#9B9C9E] w-9 text-right"
              inputClassName="w-9"
              onCommit={(val) => setPxPerSec(val)}
            />
            <button
              type="button"
              onClick={() => setPxPerSec((p) => Math.min(48, p + 4))}
              className="btn-press p-1 rounded hover:bg-white/[0.08] text-[#9B9C9E] hover:text-white cursor-pointer"
            >
              <ZoomIn className="w-3.5 h-3.5" />
            </button>
          </div>
        </div>

        {/* Scrollable Sequence Track */}
        <div
          ref={timelineRef}
          onClick={(e) => {
            if (!timelineRef.current || totalDuration <= 0) return;
            const rect = timelineRef.current.getBoundingClientRect();
            const x = e.clientX - rect.left + timelineRef.current.scrollLeft - 16;
            seekGlobal(Math.max(0, x / pxPerSec));
          }}
          className="flex-1 overflow-x-auto overflow-y-hidden px-4 py-2 relative select-none"
        >
          <div
            style={{ width: Math.max(640, totalDuration * pxPerSec + 48) }}
            className="h-full relative flex flex-col justify-between"
          >
            {/* Ruler Ticks */}
            <div className="h-5 border-b border-white/[0.08] relative text-[10px] font-mono-stats text-[#686B6E]">
              {Array.from({ length: Math.ceil(Math.max(30, totalDuration + 5) / 10) + 1 }).map(
                (_, idx) => {
                  const sec = idx * 10;
                  return (
                    <span
                      key={sec}
                      style={{ left: sec * pxPerSec }}
                      className="absolute top-0 -translate-x-1/2 border-l border-white/[0.1] pl-1"
                    >
                      {formatDuration(sec)}
                    </span>
                  );
                }
              )}
            </div>

            {/* Segments Strip — strict 1:1 pxPerSec coordinate alignment with ruler & playhead */}
            <div className="flex-1 my-2 relative">
              {timelineMap.map((m) => {
                const seg = m.segment;
                const leftPx = m.globalStart * pxPerSec;
                const widthPx = Math.max(4, m.duration * pxPerSec);
                const selected = selectedSegId === seg.id;
                const thumbUrl = `${mediaServerBaseUrl}/thumb/${seg.clipId}`;
                return (
                  <div
                    key={seg.id}
                    onClick={(e) => {
                      e.stopPropagation();
                      setSelectedSegId(seg.id);
                      seekGlobal(m.globalStart);
                    }}
                    style={{ left: leftPx, width: widthPx }}
                    className={`absolute top-0 bottom-0 rounded-md overflow-hidden border transition-colors cursor-pointer group ${
                      selected
                        ? 'border-[#A6B0F2] ring-2 ring-[#A6B0F2]/50 z-10'
                        : 'border-[#080B12] hover:border-white/[0.35]'
                    }`}
                  >
                    <img
                      src={thumbUrl}
                      alt={seg.clipTitle}
                      className="absolute inset-0 w-full h-full object-cover opacity-55"
                    />
                    <div className="absolute inset-0 bg-gradient-to-t from-black/85 via-black/35 to-black/55" />

                    {/* Left trim drag handle */}
                    <div
                      onMouseDown={(e) => handleStartTrimDrag(seg, 'start', e)}
                      className="absolute left-0 top-0 bottom-0 w-2 bg-[#82DBF7]/70 hover:bg-[#82DBF7] opacity-0 group-hover:opacity-100 cursor-ew-resize z-10"
                    />

                    {/* Right trim drag handle */}
                    <div
                      onMouseDown={(e) => handleStartTrimDrag(seg, 'end', e)}
                      className="absolute right-0 top-0 bottom-0 w-2 bg-[#FFD47D]/70 hover:bg-[#FFD47D] opacity-0 group-hover:opacity-100 cursor-ew-resize z-10"
                    />

                    <div className="relative h-full p-1.5 flex flex-col justify-between text-[10px]">
                      <div className="flex items-center gap-1 min-w-0">
                        <GameIcon gameId={seg.gameId} size={12} />
                        <span className="truncate font-semibold text-white">{seg.clipTitle}</span>
                      </div>
                      <span className="font-mono-stats text-[#82DBF7] self-end">
                        {m.duration.toFixed(1)}s
                      </span>
                    </div>
                  </div>
                );
              })}
            </div>

            {/* Playhead Indicator */}
            {totalDuration > 0 && (
              <div
                style={{ left: globalTime * pxPerSec }}
                className="absolute top-0 bottom-0 w-0.5 bg-[#F03A38] shadow-[0_0_8px_#F03A38] pointer-events-none z-20"
              >
                <div className="w-2.5 h-2.5 rounded-full bg-[#F03A38] -translate-x-1/2 -mt-0.5" />
              </div>
            )}
          </div>
        </div>
      </div>

      {/* Import Clips & Highlight Chapters Modal (Fixed Dimensions) */}
      {importModalOpen && createPortal(
        <div className="fixed inset-0 z-[9000] bg-black/70 backdrop-blur-sm flex items-center justify-center p-4">
          <div role="dialog" aria-modal="true" aria-label={t('editor.importClips')}
            className="modal-enter dpm-glass-modal neon-edge-bottom neon-edge-bottom--indigo w-full max-w-3xl h-[580px] max-h-[86vh] rounded-xl p-5 flex flex-col gap-3.5">
            <div className="shrink-0 flex items-start justify-between gap-3">
              <div>
                <h3 className="text-sm font-bold text-white flex items-center gap-2">
                  <Plus className="w-4 h-4 text-[#A6B0F2]" />
                  {t('editor.importClips')}
                </h3>
                <p className="text-xs text-[#9B9C9E] mt-0.5">{t('editor.selectFromLibrary')}</p>
              </div>
              <button
                type="button"
                onClick={() => setImportModalOpen(false)}
                aria-label={t('disclaimer.closeBtn')}
                className="btn-press p-1 rounded text-[#9B9C9E] hover:text-white hover:bg-white/[0.08] cursor-pointer"
              >
                <X className="w-4 h-4" />
              </button>
            </div>

            <div className="shrink-0 grid grid-cols-1 md:grid-cols-12 gap-2.5">
              <div className="md:col-span-7 relative">
                <Search className="w-3.5 h-3.5 text-[#686B6E] absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none" />
                <input
                  type="text"
                  value={importSearch}
                  onChange={(e) => setImportSearch(e.target.value)}
                  placeholder={t('editor.searchClipsPlaceholder')}
                  className="w-full h-8 pl-8 pr-3 rounded-md bg-[#0A0D16]/85 border border-white/[0.11] focus:border-[#A6B0F2]/60 focus:outline-none text-xs text-white placeholder:text-[#686B6E]"
                />
              </div>
              <div className="md:col-span-5">
                <SelectDropdown
                  value={importGameFilter}
                  options={importGameOptions}
                  searchable
                  onChange={setImportGameFilter}
                />
              </div>
            </div>

            <div className="flex-1 min-h-0 overflow-y-auto space-y-2 pr-1">
              {filteredImportClips.length === 0 ? (
                <div className="h-full flex items-center justify-center text-xs text-[#686B6E]">
                  {t('common.noResults')}
                </div>
              ) : (
                filteredImportClips.map((clip) => {
                  const thumbUrl = clip.thumbnailPath
                    ? `${mediaServerBaseUrl}/thumb/${clip.id}`
                    : '';
                  const chapters = clip.metadata?.chapters ?? [];
                  const displayTitle = formatClipDisplayTitle(clip, language, t('library.victory'), t('library.defeat'));
                  return (
                    <div
                      key={clip.id}
                      className="dpm-glass rounded-lg p-2.5 space-y-2 border border-white/[0.08]"
                    >
                      <div className="flex items-center justify-between gap-3">
                        <div className="flex items-center gap-3 min-w-0">
                          <div className="w-24 h-14 rounded bg-[#060708] overflow-hidden shrink-0 border border-white/[0.08]">
                            {thumbUrl && (
                              <img
                                src={thumbUrl}
                                alt={displayTitle}
                                className="w-full h-full object-cover"
                              />
                            )}
                          </div>
                          <div className="min-w-0 space-y-1">
                            <p className="text-xs font-bold text-white truncate">{displayTitle}</p>
                            <div className="flex items-center gap-1.5 text-[11px] text-[#9B9C9E]">
                              <GameIcon gameId={clip.gameId} size={13} />
                              <span>{clip.gameName}</span>
                              <span className="font-mono-stats text-[#82DBF7]">
                                {formatDuration(clip.durationSeconds)}
                              </span>
                            </div>
                          </div>
                        </div>

                        <button
                          type="button"
                          onClick={() => {
                            handleImportSegment(clip);
                            setImportModalOpen(false);
                          }}
                          className="btn-press shrink-0 inline-flex items-center gap-1 px-3 py-1.5 rounded-md bg-[#A6B0F2]/20 hover:bg-[#A6B0F2]/30 border border-[#A6B0F2]/45 text-xs font-bold text-white cursor-pointer"
                        >
                          <Plus className="w-3.5 h-3.5" />
                          {t('editor.addFullClip')}
                        </button>
                      </div>

                      {chapters.length > 0 && (
                        <div className="pt-1.5 border-t border-white/[0.06] space-y-1">
                          <p className="text-[10px] text-[#9B9C9E] flex items-center gap-1">
                            <Sparkles className="w-3 h-3 text-[#DECCFB]" />
                            {t('editor.chaptersAvailable')}
                          </p>
                          <div className="flex flex-wrap gap-1.5">
                            {chapters.map((ch) => (
                              <button
                                key={ch.id}
                                type="button"
                                onClick={() => {
                                  handleImportSegment(
                                    clip,
                                    ch.startSeconds,
                                    ch.endSeconds,
                                    ch.label
                                  );
                                  setImportModalOpen(false);
                                }}
                                className="btn-press inline-flex items-center gap-1.5 px-2 py-1 rounded bg-white/[0.05] hover:bg-[#818CF8]/25 border border-white/[0.1] text-[11px] text-[#E8E8E8] cursor-pointer"
                              >
                                <Plus className="w-3 h-3 text-[#A6B0F2]" />
                                <span>{ch.label}</span>
                                <span className="font-mono-stats text-[10px] text-[#82DBF7]">
                                  {formatDuration(ch.endSeconds - ch.startSeconds)}
                                </span>
                              </button>
                            ))}
                          </div>
                        </div>
                      )}
                    </div>
                  );
                })
              )}
            </div>
          </div>
        </div>,
        document.body,
      )}
    </div>
  );
}
