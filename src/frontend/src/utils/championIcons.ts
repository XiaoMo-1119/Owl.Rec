import { useEffect, useState } from 'react';

interface CachedChampionCatalog {
  version: string;
  nameToId: Record<string, string>;
  fetchedAt: number;
}

const STORAGE_KEY = 'owlrec_lol_champion_catalog_v1';
const CACHE_TTL_MS = 24 * 60 * 60 * 1000;

const ALIAS_MAP: Record<string, string> = {
  wukong: 'MonkeyKing',
  monkeyking: 'MonkeyKing',
  nunuwillump: 'Nunu',
  'nunu&willump': 'Nunu',
  renataglasc: 'Renata',
  jarvaniv: 'JarvanIV',
  kaisa: 'Kaisa',
  "kai'sa": 'Kaisa',
  khazix: 'Khazix',
  "kha'zix": 'Khazix',
  velkoz: 'Velkoz',
  "vel'koz": 'Velkoz',
  chogath: 'Chogath',
  "cho'gath": 'Chogath',
  kogmaw: 'KogMaw',
  "kog'maw": 'KogMaw',
  reksai: 'RekSai',
  "rek'sai": 'RekSai',
  belveth: 'Belveth',
  "bel'veth": 'Belveth',
  ksante: 'KSante',
  "k'sante": 'KSante',
  leblanc: 'Leblanc',
  aurelionsol: 'AurelionSol',
  drmundo: 'DrMundo',
  leesin: 'LeeSin',
  masteryi: 'MasterYi',
  missfortune: 'MissFortune',
  tahmkench: 'TahmKench',
  twistedfate: 'TwistedFate',
  xinzhao: 'XinZhao',
};

let memoryCatalog: CachedChampionCatalog | null = null;
let inflightPromise: Promise<CachedChampionCatalog | null> | null = null;

async function loadChampionCatalog(): Promise<CachedChampionCatalog | null> {
  if (memoryCatalog && Date.now() - memoryCatalog.fetchedAt < CACHE_TTL_MS) {
    return memoryCatalog;
  }

  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    if (raw) {
      const parsed = JSON.parse(raw) as CachedChampionCatalog;
      if (parsed?.version && parsed?.nameToId && Date.now() - parsed.fetchedAt < CACHE_TTL_MS) {
        memoryCatalog = parsed;
        return parsed;
      }
    }
  } catch {
    // Ignore corrupt localStorage cache.
  }

  if (inflightPromise) {
    return inflightPromise;
  }

  inflightPromise = (async () => {
    try {
      const verRes = await fetch('https://ddragon.leagueoflegends.com/api/versions.json');
      if (!verRes.ok) return null;
      const versions = (await verRes.json()) as string[];
      const version = versions[0];
      if (!version) return null;

      const champRes = await fetch(`https://ddragon.leagueoflegends.com/cdn/${version}/data/zh_TW/champion.json`);
      if (!champRes.ok) return null;
      const champJson = (await champRes.json()) as {
        data: Record<string, { id: string; name: string; key: string }>;
      };

      const nameToId: Record<string, string> = {};
      for (const entry of Object.values(champJson.data)) {
        nameToId[entry.id.toLowerCase()] = entry.id;
        nameToId[entry.name.trim().toLowerCase()] = entry.id;
        const compact = entry.id.replace(/[^a-z0-9]/gi, '').toLowerCase();
        nameToId[compact] = entry.id;
      }

      const catalog: CachedChampionCatalog = {
        version,
        nameToId,
        fetchedAt: Date.now(),
      };
      memoryCatalog = catalog;
      try {
        localStorage.setItem(STORAGE_KEY, JSON.stringify(catalog));
      } catch {
        // Ignore quota error.
      }
      return catalog;
    } catch {
      return null;
    } finally {
      inflightPromise = null;
    }
  })();

  return inflightPromise;
}

export function resolveChampionIdSync(
  championId?: string | null,
  championName?: string | null,
  catalog?: CachedChampionCatalog | null
): string | null {
  const candidates = [championId, championName].filter((s): s is string => Boolean(s && s.trim()));
  for (const raw of candidates) {
    const trimmed = raw.trim();
    const lower = trimmed.toLowerCase();
    const compact = lower.replace(/[^a-z0-9]/g, '');

    if (ALIAS_MAP[lower]) return ALIAS_MAP[lower];
    if (ALIAS_MAP[compact]) return ALIAS_MAP[compact];
    if (catalog?.nameToId[lower]) return catalog.nameToId[lower];
    if (catalog?.nameToId[compact]) return catalog.nameToId[compact];

    if (/^[A-Za-z][A-Za-z0-9]+$/.test(trimmed)) {
      return trimmed;
    }
  }
  return null;
}

export function useChampionIconUrl(championId?: string | null, championName?: string | null): string | null {
  const [catalog, setCatalog] = useState<CachedChampionCatalog | null>(memoryCatalog);

  useEffect(() => {
    if (!championId && !championName) return;
    if (catalog && Date.now() - catalog.fetchedAt < CACHE_TTL_MS) return;

    let active = true;
    void loadChampionCatalog().then((loaded) => {
      if (active && loaded) {
        setCatalog(loaded);
      }
    });
    return () => {
      active = false;
    };
  }, [championId, championName, catalog]);

  const resolvedId = resolveChampionIdSync(championId, championName, catalog);
  if (!resolvedId) return null;

  const version = catalog?.version ?? '15.23.1';
  return `https://ddragon.leagueoflegends.com/cdn/${version}/img/champion/${resolvedId}.png`;
}
