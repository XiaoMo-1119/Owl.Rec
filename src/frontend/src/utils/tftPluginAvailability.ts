import type { TftPluginStatus } from '../types/models';

export function canUseTftFeatures(status: TftPluginStatus): boolean {
  return status === 'ready';
}

export function isTftPluginInstalled(status: TftPluginStatus): boolean {
  return status === 'ready' || status === 'updateRequired' || status === 'uiUnknown';
}

interface TftPluginPushStatus {
  installed?: unknown;
  checking?: unknown;
  uiAvailable?: unknown;
}

/** Reject stale status responses after install/remove or when a WebView is closed. */
export function createTftPluginAvailability(
  readInstalled: () => Promise<unknown>,
  readUiAvailable: () => Promise<unknown>,
  publish: (status: TftPluginStatus) => void,
) {
  let version = 0;
  let active = true;
  const statusOf = (installed: unknown, uiAvailable?: unknown): TftPluginStatus => {
    if (installed !== true) return installed === false ? 'missing' : 'unknown';
    return uiAvailable === true ? 'ready' : uiAvailable === false ? 'updateRequired' : 'uiUnknown';
  };
  return {
    async refresh(showChecking = true) {
      if (!active) return;
      const request = ++version;
      if (showChecking) publish('checking');
      let installed: unknown;
      let uiAvailable: unknown;
      try {
        installed = await readInstalled();
        if (!active || version !== request) return;
        // Installing the native package alone is insufficient. A previous version DLL
        // can still analyze saved games but cannot serve the current hashed UI assets.
        if (installed === true) uiAvailable = await readUiAvailable();
      } catch {
        // An installed package remains manageable if its separate UI status fails.
      }
      if (active && version === request) publish(statusOf(installed, uiAvailable));
    },
    receive(change: TftPluginPushStatus) {
      if (!active) return;
      ++version;
      publish(change.checking === true ? 'checking' : statusOf(change.installed, change.uiAvailable));
    },
    close() {
      active = false;
      ++version;
    },
  };
}
