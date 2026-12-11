import type { ReplayMarker } from '../components/tftAugmentReplayEvents';
import type { TftQueueMode } from '../types/models';

type RoundOutcome = NonNullable<ReplayMarker['roundOutcome']>;
type RoundEvidence = RoundOutcome | 'nonWin';
function displayOutcome(values: Set<RoundEvidence> | undefined): RoundOutcome | undefined {
  if (!values?.size) return undefined;
  const exact = [...values].filter(value => value !== 'nonWin');
  if (exact.length > 1 || exact[0] === 'win' && values.has('nonWin')) return undefined;
  return exact[0];
}

const stageLabel = /^(?:(?:Stage\s+)?([1-8]-[1-7])|(?:增幅裝置|增幅装置|選秀|选秀|Augment|Carousel)\s*\(Stage\s+([1-8]-[1-7])\))$/i;

export function tftTimelineStage(event: ReplayMarker) {
  if (event.eventType !== 'Objective' || event.augment || event.shop || event.upgrade) return undefined;
  const match = event.label.trim().match(stageLabel);
  const stage = match?.[1] ?? match?.[2];
  return stage && !/^1-[5-7]$/.test(stage) ? stage : undefined;
}

// Riot Data Dragon Standard stage data: 1-1 is an encounter, the next three
// are opening mobs, and -7 is the neutral fight from stage 2 onward.
function isStandardPve(stage: string | undefined, queueMode?: TftQueueMode | null) {
  return (queueMode === 'normal' || queueMode === 'ranked') &&
    stage !== undefined && /^(?:1-[2-4]|[2-8]-7)$/.test(stage);
}

/** Change the playback shelf without removing evidence from review, exports or storage. */
export function focusTftTimeline<T extends { event: ReplayMarker }>(markers: T[], queueMode?: TftQueueMode | null) {
  const chosen = new Set(markers.flatMap(({event}) =>
    event.augment?.kind === 'selected' ? [event.augment.stage] : []));
  const reviewedAugments = new Set(markers.flatMap(({event}) =>
    event.augment?.kind === 'offered' || event.augment?.kind === 'selected' ? [event.augment.stage] : []));
  const recordedAugments = new Map<string, T>();
  for (const marker of markers) {
    const {event} = marker;
    if (event.eventType !== 'Objective' || event.augment || !Number.isFinite(event.offsetSeconds) || event.offsetSeconds < 0) continue;
    const stage = /^(?:增幅裝置|增幅装置|Augment)\s*\(Stage\s+(2-1|3-2|4-2)\)$/i.exec(event.label.trim())?.[1];
    if (!stage || reviewedAugments.has(stage)) continue;
    const existing = recordedAugments.get(stage);
    if (!existing || event.offsetSeconds < existing.event.offsetSeconds) recordedAugments.set(stage, marker);
  }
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
  const evidence = new Map<string, Set<RoundEvidence>>();
  const newestFirst = [...stages].reverse();
  const fallback = new Map<string, { marker: T; outcome: RoundOutcome; conflict?: boolean }>();
  const absentEvidence = new Map<string, Set<RoundEvidence>>();
  for (const marker of markers) {
    const {event} = marker;
    const fromHud = event.eventType === 'TftRoundHudWin' || event.eventType === 'TftRoundNonWin';
    const outcome = event.eventType === 'TftRoundWin' || event.eventType === 'TftRoundHudWin' ? 'win'
      : event.eventType === 'TftRoundLoss' ? 'loss' : event.eventType === 'TftRoundDraw' ? 'draw'
        : event.eventType === 'TftRoundNonWin' ? (event.verifiedReplayLoss ? 'loss' : 'nonWin') : null;
    const exact = /^Stage ([1-8]-[1-7])$/.exec(event.label)?.[1];
    if (!outcome || !exact || isStandardPve(exact, queueMode) || !Number.isFinite(event.offsetSeconds)) continue;
    if (!stages.some(stage => stage.stage === exact)) {
      // A highlight can omit the round's opening but keep a verified result.
      // The HUD read is during the next round, not a seek point for the previous one.
      // It can still contradict explicit evidence whose stage opening was clipped out.
      const first = fallback.get(exact);
      const values = absentEvidence.get(exact) ?? new Set<RoundEvidence>();
      values.add(outcome);
      absentEvidence.set(exact, values);
      if (fromHud || outcome === 'nonWin') continue;
      if (!first) fallback.set(exact, {marker, outcome});
      else if (first.outcome !== outcome) first.conflict = true;
      continue;
    }
    const [stageNumber, roundNumber] = exact.split('-').map(Number);
    const beforeResult = newestFirst.filter(({event: start}) => start.offsetSeconds <= event.offsetSeconds);
    const observed = beforeResult.find(({stage}) => stage === exact);
    if (!observed) continue;
    const start = observed.event.sourceOffsetSeconds ?? observed.event.offsetSeconds;
    const result = event.sourceOffsetSeconds ?? event.offsetSeconds;
    if (result < start || result - start > 120) continue;
    if (fromHud) {
      // Allow the confirmed next-round slot only, for a short interval after its opening.
      const next = beforeResult[0];
      if (beforeResult[1] !== observed || next?.stage !== `${stageNumber}-${roundNumber + 1}` ||
          result - (next.event.sourceOffsetSeconds ?? next.event.offsetSeconds) > 15) continue;
    } else if (beforeResult[0] !== observed) continue;
    const values = evidence.get(observed.event.id) ?? new Set<RoundEvidence>();
    values.add(outcome);
    evidence.set(observed.event.id, values);
  }
  const annotated = visible.map(item => {
    if (isStandardPve(tftTimelineStage(item.event), queueMode))
      return {...item, event: {...item.event, roundKind: 'pve' as const}};
    const values = evidence.get(item.event.id);
    const roundOutcome = displayOutcome(values);
    return roundOutcome ? {...item, event: {...item.event, roundOutcome}} : item;
  });
  for (const [stage, {marker, outcome, conflict}] of fallback) {
    if (!conflict && displayOutcome(absentEvidence.get(stage)) === outcome)
      annotated.push({...marker, event: {...marker.event, eventType: 'Objective', roundOutcome: outcome}});
  }
  // Keep the recorded augment phase clickable while OCR is pending or missed.
  // The unmodified objective above remains available as a round/result anchor.
  for (const [stage, marker] of recordedAugments) {
    annotated.push({ ...marker, event: { ...marker.event, id: `tft-recorded-augment:${marker.event.id}`,
      augment: { stage, kind: 'phase' as const } } });
  }
  return annotated;
}
