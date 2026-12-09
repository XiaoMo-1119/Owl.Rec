import { useState } from 'react';
import { Minimize2, Power, X } from 'lucide-react';
import { useI18n } from '../i18n';

interface CloseConfirmModalProps {
  open: boolean;
  onCancel: () => void;
  onConfirm: (action: 'HideToTray' | 'ExitApp', remember: boolean) => void;
}

export function CloseConfirmModal({ open, onCancel, onConfirm }: CloseConfirmModalProps) {
  const { t } = useI18n();
  const [remember, setRemember] = useState(false);

  if (!open) return null;

  return (
    <div className="fixed inset-0 z-50 bg-black/65 backdrop-blur-sm flex items-center justify-center p-4">
      <div className="modal-enter dpm-glass-modal neon-edge-bottom neon-edge-bottom--indigo w-full max-w-md rounded-xl p-5 space-y-4">
        <div className="flex items-start justify-between gap-3">
          <div>
            <h3 className="text-sm font-bold text-white">{t('close.title')}</h3>
            <p className="text-xs text-[#9B9C9E] mt-1">{t('close.desc')}</p>
          </div>
          <button
            onClick={onCancel}
            className="btn-press p-1 rounded text-[#9B9C9E] hover:text-white hover:bg-white/[0.08] cursor-pointer"
          >
            <X className="w-4 h-4" />
          </button>
        </div>

        <label className="flex items-center gap-2.5 p-2.5 rounded-md bg-[#0A0D16]/75 border border-white/[0.09] text-xs text-[#E8E8E8] cursor-pointer">
          <input
            type="checkbox"
            checked={remember}
            onChange={(e) => setRemember(e.target.checked)}
            className="accent-[#A6B0F2]"
          />
          <span>{t('close.remember')}</span>
        </label>

        <div className="grid grid-cols-2 gap-2.5 pt-1">
          <button
            onClick={() => onConfirm('HideToTray', remember)}
            className="btn-press flex items-center justify-center gap-2 py-2.5 px-3 rounded-md bg-[#A6B0F2]/18 hover:bg-[#A6B0F2]/28 border border-[#A6B0F2]/45 text-white text-xs font-semibold cursor-pointer"
          >
            <Minimize2 className="w-3.5 h-3.5 text-[#A6B0F2]" />
            {t('close.hide')}
          </button>
          <button
            onClick={() => onConfirm('ExitApp', remember)}
            className="btn-press flex items-center justify-center gap-2 py-2.5 px-3 rounded-md bg-[#F03A38]/18 hover:bg-[#F03A38]/28 border border-[#F03A38]/45 text-[#FCA5A5] text-xs font-semibold cursor-pointer"
          >
            <Power className="w-3.5 h-3.5 text-[#F03A38]" />
            {t('close.exit')}
          </button>
        </div>
      </div>
    </div>
  );
}
