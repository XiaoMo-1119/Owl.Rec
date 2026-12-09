import type { ClipRecord } from '../types/models';

/** Reformat generated Darktide titles without changing custom names or video files. */
export function getRecordingTitle(
  clip: Pick<ClipRecord, 'title' | 'gameId' | 'gameName' | 'metadata'>,
  characterLabel: string,
  resultText: string,
): string {
  if (clip.gameId.toLowerCase() !== 'darktide') return clip.title;

  // DarktideIntegration.BuildTitle used the mission code in its stored title.
  const missionName = clip.metadata?.missionName;
  const generatedBase = '黑潮：' + (missionName?.trim() ? missionName : '任務實錄');
  const generatedTitle = clip.title === generatedBase
    || clip.title === generatedBase + ' · 完成'
    || clip.title === generatedBase + ' · 失敗';
  if (!generatedTitle) return clip.title;

  return [characterLabel, resultText].filter(Boolean).join(' · ') || clip.gameName;
}
