namespace OwlRec.Core.Games;

internal static partial class TftTraitsReviewer
{
    internal sealed record FinalRailEvidence(double Offset, byte[] PixelsHash, IReadOnlyList<RailBand> Bands,
        List<LeftBarTraitObservation> Observations);

    // Keep the established sparse sampling and add no more than one neighboring
    // frame, through the same decode pipe, at the final ordinary sample.
    internal static int? FinalRailConfirmationFrameIndex(IReadOnlyList<int> ordinary, double start, double end)
    {
        if (ordinary.Count < 2 || !double.IsFinite(start) || !double.IsFinite(end) || end <= start) return null;
        var last = ordinary[^1];
        var span = (end - start) * SampleRate;
        if (last + 1 < span) return last + 1;
        if (last - 1 > ordinary[^2]) return last - 1;
        return null;
    }

    internal static void CorroborateFinalRail(FinalRailEvidence original, FinalRailEvidence nearby)
    {
        var separation = Math.Abs(original.Offset - nearby.Offset);
        if (separation is < .5 or > 1.1 || original.PixelsHash.AsSpan().SequenceEqual(nearby.PixelsHash) ||
            original.Bands.Count(a => nearby.Bands.Any(b =>
                Math.Abs(a.Center - b.Center) <= 6 && Math.Abs(a.Height - b.Height) <= 8)) < 3)
            return;

        static Dictionary<string, int> ExactCounts(IEnumerable<LeftBarTraitObservation> rows) => rows
            .Where(r => r.ExactNameConfirmed && r is { Count: >= 1 and <= 15, ApiName: not null })
            .GroupBy(r => r.ApiName!, StringComparer.OrdinalIgnoreCase)
            .Where(g => !g.Any(r => r.CountConflicted) && g.Select(r => r.Count).Distinct().Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Count!.Value, StringComparer.OrdinalIgnoreCase);
        var known = ExactCounts(original.Observations);
        var repeat = ExactCounts(nearby.Observations);
        var shared = known.Where(row => repeat.ContainsKey(row.Key)).ToArray();
        // Each accepted value needs two other exact common counts as context.
        // A contradictory common row is evidence that the board changed.
        if (shared.Length < 3 || shared.Any(row => repeat[row.Key] != row.Value) ||
            nearby.Observations.Any(row => row.CountConflicted && row.ApiName is { } key && known.ContainsKey(key)))
            return;

        for (var i = 0; i < original.Observations.Count; i++)
        {
            var row = original.Observations[i];
            if (row is { ExactNameConfirmed: true, NeedsTemporalConfirmation: true, CountConflicted: false, Count: int count, ApiName: { } id } &&
                repeat.GetValueOrDefault(id) == count && known.GetValueOrDefault(id) == count &&
                !nearby.Observations.Any(n => n.CountConflicted && string.Equals(n.ApiName, id, StringComparison.OrdinalIgnoreCase)))
                original.Observations[i] = row with { NeedsTemporalConfirmation = false };
        }
    }
}
