import { useEffect, useState } from 'react';
import { api, bridge } from '../api/bridge';
import type { TftFinalTrait } from '../types/models';

const none: Record<string, TftFinalTrait[]> = {};
const batchSize = 100;

export function useTftLibraryTraits(clipIds: string[], enabled: boolean) {
  const key = enabled ? JSON.stringify(clipIds) : '';
  const [snapshot, setSnapshot] = useState<{ key: string; traits: Record<string, TftFinalTrait[]> }>();
  useEffect(() => {
    if (!key || key === '[]') return;
    const ids = JSON.parse(key) as string[];
    const activeIds = new Set(ids);
    let alive = true;
    let request = 0;
    let refreshTimer: number | undefined;
    const load = async () => {
      const work = ++request;
      const traits: Record<string, TftFinalTrait[]> = Object.create(null);
      try {
        // A bounded batch for the list, never a bridge call triggered by each row/hover.
        for (let i = 0; i < ids.length && alive && request === work; i += batchSize) {
          const result = await api.getTftLibraryTraits(ids.slice(i, i + batchSize));
          if (!alive || request !== work) return;
          if (result) Object.assign(traits, result.traitsByClip);
        }
      } catch { /* Keep any saved results already read; no analysis as a fallback. */ }
      if (alive && work === request) setSnapshot({ key, traits });
    };
    const off = bridge.on<{ clipId: string }>('tft-augments:updated', event => {
      if (!event || (event.clipId !== '*' && !activeIds.has(event.clipId))) return;
      window.clearTimeout(refreshTimer);
      refreshTimer = window.setTimeout(() => void load(), 130);
    });
    void load();
    return () => { alive = false; window.clearTimeout(refreshTimer); off(); };
  }, [key]);
  return key && snapshot?.key === key ? snapshot.traits : none;
}
