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

// Class-specific Darktide emblem assets published in the Games Lantern catalog.
const darktideClasses = new Map<string, { en: string; zhTW: string; zhCN: string; icon: string }>([
  ['veteran', { en: 'Veteran', zhTW: '老兵', zhCN: '老兵', icon: 'class_veteran_achievement_12.webp' }],
  ['zealot', { en: 'Zealot', zhTW: '狂信徒', zhCN: '狂信徒', icon: 'class_zealot_achievement_12.webp' }],
  ['psyker', { en: 'Psyker', zhTW: '靈能者', zhCN: '灵能者', icon: 'class_psyker_achievement_12.webp' }],
  ['ogryn', { en: 'Ogryn', zhTW: '歐格林', zhCN: '欧格林', icon: 'class_ogryn_achievement_12.webp' }],
  ['adamant', { en: 'Arbites', zhTW: '法務部仲裁官', zhCN: '法务部仲裁官', icon: 'achievement_icon_adamant_0001.webp' }],
  ['broker', { en: 'Hive Scum', zhTW: '巢都渣滓', zhCN: '巢都渣滓', icon: 'achievement_icon_broker_0001.webp' }],
  ['cryptic', { en: 'Skitarii', zhTW: '護教軍', zhCN: '护教军', icon: 'achievement_icon_cryptic_0001.webp' }],
  ['dauntless', { en: 'Sister Novitiate', zhTW: '見習修女', zhCN: '见习修女', icon: 'achievement_icon_dauntless_0001.webp' }],
]);

function findApexLegend(name: string) {
  return apexLegends.get(normalize(name.trim().replace(/^#character_(.+)_name$/i, '$1')));
}

export function getCharacterDisplayName(gameId: string, name: string | null | undefined, language: string) {
  if (!name) return name;
  if (gameId === 'darktide') {
    const characterClass = darktideClasses.get(normalize(name));
    if (!characterClass) return name;
    return language === 'zh-TW' ? characterClass.zhTW : language === 'zh-CN' ? characterClass.zhCN : characterClass.en;
  }
  if (gameId !== 'apex_legends') return name;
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
  if (gameId === 'darktide') {
    const id = normalize(name);
    const characterClass = darktideClasses.get(id);
    return characterClass
      ? `https://gameslantern.com/storage/sites/darktide/exporter/content/ui/textures/icons/achievements/class_achievements/${id}/${characterClass.icon}`
      : null;
  }
  return null;
}
