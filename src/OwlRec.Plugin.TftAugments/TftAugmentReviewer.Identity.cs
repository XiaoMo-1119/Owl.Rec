namespace OwlRec.Core.Games;

using OwlRec.Core.Models;
using Windows.Media.Ocr;

internal static partial class TftAugmentReviewer
{
    // This key is only for tracking an observed title. It is not a Riot ID.
    private static bool IsTitleOnly(string id) => id.StartsWith("name:", StringComparison.Ordinal);

    // Some installations can still have a partial catalog. Data Dragon 16.24.1 gives
    // these two distinct IDs the same zh_TW title. Never treat a missing rival as proof.
    private static bool MissingKnownRival(string key, TftAugmentCatalog.Card[] variants) =>
        key == "複製" && variants.Any(c => c.Locale == "zh_TW" && c.Id is "DA_Cloning" or "DA_Replication") &&
        !(variants.Any(c => c.Id == "DA_Cloning") && variants.Any(c => c.Id == "DA_Replication"));

    internal static TftAugmentChoice ToChoice(TftAugmentCatalog.Card card, double time) =>
        IsTitleOnly(card.Id)
            ? new(card.Name, null, time)
            : new(card.Name, card.Description, time, card.ImageFile, card.Category) { CatalogId = card.Id };

    // Different verified IDs with the exact same localized title are different offers.
    // Retain the existing tier-OCR reconciliation for genuinely different tier spellings.
    internal static bool CompatibleOffer(string id, string name, TftAugmentCatalog.Card other) =>
        id == other.Id ||
        (AreSameAugmentFamily(name, other.Name) &&
         (IsTitleOnly(id) || IsTitleOnly(other.Id) || TftAugmentCatalog.Normalize(name) != TftAugmentCatalog.Normalize(other.Name)));

    internal static bool StrongerOffer(string currentId, string currentName, TftAugmentCatalog.Card incoming) =>
        !IsTitleOnly(incoming.Id) &&
        (IsTitleOnly(currentId) || TierSpecificity(incoming.Name) > TierSpecificity(currentName));

    // ID collisions are per installed locale/catalog, not a list of hardcoded augment names.
    internal sealed class AmbiguousOffer
    {
        private const int Gram = 4;
        private readonly TftAugmentCatalog.Card[] _cards;
        private readonly HashSet<string>[] _all;
        private readonly HashSet<string>[] _unique;
        private readonly bool _comparable;

        internal AmbiguousOffer(TftAugmentCatalog.Card[] cards, bool complete)
        {
            _cards = cards;
            _all = cards.Select(c =>
            {
                var text = TftAugmentCatalog.Normalize(c.Description ?? "");
                return Enumerable.Range(0, Math.Max(0, text.Length - Gram + 1))
                    .Select(i => text.Substring(i, Gram)).ToHashSet(StringComparer.Ordinal);
            }).ToArray();
            _unique = _all.Select((grams, index) => grams.Where(g =>
                !_all.Where((_, i) => i != index).Any(other => other.Contains(g))).ToHashSet(StringComparer.Ordinal)).ToArray();
            _comparable = complete && _all.All(g => g.Count > 0);
        }

        // Require two *different*, non-overlapping chunks unique to one ID, plus substantial
        // coverage of the observed text. Identical/missing effects, a lone number, or text
        // supporting two rivals must not inherit art or a category from the first catalog row.
        internal TftAugmentCatalog.Card? Resolve(IReadOnlyList<string> lines)
        {
            var observed = TftAugmentCatalog.Normalize(string.Concat(lines));
            if (!_comparable || observed.Length < Gram * 2 || observed.Length > 1024)
                return null;

            var exclusive = new HashSet<string>();
            var chunks = Enumerable.Range(0, observed.Length - Gram + 1).Select(i => observed.Substring(i, Gram)).ToArray();
            var supported = -1;
            var matched = 0;
            for (var c = 0; c < _cards.Length; c++)
            {
                exclusive.Clear();
                var next = 0;
                var end = 0;
                var coverage = 0;
                for (var i = 0; i < chunks.Length; i++)
                {
                    var chunk = chunks[i];
                    if (!_all[c].Contains(chunk)) continue;
                    coverage += Math.Min(Gram, i + Gram - end);
                    end = i + Gram;
                    if (i < next || !_unique[c].Contains(chunk) || !exclusive.Add(chunk)) continue;
                    next = i + Gram;
                }
                if (exclusive.Count < 2) continue;
                if (supported >= 0) return null; // contradictory frame, even if one match is longer
                supported = c;
                matched = coverage;
            }
            return supported >= 0 && matched >= Math.Ceiling(observed.Length * 0.55) ? _cards[supported] : null;
        }
    }

    internal static TftAugmentCatalog.Card? ResolveOfferBody(CardCatalog catalog,
        TftAugmentCatalog.Card? title, IReadOnlyList<string> body) =>
        title is not null && catalog.Collisions.TryGetValue(title.Id, out var collision)
            ? collision.Resolve(body) ?? title
            : title;

    private static async Task ResolveVisibleIdentitiesAsync(OcrEngine engine, byte[] frame,
        CardCatalog catalog, TftAugmentCatalog.Card?[] slots, CancellationToken ct)
    {
        for (var slot = 0; slot < slots.Length; slot++)
        {
            if (slots[slot] is not { } title || !catalog.Collisions.ContainsKey(title.Id)) continue;
            // Same lane only. Do not use the neighboring offer or the catalog icon from a name hit.
            var body = await RecognizeLinesAsync(engine, frame, 336 + 432 * slot, 565, 384, 148, false, ct);
            slots[slot] = ResolveOfferBody(catalog, title, body);
        }
    }
}
