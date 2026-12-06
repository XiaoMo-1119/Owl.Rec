import { useEffect, useId, useRef } from 'react';
import { createPortal } from 'react-dom';
import { AlertTriangle, Trash2, X } from 'lucide-react';

interface FavoriteDeleteConfirmModalProps {
  open: boolean;
  title: string;
  message: string;
  confirmLabel: string;
  cancelLabel: string;
  busy?: boolean;
  onCancel: () => void;
  onConfirm: () => void;
}

export function FavoriteDeleteConfirmModal({
  open,
  title,
  message,
  confirmLabel,
  cancelLabel,
  busy = false,
  onCancel,
  onConfirm,
}: FavoriteDeleteConfirmModalProps) {
  const titleId = useId();
  const dialogRef = useRef<HTMLDivElement>(null);
  const cancelBtnRef = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    if (!open) return;

    const prevFocused = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    window.setTimeout(() => cancelBtnRef.current?.focus(), 0);

    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && !busy) {
        e.preventDefault();
        onCancel();
        return;
      }

      if (e.key === 'Tab' && dialogRef.current) {
        const focusable = Array.from(
          dialogRef.current.querySelectorAll<HTMLElement>(
            'button:not([disabled]), [tabindex]:not([tabindex="-1"])'
          )
        );
        if (focusable.length === 0) return;
        const first = focusable[0];
        const last = focusable[focusable.length - 1];
        if (e.shiftKey && document.activeElement === first) {
          e.preventDefault();
          last.focus();
        } else if (!e.shiftKey && document.activeElement === last) {
          e.preventDefault();
          first.focus();
        }
      }
    };

    window.addEventListener('keydown', onKeyDown, true);
    return () => {
      window.removeEventListener('keydown', onKeyDown, true);
      prevFocused?.focus?.();
    };
  }, [open, busy, onCancel]);

  if (!open) return null;

  return createPortal(
    <div
      className="fixed inset-0 z-[9999] bg-black/70 backdrop-blur-sm flex items-center justify-center p-4"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget && !busy) {
          onCancel();
        }
      }}
    >
      <div
        ref={dialogRef}
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        className="modal-enter dpm-glass-modal neon-edge-bottom neon-edge-bottom--loss w-full max-w-md rounded-xl p-5 space-y-4 text-xs"
      >
        <div className="flex items-start justify-between gap-3">
          <div className="flex items-center gap-2.5 text-[#FCA5A5]">
            <div className="w-8 h-8 rounded-lg bg-[#F03A38]/15 border border-[#F03A38]/40 flex items-center justify-center shrink-0">
              <AlertTriangle className="w-4 h-4 text-[#F03A38]" />
            </div>
            <h3 id={titleId} className="text-sm font-bold text-white">
              {title}
            </h3>
          </div>
          <button
            type="button"
            onClick={onCancel}
            disabled={busy}
            className="btn-press p-1 rounded text-[#9B9C9E] hover:text-white hover:bg-white/[0.08] cursor-pointer disabled:opacity-40"
          >
            <X className="w-4 h-4" />
          </button>
        </div>

        <p className="text-[#CDCECF] leading-relaxed bg-[#0A0D16]/75 border border-white/[0.08] rounded-lg p-3.5">
          {message}
        </p>

        <div className="flex items-center justify-end gap-2 pt-1">
          <button
            ref={cancelBtnRef}
            type="button"
            onClick={onCancel}
            disabled={busy}
            className="btn-press px-3.5 py-1.5 rounded-md bg-white/[0.06] hover:bg-white/[0.12] border border-white/[0.1] text-[#E8E8E8] font-semibold cursor-pointer disabled:opacity-45"
          >
            {cancelLabel}
          </button>
          <button
            type="button"
            onClick={onConfirm}
            disabled={busy}
            className="btn-press inline-flex items-center gap-1.5 px-4 py-1.5 rounded-md bg-[#F03A38] hover:bg-[#DC2626] text-white font-bold shadow-[0_0_16px_rgba(240,58,56,0.35)] disabled:opacity-50 cursor-pointer"
          >
            <Trash2 className="w-3.5 h-3.5" />
            {confirmLabel}
          </button>
        </div>
      </div>
    </div>,
    document.body
  );
}
