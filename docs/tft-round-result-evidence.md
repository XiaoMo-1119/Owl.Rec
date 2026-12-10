# TFT round result evidence

The current passive recorder saves a result only for an explicitly identified
local Standard normal/ranked match, with a confirmed PvP stage and two fresh,
matching, explicitly personal result text reads. Generic result text, damage,
streaks, elimination, and the absence of a health change are not round evidence.
A result never triggers a recording or an export. Older labels are not retroactively
interpreted as verified outcomes. Coverage of the text path in live play is not
established by the synthetic tests.

## HUD validation (Set 19.1, 2026-12-10)

[Riot's Stage and Round Data](https://developer.riotgames.com/docs/tft#stage-and-round-data)
documents the icon states. The [16.24.1 static manifest](https://ddragon.leagueoflegends.com/cdn/16.24.1/data/en_US/tft-stage-round-data.json)
maps the relevant Standard19 combat and augment icons. For both families, the
downloaded Victory artwork differs from Defeat, but Defeat and Draw are
byte-identical. Local recording crops show the completed blue and red icons
beside the current yellow stage marker. This confirms a promising separate
signal for victory versus non-victory, not defeat versus draw. It is not a
substantiated claim of classifier accuracy across HUD sizes, modes, or patches.

If adding image matching, lock onto the player's actual stage bar and the
current round indicator, map prior cells by stage and slot, and compare finalized
state sprites across frames. Reject default, active, neutral and low-confidence
matches. For these icon families, a red icon alone can be tagged non-victory only.
Require independent explicit evidence for defeat versus draw, or leave the
result unmarked. Validate against hand-labeled real rounds at multiple HUD scales
and with spectator transitions before enabling automatic tagging by icon.
