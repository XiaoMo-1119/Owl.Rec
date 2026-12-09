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

// The plugin always uses the bundled mark: TFT shares a desktop executable with League.
export function TftGameMark({ size = 15, className = '' }: Pick<GameIconProps, 'size' | 'className'>) {
  return (
    <span
      aria-hidden="true"
      data-game-mark="tft"
      style={{ width: size, height: size }}
      className={`shrink-0 inline-flex items-center justify-center rounded-[3px] bg-[#1D160B] border border-[#FFD47D]/65 ${className}`}
    >
      <svg viewBox="0 0 24 24" className="w-[78%] h-[78%]" fill="none">
        <path d="M5 6h14v3.2h-5.3V19h-3.4V9.2H5V6z" fill="#FFD47D" />
      </svg>
    </span>
  );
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

  if (gameId === 'tft') {
    return <TftGameMark size={size} className={className} />;
  }

  if (gameId === 'riot_valorant') {
    return (
      <span
        style={{ width: size, height: size }}
        className={`shrink-0 inline-flex items-center justify-center rounded-[3px] bg-[#210D14] border border-[#F03A38]/65 ${className}`}
      >
        <svg viewBox="0 0 24 24" className="w-[80%] h-[80%]" fill="none">
          <path d="M4 6l6.5 9.5H6.8L4 11.4V6zm16 0v5.5L13.6 19h-3.7L20 6z" fill="#FF6B6B" />
        </svg>
      </span>
    );
  }

  if (gameId === 'riot_lor') {
    return (
      <span
        style={{ width: size, height: size }}
        className={`shrink-0 inline-flex items-center justify-center rounded-[3px] bg-[#0F1B2E] border border-[#82DBF7]/60 ${className}`}
      >
        <svg viewBox="0 0 24 24" className="w-[80%] h-[80%]" fill="none">
          <path d="M12 3l6.5 9-6.5 9-6.5-9L12 3z" stroke="#82DBF7" strokeWidth="1.8" fill="#182C46" />
          <path d="M12 7.5l2.8 4.5-2.8 4.5-2.8-4.5L12 7.5z" fill="#FFD47D" />
        </svg>
      </span>
    );
  }

  if (gameId === 'apex_legends') {
    return (
      <span
        style={{ width: size, height: size }}
        className={`shrink-0 inline-flex items-center justify-center rounded-[3px] bg-[#240D10] border border-[#EF4444]/65 ${className}`}
      >
        <svg viewBox="0 0 24 24" className="w-[80%] h-[80%]" fill="none">
          <path d="M12 4L4.5 19h3.4l4.1-8.4L16.1 19h3.4L12 4z" fill="#F87171" />
          <path d="M9.5 15.5h5L12 19l-2.5-3.5z" fill="#FCA5A5" />
        </svg>
      </span>
    );
  }

  if (gameId === 'overwatch2') {
    return (
      <span
        style={{ width: size, height: size }}
        className={`shrink-0 inline-flex items-center justify-center rounded-[3px] bg-[#1E1912] border border-[#FB923C]/65 ${className}`}
      >
        <svg viewBox="0 0 24 24" className="w-[80%] h-[80%]" fill="none">
          <path d="M6.2 8.2A7.5 7.5 0 0 1 17.8 8.2" stroke="#FB923C" strokeWidth="2.3" strokeLinecap="round" />
          <path d="M6 9.8a7.5 7.5 0 1 0 12 0l-3.4 4.2-2.6-3.1-2.6 3.1L6 9.8z" stroke="#E5E7EB" strokeWidth="1.8" strokeLinejoin="round" />
        </svg>
      </span>
    );
  }

  if (gameId === 'cs2') {
    return (
      <span
        style={{ width: size, height: size }}
        className={`shrink-0 inline-flex items-center justify-center rounded-[3px] bg-[#1D1508] border border-[#F59E0B]/70 ${className}`}
      >
        <svg viewBox="0 0 24 24" className="w-[82%] h-[82%]" fill="none">
          <path d="M4 16l4.5-9.5h4l-2 4.5h3.5L17 7h3v10h-2.5v-4.5L14 17H9.5l1.8-4.2H7.8L6.3 16H4z" fill="#FBBF24" />
        </svg>
      </span>
    );
  }

  if (gameId === 'pubg') {
    return (
      <span
        style={{ width: size, height: size }}
        className={`shrink-0 inline-flex items-center justify-center rounded-[3px] bg-[#1B170A] border border-[#FACC15]/70 ${className}`}
      >
        <svg viewBox="0 0 24 24" className="w-[80%] h-[80%]" fill="none">
          <rect x="4" y="6" width="16" height="12" rx="2" stroke="#FACC15" strokeWidth="2" />
          <path d="M8.5 14.5v-5h3.2a1.8 1.8 0 0 1 0 3.5H8.5M14.5 9.5v5" stroke="#FEF08A" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" />
        </svg>
      </span>
    );
  }

  if (gameId === 'r6_siege') {
    return (
      <span
        style={{ width: size, height: size }}
        className={`shrink-0 inline-flex items-center justify-center rounded-[3px] bg-[#0D1A26] border border-[#38BDF8]/65 ${className}`}
      >
        <svg viewBox="0 0 24 24" className="w-[80%] h-[80%]" fill="none">
          <path d="M8 5h5.5a3.5 3.5 0 0 1 0 7H11v7H8V5zm3.5 7l4.5 7" stroke="#38BDF8" strokeWidth="2.1" strokeLinecap="round" strokeLinejoin="round" />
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

  if (gameId === 'generic') {
    return (
      <Gamepad2
        size={size}
        strokeWidth={2.1}
        className={`shrink-0 text-[#A6B0F2] ${className}`}
      />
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
