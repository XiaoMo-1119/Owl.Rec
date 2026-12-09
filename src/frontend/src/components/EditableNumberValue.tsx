import { useEffect, useRef, useState } from 'react';
import { useI18n } from '../i18n';

interface EditableNumberValueProps {
  value: number;
  min: number;
  max: number;
  decimals?: number;
  suffix?: string;
  disabled?: boolean;
  className?: string;
  inputClassName?: string;
  onCommit: (nextValue: number) => void;
}

export function EditableNumberValue({
  value,
  min,
  max,
  decimals = 0,
  suffix = '',
  disabled = false,
  className = '',
  inputClassName = 'w-14',
  onCommit,
}: EditableNumberValueProps) {
  const { t } = useI18n();
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState('');
  const inputRef = useRef<HTMLInputElement>(null);

  const formatted = decimals > 0 ? value.toFixed(decimals) : String(Math.round(value));

  useEffect(() => {
    if (!editing) return;
    const id = window.setTimeout(() => {
      inputRef.current?.focus();
      inputRef.current?.select();
    }, 0);
    return () => window.clearTimeout(id);
  }, [editing]);

  const commit = () => {
    setEditing(false);
    const parsed = Number(draft.trim());
    if (!Number.isFinite(parsed)) return;
    const clamped = Math.min(max, Math.max(min, parsed));
    const factor = Math.pow(10, decimals);
    const rounded = Math.round(clamped * factor) / factor;
    if (rounded !== value) {
      onCommit(rounded);
    }
  };

  if (editing && !disabled) {
    return (
      <span
        className="inline-flex items-center gap-0.5 shrink-0"
        onClick={(e) => e.stopPropagation()}
      >
        <input
          ref={inputRef}
          type="text"
          inputMode="decimal"
          value={draft}
          onChange={(e) => setDraft(e.target.value)}
          onBlur={commit}
          onKeyDown={(e) => {
            if (e.key === 'Enter') {
              e.preventDefault();
              commit();
            } else if (e.key === 'Escape') {
              e.preventDefault();
              setEditing(false);
            }
          }}
          className={`${inputClassName} px-1.5 py-0.5 rounded bg-[#141926] border border-[#A6B0F2]/80 text-white font-mono-stats tabular-nums text-right text-xs outline-none shadow-[0_0_8px_rgba(166,176,242,0.3)]`}
        />
        {suffix ? <span className="font-mono-stats text-xs opacity-80">{suffix}</span> : null}
      </span>
    );
  }

  return (
    <button
      type="button"
      disabled={disabled}
      data-owl-tip={disabled ? undefined : t('common.clickToEditNumber')} aria-label={disabled ? undefined : t('common.clickToEditNumber')}
      onClick={(e) => {
        e.preventDefault();
        e.stopPropagation();
        if (disabled) return;
        setDraft(formatted);
        setEditing(true);
      }}
      className={`font-mono-stats tabular-nums rounded px-1 -mx-1 border border-transparent hover:border-white/25 hover:bg-white/[0.06] transition-colors cursor-text disabled:cursor-not-allowed disabled:opacity-50 ${className}`}
    >
      {formatted}
      {suffix}
    </button>
  );
}
