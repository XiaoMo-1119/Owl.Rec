import { useCallback, useEffect, useRef, useState } from 'react';
import { api, bridge } from '../api/bridge';
import type { TftPluginStatus, TftReviewToolUpdateStatus } from '../types/models';
import { isTftPluginInstalled } from './tftPluginAvailability';
import { createTftReviewToolUpdates } from './tftReviewToolUpdates';

export function useTftReviewToolUpdates(pluginStatus: TftPluginStatus) {
  const installed = isTftPluginInstalled(pluginStatus);
  const [status, setStatus] = useState<TftReviewToolUpdateStatus | null>(null);
  const [restartState, setRestartState] = useState<'idle' | 'busy' | 'error' | 'notReady' | 'restarting'>('idle');
  const restartInFlight = useRef(false);
  const ref = useRef<ReturnType<typeof createTftReviewToolUpdates> | null>(null);

  useEffect(() => {
    setStatus(null);
    if (!installed) return;
    const controller = createTftReviewToolUpdates(api.getTftReviewToolUpdateStatus, api.checkTftReviewToolUpdate,
      api.applyTftReviewToolUpdate, setStatus);
    ref.current = controller;
    const offStatus = bridge.on('tft-augments:update-statusChanged', controller.receive);
    const offResume = bridge.on('window:resumed', controller.readCached);
    // A native event that races the initial or resumed cache read wins.
    void controller.readCached();
    return () => {
      controller.close();
      ref.current = null;
      offStatus();
      offResume();
    };
  }, [installed]);

  const invoke = useCallback((action: 'check' | 'apply') => { void ref.current?.invoke(action); }, []);
  useEffect(() => {
    if (!installed || status?.state !== 'restartRequired') setRestartState('idle');
  }, [installed, status?.state]);
  const restart = useCallback(async () => {
    if (!installed || status?.state !== 'restartRequired' || restartInFlight.current) return;
    restartInFlight.current = true;
    setRestartState('restarting');
    try {
      const result = await api.restartForTftHelper();
      if (result === 'accepted') return; // the native process is exiting
      setRestartState(result === 'busy' || result === 'notReady' ? result : 'error');
      restartInFlight.current = false;
    } catch {
      setRestartState('error');
      restartInFlight.current = false;
    }
  }, [installed, status?.state]);
  return { status: installed ? status : null, invoke, restart, restartState };
}

export type TftReviewToolUpdates = ReturnType<typeof useTftReviewToolUpdates>;

/** Debounce progress text, not the update. A fast result displays immediately
 * and remains visible; a real wait still has a clear, single status message. */
export function useReadableUpdateStatus<T>(value: T, working: boolean): T {
  const [readable, setReadable] = useState(value);
  useEffect(() => {
    if (!working) { setReadable(value); return; }
    const id = window.setTimeout(() => setReadable(value), 180);
    return () => window.clearTimeout(id);
  }, [value, working]);
  return working ? readable : value;
}
