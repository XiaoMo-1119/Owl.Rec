// Synthetic archive in the v1.1.11 format. Seven confirmed physical rerolls
// (not a count of pictures); only four had five verified original offers.
export function levelReceiptFixture() {
  const picks = [
    ['DA_Taric19','DA_Draven19'], ['DA_Ziggs19'],
    ['DA_Karthus19','DA_Kaisa19','DA_Qiyana19','DA_Karthus19','DA_Yunara19'],
    ['DA_Draven19','DA_KSante19','DA_Braum19','DA_Amumu19','DA_Evelynn19'],
    ['DA_Sett19','DA_Bard19','DA_Gnar19','DA_Nasus19','DA_Lux19'],
    ['DA_Locke19','DA_Yorick19'], ['DA_Galio19','DA_Senna19','DA_Briar19','DA_Varus19','DA_Lucian19'],
  ];
  const cost = id => /Alune|Locke|Yorick/.test(id) ? 4 : /Taric|Ziggs|Yunara|Sett|Gnar|Varus/.test(id) ? 1
    : /Karthus|Qiyana|Nasus|Lux|Lucian/.test(id) ? 2 : 3;
  const ids = new Set(['DA_Alune19',...picks.flat()]);
  const snapshots = picks.map((row, i) => ({ offsetSeconds: 6+i, rollIndex: i+1, isFreeRoll: false,
    cards: row.map((id,j) => ({slot:j+1, name:id, cost:cost(id), purchased:false})) }));
  const rounds = [{ stage:'4-1', offsetSeconds:5, startLevel:7, endLevel:7, level:7,
    rollCount:19, rollGoldSpent:0, totalGoldSpent:0, isRollDown:true, snapshots, starHits:[] }];
  const targets = [...ids].map(id => {
    const i = picks.findIndex(row=>row.includes(id));
    return {championId:id, name:id.slice(3,-2), cost:cost(id), acquiredCopies:null, expectedCopies:null,
      offeredCopies:picks.filter(row=>row.length===5).flat().filter(unit=>unit===id).length,
      earlierOffer:i<0 ? null : { scope:'stitched', firstObservedAtSeconds:6+i, earlierConfirmedRerolls:i,
        earlierCompleteRerolls:picks.slice(0,i).filter(row=>row.length===5).length, earlierUnmatchedInputs:0 } };
  });
  return { rounds, luck:{ confirmedRerolls:7, sampledRerolls:4, sampledSlots:20, earlierOfferStatus:'analyzed',
    baselineStatus:'unknownPatch', twoStarAnalysisVersion:1, playedChampionIds:['DA_Alune19','DA_Locke19'], targets } };
}
