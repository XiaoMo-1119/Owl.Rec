import { useEffect, useMemo, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { Check, ChevronDown, Search, X } from 'lucide-react';
import { useI18n } from '../i18n';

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
  searchable?: boolean;
  searchPlaceholder?: string;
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
  searchable,
  searchPlaceholder,
}: SelectDropdownProps<T>) {
  const { t } = useI18n();
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');
  const [pos, setPos] = useState<PortalPos>({ left: 0, width: 160, openUpward: false });
  const buttonRef = useRef<HTMLButtonElement>(null);
  const menuRef = useRef<HTMLDivElement>(null);
  const searchInputRef = useRef<HTMLInputElement>(null);

  const selected = options.find((o) => o.value === value) ?? options[0];
  const showSearch = searchable ?? options.length >= 6;

  const filteredOptions = useMemo(() => {
    if (!showSearch) return options;
    const q = query.trim().toLowerCase();
    if (!q) return options;
    return options.filter(
      (opt) =>
        opt.label.toLowerCase().includes(q) ||
        String(opt.value).toLowerCase().includes(q) ||
        (opt.sublabel?.toLowerCase().includes(q) ?? false)
    );
  }, [options, query, showSearch]);

  useEffect(() => {
    if (!open) {
      setQuery('');
      return;
    }

    if (showSearch) {
      window.setTimeout(() => searchInputRef.current?.focus(), 20);
    }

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
  }, [open, showSearch]);

  const handleToggle = () => {
    if (disabled) return;
    if (!open && buttonRef.current) {
      const rect = buttonRef.current.getBoundingClientRect();
      const spaceBelow = window.innerHeight - rect.bottom;
      const estimatedHeight = showSearch ? 290 : 240;
      const openUpward = spaceBelow < estimatedHeight && rect.top > estimatedHeight;
      const width = Math.max(rect.width, showSearch ? 180 : 120);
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
            className="modal-enter dpm-glass-popover rounded-md flex flex-col max-h-72 overflow-hidden"
          >
            {showSearch && (
              <div className="shrink-0 p-1.5 border-b border-white/[0.08] bg-[#090C14]/70">
                <div className="relative">
                  <Search className="w-3 h-3 text-[#686B6E] absolute left-2.5 top-1/2 -translate-y-1/2 pointer-events-none" />
                  <input
                    ref={searchInputRef}
                    type="text"
                    value={query}
                    onChange={(e) => setQuery(e.target.value)}
                    placeholder={searchPlaceholder ?? t('common.searchDropdown')}
                    className="w-full h-7 pl-7 pr-6 rounded bg-white/[0.05] border border-white/[0.09] focus:border-[#A6B0F2]/60 focus:outline-none text-[11px] text-white placeholder:text-[#686B6E]"
                  />
                  {query && (
                    <button
                      type="button"
                      onClick={() => setQuery('')}
                      className="absolute right-1.5 top-1/2 -translate-y-1/2 text-[#9B9C9E] hover:text-white cursor-pointer"
                    >
                      <X className="w-3 h-3" />
                    </button>
                  )}
                </div>
              </div>
            )}

            <div className="flex-1 overflow-y-auto py-1">
              {filteredOptions.length === 0 ? (
                <p className="px-3 py-3 text-center text-[11px] text-[#686B6E]">
                  {t('common.noResults')}
                </p>
              ) : (
                filteredOptions.map((opt) => {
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
                })
              )}
            </div>
          </div>,
          document.body
        )}
    </div>
  );
}
