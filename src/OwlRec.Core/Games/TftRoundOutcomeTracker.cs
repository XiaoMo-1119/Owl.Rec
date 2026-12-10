using System.Text;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

// Passive evidence only. Legacy highlights still use the old, broader signals;
// none of those signals can come through this independent verified lane.
internal sealed class TftRoundOutcomeTracker
{
    private static readonly TimeSpan MaxConfirmationGap = TimeSpan.FromSeconds(4);
    private (string Round, TimelineEventType Outcome, DateTimeOffset? FreshAt)? _candidate;
    private TimelineEventType? _lastExplicit;
    private string? _episodeRound;
    private DateTimeOffset? _lastScanAt;
    private int _quietScans;
    private readonly HashSet<(string Round, TimelineEventType Outcome)> _reported = [];

    internal static bool IsMarker(TimelineEventType kind) =>
        kind is TimelineEventType.TftRoundWin or TimelineEventType.TftRoundLoss or
            TimelineEventType.TftRoundHudWin or TimelineEventType.TftRoundNonWin or TimelineEventType.TftRoundDraw;

    internal void Reset()
    {
        _candidate = null;
        _lastExplicit = null;
        _episodeRound = null;
        _lastScanAt = null;
        _quietScans = 0;
        _reported.Clear();
    }

    internal TimelineEventType? Observe(string? round, bool hasStageSample, string? banner, bool freshlyRead, DateTimeOffset now)
    {
        if (_lastScanAt is { } previous && now <= previous) return null;
        _lastScanAt = now;

        var result = ReadExplicitPersonalRoundResult(banner);
        if (result is null)
        {
            _candidate = null;
            // A missing/partial foreground scan cannot re-arm a lingering
            // result and assign it to a different stage after an Alt-Tab.
            _quietScans = hasStageSample ? Math.Min(2, _quietScans + 1) : 0;
            if (_quietScans == 2)
            {
                _lastExplicit = null;
                _episodeRound = null;
            }
            return null;
        }

        _quietScans = 0;
        if (_lastExplicit is null)
        {
            _episodeRound = round;
            _lastExplicit = result;
            _candidate = null;
        }
        // Don't carry a result through a stage change, even if another OCR
        // pass changes its reading. A round-less first sighting stays unknown.
        if (round is null || !string.Equals(round, _episodeRound, StringComparison.Ordinal))
        {
            _candidate = null;
            return null;
        }

        // An opposite exact result in the same stage is recorded only after the
        // same double confirmation. The display can then leave it unmarked.
        if (_lastExplicit != result)
        {
            _lastExplicit = result;
            _candidate = null;
        }
        if (!freshlyRead) return null; // A cached OCR string isn't independent confirmation.

        if (_candidate is not { } candidate || candidate.Round != round || candidate.Outcome != result ||
            candidate.FreshAt is not { } first || now - first > MaxConfirmationGap)
        {
            _candidate = (round, result.Value, now);
            return null;
        }

        return _reported.Add((round, result.Value)) ? result : null;
    }

    private static TimelineEventType? ReadExplicitPersonalRoundResult(string? text)
    {
        // At most four readings (normal/contrast × primary/English OCR).
        if (string.IsNullOrWhiteSpace(text) || text.Length > 256) return null;
        var normalized = text.Normalize(NormalizationForm.FormKC);
        var lines = normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length is 0 or > 4) return null;
        TimelineEventType? consensus = null;
        foreach (var line in lines)
        {
            var outcome = ParsePhrase(NormalizeLine(line));
            // All nonempty passes must independently describe the same personal result.
            // Don't cherry-pick one plausible phrase out of context or across opposite results.
            if (outcome is null || (consensus.HasValue && consensus != outcome)) return null;
            consensus = outcome;
        }
        return consensus;
    }

    private static TimelineEventType? ParsePhrase(string key)
    {
        // Exact, self-addressed phrasing is essential. Don't accept a generic
        // "Victory", "Defeat", "Round Win", another player's feed or tooltip.
        return key switch
        {
            "YOU WON THE ROUND" or "YOU WON THIS ROUND" or "YOU WIN THIS ROUND" or
                "你贏得本回合" or "你贏得了這個回合" or "你本回合獲勝" or "你赢得本回合" or "你赢得了这个回合" or
                "你本回合获胜" => TimelineEventType.TftRoundWin,
            "YOU LOST THE ROUND" or "YOU LOST THIS ROUND" or "YOU LOSE THIS ROUND" or
                "你輸掉本回合" or "你輸掉了這個回合" or "你本回合落敗" or "你输掉本回合" or "你输掉了这个回合" or
                "你本回合落败" => TimelineEventType.TftRoundLoss,
            "YOU DREW THE ROUND" or "YOU DREW THIS ROUND" or "YOU TIED THIS ROUND" or
                "你本回合打成平手" or "你在本回合打成平手" or "你本回合打成平局" or
                "你在本回合打成平局" => TimelineEventType.TftRoundDraw,
            _ => null
        };
    }

    private static string NormalizeLine(string text)
    {
        var key = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .ToUpperInvariant().TrimEnd('!', '.', '。').TrimEnd();
        // Windows OCR can segment each Han character as a separate word.
        // Only remove segmentation spaces in all-Han phrases: English still requires word boundaries.
        return key.Length != 0 && key.All(c => c is ' ' or (>= '\u4E00' and <= '\u9FFF'))
            ? key.Replace(" ", "", StringComparison.Ordinal) : key;
    }
}
