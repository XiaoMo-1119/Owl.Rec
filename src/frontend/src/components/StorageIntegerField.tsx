import { useEffect, useRef, useState } from 'react';

interface Props {
  id: string;
  value: number;
  min: number;
  max: number;
  unit: string;
  onCommit: (n: number) => void;
}

/** Editing retention or disk limits must never persist a half-typed value. */
export function StorageIntegerField({ id, value, min, max, unit, onCommit }: Props) {
  const [draft, setDraft] = useState(String(value));
  const cancelOnBlur = useRef(false);
  useEffect(() => { setDraft(String(value)); }, [value]);

  return (
    <div className="flex items-center gap-2 shrink-0">
      <input
        id={id}
        type="text"
        inputMode="numeric"
        value={draft}
        aria-describedby={id + '-unit'}
        onChange={(e) => setDraft(e.currentTarget.value)}
        onKeyDown={(e) => {
          if (e.nativeEvent.isComposing) return;
          if (e.key === 'Escape' || e.key === 'Enter') {
            e.preventDefault();
            cancelOnBlur.current = e.key === 'Escape';
            e.currentTarget.blur();
          }
        }}
        onBlur={(e) => {
          const text = e.currentTarget.value.trim();
          const n = Number(text);
          const next = !cancelOnBlur.current && /^\d+$/.test(text) && Number.isSafeInteger(n)
            ? Math.max(min, Math.min(max, n)) : value;
          cancelOnBlur.current = false;
          setDraft(String(next));
          if (next !== value) onCommit(next);
        }}
        className="w-20 px-2.5 py-1.5 rounded-md bg-[#101420] border border-white/[0.12] focus:border-[#82DBF7]/60 focus:outline-none text-center font-mono-stats font-bold text-[#82DBF7]"
      />
      <span id={id + '-unit'} className="text-[#9B9C9E]">{unit}</span>
    </div>
  );
}
