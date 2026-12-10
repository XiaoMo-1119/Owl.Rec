import type { TftReviewToolUpdateState, TftReviewToolUpdateStatus } from '../types/models';

const states = new Set<TftReviewToolUpdateState>([
  'idle', 'notInstalled', 'checking', 'upToDate', 'available', 'installing',
  'restartRequired', 'hostUpdateRequired', 'hostCompatible', 'repairRequired', 'waitingForIdle', 'restartTftRequired',
  'captureUnavailable', 'standardLaunchRequired', 'unavailable', 'updateRejected', 'error',
]);

const hostVersionPattern = /^(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)$/;
const helperVersionPattern = /^(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)(?:-(?:beta|rc)(?:\.[1-9]\d*)?)?$/;
const versionOf = (value: unknown, pattern: RegExp) =>
  typeof value === 'string' && value.length <= 48 && pattern.test(value) ? value : null;

export function isTftReviewToolUpdateBusy(state?: TftReviewToolUpdateState) {
  return state === 'checking' || state === 'installing';
}

export function tftReleaseNotes(value: unknown): string | undefined {
  return typeof value === 'string' && value.length > 0 && value.length <= 320 && value === value.trim() &&
    !/[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/u.test(value) ? value : undefined;
}

/** Old signed bilingual notes use one spaced delimiter; do not change the signed text. */
export function localizedTftReleaseNotes(notes: string | undefined, language: string): string | undefined {
  if (!notes) return undefined;
  const parts = notes.split(' / ');
  if (parts.length !== 2 || !/\p{Script=Han}/u.test(parts[0]) ||
      /\p{Script=Han}/u.test(parts[1]) || !/[A-Za-z]/.test(parts[1])) return notes;
  return language === 'en' ? parts[1] : parts[0];
}

function parseUpdate(encoded: unknown): TftReviewToolUpdateStatus | null {
  if (!encoded || typeof encoded !== 'object') return null;
  const { state, installedVersion, availableVersion, hostVersion, compatibleHostVersion, installedSource,
    independentUpdatesSupported, releaseNotes, installedReleaseNotes } = encoded as TftReviewToolUpdateStatus;
  if (!states.has(state)) return null;
  const host = versionOf(hostVersion, hostVersionPattern);
  const compatible = versionOf(compatibleHostVersion, hostVersionPattern);
  const available = versionOf(availableVersion, helperVersionPattern);
  const source = installedSource === 'signed' || installedSource === 'hostPinned' ? installedSource : null;
  if (state === 'available' && (!available || !host || compatible !== host || independentUpdatesSupported !== true)) return null;
  const notes = independentUpdatesSupported === true && available && host && compatible === host &&
    (state === 'available' || state === 'installing' || state === 'restartRequired') ? tftReleaseNotes(releaseNotes) : undefined;
  const installedNotes = source === 'signed' && versionOf(installedVersion, helperVersionPattern)
    ? tftReleaseNotes(installedReleaseNotes) : undefined;
  return {
    state,
    ...(installedNotes !== undefined ? { installedReleaseNotes: installedNotes } : {}),
    ...(notes !== undefined ? { releaseNotes: notes } : {}), installedVersion: versionOf(installedVersion, source === 'signed' ? helperVersionPattern : hostVersionPattern),
    availableVersion: available,
    ...(hostVersion !== undefined ? { hostVersion: host } : {}),
    ...(compatibleHostVersion !== undefined ? { compatibleHostVersion: compatible } : {}),
    ...(installedSource !== undefined ? { installedSource: source } : {}),
    ...(typeof independentUpdatesSupported === 'boolean' ? { independentUpdatesSupported } : {}),
  };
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
  let pending: 'check' | 'apply' | null = null;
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
      // Applying a native package verifies the signed index again before
      // download. Its internal check and availability states are not new UI
      // actions, and must not briefly enable the same Apply button.
      if (pending === 'apply' && (next.state === 'checking' || next.state === 'available' || next.state === 'installing')) return;
      if (pending === 'check' && next.state === 'checking') return;
      if (!isTftReviewToolUpdateBusy(next.state)) ++terminalEvent;
      set(next);
    },
    async invoke(action: 'check' | 'apply') {
      if (!active || pending || status?.state === 'notInstalled'
        || (status?.state === 'restartRequired' || status?.state === 'restartTftRequired') || isTftReviewToolUpdateBusy(status?.state)
        || (action === 'apply' && status?.state !== 'available')) return;
      pending = action;
      ++generation;
      const lastTerminal = terminalEvent;
      set(withState(action === 'apply' ? 'installing' : 'checking'));
      try {
        const result = parseUpdate(await (action === 'apply' ? apply() : check()));
        if (active && lastTerminal === terminalEvent) set(result ?? withState('unavailable'));
      } catch {
        if (active && lastTerminal === terminalEvent) set(withState('error'));
      } finally {
        pending = null;
      }
    },
    close() { active = false; },
  };
}
