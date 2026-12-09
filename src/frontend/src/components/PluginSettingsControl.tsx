import { Suspense, useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { Settings, X } from 'lucide-react';
import { useI18n } from '../i18n';

type Props = {
  pluginName: string;
  icon?: ReactNode;
  disabled?: boolean;
  children: ReactNode;
};

// Host-owned contract for installed plugin cards: provide a name, mark and settings
// content. Optional/lazy content must not mount (or request its package) until opened.
export function PluginSettingsControl({ pluginName, icon, disabled = false, children }: Props) {
  const { t } = useI18n();
  const [open, setOpen] = useState(false);
  const trigger = useRef<HTMLButtonElement>(null);
  const dialog = useRef<HTMLDialogElement>(null);
  const backdropPress = useRef(false);
  const id = useId();
  const label = t('plugins.settingsFor', { name: pluginName });

  useEffect(() => {
    if (disabled) { setOpen(false); return; }
    if (!open) return;
    const modal = dialog.current;
    const button = trigger.current;
    if (!modal) return;
    modal.showModal();
    return () => {
      if (modal.open) modal.close();
      if (button?.isConnected && !button.disabled) button.focus({ preventScroll: true });
    };
  }, [open, disabled]);

  return <>
    <button ref={trigger} type="button" aria-label={label} data-owl-tip={label} aria-haspopup="dialog"
      aria-expanded={open && !disabled} aria-controls={open && !disabled ? id : undefined}
      disabled={disabled} onClick={() => setOpen(true)}
      className="btn-press inline-flex size-8 shrink-0 cursor-pointer items-center justify-center rounded-md border border-white/15 bg-white/[0.04] text-[#CDCECF] hover:bg-white/10 hover:text-white focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[#82DBF7] disabled:cursor-default disabled:opacity-45">
      <Settings aria-hidden="true" className="size-4" />
    </button>
    {open && !disabled && <dialog ref={dialog} id={id} aria-modal="true" aria-labelledby={id + '-heading'}
      className="dpm-glass-modal fixed inset-0 m-auto max-h-[calc(100dvh_-_2rem)] w-[min(46rem,calc(100%_-_2rem))] max-w-none flex-col overflow-hidden rounded-xl p-0 text-[#E8E8E8] shadow-2xl open:flex backdrop:bg-black/70 backdrop:backdrop-blur-sm"
      onCancel={event => { event.preventDefault(); setOpen(false); }}
      onPointerDown={event => { backdropPress.current = isBackdrop(event); }}
      onClick={event => {
        if (backdropPress.current && isBackdrop(event)) setOpen(false);
        backdropPress.current = false;
      }}
      onKeyDown={event => {
        // Let hotkey editors consume Escape / Tab before normal dialog navigation.
        if (event.key !== 'Tab' || event.defaultPrevented) return;
        const nodes = Array.from(event.currentTarget.querySelectorAll<HTMLElement>(
          'a[href], button, input, select, textarea, [tabindex]',
        )).filter(el => el.tabIndex >= 0 && !el.matches(':disabled') && el.getClientRects().length > 0);
        const first = nodes[0], last = nodes[nodes.length - 1];
        if (first && ((event.shiftKey && document.activeElement === first) || (!event.shiftKey && document.activeElement === last))) {
          event.preventDefault();
          (event.shiftKey ? last : first).focus();
        }
      }}>
      <header className="flex shrink-0 items-center justify-between gap-4 border-b border-white/10 px-5 py-4">
        <div className="flex min-w-0 items-center gap-3">
          {icon && <span aria-hidden="true" className="shrink-0">{icon}</span>}
          <div className="min-w-0">
            <div className="mb-0.5 text-[11px] font-semibold text-[#A6B0F2]">{t('plugins.settings')}</div>
            <h2 id={id + '-heading'} className="break-words text-lg font-bold leading-tight">{pluginName}</h2>
          </div>
        </div>
        <button type="button" autoFocus aria-label={t('plugins.closeSettings')} data-owl-tip={t('plugins.closeSettings')}
          onClick={() => setOpen(false)}
          className="btn-press grid size-8 shrink-0 cursor-pointer place-items-center rounded-md text-[#B6B8C5] hover:bg-white/10 hover:text-white focus-visible:outline-2 focus-visible:outline-[#82DBF7]">
          <X aria-hidden="true" className="size-4" />
        </button>
      </header>
      <div className="min-h-0 space-y-4 overflow-y-auto overscroll-contain p-4 sm:p-5">
        <Suspense fallback={<p role="status" className="text-xs text-[#CDCECF]">{t('plugins.loadingSettings')}</p>}>
          {children}
        </Suspense>
      </div>
    </dialog>}
  </>;
}

function isBackdrop(event: { currentTarget: HTMLDialogElement; target: EventTarget; clientX: number; clientY: number }) {
  if (event.target !== event.currentTarget) return false;
  const rect = event.currentTarget.getBoundingClientRect();
  return event.clientX < rect.left || event.clientX > rect.right || event.clientY < rect.top || event.clientY > rect.bottom;
}
