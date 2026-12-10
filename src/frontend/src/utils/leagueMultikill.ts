import type { AppLanguage } from '../types/models';

const names = {
  en: ['Double', 'Triple', 'Quadra', 'Penta', 'Hexa'],
  'zh-TW': ['雙殺', '三殺', '四殺', '五殺', '六殺'],
  'zh-CN': ['双杀', '三杀', '四杀', '五杀', '六杀'],
};

export function leagueMultikillCount(label: string): number {
  const numeric = label.match(/\b([1-9]\d*)\s*(?:連殺|连杀|殺|杀|[- ]?kills?\b|x\b)/i)?.[1];
  if (numeric) return Number(numeric);
  if (/六|hexa/i.test(label)) return 6;
  if (/五|penta/i.test(label)) return 5;
  if (/四|quadra/i.test(label)) return 4;
  if (/三|triple/i.test(label)) return 3;
  return 2;
}

export function leagueMultikillName(label: string, language: AppLanguage): string {
  const count = leagueMultikillCount(label);
  return names[language][count - 2] ?? (language === 'en' ? count + ' kills' : count + (language === 'zh-TW' ? '殺' : '杀'));
}

export function leagueMultikillBadge(label: string, language: AppLanguage, occurrences = 1): string {
  const name = leagueMultikillName(label, language);
  return occurrences > 1 ? name + ' ×' + (occurrences > 99 ? '99+' : occurrences) : name;
}

// Keep time anchors unchanged except for the text box at the very ends;
// stagger overlapping labels instead of covering neighboring buttons.
export function layoutLeagueMultikills(items: { id: string; x: number; label: string }[], trackWidth: number) {
  const placements = new Map<string, { left: number; width: number; row: number }>();
  const rowEnds: number[] = [];
  for (const item of [...items].sort((a, b) => a.x - b.x)) {
    const estimatedWidth = Array.from(item.label).reduce((n, c) => n + (c.charCodeAt(0) > 255 ? 10 : 6), 10);
    const width = Math.min(trackWidth, estimatedWidth);
    const left = Math.max(0, Math.min(trackWidth - width, item.x - width / 2));
    let row = rowEnds.findIndex(end => left >= end + 3);
    if (row < 0) row = rowEnds.length;
    rowEnds[row] = left + width;
    placements.set(item.id, { left, width, row });
  }
  return { placements, extraHeight: Math.max(0, rowEnds.length - 1) * 15 };
}
