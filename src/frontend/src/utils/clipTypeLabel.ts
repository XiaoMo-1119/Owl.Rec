import type { useI18n } from '../i18n';
import type { ClipRecord } from '../types/models';

export function getClipTypeLabel(clip: ClipRecord, t: ReturnType<typeof useI18n>['t']): string {
  switch (clip.clipType) {
    case 'FullMatch':
      if (clip.metadata?.recordingMode === 'FullGame') return t('games.mode.fullGame');
      if (clip.metadata?.recordingMode === 'ManualOnly') return t('games.mode.manualOnly');
      return t('games.mode.fullMatch');
    case 'AutoHighlight': {
      const mode = t('games.mode.highlights');
      const n = clip.metadata?.chapters?.length ?? 0;
      return n > 1 ? t('clip.chapterParts', { mode, n }) : mode;
    }
    case 'TrimmedExport':
      return t('library.tab.trimmedExport');
    default:
      return t('library.tab.replay');
  }
}
