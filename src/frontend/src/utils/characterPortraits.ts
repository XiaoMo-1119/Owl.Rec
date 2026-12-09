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

const darktideClasses = {
  veteran: { en: 'Veteran', zhTW: '老兵', zhCN: '老兵', aliases: ['veteran', '老兵'] },
  zealot: { en: 'Zealot', zhTW: '狂信徒', zhCN: '狂信徒', aliases: ['zealot', '狂信徒'] },
  psyker: { en: 'Psyker', zhTW: '靈能者', zhCN: '灵能者', aliases: ['psyker', '靈能者', '灵能者'] },
  ogryn: { en: 'Ogryn', zhTW: '歐格林', zhCN: '欧格林', aliases: ['ogryn', '歐格林', '欧格林'] },
  adamant: { en: 'Arbites', zhTW: '法務部仲裁官', zhCN: '法务部仲裁官', aliases: ['adamant', 'arbites', 'arbitrator', '法務部仲裁官', '法务部仲裁官'] },
  broker: { en: 'Hive Scum', zhTW: '巢都渣滓', zhCN: '巢都渣滓', aliases: ['broker', 'hive scum', '巢都渣滓'] },
  cryptic: { en: 'Skitarii', zhTW: '護教軍', zhCN: '护教军', aliases: ['cryptic', 'skitarii', 'skitarius', 'skitarii alpha primus', '護教軍', '护教军'] },
  dauntless: { en: 'Sister Novitiate', zhTW: '見習修女', zhCN: '见习修女', aliases: ['dauntless', 'sister novitiate', 'sisters novitiate', '見習修女', '见习修女'] },
} as const;

export type DarktideClassId = keyof typeof darktideClasses;

const darktideByAlias = new Map(
  (Object.keys(darktideClasses) as DarktideClassId[]).flatMap(id => {
    const role = darktideClasses[id];
    return role.aliases.map(alias => [normalize(alias), { id, ...role }] as const);
  }),
);

export function findDarktideClass(name?: string | null) {
  return name ? darktideByAlias.get(normalize(name)) : undefined;
}

function findApexLegend(name: string) {
  return apexLegends.get(normalize(name.trim().replace(/^#character_(.+)_name$/i, '$1')));
}

export function getCharacterDisplayName(gameId: string, name: string | null | undefined, language: string) {
  if (!name) return name;
  if (gameId === 'darktide') {
    const characterClass = findDarktideClass(name);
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
  return null;
}
