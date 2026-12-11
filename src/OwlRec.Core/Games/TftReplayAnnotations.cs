using System.Text.RegularExpressions;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

internal static partial class TftReplayAnnotations
{
    internal static bool IsPassive(TimelineEventType type) =>
        type == TimelineEventType.TftUnlockCue || TftRoundOutcomeTracker.IsMarker(type);

    [GeneratedRegex(@"^\[[0-9.:-]{23}\]\s*(?:\[\s*\d{1,8}\]\s*)?TFT: \[Client\] TFTAudioEventSubsystem: Event\[A_VO_(?<unit>[A-Za-z_]{3,28}19)_Unlock_Cue\] Plays on Actor\[None\] with Interrupt Channel \[AC_VO_Unlock19\]\s*$",
        RegexOptions.CultureInvariant)]
    private static partial Regex UnlockVoice();

    // Match Riot Set 19 cue IDs only. In contrast to loading the unlock UI,
    // these indicate the announcement played, not who owns or bought a unit.
    internal static string? ReadUnlockCue(string line)
    {
        if (line.Length is < 100 or > 256 || !line.Contains("_Unlock_Cue]", StringComparison.Ordinal))
            return null;
        var source = UnlockVoice().Match(line);
        if (!source.Success) return null;
        var unit = source.Groups["unit"].Value;
        return unit switch
        {
            "Seraphine19" => "DA_Seraphine19_Indie",
            "AkaliTrueDamage19" or "Akali_TrueDamage19" => "DA_Akali_TrueDamage19",
            "AkaliKDA19" or "Alistar19" or "Alune19" or "Aphelios19" or "Ashe19" or "BaronNashor19" or
            "Evelynn19" or "Gwen19" or "Janna19" or "Jinx19" or "Kayle19" or "Kobuko19" or "LeeSin19" or
            "Lulu19" or "Mordekaiser19" or "Pyke19" or "Rakan19" or "Samira19" or "Smeech19" or "Sona19" or
            "Taliyah19" or "Teemo19" or "Thresh19" or "Tibbers19" or "Tristana19" or "Vayne19" or
            "Vladimir19" or "Wukong19" or "Yasuo19" or "Zac19" => "DA_" + unit,
            _ => null
        };
    }
}
