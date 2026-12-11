import { useEffect, useState } from 'react';
import { api, bridge } from '../api/bridge';
import type { ClipRecord, TftFinalTrait } from '../types/models';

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
    const scheduleLoad = () => {
      window.clearTimeout(refreshTimer);
      refreshTimer = window.setTimeout(() => void load(), 130);
    };
    const off = bridge.on<{ clipId: string }>('tft-augments:updated', event => {
      if (!event || (event.clipId !== '*' && !activeIds.has(event.clipId))) return;
      scheduleLoad();
    });
    const offBoard = bridge.on<ClipRecord>('clip:updated', clip => {
      if (clip?.gameId === 'tft' && activeIds.has(clip.id) && clip.metadata?.tftFinalBoard?.units?.length) scheduleLoad();
    });
    void load();
    return () => { alive = false; window.clearTimeout(refreshTimer); off(); offBoard(); };
  }, [key]);
  return key && snapshot?.key === key ? snapshot.traits : none;
}
