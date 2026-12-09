import { useMemo, useRef } from 'react';
import { ListChecks, RefreshCw, Sparkles, Star, Store } from 'lucide-react';
import { formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import { formatEventLabel } from '../utils/eventLabels';
import { EventIcon, getEventVisual } from './EventIcon';
import type { ReplayMarker } from './tftAugmentReplayEvents';
import './tftDirectEventRail.css';

export type PositionedTftReplayMarker = { event: ReplayMarker; time: number };
const markerWidth = 44;
const horizontalGap = 3;

function displayTime(seconds: number) {
  const hundredths = Math.round(seconds * 100);
  const tail = String(hundredths % 100).padStart(2, '0').replace(/0+$/, '');
  return `${formatDuration(Math.floor(hundredths / 100))}${tail ? `.${tail}` : ''}`;
}

export function TftDirectEventRail({ markers, width, duration, currentTime, disabled, gameId, onSelect }: {
  markers: readonly PositionedTftReplayMarker[];
  width: number;
  duration: number;
  currentTime: number;
  disabled: boolean;
  gameId?: string;
  onSelect: (marker: PositionedTftReplayMarker) => void;
}) {
  const { t, language } = useI18n();
  const rail = useRef<HTMLDivElement>(null);
  const centers = useMemo(() => markers.map(({ time }) =>
    Math.min(width - markerWidth / 2, Math.max(markerWidth / 2, time / duration * width))), [markers, width, duration]);
  const positioned = width >= markerWidth && centers.every((x, i) => i === 0 || x - centers[i - 1] >= markerWidth + horizontalGap);
  const pct = (seconds: number) => `${Math.min(100, Math.max(0, seconds / duration * 100))}%`;
  if (!markers.length) return null;

  return <div className="tft-event-rail" data-testid="tft-replay-event-lane" data-layout={positioned ? 'positioned' : 'scroll'}>
    {!positioned && <div aria-hidden="true" className="tft-event-rail__overview">
      {markers.map(({ event, time }) => <i key={event.id} style={{ left: pct(time) }} />)}
      <span style={{ left: pct(currentTime) }} />
    </div>}
    <div ref={rail} role="group" aria-label={t('clip.timelineEvents')} className="tft-event-rail__buttons"
      onKeyDown={e => {
        if (disabled || !['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(e.key) ||
            !(e.target instanceof HTMLButtonElement)) return;
        const buttons = Array.from(rail.current?.querySelectorAll<HTMLButtonElement>('button[data-event-jump]') ?? []);
        const index = buttons.indexOf(e.target);
        if (index < 0) return;
        e.preventDefault();
        e.stopPropagation();
        const next = e.key === 'Home' ? 0 : e.key === 'End' ? buttons.length - 1 :
          Math.max(0, Math.min(buttons.length - 1, index + (e.key === 'ArrowLeft' ? -1 : 1)));
        buttons[next]?.focus();
      }}>
      {markers.map((marker, index) => {
        const { event, time } = marker;
        const visual = getEventVisual(event.eventType, event.label, gameId);
        const stage = visual.kind === 'stage' ? event.label.match(/\b[1-8]-[1-7]\b/)?.[0] : undefined;
        const augment = event.augment;
        const shop = event.shop;
        const upgrade = event.upgrade;
        const shopLabel = shop ? t(shop.kind === 'freeReroll' ? 'clip.eventFreeReroll' : 'clip.eventShopFrame') : '';
        const name = augment ? t(augment.kind === 'selected' ? 'clip.eventAugmentPicked' :
          augment.kind === 'replacement' ? 'clip.eventAugmentChanged' : 'clip.eventAugmentOffered',
          { stage: augment.stage, name: augment.name ?? '' }) : shop ? `${shop.stage ? `${shop.stage} ` : ''}${shopLabel}` : upgrade
          ? t('clip.eventUnitUpgrade', { name: upgrade.name, n: upgrade.stars }) : formatEventLabel(event.label, language, gameId);
        const Icon = augment ? (augment.kind === 'selected' ? ListChecks : augment.kind === 'replacement' ? RefreshCw : Sparkles)
          : shop ? (shop.kind === 'freeReroll' ? RefreshCw : Store) : upgrade ? Star : null;
        const tone = augment ? 'border-violet-400/35 bg-violet-500/15 text-violet-200'
          : shop ? 'border-cyan-400/35 bg-cyan-500/15 text-cyan-200'
            : upgrade ? 'border-amber-400/35 bg-amber-500/15 text-amber-200' : `${visual.bgClass} ${visual.borderClass} ${visual.textClass}`;
        const compactName = stage ?? augment?.stage ?? (upgrade ? t('clip.eventStarLevel', { n: upgrade.stars }) : formatDuration(time));
        const clock = displayTime(time);
        const clocks = [`${t('clip.eventVideoTime')} ${clock}`];
        if (event.gameTimeSeconds != null && Number.isFinite(event.gameTimeSeconds) && event.gameTimeSeconds >= 0)
          clocks.push(`${t('clip.matchLabel')} ${displayTime(event.gameTimeSeconds)}`);
        if (event.sourceOffsetSeconds != null && Math.abs(event.sourceOffsetSeconds - time) >= 0.005)
          clocks.push(`${t('clip.eventSourceTime')} ${displayTime(event.sourceOffsetSeconds)}`);
        const label = `${t('clip.eventJump', { name })} · ${clocks.join(' · ')}`;
        return <button key={event.id} type="button" aria-label={label} title={label} disabled={disabled}
          data-event-jump={event.id} data-event-kind={augment?.kind ?? shop?.kind ?? (upgrade ? 'upgrade' : visual.kind)}
          data-near-playhead={Math.abs(currentTime - time) < 0.055 ? 'true' : undefined}
          style={positioned ? { left: centers[index], width: markerWidth } : undefined}
          className="tft-event-rail__button" onClick={() => onSelect(marker)}>
          <span aria-hidden="true" className={`tft-event-rail__icon ${tone}`}>
            {Icon ? <Icon size={11} /> : <EventIcon eventType={event.eventType} label={event.label} gameId={gameId} size={11} />}
          </span>
          {positioned ? <span aria-hidden="true" data-testid={stage ? 'tft-replay-stage-label' : undefined}
            className="tft-event-rail__compact-label font-mono-stats">{compactName}</span> : <>
            <span aria-hidden="true" className="tft-event-rail__name" data-testid={stage ? 'tft-replay-stage-label' : undefined}>{name}</span>
            <span aria-hidden="true" className="tft-event-rail__time font-mono-stats">{clock}</span>
          </>}
        </button>;
      })}
    </div>
  </div>;
}
