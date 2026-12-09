import { useEffect, useId, useRef, useState } from 'react';
import { Keyboard, ScanSearch } from 'lucide-react';
import { api, bridge } from '../api/bridge';
import { useI18n } from '../i18n';
import type { TftPlannerPosition } from '../types/models';
import { capturePlannerShortcut } from './tftDesktopPlannerShortcut';

type Capture = { ready: boolean; timer: number; candidate?: { code: string; shortcut: string } };
type ShortcutIssue = 'invalid' | 'conflict' | 'unavailable' | 'saveFailed';

const plannerPositions = [
  { value: 'topLeft', corner: 'left-0.5 top-0.5' },
  { value: 'underOsd', corner: 'right-0.5 top-[5px]' },
  { value: 'bottomLeft', corner: 'bottom-0.5 left-0.5' },
  { value: 'bottomRight', corner: 'bottom-0.5 right-0.5' },
] as const;

export function TftDesktopCompanionSettings({ shortcut, onShortcut, position, onPosition }: {
  shortcut: string;
  onShortcut: (shortcut: string) => Promise<void>;
  position: TftPlannerPosition;
  onPosition: (position: TftPlannerPosition) => Promise<void>;
}) {
  const { t } = useI18n();
  const [state, setState] = useState<{ label: string; hint: string; shortcutConflict: boolean; canRegisterPlan?: boolean } | null>(null);
  const [failed, setFailed] = useState(false);
  const [listening, setListening] = useState(false);
  const [saving, setSaving] = useState(false);
  const [issue, setIssue] = useState<ShortcutIssue | null>(null);
  const capture = useRef<Capture | null>(null);
  const hintId = useId();
  const positionId = useId();
  const selectedPosition = plannerPositions.some(option => option.value === position) ? position : 'underOsd';

  const stop = () => {
    const session = capture.current;
    if (!session) return;
    capture.current = null;
    window.clearTimeout(session.timer);
    setListening(false);
    void api.setTftDesktopPlannerShortcutCapture(false).catch(() => {});
  };

  useEffect(() => {
    window.addEventListener('blur', stop);
    return () => {
      window.removeEventListener('blur', stop);
      if (!capture.current) return;
      window.clearTimeout(capture.current.timer);
      capture.current = null;
      void api.setTftDesktopPlannerShortcutCapture(false).catch(() => {});
    };
  }, []);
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

  const start = async () => {
    if (capture.current) { stop(); return; }
    setIssue(null);
    const session: Capture = { ready: false, timer: window.setTimeout(stop, 20000) };
    capture.current = session;
    setListening(true);
    const ready = await api.setTftDesktopPlannerShortcutCapture(true).catch(() => false);
    if (capture.current !== session) return;
    session.ready = !!ready;
    if (!ready) { stop(); setIssue('unavailable'); }
  };

  const save = async (value: string, from?: Capture) => {
    setIssue(null);
    setSaving(true);
    try {
      const validation = value ? await api.validateTftDesktopPlannerShortcut(value) : null;
      if (from && capture.current !== from) return;
      if (value && validation?.outcome !== 'accepted') { setIssue(validation?.outcome ?? 'unavailable'); return; }
      if (from) stop();
      await onShortcut(validation?.outcome === 'accepted' ? validation.shortcut : value);
    } catch {
      setIssue('saveFailed');
    } finally {
      setSaving(false);
    }
  };

  if (!state) return null;
  return (
    <section className="dpm-glass rounded-md p-5 space-y-3 text-xs">
      <div className="flex flex-wrap items-start justify-between gap-2">
        <div className="space-y-1">
          <h2 className="flex items-center gap-1.5 text-[11px] font-bold tracking-[0.08em] text-[#A6B0F2]">
            <ScanSearch aria-hidden="true" className="h-4 w-4" />{state.label}
          </h2>
          <p className="text-[11px] leading-relaxed text-[#CDCECF]">{state.hint}</p>
        </div>
        <div className="flex flex-wrap items-center gap-2">
        <button type="button"
          className="btn-press rounded-md border border-[#82DBF7]/35 bg-[#82DBF7]/[0.10] px-3 py-1.5 text-xs text-[#82DBF7] hover:bg-white/10"
          onClick={() => {
            setFailed(false);
            void api.openTftDesktopPlanner().then(ok => setFailed(!ok)).catch(() => setFailed(true));
          }}>
          {t('settings.tft.openCompanion')}
        </button>
        {state.canRegisterPlan && shortcut && (
          <button type="button"
            className="btn-press rounded-md border border-white/[0.12] px-3 py-1.5 text-xs text-[#D7DEF1] hover:bg-white/10 focus-visible:outline-[#82DBF7]"
            onClick={() => {
              setFailed(false);
              void api.registerTftDesktopPlannerCode().then(ok => setFailed(!ok)).catch(() => setFailed(true));
            }}>
            {t('settings.tft.registerCompanionCode')}
          </button>
        )}
        </div>
      </div>
      <div className="rounded-md border border-white/[0.08] bg-white/[0.02] px-3 py-2.5 space-y-1.5">
        <div className="flex flex-wrap items-center gap-x-2.5 gap-y-1.5">
          <span className="inline-flex items-center gap-2 text-[11px] text-[#E8E8E8]">
            <Keyboard aria-hidden="true" className="h-3.5 w-3.5 text-[#82DBF7]" />
            {t('settings.tft.companionShortcut')}
          </span>
          <button type="button" data-hotkey-capture="true" aria-pressed={listening} aria-describedby={hintId}
            aria-label={`${t('settings.tft.companionShortcut')}: ${shortcut ? shortcut.replaceAll('+', ' + ') : t('settings.tft.companionOff')}`}
            aria-disabled={saving && !listening} onClick={() => { if (!saving) void start(); }} onBlur={stop}
            onKeyDown={(event) => {
              const session = capture.current;
              if (!session) return;
              const result = capturePlannerShortcut(event.nativeEvent);
              if (result.kind === 'tab') { stop(); return; }
              event.preventDefault();
              event.stopPropagation();
              if (result.kind === 'cancel') { stop(); setIssue(null); return; }
              if (!session.ready || event.repeat || saving) return;
              if (result.kind === 'invalid') { session.candidate = undefined; setIssue('invalid'); }
              if (result.kind === 'key') { setIssue(null); session.candidate = { code: event.code, shortcut: result.shortcut }; }
            }}
            onKeyUp={(event) => {
              const session = capture.current;
              if (!session?.candidate || saving || session.candidate.code !== event.code) return;
              event.preventDefault();
              const { shortcut: candidate } = session.candidate;
              session.candidate = undefined;
              void save(candidate, session);
            }}
            className={`btn-press min-w-28 rounded border px-3 py-1.5 font-mono-stats outline-none focus-visible:ring-2 focus-visible:ring-[#82DBF7] focus-visible:ring-offset-2 focus-visible:ring-offset-[#0A0D16] ${
              listening ? 'border-[#FFD47D] bg-[#FFD47D] font-bold text-[#060708]' : 'border-white/[0.12] bg-[#101420] text-white hover:border-[#A6B0F2]/50'
            }`}>
            {listening ? t('settings.hotkeyPrompt') : shortcut ? <kbd>{shortcut.replaceAll('+', ' + ')}</kbd> : t('settings.tft.companionOff')}
          </button>
          <button type="button" disabled={!shortcut || saving} onClick={() => void save('')}
            className="btn-press rounded px-2 py-1.5 text-[#CDCECF] hover:bg-white/[0.08] focus-visible:outline-[#82DBF7] disabled:opacity-45">
            {t('settings.tft.companionOff')}
          </button>
          <button type="button" disabled={shortcut === 'F10' || saving} onClick={() => void save('F10')}
            className="btn-press rounded px-2 py-1.5 text-[#CDCECF] hover:bg-white/[0.08] focus-visible:outline-[#82DBF7] disabled:opacity-45">
            {t('settings.tft.companionReset')}
          </button>
        </div>
        <p id={hintId} className="text-[11px] leading-relaxed text-[#CDCECF]">{t(listening ? 'settings.tft.companionCaptureHint' : 'settings.tft.companionKeyHint')}</p>
        {issue && <p role="status" className="text-[11px] leading-relaxed text-[#FFD47D]">{t(`settings.tft.companion.${issue}`)}</p>}
      </div>
      <fieldset aria-describedby={positionId + '-hint'} data-testid="tft-planner-position"
        className="min-w-0 rounded-md border border-white/[0.08] bg-white/[0.02] px-3 pt-1.5 pb-2.5">
        <legend className="px-1 text-[11px] font-semibold text-[#E8E8E8]">{t('settings.tft.companionPosition')}</legend>
        <div className="grid max-w-[27rem] grid-cols-2 gap-1.5">
          {plannerPositions.map(option => (
            <label key={option.value} className="relative min-w-0 cursor-pointer">
              <input type="radio" className="peer sr-only" name={positionId} value={option.value}
                checked={selectedPosition === option.value}
                onChange={() => { void onPosition(option.value).catch(() => {}); }} />
              <span className="flex h-full min-w-0 items-center gap-2 rounded-md border border-white/[0.12] bg-[#101420] px-2 py-1.5 text-[11px] leading-tight text-[#CDCECF] hover:border-[#A6B0F2]/60 peer-checked:border-[#82DBF7]/60 peer-checked:bg-[#82DBF7]/[0.13] peer-checked:text-white peer-focus-visible:outline peer-focus-visible:outline-[#82DBF7]">
                <span aria-hidden="true" className="relative h-4 w-5 shrink-0 rounded-sm border border-current text-[#82DBF7]">
                  {option.value === 'underOsd' && <span className="absolute right-0.5 top-0.5 h-px w-2 rounded bg-current opacity-65" />}
                  <span className={`absolute h-1 w-2 rounded-[1px] bg-current ${option.corner}`} />
                </span>
                <span>{t(`settings.tft.companionPosition.${option.value}`)}</span>
              </span>
            </label>
          ))}
        </div>
        <p id={positionId + '-hint'} className="mt-1.5 text-[11px] leading-relaxed text-[#CDCECF]">
          {t('settings.tft.companionPositionHint')}
        </p>
      </fieldset>
      {shortcut && state.shortcutConflict && !listening && (
        <p role="status" className="text-[11px] text-[#FFD47D]">{t('settings.tft.companionConflict')}</p>
      )}
      {failed && <p role="alert" className="text-[11px] text-[#FF727C]">{t('settings.tft.companionFailed')}</p>}
    </section>
  );
}
