export function readableTftId(id: string) {
  return id.replace(/^(?:DA_(?:\d+_)?|TFT\d*_)(?:Item_)?/i, '')
    .replace(/^Item_/, '').replace(/_/g, ' ').replace(/([a-z])([A-Z])/g, '$1 $2').trim() || id;
}

export function tftBoardUnitName(id: string, setNumber?: number | null) {
  const suffix = setNumber && setNumber > 0 ? String(setNumber) : setNumber == null && /^DA_[A-Za-z_][A-Za-z0-9_]*19$/i.test(id) ? '19' : null;
  const normalized = /^DA_(?!\d+_)/i.test(id) && suffix && id.endsWith(suffix) ? id.slice(0, -suffix.length) : id;
  return readableTftId(normalized);
}

export function cachedTftBoardPortrait(base: string, championId: string, setNumber?: number | null) {
  if (!base || championId.length > 160 || !/^DA_[A-Za-z0-9_]+$/i.test(championId)) return null;
  // Archive or mismatched sets never receive art from the current official roster.
  const documentedSet = /^DA_(\d+)_/i.exec(championId)?.[1];
  if (documentedSet && documentedSet !== '19') return null;
  if (setNumber != null && setNumber !== 19) return null;
  if (setNumber == null && !documentedSet && !/^DA_[A-Za-z_][A-Za-z0-9_]*19$/i.test(championId)) return null;
  return `${base.replace(/\/$/, '')}/tft-champion-icon/by-id/${encodeURIComponent(championId)}?set=19`;
}

export function cachedTftTraitIcon(base: string, file?: string | null) {
  return base && file && file.length <= 160 && !file.includes('..') && /^[\w.+-]+\.png$/i.test(file)
    ? `${base.replace(/\/$/, '')}/tft-trait-icon/${encodeURIComponent(file)}?cached=1`
    : null;
}
