namespace OwlRec.Core.Games;

internal static class TftBoardArtWarmPolicy
{
    internal static bool CanRun(string? gameId, bool requestedByReview, bool activeMatchOrRecording) =>
        !activeMatchOrRecording && (gameId is null ||
            (requestedByReview && string.Equals(gameId, "tft", StringComparison.OrdinalIgnoreCase)));
}
