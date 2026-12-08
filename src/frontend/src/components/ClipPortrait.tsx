import { useState } from 'react';
import { GameIcon } from './GameIcon';
import { useI18n } from '../i18n';
import type { ClipRecord } from '../types/models';
import { getCharacterDisplayName, getCharacterPortraitUrl } from '../utils/characterPortraits';
import { useChampionIconUrl } from '../utils/championIcons';

interface ClipPortraitProps {
  clip: ClipRecord;
  className: string;
  gameIconSize: number;
}

export function ClipPortrait({ clip, className, gameIconSize }: ClipPortraitProps) {
  const { language } = useI18n();
  const champion = clip.gameId === 'lol' ? clip.metadata : undefined;
  const championUrl = useChampionIconUrl(champion?.championId, champion?.championName);
  const characterName = clip.metadata?.characterName;
  const url = championUrl ?? getCharacterPortraitUrl(clip.gameId, characterName);
  const displayName = champion?.championName ?? getCharacterDisplayName(clip.gameId, characterName, language);
  const [failedUrl, setFailedUrl] = useState<string>();

  if (url && url !== failedUrl) {
    return <img src={url} alt={displayName || clip.gameName} onError={() => setFailedUrl(url)}
      className={`${className} rounded object-cover bg-[#0D0F10]`} />;
  }

  return (
    <span className={`${className} flex items-center justify-center rounded bg-[#0D0F10] border border-white/10 shadow`}
      title={clip.gameName}>
      <GameIcon gameId={clip.gameId} size={gameIconSize} />
    </span>
  );
}
