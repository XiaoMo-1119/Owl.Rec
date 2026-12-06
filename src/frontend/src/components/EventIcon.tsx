import { ArrowUpCircle, Bookmark, Flag, Flame, Handshake, ShieldCheck, Skull, Swords, Trophy, Zap } from 'lucide-react';
import type { TimelineEventType } from '../types/models';

export interface EventVisual {
  color: string;
  bgClass: string;
  textClass: string;
  borderClass: string;
  badgeText?: string;
  kind: 'kill' | 'multikill' | 'death' | 'assist' | 'dragon' | 'baron' | 'herald' | 'objective' | 'bookmark' | 'missionStart' | 'missionEnd' | 'custom';
}

export function getEventVisual(eventType: TimelineEventType, label = ''): EventVisual {
  const lower = label.toLowerCase();

  if (eventType === 'Objective') {
    if (label.includes('飛龍') || label.includes('小龍') || lower.includes('dragon')) {
      return {
        kind: 'dragon',
        color: '#FB923C',
        bgClass: 'bg-orange-500/15',
        textClass: 'text-orange-300',
        borderClass: 'border-orange-500/35',
      };
    }
    if (label.includes('巴龍') || lower.includes('baron')) {
      return {
        kind: 'baron',
        color: '#C084FC',
        bgClass: 'bg-purple-500/15',
        textClass: 'text-purple-300',
        borderClass: 'border-purple-500/35',
      };
    }
    if (label.includes('預示者') || label.includes('幼蟲') || lower.includes('herald') || lower.includes('horde')) {
      return {
        kind: 'herald',
        color: '#A78BFA',
        bgClass: 'bg-violet-500/15',
        textClass: 'text-violet-300',
        borderClass: 'border-violet-500/35',
      };
    }
    return {
      kind: 'objective',
      color: '#EAB308',
      bgClass: 'bg-yellow-500/15',
      textClass: 'text-yellow-300',
      borderClass: 'border-yellow-500/35',
    };
  }

  switch (eventType) {
    case 'Kill':
      return {
        kind: 'kill',
        color: '#22C55E',
        bgClass: 'bg-emerald-500/15',
        textClass: 'text-emerald-300',
        borderClass: 'border-emerald-500/35',
      };
    case 'Multikill': {
      const badgeText = label.includes('五') || lower.includes('penta')
        ? '5X'
        : label.includes('四')
        ? '4X'
        : label.includes('三')
        ? '3X'
        : '2X';
      return {
        kind: 'multikill',
        color: '#E8A838',
        bgClass: 'bg-amber-500/15',
        textClass: 'text-amber-300',
        borderClass: 'border-amber-500/40',
        badgeText,
      };
    }
    case 'Death':
      return {
        kind: 'death',
        color: '#E5484D',
        bgClass: 'bg-rose-500/15',
        textClass: 'text-rose-300',
        borderClass: 'border-rose-500/35',
      };
    case 'Assist':
      return {
        kind: 'assist',
        color: '#38BDF8',
        bgClass: 'bg-sky-500/15',
        textClass: 'text-sky-300',
        borderClass: 'border-sky-500/35',
      };
    case 'Bookmark':
      return {
        kind: 'bookmark',
        color: '#F4F5F7',
        bgClass: 'bg-zinc-200/10',
        textClass: 'text-zinc-100',
        borderClass: 'border-zinc-400/35',
      };
    case 'MissionStart':
      return {
        kind: 'missionStart',
        color: '#2DD4BF',
        bgClass: 'bg-teal-500/15',
        textClass: 'text-teal-300',
        borderClass: 'border-teal-500/35',
      };
    case 'MissionEnd':
      return {
        kind: 'missionEnd',
        color: '#22C55E',
        bgClass: 'bg-emerald-500/15',
        textClass: 'text-emerald-300',
        borderClass: 'border-emerald-500/35',
      };
    default:
      return {
        kind: 'custom',
        color: '#A1A1AA',
        bgClass: 'bg-zinc-500/15',
        textClass: 'text-zinc-300',
        borderClass: 'border-zinc-500/35',
      };
  }
}

interface EventIconProps {
  eventType: TimelineEventType;
  label?: string;
  size?: number;
  className?: string;
}

export function EventIcon({ eventType, label = '', size = 13, className = '' }: EventIconProps) {
  const visual = getEventVisual(eventType, label);

  if (visual.kind === 'dragon') {
    return (
      <svg
        width={size}
        height={size}
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        strokeWidth="2"
        strokeLinecap="round"
        strokeLinejoin="round"
        className={className}
      >
        <path d="M4 18c2-6 5-10 10-12l-2 4 6-2c-1 5-4 8-8 9l4 2c-4 1-7 0-10-1z" />
      </svg>
    );
  }

  if (visual.kind === 'baron') {
    return (
      <svg
        width={size}
        height={size}
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        strokeWidth="2"
        strokeLinecap="round"
        strokeLinejoin="round"
        className={className}
      >
        <path d="M4 17l2-9 6 4 6-4 2 9H4z" />
        <path d="M12 4v4M7 19h10" />
      </svg>
    );
  }

  if (visual.kind === 'herald') {
    return (
      <svg
        width={size}
        height={size}
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        strokeWidth="2"
        strokeLinecap="round"
        strokeLinejoin="round"
        className={className}
      >
        <path d="M2 12s4-6 10-6 10 6 10 6-4 6-10 6-10-6-10-6z" />
        <circle cx="12" cy="12" r="2.5" />
      </svg>
    );
  }

  switch (visual.kind) {
    case 'kill':
      return <Swords size={size} className={className} />;
    case 'multikill':
      return <Flame size={size} className={className} />;
    case 'death':
      return <Skull size={size} className={className} />;
    case 'assist':
      if (label.includes('升級') || label.includes('升级') || label.toLowerCase().includes('level')) {
        return <ArrowUpCircle size={size} className={className} />;
      }
      return <Handshake size={size} className={className} />;
    case 'objective':
      return <Trophy size={size} className={className} />;
    case 'bookmark':
      return <Bookmark size={size} className={className} />;
    case 'missionStart':
      return <Flag size={size} className={className} />;
    case 'missionEnd':
      return <ShieldCheck size={size} className={className} />;
    default:
      return <Zap size={size} className={className} />;
  }
}
