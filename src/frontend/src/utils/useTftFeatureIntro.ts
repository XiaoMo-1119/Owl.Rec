import { useCallback, useEffect, useState } from 'react';
import { api } from '../api/bridge';
import type { AppLanguage, RecorderStatusSnapshot, TftPluginStatus } from '../types/models';
import {
  dismissInstalledIntro,
  mayShowTftIntro,
  observeInstalledUpgrade,
  parseFeatureIntro,
  type FeatureIntro,
  type IntroProgress,
} from './optionalFeatureIntro';

function getStore() {
  try { return window.localStorage; } catch { return undefined; }
}

const foreground = () => document.visibilityState === 'visible' && document.hasFocus();

export function useTftFeatureIntro({
  pluginStatus, enabled, recorder, unobstructed, language,
}: {
  pluginStatus: TftPluginStatus;
  enabled: boolean;
  recorder: RecorderStatusSnapshot | null;
  unobstructed: boolean;
  language?: AppLanguage;
}) {
  const [progress, setProgress] = useState<IntroProgress | null>(null);
  const [displayVersion, setDisplayVersion] = useState('');
  const [visible, setVisible] = useState(foreground);
  const [intro, setIntro] = useState<{ version: string; descriptor: FeatureIntro } | null>(null);

  const observeBoot = useCallback((version: string, previous: string | undefined, enabledOnStartup: boolean) => {
    setDisplayVersion(version);
    setProgress(observeInstalledUpgrade(getStore(), version, previous, enabledOnStartup));
  }, []);

  useEffect(() => {
    const update = () => setVisible(foreground());
    update();
    document.addEventListener('visibilitychange', update);
    window.addEventListener('focus', update);
    window.addEventListener('blur', update);
    return () => {
      document.removeEventListener('visibilitychange', update);
      window.removeEventListener('focus', update);
      window.removeEventListener('blur', update);
    };
  }, []);

  const canOpen = mayShowTftIntro(progress, pluginStatus, enabled, recorder, visible && unobstructed);
  const installVersion = progress?.version;
  useEffect(() => {
    if (!canOpen || !installVersion) {
      setIntro(null);
      return;
    }
    let live = true;
    // Let startup and the native recorder finish publishing state. A change to
    // recording or install availability cancels the request/response.
    const timer = window.setTimeout(() => {
      void api.getTftFeatureIntro()
        .then(raw => {
          if (!live) return;
          const descriptor = parseFeatureIntro(raw);
          if (descriptor?.id === 'tft') setIntro({ version: installVersion, descriptor });
        })
        .catch(() => { /* A legacy/unavailable plugin has no introduction. */ });
    }, 450);
    return () => { live = false; window.clearTimeout(timer); };
  }, [canOpen, installVersion]);

  const dismiss = useCallback(() => {
    if (progress) setProgress(dismissInstalledIntro(getStore(), progress));
  }, [progress]);

  const localized = canOpen && intro?.version === installVersion
    ? intro?.descriptor.locales[language ?? 'en'] ?? intro?.descriptor.locales.en ?? null
    : null;

  return { observeBoot, dismiss, localized, displayVersion };
}
