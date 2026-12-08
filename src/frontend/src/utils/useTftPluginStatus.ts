import { useCallback, useEffect, useRef, useState } from 'react';
import { api, bridge } from '../api/bridge';
import type { TftPluginStatus } from '../types/models';
import { createTftPluginAvailability } from './tftPluginAvailability';

export function useTftPluginStatus() {
  const [status, setStatus] = useState<TftPluginStatus>('checking');
  const controllerRef = useRef<ReturnType<typeof createTftPluginAvailability> | null>(null);

  useEffect(() => {
    const controller = createTftPluginAvailability(api.getTftAugmentStatus, api.getTftOptionalUiStatus, setStatus);
    controllerRef.current = controller;
    const off = bridge.on<{ installed?: boolean; checking?: boolean; uiAvailable?: boolean }>(
      'tft-augments:statusChanged', change => controller.receive(change ?? {}));
    const offResume = bridge.on('window:resumed', () => { void controller.refresh(); });
    void controller.refresh();
    return () => {
      controller.close();
      controllerRef.current = null;
      off();
      offResume();
    };
  }, []);

  const refresh = useCallback(() => { void controllerRef.current?.refresh(); }, []);
  return { status, refresh };
}
