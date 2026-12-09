using System.Text.Json;

namespace OwlRec.Plugin.TftAugments;

// A clipboard code is an exact selector, never a live solver input. Only the
// roster independently published before play or explicitly registered out of
// match supplies the search's actual inputs. Nothing here reads the game.
internal sealed class TftSmitchPlannerLiveLineups
{
    internal sealed record Lineup(TftPlanCatalog Catalog, IReadOnlyList<TftPlanUnit> Units, DateTimeOffset ExpiresAt);
    internal sealed record HotkeySelection(string State, Lineup? Approved = null, int[]? Key = null);
    private const int MaxSaved = 8;
    private readonly List<(string Key, Lineup Plan)> _saved = [];

    internal void Register(int[] ids, TftPlanCatalog catalog, IReadOnlyList<TftPlanUnit> units, DateTimeOffset expires)
    {
        var key = Key(ids);
        _saved.RemoveAll(p => p.Key == key);
        if (_saved.Count >= MaxSaved) _saved.RemoveAt(0);
        _saved.Add((key, new(catalog, units.ToArray(), expires)));
    }

    internal Lineup? Find(int[] selector, TftPlanCatalog? catalog, DateTimeOffset publicUntil, DateTimeOffset now)
    {
        if (selector.Distinct().Count() != selector.Length) return null;
        _saved.RemoveAll(p => p.Plan.ExpiresAt <= now);
        var key = Key(selector);
        foreach (var (saved, plan) in _saved)
            if (saved == key) return plan;
        return now < publicUntil && catalog?.PublicLineups.TryGetValue(key, out var units) == true
            ? new(catalog, units, publicUntil) : null;
    }

    internal void Clear() => _saved.Clear();

    internal HotkeySelection SelectForHotkey(Func<string?> read, Func<bool> mayContinue, TftSmitchPlannerClipboardSession clipboard,
        bool hasSavedPlan, TftPlanCatalog? catalog, DateTimeOffset catalogUntil, DateTimeOffset now)
    {
        if (!mayContinue()) return new("blocked");
        var (state, ids) = clipboard.ForLiveSelection(read, hasSavedPlan);
        if (!mayContinue()) return new("blocked");
        if (ids is null) return new(state == "invalid" && hasSavedPlan ? "invalidRecall" : state);
        if (Find(ids, catalog, catalogUntil, now) is { } lineup) return new("workingLocal", lineup, ids);

        var verifiedCatalog = now < catalogUntil ? catalog : null;
        var error = verifiedCatalog is null ? TftSmitchPlannerClipboardSession.ValidatePinnedSet19(ids)
            : TftSmitchPlannerLogic.Resolve(ids, verifiedCatalog).Error;
        if (error != TftPlanImportError.None) return new(TftSmitchPlannerClipboardSession.ErrorKey(error));
        clipboard.QueueValidated(ids);
        return new(verifiedCatalog is null ? "liveCatalogMissing" : "liveCodeNotRegistered");
    }

    internal static string Key(IEnumerable<int> ids) => string.Join(',', ids.Distinct().Order());

    internal static IReadOnlyDictionary<string, TftPlanUnit[]> ReadPublic(JsonElement root, TftPlanCatalog catalog)
    {
        var result = new Dictionary<string, TftPlanUnit[]>(StringComparer.Ordinal);
        var comps = Field(root, "comps");
        if (comps.ValueKind != JsonValueKind.Array || comps.GetArrayLength() is 0 or > 512) return result;
        var shares = Field(root, "shareCodes");
        var unitCodes = catalog.Codes.Where(x => x.Value.Length == 1)
            .GroupBy(x => x.Value[0].Key, StringComparer.Ordinal).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().Key, StringComparer.Ordinal);
        foreach (var comp in comps.EnumerateArray())
        {
            if (Text(comp, "id") is not { Length: > 0 and <= 100 } id || id.StartsWith("s19pbe", StringComparison.OrdinalIgnoreCase) ||
                Text(comp, "status") != "ready" ||
                Text(Field(comp, "statsMeta"), "version") != "19.1") continue;
            var boards = Field(comp, "boards");
            // The provider's public copy button emits these literal codes. Accept
            // only codes attached to this complete, live-patch published record.
            var share = Field(shares, id);
            var level = Field(share, "lv");
            if (level.ValueKind == JsonValueKind.Number && level.TryGetInt32(out var lv) && lv is >= 5 and <= 10 &&
                IsPublishedBoard(Field(boards, $"lv{lv}")))
            {
                var (error, ids) = TftSmitchPlannerLogic.Decode(Text(share, "code"));
                if (error == TftPlanImportError.None) Add(ids);
            }

            // The live pinned web editor can also serialize another fully
            // published board for the same guide. Match the whole exact roster,
            // never a core, subset, missing unit, or tier suggestion.
            for (var boardLevel = 5; boardLevel <= 10; boardLevel++)
            {
                var board = Field(boards, $"lv{boardLevel}");
                if (!IsPublishedBoard(board)) continue;
                var all = Field(board, "units");
                if (all.ValueKind != JsonValueKind.Array || all.GetArrayLength() is < 4 or > 10) continue;
                var exact = new List<int>(all.GetArrayLength());
                foreach (var unit in all.EnumerateArray())
                {
                    if (Text(unit, "key") is not { } unitKey || !unitCodes.TryGetValue(unitKey, out var code) || exact.Contains(code)) break;
                    exact.Add(code);
                }
                if (exact.Count == all.GetArrayLength()) Add(exact.ToArray());
            }
        }
        return result;

        void Add(int[] ids)
        {
            if (result.Count >= 2048 || ids.Length is < 4 or > 10 || ids.Distinct().Count() != ids.Length) return;
            var (error, units) = TftSmitchPlannerLogic.Resolve(ids, catalog);
            if (error == TftPlanImportError.None && units.Length == ids.Length) result.TryAdd(Key(ids), units);
        }
    }

    private static bool IsPublishedBoard(JsonElement board) => Text(board, "status") == "ok" &&
        Text(board, "source") is "owner" or "derived" or "pros";
    private static JsonElement Field(JsonElement item, string key) => item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(key, out var result) ? result : default;
    private static string? Text(JsonElement item, string key) => Field(item, key) is { ValueKind: JsonValueKind.String } text
        ? text.GetString() : null;
}
