# TFT round result evidence

The passive recorder saves results only for an explicitly identified local
Standard normal/ranked match. A result can come from two fresh, matching,
explicitly personal PvP result text reads or two verified round bar captures.
Generic result text, damage,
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

The foreground reader aligns an independently confirmed stage badge with the
yellow current slot and tests the preceding same-stage PvP slot. It compares
both glyph shape and finalized color on two consistent captures after the stage
transition. Carousel and PvE results are not read. Blue is a win; red is only
non-win. Separately confirmed loss or draw text can refine red, while contradictions do not
display an outcome. The timeline uses the previous round's existing jump target,
never a new target at the later read.

In 24 hand-checked foreground HUD crops from three separate local recordings,
22 were correctly classified and two dimmed augment screens were skipped. This
is a check of the pixel classifier, not live-match recall or an accuracy estimate
across clients. A dedicated draw marker accepts only repeated, explicit personal round draw text;
no real match showing that text has been verified. On a subsequent local recording, the red
HUD icon did not have a corresponding distinct loss banner in the checked settlement frames or
a player-scoped round result in the local log. Normal/contrast OCR duplicates now count as
one observation, while contradictory reads cannot anchor a result.
Synthetic tests also exercise two HUD sizes, queue restrictions,
time boundaries, and timeline display. Untested modes or uncertain frames need
no badge; already recorded clips are not reprocessed by this change.

### Low-light and multilingual regression check

During augment selection the gold active glyph, the prior combat glyph and the
stage number can all be dimmed. The host now adjusts the two glyphs' brightness
floors only when the expected active augment contains a dim gold core and no
bright gold. It still requires the expected shapes, geometry and agreement
between two captures. Native Windows OCR retries a dim stage crop at a bounded
1.8× exposure only if both ordinary passes were blank or showed only the same
single digit. A retry must supply an unambiguous badge consistent with any
digit already read. Personal result phrases allow Han word spacing and
equivalent whole-phrase readings; unknown or conflicting passes, generic
“defeat”, and a cached repeat are not evidence.

On the same **24 development crops from three recordings** described above,
the stage-number check with native zh-Hant/en-US OCR and the separate icon
classifier each went from 22 correct / 2 unread to 24 correct / 0 unread;
neither returned a wrong label. Icon references were 9 blue and 15 red.
Another 12-row HUD sheet yielded the nine expected prior-combat glyphs and
three correct abstentions for inapplicable slots. Offline replay of four frames
each from the three original 1080p recordings at stage 3-2 read the correct
number in all 12 frames and emitted one stage 3-1 event per recording through
the normal scan handler (two HUD wins, one unresolved non-win).

These are deliberately targeted checks, not an independent match-level
benchmark. Stage/glyph labels cannot distinguish a defeat from a draw; there
are no independently verified loss/draw round labels in this set. The replay
exercised detection, not live foreground capture or app installation.
