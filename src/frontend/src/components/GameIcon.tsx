import { useEffect, useState } from 'react';
import { Gamepad2, LayoutGrid } from 'lucide-react';

interface GameIconProps {
  gameId: string;
  size?: number;
  className?: string;
}

let mediaBaseUrl = '';
let iconVersion = 1;
const listeners = new Set<() => void>();

export function configureGameIconServer(url: string) {
  if (mediaBaseUrl !== url) {
    mediaBaseUrl = url;
    iconVersion++;
    for (const fn of listeners) fn();
  }
}

export function bumpGameIconVersion() {
  iconVersion++;
  for (const fn of listeners) fn();
}

export function GameIcon({ gameId, size = 15, className = '' }: GameIconProps) {
  const [tick, setTick] = useState(0);
  const [imgFailed, setImgFailed] = useState(false);

  useEffect(() => {
    const onBump = () => {
      setImgFailed(false);
      setTick((t) => t + 1);
    };
    listeners.add(onBump);
    return () => {
      listeners.delete(onBump);
    };
  }, []);

  if (gameId === 'all') {
    return <LayoutGrid size={size} className={`shrink-0 text-[#A6B0F2] ${className}`} />;
  }

  const canTryRealExeIcon = Boolean(mediaBaseUrl) && mediaBaseUrl !== 'http://127.0.0.1:0' && gameId !== 'generic';
  const realIconUrl = canTryRealExeIcon
    ? `${mediaBaseUrl}/game-icon/${encodeURIComponent(gameId)}?v=${iconVersion}_${tick}`
    : '';

  if (realIconUrl && !imgFailed) {
    return (
      <img
        src={realIconUrl}
        alt=""
        style={{ width: size, height: size }}
        className={`shrink-0 object-contain rounded-[3px] ${className}`}
        onError={() => setImgFailed(true)}
      />
    );
  }

  if (gameId === 'lol') {
    return (
      <span
        style={{ width: size, height: size }}
        className={`shrink-0 inline-flex items-center justify-center rounded-[3px] bg-[#0B1E33] border border-[#C89B3C]/70 ${className}`}
      >
        <svg viewBox="0 0 24 24" className="w-[78%] h-[78%]" fill="none">
          <path d="M7 4h4v12h7v4H7V4z" fill="#F0E6D2" />
          <path d="M6 4h5v1.5H6V4z" fill="#C89B3C" />
        </svg>
      </span>
    );
  }

  if (gameId === 'darktide') {
    return (
      <span
        style={{ width: size, height: size }}
        className={`shrink-0 inline-flex items-center justify-center rounded-[3px] bg-[#13191B] border border-[#4AC97E]/45 ${className}`}
      >
        <svg viewBox="0 0 24 24" className="w-[82%] h-[82%]" fill="none" stroke="#82DBF7" strokeWidth="1.9">
          <path d="M12 3v18M8 7l4-2 4 2M5 10l7 3 7-3M9 17h6" strokeLinecap="round" strokeLinejoin="round" />
        </svg>
      </span>
    );
  }

  return (
    <span
      style={{ width: size, height: size }}
      className={`shrink-0 inline-flex items-center justify-center rounded-[3px] bg-[#191C22] border border-white/[0.15] text-[#A6B0F2] ${className}`}
    >
      <Gamepad2 size={Math.max(10, Math.round(size * 0.72))} />
    </span>
  );
}
