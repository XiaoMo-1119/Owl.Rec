import type { AppLanguage } from '../types/models';
import type { TftReferenceEffects } from './tftOfficialTraitReference';

/** Read-only projection of the host's independently signed JSON schema. No art paths or HTML. */
type TraitText = {
  description: string;
  breakpoints: number[];
  effects?: Omit<TftReferenceEffects, 'dec8'> | null;
};
type CardText = { name: string; description: string };
type Entry<T> = { id: string; locales: Partial<Record<AppLanguage, T>> };
type WirePack = {
  schema: 1; channel: 'owlrec-tft-reference-v1'; setNumber: number; gamePatch: string; revision: number;
  traits: Entry<TraitText>[]; champions: Entry<CardText>[]; augments: Entry<CardText>[];
};
export interface ContentKey { setNumber: number; gamePatch: string }
export type TftContentReference = ContentKey & {
  revision: number;
  traits: ReadonlyMap<string, Entry<TraitText>['locales']>;
  champions: ReadonlyMap<string, Entry<CardText>['locales']>;
};

/** Only a canonical pair from this recording is a lookup key. Don't infer the patch from a set, name, or timestamp. */
export function tftContentKey(setNumber?: number | null, gamePatch?: string | null): ContentKey | null {
  if (!Number.isInteger(setNumber) || setNumber! < 1 || setNumber! > 999 ||
      typeof gamePatch !== 'string' || !/^[1-9][0-9]{0,2}\.[1-9][0-9]{0,2}$/.test(gamePatch)) return null;
  return { setNumber: setNumber!, gamePatch };
}

function indexRows<T>(rows: Entry<T>[]) {
  const indexed = new Map<string, Entry<T>['locales']>();
  for (const row of rows) {
    if (!row || typeof row.id !== 'string' || !row.locales || indexed.has(row.id)) return null;
    indexed.set(row.id, row.locales);
  }
  return indexed;
}

/** Signature, digest, strict payload/locale schema and bounds are enforced before the host exposes this DTO. */
export function indexTftContent(raw: unknown, scope: ContentKey): TftContentReference | null {
  if (!raw || typeof raw !== 'object') return null;
  const pack = raw as WirePack;
  if (pack.schema !== 1 || pack.channel !== 'owlrec-tft-reference-v1' || pack.setNumber !== scope.setNumber ||
      pack.gamePatch !== scope.gamePatch || !Number.isSafeInteger(pack.revision) || pack.revision <= 0 ||
      !Array.isArray(pack.traits) || !Array.isArray(pack.champions) || !Array.isArray(pack.augments)) return null;
  const traits = indexRows(pack.traits), champions = indexRows(pack.champions);
  return traits && champions ? { ...scope, revision: pack.revision, traits, champions } : null;
}

export function findContentTrait(pack: TftContentReference | null | undefined, id: string, language: AppLanguage) {
  const row = pack?.traits.get(id)?.[language];
  return row ? { description: row.description, breakpoints: row.breakpoints,
    effects: row.effects ? { ...row.effects, dec8: false } : null } : null;
}

/** One snapshot per mounted exact scope, including in-flight reads. Nothing survives the last subscriber. */
export function createTftContentStore(read: (scope: ContentKey) => Promise<unknown>,
  observe: (scope: ContentKey, changed: () => void) => () => void) {
  type Entry = { current: TftContentReference | null; listeners: Set<() => void>; generation: number; off: () => void };
  const entries = new Map<string, Entry>();
  const id = (scope: ContentKey) => `${scope.setNumber}:${scope.gamePatch}`;
  return {
    get: (scope: ContentKey | null) => scope ? entries.get(id(scope))?.current ?? null : null,
    subscribe(scope: ContentKey | null, listener: () => void) {
      if (!scope) return () => {};
      const key = id(scope);
      let entry = entries.get(key);
      if (!entry) {
        entry = { current: null, listeners: new Set(), generation: 0, off: () => {} };
        entries.set(key, entry);
        const active = entry;
        const refresh = async () => {
          const generation = ++active.generation;
          let next: TftContentReference | null = null;
          try { next = indexTftContent(await read(scope), scope); } catch { /* stock reference remains usable offline */ }
          if (entries.get(key) !== active || active.generation !== generation || active.current === next) return;
          active.current = next;
          for (const notify of active.listeners) notify();
        };
        active.off = observe(scope, () => { void refresh(); });
        void refresh();
      }
      entry.listeners.add(listener);
      return () => {
        if (!entry.listeners.delete(listener) || entry.listeners.size > 0) return;
        entry.off();
        entries.delete(key);
      };
    },
  };
}
