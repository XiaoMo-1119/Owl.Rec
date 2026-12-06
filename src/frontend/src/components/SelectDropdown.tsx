import { useEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { Check, ChevronDown } from 'lucide-react';

export interface SelectOption<T extends string | number> {
  value: T;
  label: string;
  sublabel?: string;
}

interface SelectDropdownProps<T extends string | number> {
  value: T;
  options: SelectOption<T>[];
  onChange: (value: T) => void;
  disabled?: boolean;
  className?: string;
  mono?: boolean;
}

interface PortalPos {
  top?: number;
  bottom?: number;
  left: number;
  width: number;
  openUpward: boolean;
}

export function SelectDropdown<T extends string | number>({
  value,
  options,
  onChange,
  disabled = false,
  className = '',
  mono = false,
}: SelectDropdownProps<T>) {
  const [open, setOpen] = useState(false);
  const [pos, setPos] = useState<PortalPos>({ left: 0, width: 160, openUpward: false });
  const buttonRef = useRef<HTMLButtonElement>(null);
  const menuRef = useRef<HTMLDivElement>(null);

  const selected = options.find((o) => o.value === value) ?? options[0];

  useEffect(() => {
    if (!open) return;

    const onMouseDown = (e: MouseEvent) => {
      const target = e.target as Node;
      if (buttonRef.current?.contains(target) || menuRef.current?.contains(target)) {
        return;
      }
      setOpen(false);
    };
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setOpen(false);
    };
    const onScrollOrResize = (e: Event) => {
      if (e.target instanceof Node && menuRef.current?.contains(e.target)) {
        return;
      }
      setOpen(false);
    };

    window.addEventListener('mousedown', onMouseDown);
    window.addEventListener('keydown', onKeyDown);
    window.addEventListener('scroll', onScrollOrResize, true);
    window.addEventListener('resize', onScrollOrResize);
    return () => {
      window.removeEventListener('mousedown', onMouseDown);
      window.removeEventListener('keydown', onKeyDown);
      window.removeEventListener('scroll', onScrollOrResize, true);
      window.removeEventListener('resize', onScrollOrResize);
    };
  }, [open]);

  const handleToggle = () => {
    if (disabled) return;
    if (!open && buttonRef.current) {
      const rect = buttonRef.current.getBoundingClientRect();
      const spaceBelow = window.innerHeight - rect.bottom;
      const openUpward = spaceBelow < 230 && rect.top > 230;
      const width = Math.max(rect.width, 120);
      const left = Math.max(8, Math.min(rect.left, window.innerWidth - width - 8));
      setPos(
        openUpward
          ? { bottom: window.innerHeight - rect.top + 6, left, width, openUpward: true }
          : { top: rect.bottom + 6, left, width, openUpward: false }
      );
    }
    setOpen((prev) => !prev);
  };

  return (
    <div className={`relative ${className}`}>
      <button
        ref={buttonRef}
        type="button"
        disabled={disabled}
        onClick={handleToggle}
        className={`btn-press w-full flex items-center justify-between gap-2 px-3 py-2 rounded-md bg-[#0A0D16]/85 hover:bg-[#0E1320]/95 backdrop-blur-md border text-xs text-left shadow-[inset_0_1px_0_rgba(255,255,255,0.08)] transition-colors ${
          open ? 'border-[#A6B0F2]/65 text-white' : 'border-white/[0.11] text-[#E8E8E8]'
        } ${disabled ? 'opacity-45 cursor-not-allowed' : 'cursor-pointer'} ${mono ? 'font-mono-stats' : ''}`}
      >
        <span className="truncate">{selected?.label ?? String(value)}</span>
        <ChevronDown
          className={`w-3.5 h-3.5 text-[#9B9C9E] shrink-0 transition-transform duration-150 ${
            open ? 'rotate-180 text-[#A6B0F2]' : ''
          }`}
        />
      </button>

      {open &&
        createPortal(
          <div
            ref={menuRef}
            style={{
              position: 'fixed',
              top: pos.top,
              bottom: pos.bottom,
              left: pos.left,
              width: pos.width,
              zIndex: 9999,
              transformOrigin: pos.openUpward ? 'bottom center' : 'top center',
            }}
            className="modal-enter dpm-glass-popover max-h-60 overflow-y-auto rounded-md py-1"
          >
            {options.map((opt) => {
              const active = opt.value === value;
              return (
                <button
                  key={String(opt.value)}
                  type="button"
                  onClick={() => {
                    onChange(opt.value);
                    setOpen(false);
                  }}
                  className={`w-full flex items-center justify-between gap-2 px-3 py-2 text-xs text-left transition-colors cursor-pointer ${
                    active
                      ? 'bg-[#A6B0F2]/18 text-white font-semibold'
                      : 'text-[#CDCECF] hover:bg-white/[0.07] hover:text-white'
                  } ${mono ? 'font-mono-stats' : ''}`}
                >
                  <span className="truncate">{opt.label}</span>
                  {active && <Check className="w-3.5 h-3.5 text-[#A6B0F2] shrink-0" />}
                </button>
              );
            })}
          </div>,
          document.body
        )}
    </div>
  );
}
