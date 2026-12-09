import type { TftReviewToolUpdateState, TftReviewToolUpdateStatus } from '../types/models';

const states = new Set<TftReviewToolUpdateState>([
  'idle', 'notInstalled', 'checking', 'upToDate', 'available', 'installing',
  'restartRequired', 'hostUpdateRequired', 'hostCompatible', 'repairRequired', 'waitingForIdle', 'restartTftRequired', 'captureUnavailable', 'standardLaunchRequired', 'unavailable', 'error',
]);

export function isTftReviewToolUpdateBusy(state?: TftReviewToolUpdateState) {
  return state === 'checking' || state === 'installing';
}

function parseUpdate(encoded: unknown): TftReviewToolUpdateStatus | null {
  if (!encoded || typeof encoded !== 'object') return null;
  const { state, installedVersion, availableVersion } = encoded as TftReviewToolUpdateStatus;
  if (!states.has(state)) return null;
  const versionOf = (value: unknown) => typeof value === 'string'
    && /^v?[0-9][A-Za-z0-9.+-]{0,62}$/.test(value) ? value : null;
  const available = versionOf(availableVersion);
  if (state === 'available' && !available) return null;
  return { state, installedVersion: versionOf(installedVersion), availableVersion: available };
}

export function createTftReviewToolUpdates(
  read: () => Promise<unknown>,
  check: () => Promise<unknown>,
  apply: () => Promise<unknown>,
  publish: (status: TftReviewToolUpdateStatus) => void,
) {
  let status: TftReviewToolUpdateStatus | undefined;
  let generation = 0;
  let terminalEvent = 0;
  let pending = false;
  let active = true;
  function set(next: TftReviewToolUpdateStatus) {
    status = next;
    publish(next);
  }
  function withState(state: TftReviewToolUpdateState): TftReviewToolUpdateStatus {
    return { installedVersion: null, availableVersion: null, ...status, state };
  }
  return {
    async readCached() {
      if (!active || pending) return;
      const seq = ++generation;
      const result = await Promise.resolve().then(read).catch(() => null);
      if (active && generation === seq) set(parseUpdate(result) ?? withState('unavailable'));
    },
    receive(result: unknown) {
      const next = parseUpdate(result);
      if (!active || !next) return;
      ++generation;
      if (!isTftReviewToolUpdateBusy(next.state)) ++terminalEvent;
      set(next);
    },
    async invoke(action: 'check' | 'apply') {
      if (!active || pending || status?.state === 'notInstalled'
        || (status?.state === 'restartRequired' || status?.state === 'restartTftRequired') || isTftReviewToolUpdateBusy(status?.state)
        || (action === 'apply' && status?.state !== 'available')) return;
      pending = true;
      ++generation;
      const lastTerminal = terminalEvent;
      set(withState(action === 'apply' ? 'installing' : 'checking'));
      try {
        const result = parseUpdate(await (action === 'apply' ? apply() : check()));
        if (active && lastTerminal === terminalEvent) set(result ?? withState('unavailable'));
      } catch {
        if (active && lastTerminal === terminalEvent) set(withState('error'));
      } finally {
        pending = false;
      }
    },
    close() { active = false; },
  };
}
