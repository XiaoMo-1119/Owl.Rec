import { labelsFor, victoryLabel } from '../i18n';
import type { AppLanguage, ClipRecord, TimelineEvent } from '../types/models';

const TURRET_P0_RE = /_P0(?:_|$)/i;
const INTERNAL_TURRET_RE = /^(?:Turret_|(?:Order|Chaos)Turret(?:Shrine|_))/i;
const INTERNAL_MINION_RE = /^(?:Minion_|(?:Order|Chaos|Super|Cannon)Minion_)/i;
const INTERNAL_INHIB_RE = /^(?:Barracks_|Inhibitor_|Inhib_)/i;
const INTERNAL_ENTITY_RE =
  /(?:^(?:Turret|Minion|SRU|HA_AP|TFT\d*|Barracks|Inhibitor|Inhib|Nexus|OrderTurret|ChaosTurret|Cherry|Strawberry|Kiwi|NPC|Monster|Creep)_|(?:_L\d+_P\d+|_\d{5,}))/i;
const TFT_AUGMENT_STAGE = /^增幅裝置 \((Stage (?:2-1|3-2|4-2))\)$/;

export function withoutDuplicateTftStages<T extends Pick<TimelineEvent, 'eventType' | 'label' | 'offsetSeconds'>>(events: T[]): T[] {
  const augmentOffsets = new Map<string, number[]>();
  for (const event of events) {
    if (event.eventType !== 'Objective') continue;
    const stage = event.label.match(TFT_AUGMENT_STAGE)?.[1];
    if (!stage) continue;
    const offsets = augmentOffsets.get(stage) ?? [];
    offsets.push(event.offsetSeconds);
    augmentOffsets.set(stage, offsets);
  }
  if (augmentOffsets.size === 0) return events;

  // Earlier recordings stored the plain stage and its augment as separate events.
  return events.filter((event) => event.eventType !== 'Objective' ||
    !augmentOffsets.get(event.label)?.some((offset) => Math.abs(offset - event.offsetSeconds) <= 5));
}

export interface SelectionNames {
  fallback: string;
  events: Record<string, string>;
}

// Send short names by source event ID. The exporter decides which events survived the cut.
export function selectionNames(clip: ClipRecord, language: AppLanguage): SelectionNames {
  const labels = labelsFor(language);
  const shortName = ({ eventType, label }: TimelineEvent) => {
    if (eventType === 'Victory') return labels['library.victory'];
    if (eventType === 'Bookmark') return labels['clip.bookmarkName'];
    if (clip.gameId === 'lol') {
      switch (eventType) {
        case 'Kill': return labels['games.evt.kills'];
        case 'Death': return labels['games.evt.deaths'];
        case 'Assist': return labels['games.evt.assists'];
        case 'Objective':
          if (/飛龍|小[龍龙]|dragon/i.test(label)) return labels['clip.dragon'];
          if (/巴龍|大龙|baron/i.test(label)) return labels['clip.baron'];
          if (/[預预]示者|先[鋒锋]|herald/i.test(label)) return labels['clip.herald'];
          if (/幼[蟲虫]|巢[蟲虫]|void\s*grub|horde/i.test(label)) return labels['clip.voidgrub'];
          break;
      }
    }
    // Other games reuse Kill and Assist for events such as round wins and level-ups.
    return formatEventLabel(label, language).replace(/\s*[(（].*$/, '').replace(/\s+PENTA$/i, '').trim();
  };
  return {
    fallback: labels['clip.segmentName'],
    events: Object.fromEntries(clip.events.map((event) => [event.id, shortName(event)])),
  };
}

// Older exports stored each short label only once. Upgrade the display only
// when the stored title still matches the old generated title exactly.
export function withExportCounts(clip: ClipRecord): ClipRecord {
  if (clip.clipType !== 'TrimmedExport' || clip.events.length < 2) return clip;
  const subject = clip.metadata?.championName?.trim() || clip.gameName.trim();
  const prefix = subject ? subject + ' · ' : '';
  if (!clip.title.startsWith(prefix)) return clip;
  const ordered = [...clip.events].sort((a, b) => a.offsetSeconds - b.offsetSeconds);
  for (const language of ['zh-TW', 'zh-CN', 'en'] as const) {
    const { events } = selectionNames(clip, language);
    const counts = new Map<string, number>();
    for (const event of ordered) {
      const label = events[event.id].trim();
      if (label) counts.set(label, (counts.get(label) ?? 0) + 1);
    }
    if (prefix + [...counts.keys()].join('+') !== clip.title) continue;
    const summary = [...counts].map(([label, n]) => n > 1 ? label + 'x' + n : label).join('+');
    return { ...clip, title: prefix + summary };
  }
  return clip;
}

function mapRiotEntityName(raw: string, language: AppLanguage): string {
  const s = raw.trim();
  if (!s) return s;

  const isCn = language === 'zh-CN';
  const isEn = language === 'en';

  if (INTERNAL_TURRET_RE.test(s)) {
    if (/Shrine|Fountain|Obelisk/i.test(s) || TURRET_P0_RE.test(s)) {
      return isEn ? 'Fountain Turret' : isCn ? '温泉防御塔' : '溫泉防禦塔';
    }
    return isEn ? 'Turret' : isCn ? '防御塔' : '防禦塔';
  }

  if (INTERNAL_MINION_RE.test(s)) {
    return isEn ? 'Minion' : '小兵';
  }

  if (INTERNAL_INHIB_RE.test(s)) {
    return isEn ? 'Inhibitor' : isCn ? '水晶兵营' : '兵營';
  }

  if (/^Nexus_/i.test(s)) {
    return isEn ? 'Nexus' : '主堡';
  }

  if (/^(?:SRU_|HA_AP_)/i.test(s)) {
    if (/Baron/i.test(s)) return isEn ? 'Baron' : isCn ? '大龙' : '巴龍';
    if (/Dragon/i.test(s)) return isEn ? 'Dragon' : isCn ? '小龙' : '飛龍';
    if (/Herald/i.test(s)) return isEn ? 'Rift Herald' : isCn ? '峡谷先锋' : '預示者';
    if (/Horde/i.test(s)) return isEn ? 'Voidgrubs' : isCn ? '虚空巢虫' : '虛空幼蟲';
    if (/Atakhan/i.test(s)) return isEn ? 'Atakhan' : isCn ? '厄塔汗' : '亞塔坎';
    if (/Red/i.test(s)) return 'Red Buff';
    if (/Blue/i.test(s)) return 'Blue Buff';
    return isEn ? 'Jungle Monster' : '野怪';
  }

  if (INTERNAL_ENTITY_RE.test(s)) {
    return isEn ? 'Neutral Unit' : isCn ? '中立单位' : '中立單位';
  }

  return s;
}

/**
 * Formats stored event labels cleanly on the client so previously recorded clips
 * carrying raw Riot entity IDs (e.g. `陣亡 (Turret_TChaos_L1_P0_1017949901_0)`)
 * display friendly names immediately.
 */
export function formatEventLabel(label: string, language: AppLanguage, gameId?: string): string {
  if (!label) return label;
  if (label.includes(' · ')) {
    const parts = label.split(' · ');
    const augmentStages = new Set(parts.map((part) => part.match(TFT_AUGMENT_STAGE)?.[1]));
    return parts.filter((part) => !augmentStages.has(part)).map((part) => formatEventLabel(part, language, gameId)).join(' · ');
  }
  if (gameId === 'darktide') {
    const matchStart = label.match(/^(?:任[務务]|[對对]局)[開开]始(?:[：:]\s*(.+))?$/);
    if (matchStart) {
      const startLabel = labelsFor(language)['clip.matchStart'];
      return matchStart[1] ? `${startLabel} · ${matchStart[1]}` : startLabel;
    }
  }
  const augmentStage = label.match(TFT_AUGMENT_STAGE)?.[1];
  if (augmentStage) return `${labelsFor(language)['clip.tftAugment']} (${augmentStage})`;
  if (label === '增幅裝置') return labelsFor(language)['clip.tftAugment'];
  if (label === '遊戲勝利') return victoryLabel(language);

  const parenMatch = label.match(/^(.+?)\s*\(([^()]+)\)$/);
  if (parenMatch) {
    const prefix = parenMatch[1];
    const entity = mapRiotEntityName(parenMatch[2], language);
    return entity ? `${prefix} (${entity})` : prefix;
  }

  const killMatch = label.match(/^(擊殺|击杀|Killed)\s+(.+)$/);
  if (killMatch) {
    const entity = mapRiotEntityName(killMatch[2], language);
    return `${killMatch[1]} ${entity}`;
  }

  return mapRiotEntityName(label, language);
}
