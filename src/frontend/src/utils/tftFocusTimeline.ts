import type { ReplayMarker } from '../components/tftAugmentReplayEvents';

const stageLabel = /^(?:(?:Stage\s+)?([1-8]-[1-7])|(?:增幅裝置|增幅装置|選秀|选秀|Augment|Carousel)\s*\(Stage\s+([1-8]-[1-7])\))$/i;

export function tftTimelineStage(event: ReplayMarker) {
  if (event.eventType !== 'Objective' || event.augment || event.shop || event.upgrade) return undefined;
  const match = event.label.trim().match(stageLabel);
  const stage = match?.[1] ?? match?.[2];
  return stage && !/^1-[5-7]$/.test(stage) ? stage : undefined;
}

/** Change the playback shelf without removing evidence from review, exports or storage. */
export function focusTftTimeline<T extends { event: ReplayMarker }>(markers: T[]) {
  const chosen = new Set(markers.flatMap(({event}) =>
    event.augment?.kind === 'selected' ? [event.augment.stage] : []));
  const previous = new Map<string, number>();
  const visible = markers.filter(({ event }) => {
    if (event.augment) return event.augment.kind === 'selected' ||
      event.augment.kind === 'offered' && !chosen.has(event.augment.stage);
    const stage = tftTimelineStage(event);
    if (!stage) return false;
    const prior = previous.get(stage);
    if (prior !== undefined && Math.abs(event.offsetSeconds - prior) <= 5) return false;
    previous.set(stage, event.offsetSeconds);
    return true;
  });

  const stages = visible.flatMap(({event}) => {
    const stage = tftTimelineStage(event);
    return stage ? [{event, stage}] : [];
  }).sort((a,b) => a.event.offsetSeconds - b.event.offsetSeconds);
  const evidence = new Map<string, Set<'win' | 'loss'>>();
  const newestFirst = [...stages].reverse();
  const fallback = new Map<string, { marker: T; outcome: 'win' | 'loss'; conflict?: boolean }>();
  for (const marker of markers) {
    const {event} = marker;
    const outcome = event.eventType === 'TftRoundWin' ? 'win' : event.eventType === 'TftRoundLoss' ? 'loss' : null;
    const exact = /^Stage ([1-8]-[1-7])$/.exec(event.label)?.[1];
    if (!outcome || !exact || !Number.isFinite(event.offsetSeconds)) continue;
    if (!stages.some(stage => stage.stage === exact)) {
      // A highlight can omit the round's opening but keep a verified result.
      const first = fallback.get(exact);
      if (!first) fallback.set(exact, {marker, outcome});
      else if (first.outcome !== outcome) first.conflict = true;
      continue;
    }
    const observed = newestFirst.find(({event: start}) => start.offsetSeconds <= event.offsetSeconds);
    if (observed?.stage !== exact) continue;
    // Do not attach to a stale stage before an omitted/unrecorded transition.
    const start = observed.event.sourceOffsetSeconds ?? observed.event.offsetSeconds;
    const result = event.sourceOffsetSeconds ?? event.offsetSeconds;
    if (result < start || result - start > 120) continue;
    const values = evidence.get(observed.event.id) ?? new Set<'win' | 'loss'>();
    values.add(outcome);
    evidence.set(observed.event.id, values);
  }
  const annotated = visible.map(item => {
    const values = evidence.get(item.event.id);
    return values?.size === 1 ? {...item, event: {...item.event, roundOutcome: [...values][0]}} : item;
  });
  for (const {marker, outcome, conflict} of fallback.values()) {
    if (!conflict) annotated.push({...marker, event: {...marker.event, eventType: 'Objective', roundOutcome: outcome}});
  }
  return annotated;
}
