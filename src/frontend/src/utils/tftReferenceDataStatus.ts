const states = ['noScope', 'missing', 'checking', 'deferred', 'verified', 'updated', 'unavailable'] as const;
type State = (typeof states)[number];
type Revision = { setNumber: number; gamePatch: string; revision: number };
export type TftReferenceDataStatus = { state: State; revisions: Revision[]; hasFallbackScopes: boolean };

/** Only consume the host's cache summary; raw catalog entries and paths don't belong on this card. */
export function parseTftReferenceDataStatus(payload: unknown): TftReferenceDataStatus | null {
  if (!payload || typeof payload !== 'object') return null;
  const { state, revisions, hasFallbackScopes } = payload as Partial<TftReferenceDataStatus>;
  if (!state || !states.includes(state) || !Array.isArray(revisions) || revisions.length > 8 ||
      typeof hasFallbackScopes !== 'boolean') return null;
  const seen = new Set<string>();
  const verified: Revision[] = [];
  for (const entry of revisions) {
    if (!entry || !Number.isInteger(entry.setNumber) || entry.setNumber < 1 || entry.setNumber > 999 ||
        typeof entry.gamePatch !== 'string' || entry.gamePatch.trim() !== entry.gamePatch ||
        !/^[1-9]\d{0,2}\.[1-9]\d{0,2}$/.test(entry.gamePatch) ||
        !Number.isInteger(entry.revision) || entry.revision < 1 || entry.revision > 2_147_483_647) return null;
    const key = `${entry.setNumber}:${entry.gamePatch}`;
    if (seen.has(key)) return null;
    seen.add(key);
    verified.push({ setNumber: entry.setNumber, gamePatch: entry.gamePatch, revision: entry.revision });
  }
  if ((!verified.length && (state === 'verified' || state === 'updated' || hasFallbackScopes)) ||
      (!!verified.length && (state === 'noScope' || state === 'missing'))) return null;
  return { state, revisions: verified, hasFallbackScopes };
}
