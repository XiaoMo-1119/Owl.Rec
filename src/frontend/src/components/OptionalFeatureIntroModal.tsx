import { useEffect, useId, useRef } from 'react';
import { Sparkles, X } from 'lucide-react';
import { useI18n } from '../i18n';
import type { IntroCopy } from '../utils/optionalFeatureIntro';

interface OptionalFeatureIntroModalProps {
  copy: IntroCopy;
  version: string;
  onDismiss: () => void;
}

export function OptionalFeatureIntroModal({ copy, version, onDismiss }: OptionalFeatureIntroModalProps) {
  const { t } = useI18n();
  const headingId = useId();
  const dialogRef = useRef<HTMLDialogElement>(null);
  const dismissLabel = t('featureIntro.dismiss');

  useEffect(() => {
    const dialog = dialogRef.current;
    if (!dialog) return;
    const priorFocus = document.activeElement;
    dialog.showModal();
    return () => {
      if (dialog.open) dialog.close();
      if (priorFocus instanceof HTMLElement && priorFocus.isConnected) priorFocus.focus({ preventScroll: true });
    };
  }, []);

  return (
    <dialog
      ref={dialogRef}
      aria-labelledby={headingId}
      className="dpm-glass-modal neon-edge-bottom neon-edge-bottom--indigo fixed inset-0 z-50 m-auto max-h-[calc(100dvh-2rem)] w-[calc(100%-2rem)] max-w-md overflow-y-auto rounded-xl p-5 text-[#E8E8E8] shadow-2xl backdrop:bg-black/65 backdrop:backdrop-blur-sm"
      onCancel={event => { event.preventDefault(); onDismiss(); }}
      onKeyDown={event => {
        if (event.key !== 'Tab') return;
        const buttons = Array.from(event.currentTarget.querySelectorAll<HTMLButtonElement>('button:not(:disabled)'));
        if (buttons.length === 0) return;
        const first = buttons[0];
        const last = buttons[buttons.length - 1];
        const active = document.activeElement;
        if ((!event.shiftKey && active === last) || (event.shiftKey && active === first)) {
          event.preventDefault();
          (event.shiftKey ? last : first).focus();
        }
      }}
    >
      <div className="flex items-start justify-between gap-3">
        <div className="flex items-start gap-2.5">
          <Sparkles aria-hidden="true" className="mt-0.5 size-4 shrink-0 text-[#A6B0F2]" />
          <div>
            <h2 id={headingId} className="text-sm font-bold text-white">{copy.title}</h2>
            <p className="mt-1 text-xs text-[#9B9C9E]">v{version}</p>
          </div>
        </div>
        <button type="button" onClick={onDismiss} aria-label={dismissLabel}
          className="btn-press grid size-8 shrink-0 cursor-pointer place-items-center rounded-md text-[#9B9C9E] hover:bg-white/10 hover:text-white focus-visible:outline focus-visible:outline-[#82DBF7]">
          <X aria-hidden="true" className="size-4" />
        </button>
      </div>
      <ul className="my-4 space-y-3">
        {copy.items.map(({ title, body }, index) => (
          <li key={title + '-' + index} className="border-t border-white/10 pt-3">
            <h3 className="text-xs font-semibold text-[#E8E8E8]">{title}</h3>
            <p className="mt-1 text-xs leading-relaxed text-[#CDCECF]">{body}</p>
          </li>
        ))}
      </ul>
      <div className="flex justify-end">
        <button type="button" onClick={onDismiss} autoFocus
          className="btn-press dpm-gold-cta cursor-pointer rounded-md px-3.5 py-2 text-xs font-semibold focus-visible:outline focus-visible:outline-[#82DBF7]">
          {dismissLabel}
        </button>
      </div>
    </dialog>
  );
}
