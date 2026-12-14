import { findDarktideClass, type DarktideClassId } from '../utils/characterPortraits';
import { DARKTIDE_CLASS_ICONS } from '../assets/darktideIcons';

const icons: Record<DarktideClassId, string> = DARKTIDE_CLASS_ICONS;

export function DarktideClassBadge({ name, label, className }: {
  name?: string | null;
  label: string;
  className: string;
}) {
  const role = findDarktideClass(name);
  if (!role) return null;
  return (
    <span
      className={className + ' flex items-center justify-center rounded bg-[#0D0F10] border border-white/10 text-[#C8D3CF]'}
      role="img"
      aria-label={label}
      data-darktide-class={role.id}
    >
      <img
        src={icons[role.id]}
        alt=""
        className="h-[78%] w-[78%] object-contain select-none pointer-events-none"
        draggable={false}
      />
    </span>
  );
}
