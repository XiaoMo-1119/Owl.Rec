import type { useI18n } from '../i18n';
import type { ClipRecord } from '../types/models';

export function getClipTypeLabel(clip: ClipRecord, t: ReturnType<typeof useI18n>['t'], sessionMembers?: ClipRecord[]): string {
  const grouped = (sessionMembers?.length ?? 0) > 1;
  if (grouped) {
    if (clip.clipType === 'AutoHighlight') return t('games.mode.highlights');
    if (clip.clipType === 'FullMatch' && clip.metadata?.recordingMode !== 'ManualOnly') {
      return t(clip.metadata?.recordingMode === 'FullGame' ? 'games.mode.fullGame' : 'games.mode.fullMatch');
    }
    const mode = clip.metadata?.gameSessionRecordingMode ??
      sessionMembers?.find(member => member.metadata?.gameSessionRecordingMode)?.metadata?.gameSessionRecordingMode;
    switch (mode) {
      case 'ReplayBufferAndHighlights': return t('games.mode.highlights');
      case 'FullMatch': return t('games.mode.fullMatch');
      case 'FullGame': return t('games.mode.fullGame');
      case 'ManualOnly': return t('games.mode.manualOnly');
    }
  }
  switch (clip.clipType) {
    case 'FullMatch':
      if (clip.metadata?.recordingMode === 'FullGame') return t('games.mode.fullGame');
      if (clip.metadata?.recordingMode === 'ManualOnly') return t('games.mode.manualOnly');
      return t('games.mode.fullMatch');
    case 'AutoHighlight': {
      const mode = t('games.mode.highlights');
      if (clip.gameId.toLowerCase() === 'tft') return mode;
      const n = clip.metadata?.chapters?.length ?? 0;
      return n > 1 ? t('clip.chapterParts', { mode, n }) : mode;
    }
    case 'TrimmedExport':
      return t('library.tab.trimmedExport');
    default:
      return t('library.tab.replay');
  }
}
