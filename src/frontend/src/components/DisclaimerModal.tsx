import { useEffect, useState } from 'react';
import { ShieldCheck, Check, LogOut, X } from 'lucide-react';
import { useI18n } from '../i18n';

interface DisclaimerModalProps {
  open: boolean;
  mode: 'accept' | 'view';
  onAccept?: () => void;
  onDecline?: () => void;
  onClose?: () => void;
}

export function DisclaimerModal({
  open,
  mode,
  onAccept,
  onDecline,
  onClose,
}: DisclaimerModalProps) {
  const { t } = useI18n();
  const [checked, setChecked] = useState(false);

  useEffect(() => {
    if (open) {
      setChecked(false);
    }
  }, [open]);

  useEffect(() => {
    if (!open || mode !== 'view') return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose?.();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [open, mode, onClose]);

  if (!open) return null;

  const clauses = [
    { title: t('disclaimer.s1.title'), body: t('disclaimer.s1.body'), highlight: false },
    { title: t('disclaimer.s2.title'), body: t('disclaimer.s2.body'), highlight: false },
    { title: t('disclaimer.s3.title'), body: t('disclaimer.s3.body'), highlight: false },
    { title: t('disclaimer.s4.title'), body: t('disclaimer.s4.body'), highlight: false },
    { title: t('disclaimer.s5.title'), body: t('disclaimer.s5.body'), highlight: false },
    { title: t('disclaimer.s6.title'), body: t('disclaimer.s6.body'), highlight: true },
  ];

  return (
    <div
      onClick={() => {
        if (mode === 'view') onClose?.();
      }}
      className="fixed inset-0 z-[70] bg-black/75 backdrop-blur-md flex items-center justify-center p-4"
    >
      <div
        onClick={(e) => e.stopPropagation()}
        className="modal-enter dpm-glass-modal neon-edge-bottom neon-edge-bottom--indigo w-full max-w-xl rounded-xl p-6 flex flex-col gap-4 max-h-[88vh]"
      >
        {/* Header */}
        <div className="shrink-0 flex items-start justify-between gap-3 border-b border-white/[0.08] pb-3.5">
          <div className="flex items-center gap-3">
            <div className="w-10 h-10 rounded-lg bg-[#A6B0F2]/16 border border-[#A6B0F2]/40 flex items-center justify-center shrink-0">
              <ShieldCheck className="w-5 h-5 text-[#A6B0F2]" />
            </div>
            <div>
              <h2 className="text-sm font-bold text-white flex items-center gap-2">
                <span>Owl.Rec</span>
                <span className="text-[#686B6E]">·</span>
                <span>{t('disclaimer.title')}</span>
              </h2>
              <p className="text-xs text-[#9B9C9E] mt-0.5">{t('disclaimer.subtitle')}</p>
            </div>
          </div>

          {mode === 'view' && (
            <button
              type="button"
              onClick={onClose}
              className="btn-press p-1 rounded text-[#9B9C9E] hover:text-white hover:bg-white/[0.08] cursor-pointer"
            >
              <X className="w-4 h-4" />
            </button>
          )}
        </div>

        {/* Scrollable Clauses */}
        <div className="flex-1 min-h-0 overflow-y-auto pr-1 space-y-2.5 text-xs">
          {clauses.map((c, idx) => (
            <div
              key={idx}
              className={`p-3.5 rounded-lg space-y-1 border ${
                c.highlight
                  ? 'bg-[#FFD47D]/[0.08] border-[#FFD47D]/35'
                  : 'bg-[#0A0D16]/75 border-white/[0.08]'
              }`}
            >
              <p className={`font-bold ${c.highlight ? 'text-[#FFD47D]' : 'text-[#82DBF7]'}`}>{c.title}</p>
              <p className={`leading-relaxed ${c.highlight ? 'text-[#FEF3C7]' : 'text-[#CDCECF]'}`}>{c.body}</p>
            </div>
          ))}
        </div>

        {/* Footer Actions */}
        {mode === 'accept' ? (
          <div className="shrink-0 space-y-3 pt-2 border-t border-white/[0.08]">
            <label className="flex items-start gap-2.5 text-xs text-[#E8E8E8] cursor-pointer select-none">
              <input
                type="checkbox"
                checked={checked}
                onChange={(e) => setChecked(e.target.checked)}
                className="w-4 h-4 mt-0.5 accent-[#A6B0F2] shrink-0 cursor-pointer"
              />
              <span className="leading-relaxed">{t('disclaimer.agreeCheckbox')}</span>
            </label>

            <div className="flex items-center justify-end gap-2.5">
              <button
                type="button"
                onClick={onDecline}
                className="btn-press inline-flex items-center gap-1.5 px-3.5 py-2 rounded-md bg-white/[0.05] hover:bg-[#F03A38]/15 border border-white/[0.1] hover:border-[#F03A38]/40 text-xs font-semibold text-[#CDCECF] hover:text-[#FCA5A5] cursor-pointer"
              >
                <LogOut className="w-3.5 h-3.5" />
                {t('disclaimer.declineBtn')}
              </button>
              <button
                type="button"
                disabled={!checked}
                onClick={onAccept}
                className="btn-press inline-flex items-center gap-1.5 px-4 py-2 rounded-md bg-gradient-to-r from-[#6366F1] to-[#8B5CF6] hover:brightness-110 disabled:opacity-40 disabled:cursor-not-allowed text-xs font-bold text-white shadow-[0_6px_20px_rgba(99,102,241,0.4)] cursor-pointer"
              >
                <Check className="w-3.5 h-3.5 stroke-[2.5]" />
                {t('disclaimer.acceptBtn')}
              </button>
            </div>
          </div>
        ) : (
          <div className="shrink-0 flex justify-end pt-2 border-t border-white/[0.08]">
            <button
              type="button"
              onClick={onClose}
              className="btn-press px-4 py-1.5 rounded-md bg-white/[0.08] hover:bg-white/[0.14] border border-white/[0.12] text-xs font-semibold text-white cursor-pointer"
            >
              {t('disclaimer.closeBtn')}
            </button>
          </div>
        )}
      </div>
    </div>
  );
}
