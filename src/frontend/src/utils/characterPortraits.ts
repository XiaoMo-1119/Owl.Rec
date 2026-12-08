import catalog from './characterPortraitCatalog.json';

// The VALORANT public asset catalog indexes display icons by agent ID.
// The Apex catalog tracks the thumbnails from EA's official Characters hub.
const normalize = (name: string) => name.normalize('NFKC').toLowerCase().replace(/[^\p{L}\p{N}]/gu, '');
const valorantIds = new Map(Object.entries(catalog.valorant));
const apexLegends = new Map<string, { name: string; zhTW?: string; image: string }>();
for (const [id, legend] of Object.entries(catalog.apex)) {
  apexLegends.set(id, legend);
  if ('zhTW' in legend) apexLegends.set(normalize(legend.zhTW), legend);
}

function findApexLegend(name: string) {
  return apexLegends.get(normalize(name.trim().replace(/^#character_(.+)_name$/i, '$1')));
}

export function getCharacterDisplayName(gameId: string, name: string | null | undefined, language: string) {
  if (!name || gameId !== 'apex_legends') return name;
  const legend = findApexLegend(name);
  if (!legend) return name;
  return (language === 'zh-TW' && legend.zhTW) || legend.name;
}

export function getCharacterPortraitUrl(gameId: string, name?: string | null): string | null {
  if (!name) return null;
  if (gameId === 'riot_valorant') {
    const id = valorantIds.get(normalize(name));
    return id ? `https://media.valorant-api.com/agents/${id}/displayicon.png` : null;
  }
  if (gameId === 'apex_legends') {
    const legend = findApexLegend(name);
    return legend ? `https://drop-assets.ea.com/images/${legend.image}?im=Resize=(160)&q=85` : null;
  }
  return null;
}
