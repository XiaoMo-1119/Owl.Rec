import { RefreshCw, Sparkles, X } from 'lucide-react';
import { useI18n } from '../i18n';

interface UpdateReadyModalProps {
  open: boolean;
  version: string;
  onLater: () => void;
  onRestartNow: () => void;
}

export function UpdateReadyModal({ open, version, onLater, onRestartNow }: UpdateReadyModalProps) {
  const { t } = useI18n();

  if (!open) return null;

  return (
    <div className="fixed inset-0 z-50 bg-black/65 backdrop-blur-sm flex items-center justify-center p-4">
      <div className="modal-enter dpm-glass-modal neon-edge-bottom neon-edge-bottom--win w-full max-w-md rounded-xl p-5 space-y-4">
        <div className="flex items-start justify-between gap-3">
          <div className="flex items-start gap-2.5">
            <div className="w-8 h-8 rounded-md bg-[#4AC97E]/15 border border-[#4AC97E]/40 flex items-center justify-center shrink-0 mt-0.5">
              <Sparkles className="w-4 h-4 text-[#4AC97E]" />
            </div>
            <div>
              <h3 className="text-sm font-bold text-white">{t('updateReady.title', { v: version })}</h3>
              <p className="text-xs text-[#9B9C9E] mt-1 leading-relaxed">{t('updateReady.desc')}</p>
            </div>
          </div>
          <button
            onClick={onLater}
            className="btn-press p-1 rounded text-[#9B9C9E] hover:text-white hover:bg-white/[0.08] cursor-pointer"
          >
            <X className="w-4 h-4" />
          </button>
        </div>

        <div className="flex items-center justify-end gap-2 pt-1">
          <button
            onClick={onLater}
            className="btn-press px-3 py-2 rounded-md bg-white/[0.06] hover:bg-white/[0.11] border border-white/[0.1] text-xs font-semibold text-[#CDCECF] cursor-pointer"
          >
            {t('updateReady.later')}
          </button>
          <button
            onClick={onRestartNow}
            className="btn-press dpm-gold-cta flex items-center gap-1.5 px-3.5 py-2 rounded-md text-xs font-bold cursor-pointer"
          >
            <RefreshCw className="w-3.5 h-3.5" />
            {t('updateReady.restartNow')}
          </button>
        </div>
      </div>
    </div>
  );
}
