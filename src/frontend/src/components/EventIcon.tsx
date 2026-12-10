import { leagueMultikillCount } from '../utils/leagueMultikill';
import {
  ArrowUpCircle,
  Award,
  Bomb,
  Bookmark,
  Bug,
  Castle,
  Compass,
  Crosshair,
  Crown,
  Flag,
  Flame,
  Handshake,
  Layers,
  ShieldCheck,
  ShieldPlus,
  Skull,
  Sparkles,
  Star,
  Swords,
  Target,
  Timer,
  Trophy,
  Zap,
} from 'lucide-react';
import type { TimelineEventType } from '../types/models';

export interface EventVisual {
  color: string;
  bgClass: string;
  textClass: string;
  borderClass: string;
  badgeText?: string;
  kind:
    | 'kill'
    | 'headshot'
    | 'knockdown'
    | 'multikill'
    | 'starUp'
    | 'death'
    | 'assist'
    | 'levelUp'
    | 'saveAlly'
    | 'dragon'
    | 'baron'
    | 'herald'
    | 'voidgrub'
    | 'turret'
    | 'carousel'
    | 'augment'
    | 'stage'
    | 'bombPlant'
    | 'bombDefuse'
    | 'mvp'
    | 'victoryCrown'
    | 'matchPoint'
    | 'breach'
    | 'objective'
    | 'bookmark'
    | 'missionStart'
    | 'missionEnd'
    | 'custom';
}

export function getEventVisual(eventType: TimelineEventType, label = '', gameId?: string): EventVisual {
  const lower = label.toLowerCase();

  // Old VALORANT files marked rounds as kills/deaths. Show those as rounds, too.
  if (gameId === 'riot_valorant') {
    const won = eventType === 'ValorantRoundWin' || (eventType === 'Kill' && /^回合[勝胜]利(?:\s|$)/.test(label));
    const lost = eventType === 'ValorantRoundLoss' || (eventType === 'Death' && /^回合失利(?:\s|$)/.test(label));
    if (won) return { kind: 'missionStart', color: '#6EE7B7', bgClass: 'bg-emerald-500/15', textClass: 'text-emerald-300', borderClass: 'border-emerald-500/35' };
    if (lost) return { kind: 'missionStart', color: '#FCA5A5', bgClass: 'bg-rose-500/15', textClass: 'text-rose-300', borderClass: 'border-rose-500/35' };
  }

  // TFT & Match Objective specialization
  if (eventType === 'Objective') {
    if (label.includes('飛龍') || label.includes('小龍') || label.includes('小龙') || lower.includes('dragon')) {
      return {
        kind: 'dragon',
        color: '#FB923C',
        bgClass: 'bg-orange-500/15',
        textClass: 'text-orange-300',
        borderClass: 'border-orange-500/35',
      };
    }
    if (label.includes('巴龍') || label.includes('大龙') || lower.includes('baron')) {
      return {
        kind: 'baron',
        color: '#C084FC',
        bgClass: 'bg-purple-500/15',
        textClass: 'text-purple-300',
        borderClass: 'border-purple-500/35',
      };
    }
    const isGrub = /幼[蟲虫]|巢[蟲虫]|void\s*grub|horde/i.test(label);
    if (isGrub || /[預预]示者|先[鋒锋]|herald/i.test(label)) {
      return {
        kind: isGrub ? 'voidgrub' : 'herald',
        color: '#A78BFA',
        bgClass: 'bg-violet-500/15',
        textClass: 'text-violet-300',
        borderClass: 'border-violet-500/35',
      };
    }
    if (label.includes('防禦塔') || label.includes('防御塔') || label.includes('兵營') || label.includes('兵营') || lower.includes('turret') || lower.includes('inhib')) {
      return {
        kind: 'turret',
        color: '#F59E0B',
        bgClass: 'bg-amber-500/15',
        textClass: 'text-amber-300',
        borderClass: 'border-amber-500/35',
      };
    }
    if (label.includes('選秀') || label.includes('选秀') || lower.includes('carousel')) {
      return {
        kind: 'carousel',
        color: '#38BDF8',
        bgClass: 'bg-sky-500/15',
        textClass: 'text-sky-300',
        borderClass: 'border-sky-500/35',
      };
    }
    if (label.includes('增幅') || label.includes('海克斯') || label.includes('強化') || label.includes('强化') || lower.includes('augment')) {
      return {
        kind: 'augment',
        color: '#C084FC',
        bgClass: 'bg-purple-500/15',
        textClass: 'text-purple-300',
        borderClass: 'border-purple-500/35',
      };
    }
    if (lower.startsWith('stage') || label.includes('階段') || label.includes('阶段')) {
      return {
        kind: 'stage',
        color: '#A6B0F2',
        bgClass: 'bg-indigo-500/15',
        textClass: 'text-indigo-300',
        borderClass: 'border-indigo-500/35',
      };
    }
    if (label.includes('拆除') || label.includes('拆彈') || label.includes('拆弹') || lower.includes('defuse')) {
      return {
        kind: 'bombDefuse',
        color: '#22D3EE',
        bgClass: 'bg-cyan-500/15',
        textClass: 'text-cyan-300',
        borderClass: 'border-cyan-500/35',
      };
    }
    if (label.includes('安裝') || label.includes('安装') || label.includes('炸彈') || label.includes('C4') || lower.includes('plant') || lower.includes('spike')) {
      return {
        kind: 'bombPlant',
        color: '#F43F5E',
        bgClass: 'bg-rose-500/15',
        textClass: 'text-rose-300',
        borderClass: 'border-rose-500/35',
      };
    }
    if (label.includes('MVP') || label.includes('全場最佳') || label.includes('全场最佳') || lower.includes('potg')) {
      return {
        kind: 'mvp',
        color: '#FACC15',
        bgClass: 'bg-yellow-500/15',
        textClass: 'text-yellow-300',
        borderClass: 'border-yellow-500/40',
      };
    }
    if (
      label.includes('吃雞') ||
      label.includes('吃鸡') ||
      label.includes('冠軍') ||
      label.includes('冠军') ||
      label.includes('擊殺王') ||
      label.includes('击杀王') ||
      label.includes('對局勝利') ||
      label.includes('对局胜利') ||
      label.includes('回合勝利') ||
      label.includes('回合胜利')
    ) {
      return {
        kind: 'victoryCrown',
        color: '#FACC15',
        bgClass: 'bg-yellow-500/15',
        textClass: 'text-yellow-300',
        borderClass: 'border-yellow-500/40',
      };
    }
    if (label.includes('賽點') || label.includes('赛点') || label.includes('延長') || label.includes('延长') || lower.includes('overtime')) {
      return {
        kind: 'matchPoint',
        color: '#FBBF24',
        bgClass: 'bg-amber-500/15',
        textClass: 'text-amber-300',
        borderClass: 'border-amber-500/35',
      };
    }
    if (label.includes('破門') || label.includes('攻堅') || lower.includes('breach')) {
      return {
        kind: 'breach',
        color: '#F59E0B',
        bgClass: 'bg-amber-500/15',
        textClass: 'text-amber-300',
        borderClass: 'border-amber-500/35',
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
    case 'Victory':
      return {
        kind: 'victoryCrown',
        color: '#FACC15',
        bgClass: 'bg-yellow-500/15',
        textClass: 'text-yellow-300',
        borderClass: 'border-yellow-500/40',
      };
    case 'Kill':
      if (label.includes('爆頭') || label.includes('爆头') || lower.includes('headshot')) {
        return {
          kind: 'headshot',
          color: '#F97316',
          bgClass: 'bg-orange-500/15',
          textClass: 'text-orange-300',
          borderClass: 'border-orange-500/35',
        };
      }
      if (label.includes('擊倒') || label.includes('击倒') || label.includes('擊傷') || label.includes('击伤') || lower.includes('knock')) {
        return {
          kind: 'knockdown',
          color: '#34D399',
          bgClass: 'bg-emerald-500/15',
          textClass: 'text-emerald-300',
          borderClass: 'border-emerald-500/35',
        };
      }
      if (label.includes('回合勝利') || label.includes('回合胜利') || label.includes('對局勝利')) {
        return {
          kind: 'victoryCrown',
          color: '#22C55E',
          bgClass: 'bg-emerald-500/15',
          textClass: 'text-emerald-300',
          borderClass: 'border-emerald-500/35',
        };
      }
      return {
        kind: 'kill',
        color: '#22C55E',
        bgClass: 'bg-emerald-500/15',
        textClass: 'text-emerald-300',
        borderClass: 'border-emerald-500/35',
      };
    case 'Multikill': {
      if (gameId === 'lol') {
        return {
          kind: 'multikill',
          color: '#FFD47D',
          bgClass: 'bg-amber-500/15',
          textClass: 'text-amber-300',
          borderClass: 'border-amber-500/40',
        };
      }
      if (label.includes('星') || label.includes('★')) {
        const starBadge = label.includes('三') || label.includes('3') ? '3★' : '2★';
        return {
          kind: 'starUp',
          color: '#FBBF24',
          bgClass: 'bg-amber-500/15',
          textClass: 'text-amber-300',
          borderClass: 'border-amber-500/40',
          badgeText: starBadge,
        };
      }
      const badgeText =
        lower.includes('ace') || label.includes('五') || lower.includes('penta')
          ? lower.includes('ace')
            ? 'ACE'
            : '5X'
          : label.includes('小隊全滅') || label.includes('團滅') || lower.includes('wipe') || lower.includes('team kill')
          ? 'WIPE'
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
      if (label.includes('升級') || label.includes('升级') || lower.includes('level')) {
        return {
          kind: 'levelUp',
          color: '#38BDF8',
          bgClass: 'bg-sky-500/15',
          textClass: 'text-sky-300',
          borderClass: 'border-sky-500/35',
        };
      }
      if (label.includes('拯救') || lower.includes('save')) {
        return {
          kind: 'saveAlly',
          color: '#38BDF8',
          bgClass: 'bg-sky-500/15',
          textClass: 'text-sky-300',
          borderClass: 'border-sky-500/35',
        };
      }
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
      if (label.includes('第') || label.includes('勝出') || label.includes('勝')) {
        return {
          kind: 'victoryCrown',
          color: '#22C55E',
          bgClass: 'bg-emerald-500/15',
          textClass: 'text-emerald-300',
          borderClass: 'border-emerald-500/35',
        };
      }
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
  gameId?: string;
}

export function EventIcon({ eventType, label = '', size = 13, className = '', gameId }: EventIconProps) {
  const visual = getEventVisual(eventType, label, gameId);

  if (visual.kind === 'multikill' && gameId === 'lol') {
    return (
      <span aria-hidden="true" style={{ width: size, height: size, fontSize: size }}
        className={`inline-flex shrink-0 items-center justify-center font-mono-stats font-bold leading-none ${className}`}>
        {leagueMultikillCount(label)}
      </span>
    );
  }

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
    case 'voidgrub':
      return <Bug size={size} className={className} />;
    case 'headshot':
      return <Crosshair size={size} className={className} />;
    case 'knockdown':
      return <Target size={size} className={className} />;
    case 'kill':
      return <Swords size={size} className={className} />;
    case 'starUp':
      return <Star size={size} className={className} />;
    case 'multikill':
      return <Flame size={size} className={className} />;
    case 'death':
      return <Skull size={size} className={className} />;
    case 'levelUp':
      return <ArrowUpCircle size={size} className={className} />;
    case 'saveAlly':
      return <ShieldPlus size={size} className={className} />;
    case 'assist':
      return <Handshake size={size} className={className} />;
    case 'turret':
      return <Castle size={size} className={className} />;
    case 'carousel':
      return <Compass size={size} className={className} />;
    case 'augment':
      return <Sparkles size={size} className={className} />;
    case 'stage':
      return <Layers size={size} className={className} />;
    case 'bombPlant':
      return <Bomb size={size} className={className} />;
    case 'bombDefuse':
      return <ShieldCheck size={size} className={className} />;
    case 'mvp':
      return <Award size={size} className={className} />;
    case 'victoryCrown':
      return <Crown size={size} className={className} />;
    case 'matchPoint':
      return <Timer size={size} className={className} />;
    case 'breach':
      return <Zap size={size} className={className} />;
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
