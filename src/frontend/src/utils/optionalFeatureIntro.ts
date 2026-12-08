import type { RecorderStatusSnapshot, TftPluginStatus } from '../types/models';

export interface IntroCopy {
  title: string;
  items: { title: string; body: string }[];
}

export interface FeatureIntro {
  id: string;
  locales: Partial<Record<'zh-TW' | 'zh-CN' | 'en', IntroCopy>>;
}

const progressKey = 'owlrec.optional-feature-intro.v1';
export interface IntroProgress {
  version: string;
  pending: boolean;
}

type IntroStore = Pick<Storage, 'getItem' | 'setItem'>;

function releaseVersion(raw?: string | null): string | null {
  const version = raw?.trim().match(/^v?(\d+)\.(\d+)\.(\d+)(?:\.(\d+))?(?:\+[\w.-]+)?$/i);
  if (!version) return null;
  const numbers = version.slice(1, 5).map(value => Number(value ?? 0));
  return numbers.every(Number.isSafeInteger) ? numbers.join('.') : null;
}

function isHigher(current: string, prior: string): boolean {
  const left = current.split('.').map(Number);
  const right = prior.split('.').map(Number);
  for (let i = 0; i < left.length; i++) {
    if (left[i] !== right[i]) return left[i] > right[i];
  }
  return false;
}

function save(storage: IntroStore | undefined, progress: IntroProgress): IntroProgress {
  try { storage?.setItem(progressKey, JSON.stringify(progress)); }
  catch { /* Keep the in-session dismissal even when storage is unavailable. */ }
  return progress;
}

export function observeInstalledUpgrade(
  storage: IntroStore | undefined,
  installedVersion: string,
  previousInstalledVersion: string | undefined,
  assistanceWasEnabled: boolean,
): IntroProgress | null {
  const current = releaseVersion(installedVersion);
  if (!current) return null;

  let previousProgress: IntroProgress | null = null;
  try {
    const raw = storage?.getItem(progressKey);
    if (raw) {
      const read = JSON.parse(raw) as IntroProgress;
      const savedVersion = typeof read?.version === 'string' ? releaseVersion(read.version) : null;
      if (savedVersion && typeof read.pending === 'boolean') previousProgress = { version: savedVersion, pending: read.pending };
    }
  } catch { /* No reliable baseline: the verified host's prior version may still be usable. */ }

  if (previousProgress?.version === current) return previousProgress;
  const prior = previousProgress?.version ?? releaseVersion(previousInstalledVersion);
  return save(storage, {
    version: current,
    pending: prior !== null && isHigher(current, prior) && assistanceWasEnabled,
  });
}

export function dismissInstalledIntro(storage: IntroStore | undefined, progress: IntroProgress): IntroProgress {
  return save(storage, { ...progress, pending: false });
}

type CaptureState = Pick<RecorderStatusSnapshot, 'state' | 'activeGameId' | 'activeGameName' | 'isManualRecording' | 'isSavingReplay'>;

export function mayShowTftIntro(
  progress: IntroProgress | null,
  pluginStatus: TftPluginStatus,
  enabled: boolean,
  recorder: CaptureState | null,
  visibleAndUnobstructed: boolean,
): boolean {
  return progress?.pending === true &&
    pluginStatus === 'ready' &&
    enabled &&
    visibleAndUnobstructed &&
    recorder?.state === 'Idle' &&
    recorder.activeGameId === '' &&
    recorder.activeGameName === '' &&
    !recorder.isManualRecording &&
    !recorder.isSavingReplay;
}

type UnknownObject = Record<string, unknown>;
const isObject = (value: unknown): value is UnknownObject =>
  typeof value === 'object' && value !== null && !Array.isArray(value);
const shortText = (value: unknown, limit: number): value is string =>
  typeof value === 'string' && value.trim().length > 0 && value.length <= limit;

export function parseFeatureIntro(raw: unknown): FeatureIntro | null {
  if (typeof raw !== 'string' || raw.length > 16384) return null;
  try {
    const entry: unknown = JSON.parse(raw);
    if (!isObject(entry) || !shortText(entry.id, 40) || !isObject(entry.locales)) return null;
    const locales: FeatureIntro['locales'] = {};
    for (const language of ['zh-TW', 'zh-CN', 'en'] as const) {
      const copy = entry.locales[language];
      if (!isObject(copy) || !shortText(copy.title, 100) || !Array.isArray(copy.items) ||
          copy.items.length === 0 || copy.items.length > 6) continue;
      const items = copy.items
        .filter((item): item is IntroCopy['items'][number] =>
          isObject(item) && shortText(item.title, 100) && shortText(item.body, 500))
        .map(({ title, body }) => ({ title, body }));
      if (items.length === copy.items.length) locales[language] = { title: copy.title, items };
    }
    return Object.keys(locales).length > 0 ? { id: entry.id, locales } : null;
  } catch { return null; }
}
