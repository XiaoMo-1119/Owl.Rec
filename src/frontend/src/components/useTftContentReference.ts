import { useCallback, useMemo, useSyncExternalStore } from 'react';
import { bridge } from '../api/bridge';
import { createTftContentStore, tftContentKey, type ContentKey } from './tftContentReference';

// Optional Helper UI only. Reads the host's already-verified local copy, never the feed.
const store = createTftContentStore(key => bridge.invoke('tft-content:get', key), (key, changed) =>
  bridge.on<Partial<ContentKey>>('tft-content:changed', value => {
    if (value?.setNumber === key.setNumber && value.gamePatch === key.gamePatch) changed();
  }));

export function useTftContentReference(setNumber?: number | null, gamePatch?: string | null) {
  const scope = useMemo(() => bridge.isHostAvailable ? tftContentKey(setNumber, gamePatch) : null, [setNumber, gamePatch]);
  const subscribe = useCallback((fn: () => void) => store.subscribe(scope, fn), [scope]);
  const snapshot = useCallback(() => store.get(scope), [scope]);
  return useSyncExternalStore(subscribe, snapshot, () => null);
}
