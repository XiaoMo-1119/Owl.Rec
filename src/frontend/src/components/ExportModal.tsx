import { CheckCircle2, Copy, Loader2, X } from 'lucide-react';
import { formatBytes } from '../api/bridge';
import type { ClipRecord } from '../types/models';

interface ExportModalProps {
  open: boolean;
  title: string;
  progress: number;
  exportedClip: ClipRecord | null;
  error: string | null;
  onCopyExported: (clipId: string) => void;
  onClose: () => void;
}

export function ExportModal({
  open,
  title,
  progress,
  exportedClip,
  error,
  onCopyExported,
  onClose,
}: ExportModalProps) {
  if (!open) return null;

  return (
    <div className="fixed inset-0 z-50 bg-black/60 backdrop-blur-sm flex items-center justify-center p-4">
      <div className="modal-enter dpm-glass-modal neon-edge-bottom neon-edge-bottom--gold w-full max-w-md rounded-xl p-5 space-y-4">
        <div className="flex items-center justify-between">
          <h3 className="text-sm font-bold text-white">{title}</h3>
          {(exportedClip || error) && (
            <button
              onClick={onClose}
              className="btn-press p-1 rounded hover:bg-white/[0.08] text-[#9B9C9E] hover:text-white cursor-pointer"
            >
              <X className="w-4 h-4" />
            </button>
          )}
        </div>

        {!exportedClip && !error && (
          <div className="space-y-3">
            <div className="flex items-center gap-2.5 text-xs text-[#E8E8E8]">
              <Loader2 className="w-4 h-4 text-[#FFD47D] animate-spin" />
              <span>正在處理影片...</span>
              <span className="ml-auto font-mono-stats text-[#82DBF7]">{Math.round(progress)}%</span>
            </div>
            <div className="h-1.5 rounded-full bg-white/[0.08] overflow-hidden">
              <div
                className="h-full bg-[#FFD47D] transition-[width] duration-200"
                style={{ width: `${Math.max(4, progress)}%` }}
              />
            </div>
          </div>
        )}

        {error && (
          <div className="p-3 rounded-md bg-[#F03A38]/12 border border-[#F03A38]/35 text-xs text-[#FCA5A5]">
            匯出失敗：{error}
          </div>
        )}

        {exportedClip && (
          <div className="space-y-3">
            <div className="p-3 rounded-md bg-[#4AC97E]/10 border border-[#4AC97E]/30 flex items-center gap-3">
              <CheckCircle2 className="w-5 h-5 text-[#4AC97E] shrink-0" />
              <div className="min-w-0">
                <p className="text-xs font-semibold text-white truncate">{exportedClip.title}</p>
                <p className="text-[11px] font-mono-stats text-[#4AC97E]">
                  檔案大小：{formatBytes(exportedClip.fileSizeBytes)}
                </p>
              </div>
            </div>

            <div className="flex items-center gap-2">
              <button
                onClick={() => onCopyExported(exportedClip.id)}
                className="btn-press dpm-gold-cta flex-1 flex items-center justify-center gap-1.5 py-2 px-3 rounded-md text-xs font-bold cursor-pointer"
              >
                <Copy className="w-3.5 h-3.5" />
                複製檔案（貼上 Discord）
              </button>
              <button
                onClick={onClose}
                className="btn-press py-2 px-3 rounded-md bg-white/[0.06] hover:bg-white/[0.1] border border-white/[0.08] text-[#E8E8E8] text-xs font-semibold cursor-pointer"
              >
                完成
              </button>
            </div>
          </div>
        )}
      </div>
    </div>
  );
}
