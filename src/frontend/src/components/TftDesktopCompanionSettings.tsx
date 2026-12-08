import { useEffect, useState } from 'react';
import { Keyboard, Puzzle } from 'lucide-react';
import { api, bridge } from '../api/bridge';
import { useI18n } from '../i18n';
import { SelectDropdown } from './SelectDropdown';

export function TftDesktopCompanionSettings({ shortcut, onShortcut }: {
  shortcut: string;
  onShortcut: (shortcut: string) => Promise<void>;
}) {
  const { t } = useI18n();
  const [state, setState] = useState<{ label: string; hint: string; shortcutConflict: boolean } | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    let current = true;
    let request = 0;
    const load = () => {
      const id = ++request;
      void api.getTftDesktopPlannerStatus().then((value) => {
        if (current && request === id) setState(value);
      }).catch(() => {
        if (current && request === id) setState(null);
      });
    };
    load();
    const off = bridge.on('settings:updated', load);
    const offPlugin = bridge.on('tft-augments:statusChanged', load);
    return () => { current = false; off(); offPlugin(); };
  }, [shortcut]);

  if (!state) return null;
  return (
    <section className="dpm-glass rounded-md p-5 space-y-3 text-xs">
      <div className="flex flex-wrap items-start justify-between gap-2">
        <div className="space-y-1">
          <h2 className="flex items-center gap-1.5 text-[11px] font-bold tracking-[0.08em] text-[#A6B0F2]">
            <Puzzle aria-hidden="true" className="h-4 w-4" />{state.label}
          </h2>
          <p className="text-[11px] leading-relaxed text-[#CDCECF]">{state.hint}</p>
        </div>
        <button type="button"
          className="btn-press rounded-md border border-[#82DBF7]/35 bg-[#82DBF7]/[0.10] px-3 py-1.5 text-xs text-[#82DBF7] hover:bg-white/10"
          onClick={() => {
            setFailed(false);
            void api.openTftDesktopPlanner().then(ok => setFailed(!ok)).catch(() => setFailed(true));
          }}>
          {t('settings.tft.openCompanion')}
        </button>
      </div>
      <div className="flex flex-wrap items-center gap-2 rounded-md border border-white/[0.08] bg-white/[0.02] px-3 py-2">
        <Keyboard aria-hidden="true" className="h-3.5 w-3.5 text-[#82DBF7]" />
        <span className="text-[11px] text-[#E8E8E8]">{t('settings.tft.companionShortcut')}</span>
        <SelectDropdown value={shortcut} className="w-40" options={[
          { value: '', label: t('settings.tft.companionOff') },
          { value: 'F10', label: 'F10' },
          { value: 'F7', label: 'F7' },
          { value: 'F8', label: 'F8' },
          { value: 'F9', label: 'F9' },
          { value: 'F11', label: 'F11' },
          { value: 'Ctrl+Shift+F9', label: 'Ctrl + Shift + F9' },
          { value: 'Ctrl+Shift+F10', label: 'Ctrl + Shift + F10' },
          { value: 'Ctrl+Shift+F11', label: 'Ctrl + Shift + F11' },
        ]} onChange={next => void onShortcut(next)} />
      </div>
      {shortcut && state.shortcutConflict && (
        <p role="status" className="text-[11px] text-[#FFD47D]">{t('settings.tft.companionConflict')}</p>
      )}
      {failed && <p role="alert" className="text-[11px] text-[#FF727C]">{t('settings.tft.companionFailed')}</p>}
    </section>
  );
}
