import type { TftPluginStatus, TftReviewToolUpdateStatus } from '../types/models';
import { tftReleaseNotes } from './tftReviewToolUpdates.ts';
import { parseTftReferenceDataStatus, type TftReferenceDataStatus } from './tftReferenceDataStatus.ts';

type DataRevision = TftReferenceDataStatus['revisions'][number];
type NoticeStorage = Pick<Storage, 'getItem' | 'setItem'>;
export type TftNativeUpdateNotice = {
  kind: 'available' | 'restartOwl' | 'installed';
  releaseNotes?: string;
  key: string;
  hostVersion: string;
  version: string;
};

const historyKey = 'owlrec.tft-update-notice-history.v1';
const limit = 32;
const hostPattern = '(?:0|[1-9][0-9]*)\\.(?:0|[1-9][0-9]*)\\.(?:0|[1-9][0-9]*)';
const helperPattern = hostPattern + '(?:-(?:beta|rc)(?:\\.[1-9][0-9]*)?)?';
const nativeKeyPattern = new RegExp(`^(?:restartTft:${hostPattern}|(?:available|restartOwl):${hostPattern}:${helperPattern}|installed:${helperPattern})$`);
const validKey = (key: unknown): key is string => typeof key === 'string' && key.length <= 108 && nativeKeyPattern.test(key);
const scopeOf = ({ setNumber, gamePatch }: DataRevision) => `${setNumber}:${gamePatch}`;
const readRevision = (value: unknown) =>
  parseTftReferenceDataStatus({ state: 'updated', revisions: [value], hasFallbackScopes: false })?.revisions[0];

export function tftNativeUpdateNotice(
  status: TftReviewToolUpdateStatus | null,
  pluginStatus: TftPluginStatus,
  showInstalled = true,
): TftNativeUpdateNotice | null {
  if (!status?.hostVersion) return null;
  const hostVersion = status.hostVersion;
  // Host compatibility repair (including restartTftRequired) belongs in
  // Settings; it is not an independently published Helper update.
  if (showInstalled && pluginStatus === 'ready' && status.installedSource === 'signed' && status.installedVersion &&
      (status.state === 'idle' || status.state === 'upToDate' || status.state === 'unavailable' || status.state === 'error')) {
    const releaseNotes = tftReleaseNotes(status.installedReleaseNotes);
    const key = `installed:${status.installedVersion}`;
    if (releaseNotes && validKey(key))
      return { kind: 'installed', key, hostVersion, version: status.installedVersion, releaseNotes };
  }
  if (pluginStatus !== 'ready' || status.independentUpdatesSupported !== true ||
      status.compatibleHostVersion !== hostVersion || !status.availableVersion ||
      (status.installedSource === 'signed' && status.availableVersion === status.installedVersion)) return null;
  const kind = status.state === 'available' ? 'available' : status.state === 'restartRequired' ? 'restartOwl' : null;
  if (!kind) return null;
  const version = status.availableVersion;
  const key = `${kind}:${hostVersion}:${version}`;
  return validKey(key) ? { kind, key, hostVersion, version, releaseNotes: tftReleaseNotes(status.releaseNotes) } : null;
}

/** Local presentation receipts, not update state. Only bounded version/scope
 * labels are retained; a receipt can neither enable Apply nor imply install.
 * Load lazily on a real notice so a missing Helper causes no storage work. */
export function createTftUpdateNoticeHistory(getStorage: () => NoticeStorage | undefined) {
  const native = new Set<string>();
  const data = new Map<string, DataRevision>();
  let loaded = false;
  const load = () => {
    if (loaded) return;
    loaded = true;
    try {
      const raw = getStorage()?.getItem(historyKey);
      if (!raw || raw.length > 8192) return;
      const saved = JSON.parse(raw);
      if (!saved || !Array.isArray(saved.native) || !Array.isArray(saved.data)) return;
      for (const key of saved.native.slice(-limit)) if (validKey(key)) native.add(key);
      for (const entry of saved.data.slice(-limit)) {
        const revision = readRevision(entry);
        if (!revision) continue;
        const scope = scopeOf(revision);
        if (revision.revision > (data.get(scope)?.revision ?? 0)) data.set(scope, revision);
      }
    } catch { /* Unavailable storage never disables in-session deduplication. */ }
  };
  const save = () => {
    try {
      getStorage()?.setItem(historyKey, JSON.stringify({ native: [...native], data: [...data.values()] }));
    } catch { /* The in-memory receipts remain valid for this session. */ }
  };
  return {
    claimNative(key: string) {
      if (!validKey(key)) return false;
      load();
      if (native.has(key)) return false;
      if (native.size >= limit) native.delete(native.values().next().value!);
      native.add(key);
      save();
      return true;
    },
    claimData(entry: unknown): DataRevision | null {
      const revision = readRevision(entry);
      if (!revision) return null;
      load();
      const scope = scopeOf(revision);
      if (revision.revision <= (data.get(scope)?.revision ?? 0)) return null;
      data.delete(scope);
      if (data.size >= limit) data.delete(data.keys().next().value!);
      data.set(scope, revision);
      save();
      return revision;
    },
  };
}
