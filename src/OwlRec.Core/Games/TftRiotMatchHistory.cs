using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace OwlRec.Core.Games;

internal enum TftRiotMatchRegion { Unknown, Americas, Asia, Europe, Sea }

internal enum TftRiotMatchStatus
{
    Disabled, NotEligible, NotFound, RateLimited, Unauthorized, Unverified, Unavailable, TimedOut, Ready
}

// Server-side only input. Never put the exact match ID or linked account PUUID
// into browser payloads, exported clip metadata, or diagnostics.
internal sealed record TftRiotMatchLookup(
    TftRiotMatchRegion Region, string MatchId, string SelfPuuid, int QueueId, int SetNumber, int Placement,
    DateTimeOffset VerifiedSelfFinishedAtUtc, bool ConfirmedLocalFinalBoardMissing)
{
    public override string ToString() => nameof(TftRiotMatchLookup);
}

// Caller supplies a trusted exact-set catalog. Do not derive IDs from translated
// names, reconstruct missing equipment IDs, or use a live-set catalog for an archive.
internal sealed class TftRiotMatchCatalog
{
    private readonly HashSet<string> _champions;
    private readonly HashSet<string> _items;
    internal int SetNumber { get; }
    internal string SetCoreName { get; }

    internal TftRiotMatchCatalog(int setNumber, string setCoreName, IEnumerable<string> championIds, IEnumerable<string> itemIds)
    {
        SetNumber = setNumber;
        SetCoreName = setCoreName;
        _champions = new(championIds, StringComparer.Ordinal);
        _items = new(itemIds, StringComparer.Ordinal);
    }

    internal bool HasChampion(string id) => _champions.Contains(id);
    internal bool HasItem(string id) => _items.Contains(id);
}

internal sealed record TftRiotFinalUnit(string ChampionId, int Stars, IReadOnlyList<string> ItemIds);
internal enum TftRiotBoardSource { RiotMatchV1 }
internal sealed record TftRiotFinalBoard(int SetNumber, IReadOnlyList<TftRiotFinalUnit> Units)
{
    internal TftRiotBoardSource Source => TftRiotBoardSource.RiotMatchV1;
}
internal sealed record TftRiotMatchResult(TftRiotMatchStatus Status, TftRiotFinalBoard? Board = null);

/// <summary>
/// A bounded prototype for the official TFT-MATCH-V1 response. No desktop caller,
/// app setting, credential lookup, log, live polling, or persistence is provided.
/// </summary>
internal sealed class TftRiotMatchHistory : IDisposable
{
    private const int MaxResponseBytes = 512 * 1024;
    private static readonly DateTimeOffset EarliestTftMatch = new(2019, 6, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly HttpClient? _http;
    private readonly Func<CancellationToken, ValueTask<string?>>? _readApprovedServerKey;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _timeout;

    // Default is deliberately offline. A public client must never be given Riot's production key.
    internal TftRiotMatchHistory() : this(null, null, TimeProvider.System, TimeSpan.FromSeconds(5)) { }

    private TftRiotMatchHistory(HttpMessageHandler? transport, Func<CancellationToken, ValueTask<string?>>? readApprovedServerKey,
        TimeProvider clock, TimeSpan timeout)
    {
        _http = transport is not null ? new HttpClient(transport, disposeHandler: true) : null;
        _readApprovedServerKey = readApprovedServerKey;
        _clock = clock;
        _timeout = timeout;
    }

    // Only a separately deployed, approved server may compose this factory. It must obtain
    // ownership and consent through Riot Sign On before accepting any lookup. The app does not call it.
    internal static TftRiotMatchHistory CreateApprovedServerTransport(Func<CancellationToken, ValueTask<string?>> readApprovedServerKey) =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(3) },
            readApprovedServerKey, TimeProvider.System, TimeSpan.FromSeconds(5));

    internal static TftRiotMatchHistory CreateFixtureTransport(HttpMessageHandler handler,
        Func<CancellationToken, ValueTask<string?>> key, TimeProvider clock, TimeSpan? timeout = null) =>
        new(handler, key, clock, timeout ?? TimeSpan.FromSeconds(5));

    internal async Task<TftRiotMatchResult> LookupAsync(TftRiotMatchLookup lookup, TftRiotMatchCatalog catalog, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_http is null || _readApprovedServerKey is null) return new(TftRiotMatchStatus.Disabled);
        var now = _clock.GetUtcNow();
        if (!lookup.ConfirmedLocalFinalBoardMissing || lookup.QueueId is not (1090 or 1100) ||
            lookup.Placement is < 1 or > 8 || lookup.SetNumber < 2 || lookup.SetNumber != catalog.SetNumber ||
            string.IsNullOrWhiteSpace(catalog.SetCoreName) || !IsValidPuuid(lookup.SelfPuuid) ||
            lookup.VerifiedSelfFinishedAtUtc < EarliestTftMatch || lookup.VerifiedSelfFinishedAtUtc > now ||
            !TryResolveMatch(lookup, out var endpoint, out var numericMatchId))
            return new(TftRiotMatchStatus.NotEligible);

        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
        attempt.CancelAfter(_timeout);
        try
        {
            var key = await _readApprovedServerKey(attempt.Token).AsTask().WaitAsync(attempt.Token);
            if (key is not { Length: >= 13 and <= 128 } || !key.StartsWith("RGAPI-", StringComparison.Ordinal) ||
                !key.All(IsAsciiIdentifier)) return new(TftRiotMatchStatus.Disabled);
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("X-Riot-Token", key);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token);
            if (response.RequestMessage?.RequestUri is { } final && final.AbsoluteUri != endpoint.AbsoluteUri)
                return new(TftRiotMatchStatus.Unverified);
            var status = response.StatusCode switch
            {
                HttpStatusCode.OK => TftRiotMatchStatus.Ready,
                HttpStatusCode.NotFound => TftRiotMatchStatus.NotFound,
                HttpStatusCode.TooManyRequests => TftRiotMatchStatus.RateLimited,
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => TftRiotMatchStatus.Unauthorized,
                >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest => TftRiotMatchStatus.Unverified,
                _ => TftRiotMatchStatus.Unavailable
            };
            if (status is not TftRiotMatchStatus.Ready) return new(status);
            if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
                response.Content.Headers.ContentLength > MaxResponseBytes)
                return new(TftRiotMatchStatus.Unverified);

            await using var stream = await response.Content.ReadAsStreamAsync(attempt.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int length;
            while ((length = await stream.ReadAsync(chunk, attempt.Token)) > 0)
            {
                if (buffer.Length + length > MaxResponseBytes) return new(TftRiotMatchStatus.Unverified);
                buffer.Write(chunk, 0, length);
            }
            buffer.Position = 0;
            using var document = JsonDocument.Parse(buffer, new JsonDocumentOptions { MaxDepth = 20 });
            return TryProjectBoard(document.RootElement, lookup, catalog, numericMatchId, now) is { } board
                ? new(TftRiotMatchStatus.Ready, board) : new(TftRiotMatchStatus.Unverified);
        }
        // Never surface upstream exceptions, request headers/URLs or raw response bodies.
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(TftRiotMatchStatus.TimedOut); }
        catch (JsonException) { return new(TftRiotMatchStatus.Unverified); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
        {
            return new(TftRiotMatchStatus.Unavailable);
        }
    }

    private static TftRiotFinalBoard? TryProjectBoard(JsonElement root, TftRiotMatchLookup expected, TftRiotMatchCatalog catalog,
        long numericMatchId, DateTimeOffset now)
    {
        if (!UniqueObject(root) || !root.TryGetProperty("metadata", out var metadata) || !UniqueObject(metadata) ||
            !root.TryGetProperty("info", out var info) || !UniqueObject(info) ||
            ReadString(metadata, "match_id") != expected.MatchId ||
            !int.TryParse(ReadString(metadata, "data_version"), NumberStyles.None, CultureInfo.InvariantCulture, out var schema) || schema < 2 ||
            !info.TryGetProperty("queue_id", out var queue) || !IntegerEquals(queue, expected.QueueId) ||
            !OptionalIntegerEquals(info, "queueId", expected.QueueId) ||
            !OptionalIntegerEquals(info, "gameId", numericMatchId) || !OptionalIntegerEquals(info, "game_id", numericMatchId) ||
            !info.TryGetProperty("tft_set_number", out var set) || !IntegerEquals(set, expected.SetNumber) ||
            ReadString(info, "tft_set_core_name") != catalog.SetCoreName ||
            ReadString(info, "endOfGameResult") != "GameComplete" ||
            !TryReadNumber(info, "game_length", out var gameLength) || gameLength is < 60 or > 14_400 ||
            !TryReadMatchTime(info, "game_datetime", now, out var wholeMatchEnd) ||
            !ConsistentCreationTime(info, wholeMatchEnd, gameLength, now) ||
            !metadata.TryGetProperty("participants", out var identities) || identities.ValueKind is not JsonValueKind.Array ||
            identities.GetArrayLength() != 8 || !info.TryGetProperty("participants", out var players) ||
            players.ValueKind is not JsonValueKind.Array || players.GetArrayLength() != 8)
            return null;

        var participants = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in identities.EnumerateArray())
            if (id.ValueKind != JsonValueKind.String || id.GetString() is not { } puuid ||
                !IsValidPuuid(puuid) || !participants.Add(puuid)) return null;
        if (!participants.Contains(expected.SelfPuuid)) return null;

        JsonElement me = default;
        foreach (var player in players.EnumerateArray())
        {
            if (!UniqueObject(player) || ReadString(player, "puuid") is not { } identity || !participants.Remove(identity)) return null;
            if (identity == expected.SelfPuuid) me = player;
        }
        if (participants.Count != 0 || me.ValueKind != JsonValueKind.Object ||
            !me.TryGetProperty("placement", out var placement) || !IntegerEquals(placement, expected.Placement) ||
            !me.TryGetProperty("last_round", out var round) || round.ValueKind != JsonValueKind.Number ||
            !round.TryGetInt32(out var lastRound) || lastRound < 1 ||
            !TryReadNumber(me, "time_eliminated", out var survived) || survived <= 0 || survived > gameLength + 60 ||
            Math.Abs((wholeMatchEnd - expected.VerifiedSelfFinishedAtUtc).TotalSeconds - (gameLength - survived)) > 180 ||
            !me.TryGetProperty("units", out var units) || units.ValueKind is not JsonValueKind.Array || units.GetArrayLength() is < 1 or > 32)
            return null;

        var roster = new List<TftRiotFinalUnit>(units.GetArrayLength());
        foreach (var unit in units.EnumerateArray())
        {
            if (!UniqueObject(unit) || ReadString(unit, "character_id") is not { } champion || !IsCanonicalId(champion) ||
                !catalog.HasChampion(champion) || !unit.TryGetProperty("tier", out var tier) ||
                tier.ValueKind != JsonValueKind.Number || !tier.TryGetInt32(out var stars) || stars is < 1 or > 4 ||
                !unit.TryGetProperty("itemNames", out var items) || items.ValueKind is not JsonValueKind.Array ||
                items.GetArrayLength() > 8 ||
                (unit.TryGetProperty("items", out var legacy) && (legacy.ValueKind is not JsonValueKind.Array ||
                    (legacy.GetArrayLength() != 0 && legacy.GetArrayLength() != items.GetArrayLength())))) return null;
            var equipment = new List<string>(items.GetArrayLength());
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } id ||
                    !IsCanonicalId(id) || !catalog.HasItem(id)) return null;
                equipment.Add(id);
            }
            // Repeated units and repeated slotted items are real match data.
            roster.Add(new(champion, stars, equipment.AsReadOnly()));
        }
        return new(expected.SetNumber, roster.AsReadOnly());
    }

    private static bool TryReadMatchTime(JsonElement value, string key, DateTimeOffset now, out DateTimeOffset timestamp)
    {
        timestamp = default;
        if (!value.TryGetProperty(key, out var token) || token.ValueKind != JsonValueKind.Number ||
            !token.TryGetInt64(out var unixMilliseconds) || unixMilliseconds < EarliestTftMatch.ToUnixTimeMilliseconds() ||
            unixMilliseconds > now.ToUnixTimeMilliseconds()) return false;
        timestamp = DateTimeOffset.FromUnixTimeMilliseconds(unixMilliseconds);
        return true;
    }

    private static bool ConsistentCreationTime(JsonElement info, DateTimeOffset end, double gameLength, DateTimeOffset now)
    {
        // Riot exposes the game-creation clock separately from the end timestamp.
        // Allow for server loading time, but do not substitute clocks for identity.
        return !info.TryGetProperty("gameCreation", out _) ||
            (TryReadMatchTime(info, "gameCreation", now, out var creation) && creation < end &&
             Math.Abs((end - creation).TotalSeconds - gameLength) <= 180);
    }

    private static bool TryResolveMatch(TftRiotMatchLookup lookup, out Uri endpoint, out long gameId)
    {
        endpoint = null!;
        gameId = 0;
        if (lookup.MatchId is not { Length: >= 5 and <= 27 }) return false;
        var id = lookup.MatchId.AsSpan();
        var separator = id.IndexOf('_');
        if (separator is < 2 or > 4 || id.Length <= separator + 1 || id[separator + 1] == '0' || id[(separator + 1)..].IndexOfAnyExceptInRange('0', '9') >= 0 ||
            !long.TryParse(id[(separator + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out gameId) || gameId <= 0) return false;
        var platform = id[..separator].ToString();
        var expectedRoute = platform switch
        {
            "NA1" or "BR1" or "LA1" or "LA2" => TftRiotMatchRegion.Americas,
            "JP1" or "KR" => TftRiotMatchRegion.Asia,
            "EUW1" or "EUN1" or "TR1" or "RU" or "ME1" => TftRiotMatchRegion.Europe,
            "TW2" or "SG2" or "VN2" or "PH2" or "TH2" or "OC1" => TftRiotMatchRegion.Sea,
            _ => TftRiotMatchRegion.Unknown
        };
        var baseUri = lookup.Region switch
        {
            TftRiotMatchRegion.Americas => "https://americas.api.riotgames.com/",
            TftRiotMatchRegion.Asia => "https://asia.api.riotgames.com/",
            TftRiotMatchRegion.Europe => "https://europe.api.riotgames.com/",
            TftRiotMatchRegion.Sea => "https://sea.api.riotgames.com/",
            _ => null
        };
        if (baseUri is null || expectedRoute != lookup.Region) return false;
        endpoint = new Uri(baseUri + "tft/match/v1/matches/" + lookup.MatchId, UriKind.Absolute);
        return true;
    }

    private static bool UniqueObject(JsonElement node)
    {
        if (node.ValueKind != JsonValueKind.Object) return false;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in node.EnumerateObject())
            if (!keys.Add(field.Name)) return false;
        return true;
    }

    private static string? ReadString(JsonElement parent, string property) =>
        parent.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool IntegerEquals(JsonElement value, long expected) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number == expected;

    private static bool OptionalIntegerEquals(JsonElement parent, string name, long expected) =>
        !parent.TryGetProperty(name, out var value) || IntegerEquals(value, expected);

    private static bool TryReadNumber(JsonElement parent, string name, out double result)
    {
        result = 0;
        return parent.TryGetProperty(name, out var number) && number.ValueKind == JsonValueKind.Number &&
            number.TryGetDouble(out result) && double.IsFinite(result);
    }

    private static bool IsAsciiIdentifier(char character) => char.IsAsciiLetterOrDigit(character) || character is '_' or '-';
    private static bool IsValidPuuid(string? value) => value is { Length: 78 } && value.All(IsAsciiIdentifier);
    private static bool IsCanonicalId(string value) => value is { Length: > 0 and <= 96 } && value.All(IsAsciiIdentifier);

    public void Dispose() => _http?.Dispose();
}
