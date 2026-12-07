import { victoryLabel } from '../i18n';
import type { AppLanguage } from '../types/models';

const TURRET_P0_RE = /_P0(?:_|$)/i;
const INTERNAL_TURRET_RE = /^(?:Turret_|(?:Order|Chaos)Turret(?:Shrine|_))/i;
const INTERNAL_MINION_RE = /^(?:Minion_|(?:Order|Chaos|Super|Cannon)Minion_)/i;
const INTERNAL_INHIB_RE = /^(?:Barracks_|Inhibitor_|Inhib_)/i;
const INTERNAL_ENTITY_RE =
  /(?:^(?:Turret|Minion|SRU|HA_AP|TFT\d*|Barracks|Inhibitor|Inhib|Nexus|OrderTurret|ChaosTurret|Cherry|Strawberry|Kiwi|NPC|Monster|Creep)_|(?:_L\d+_P\d+|_\d{5,}))/i;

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
export function formatEventLabel(label: string, language: AppLanguage): string {
  if (!label) return label;
  if (label.includes(' · ')) return label.split(' · ').map((part) => formatEventLabel(part, language)).join(' · ');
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
