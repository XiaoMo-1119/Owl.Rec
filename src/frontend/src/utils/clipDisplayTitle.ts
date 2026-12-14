import type { AppLanguage, ClipRecord } from '../types/models';
import { getCharacterDisplayName } from './characterPortraits';
import { getRecordingTitle } from './recordingTitle';

export function getMatchResult(clip: Pick<ClipRecord, 'metadata' | 'events'>): 'Win' | 'Lose' | undefined {
  const result = clip.metadata?.result?.trim().toLowerCase();
  if (result === 'win' || result === 'victory') return 'Win';
  if (result === 'lose' || result === 'loss' || result === 'defeat') return 'Lose';
  if (!result && clip.events.some(event => event.eventType === 'Victory')) return 'Win';
  return undefined;
}

export function getClipCharacterLabel(
  clip: Pick<ClipRecord, 'gameId' | 'metadata'>,
  language: AppLanguage,
): string {
  return (clip.gameId === 'lol' ? clip.metadata?.championName?.trim() : undefined)
    || getCharacterDisplayName(clip.gameId, clip.metadata?.characterName, language)?.trim()
    || '';
}

export function formatClipDisplayTitle(
  clip: Pick<ClipRecord, 'title' | 'gameId' | 'gameName' | 'metadata' | 'events'>,
  language: AppLanguage,
  victoryLabel: string,
  defeatLabel: string,
): string {
  const result = getMatchResult(clip);
  const resultText = result ? (result === 'Win' ? victoryLabel : defeatLabel) : '';
  const characterLabel = getClipCharacterLabel(clip, language);
  return getRecordingTitle(clip, characterLabel, resultText);
}
