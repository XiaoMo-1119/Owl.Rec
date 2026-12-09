import { findDarktideClass, type DarktideClassId } from '../utils/characterPortraits';

// Owl.Rec vector emblems: original, single-color silhouettes sized for a Library tile.
const paths: Record<DarktideClassId, string> = {
  veteran: 'M3 5l5 3v3L3 8z M3 10l5 3v3l-5-3z M3 15l5 3v3l-5-3z M21 5l-5 3v3l5-3z M21 10l-5 3v3l5-3z M21 15l-5 3v3l5-3z M10 3h4v15l-2 3-2-3z',
  zealot: 'M13 2c1 4-2 5-2 8 2 0 3-2 3-4 4 3 6 6 6 9a8 8 0 0 1-16 0c0-4 2-6 5-9-1 4 0 5 1 6 0-4 2-5 3-10z M12 13c0 3-2 3-2 5a2 2 0 0 0 4 0c0-2-1-3-2-5z',
  psyker: 'M1 12c4-5 7-7 11-7s7 2 11 7c-4 5-7 7-11 7S5 17 1 12zm3 0c3 3 5 5 8 5s5-2 8-5c-3-3-5-5-8-5s-5 2-8 5z M12 8l3 4-3 4-3-4z M11 1h2v3h-2z M11 20h2v3h-2z',
  ogryn: 'M4 12V8a2 2 0 0 1 3-2V5a2 2 0 0 1 4-1 2 2 0 0 1 4 0 2 2 0 0 1 4 1v5h-6v2h6v4l-4 5H8l-4-4z M7 9v3h2V9z M11 7v5h2V7z M15 7v3h2V7z',
  adamant: 'M12 2l8 3v6c0 5-3 8-8 11-5-3-8-6-8-11V5z M12 5l-5 2v4c0 3 2 6 5 8 3-2 5-5 5-8V7z M8 10h8v2H8z M11 7h2v9h-2z',
  broker: 'M12 1l4 4-4 4-4-4z M4 7l4 3-4 3-3-3z M20 7l3 3-3 3-4-3z M6 12l6 5 6-5v4l-6 6-6-6z M11 10h2v3h-2z',
  cryptic: 'M10 2h4l1 3 3 1 3-1 2 4-2 2v2l2 2-2 4-3-1-3 1-1 3h-4l-1-3-3-1-3 1-2-4 2-2v-2L1 9l2-4 3 1 3-1z M12 6a6 6 0 1 0 0 12 6 6 0 0 0 0-12z M9 10h6v3h-2v3h-2v-3H9z',
  dauntless: 'M12 1c2 3 4 6 4 9 0 2-1 4-2 6 3-1 4-3 4-5-1-2-2-3-3-3 4-2 8 1 7 5-1 3-3 5-7 5v2h-2l-1 3-1-3H9v-2c-4 0-6-2-7-5-1-4 3-7 7-5-1 0-2 1-3 3 0 2 1 4 4 5-1-2-2-4-2-6 0-3 2-6 4-9z',
};

export function DarktideClassBadge({ name, label, className }: {
  name?: string | null;
  label: string;
  className: string;
}) {
  const role = findDarktideClass(name);
  if (!role) return null;
  return (
    <span className={className + ' flex items-center justify-center rounded bg-[#0D0F10] border border-white/10 text-[#C8D3CF]'}
      title={label} role="img" aria-label={label} data-darktide-class={role.id}>
      <svg viewBox="0 0 24 24" className="h-[58%] w-[58%]" fill="currentColor" aria-hidden="true">
        <path d={paths[role.id]} fillRule="evenodd" />
      </svg>
    </span>
  );
}
