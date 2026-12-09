using System.Text.Json;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

internal static class TftFinalBoardReader
{
    // Call only for the known local player after the enclosing match identity and final placement are verified.
    internal static TftFinalBoard? Read(JsonElement player, string? setCoreName)
    {
        var pieces = RiotLocalClient.Property(player, "boardPieces");
        if (pieces.ValueKind != JsonValueKind.Array || pieces.GetArrayLength() is 0 or > 40) return null;

        var units = new List<TftBoardUnit>(pieces.GetArrayLength());
        foreach (var piece in pieces.EnumerateArray())
        {
            if (RiotLocalClient.Text(piece, "championName") is not { } name || !IsGameId(name) ||
                RiotLocalClient.Integer(piece, "starLevel") is not { } stars || stars is < 1 or > 9)
                return null; // Never present a truncated roster as the final board.
            units.Add(new TftBoardUnit(name, stars, ReadItems(piece)));
        }
        return new TftFinalBoard(units, ReadSetNumber(setCoreName));
    }

    internal static int? ReadSetNumber(string? setCoreName)
    {
        const string prefix = "TFTSet";
        return setCoreName?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true &&
               int.TryParse(setCoreName.AsSpan(prefix.Length), System.Globalization.NumberStyles.None,
                   System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
    }

    private static string[]? ReadItems(JsonElement piece)
    {
        var items = RiotLocalClient.Property(piece, "itemNames");
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > 20) return null;
        var result = new List<string>(items.GetArrayLength());
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } name || !IsGameId(name)) return null;
            result.Add(name);
        }
        return result.ToArray();
    }

    private static bool IsGameId(string value) =>
        value.Length is > 0 and <= 100 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');
}
