using System.Globalization;
using System.Runtime.InteropServices;

namespace OwlRec.Plugin.TftAugments;

// Per process / plugin instance, no file, setting, diagnostic, HTTP or game-state dependency.
// Only bounded parsed IDs are retained; the clipboard string never leaves ReadCode.
internal sealed class TftSmitchPlannerClipboardSession
{
    private int[]? _preparedIds;
    private int[]? _pendingIds;

    // Numeric-only Set19/19.1 validator from Choko TFT Lab's public code table:
    // https://www.chokomkp.com/data/s19/site-data.json. TFTEZ's independently
    // checked Set19 builder corrects 449/44a/44b for Graves/Nasus/Mordekaiser.
    // No roster, images, names or dynamic data are used to validate a clipboard code in match.
    private const string UniqueSet19Codes =
        "3e93ea3ec3ed3ee3ef3f03f13f23f33f43f53f63f73f83fa3fb3fc3fd3fe3ff400401402403404405406407408409" +
        "40a40b40c40d40e40f41041141241341441541641741841941a41c41d41e42042142242342442542642742842942a" +
        "42c42d42e42f43043143243343443543643743843943a43b43c43d43e43f44044144244344444544744844944a44b44f";
    private static readonly HashSet<int> PinnedSet19 =
        Enumerable.Range(0, UniqueSet19Codes.Length / 3).Select(i =>
            int.Parse(UniqueSet19Codes.AsSpan(i * 3, 3), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToHashSet();

    internal static TftPlanImportError ValidatePinnedSet19(int[] ids)
    {
        foreach (var id in ids)
        {
            if (!PinnedSet19.Contains(id)) return TftPlanImportError.UnknownUnit;
        }
        return ids.Length == 0 ? TftPlanImportError.Invalid : TftPlanImportError.None;
    }

    internal string Recall(Func<string?> read, bool canRecall, Func<int[], TftPlanImportError> validate)
    {
        var (state, ids) = ReadCode(read);
        if (ids is null) return state == "blocked" ? (canRecall ? "recall" : "prepare") : state;
        if (canRecall && _preparedIds is not null && ids.AsSpan().SequenceEqual(_preparedIds))
            return "recall";
        var validity = validate(ids);
        if (validity != TftPlanImportError.None) return ErrorKey(validity);
        _pendingIds = ids;
        return "queuedClipboard";
    }

    internal (string State, int[]? Ids) ForLiveSelection(Func<string?> read, bool canRecall)
    {
        var (state, ids) = ReadCode(read);
        if (ids is null) return (state == "blocked" ? (canRecall ? "recall" : "prepare") : state, null);
        if (canRecall && _preparedIds is not null && ids.Distinct().Count() == ids.Length &&
            TftSmitchPlannerLiveLineups.Key(ids) == TftSmitchPlannerLiveLineups.Key(_preparedIds)) return ("recall", null);
        return ("working", ids);
    }

    internal (string State, int[]? Ids) ForRegistration(Func<string?> read) => ReadCode(read);

    internal void QueueValidated(int[] ids) => _pendingIds = ids.ToArray();

    internal (string State, int[]? Ids) ForPreparation(Func<string?> read, Func<int[], TftPlanImportError> validate)
    {
        var (state, ids) = ReadCode(read);
        if (state == "blocked") return (state, null);
        if (ids is not null)
        {
            var validity = validate(ids);
            if (validity == TftPlanImportError.None) return ("working", ids);
            state = ErrorKey(validity);
        }
        // A new valid clipboard code takes priority. Unrelated clipboard content doesn't
        // destroy the user's earlier explicit import.
        return _pendingIds is { } pending ? ("working", pending.ToArray()) : (state, null);
    }

    internal void Prepared(int[] ids)
    {
        _preparedIds = ids.ToArray();
        _pendingIds = null;
    }

    internal void Clear()
    {
        _preparedIds = null;
        _pendingIds = null;
    }

    private static (string State, int[]? Ids) ReadCode(Func<string?> read)
    {
        try
        {
            var decoded = TftSmitchPlannerLogic.Decode(read());
            return decoded.Error == TftPlanImportError.None ? ("working", decoded.Codes) : (ErrorKey(decoded.Error), null);
        }
        catch (OperationCanceledException) { return ("blocked", null); }
        catch (ExternalException) { return ("clipboardBusy", null); }
    }

    internal static string ErrorKey(TftPlanImportError error) => error switch
    {
        TftPlanImportError.WrongSet => "wrongSet",
        TftPlanImportError.UnknownUnit => "unknown",
        TftPlanImportError.AmbiguousUnit => "ambiguous",
        _ => "invalid"
    };
}
