using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using OwlRec.Core.Games;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftRiotMatchHistoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 13, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MatchEnded = Now.AddMinutes(-10);
    private static readonly long NumericId = 7521536451;
    private static readonly string Self = new('R', 78);
    private const string Unit = "DA_Gnar19", Item = "TFT_Item_InfinityEdge";

    [Fact]
    public async Task DesktopDefaultIsOffEvenForAnEligibleMatch()
    {
        using var history = new TftRiotMatchHistory();
        var result = await history.LookupAsync(Request(), Catalog(), default);
        Assert.Equal(TftRiotMatchStatus.Disabled, result.Status);
        Assert.Null(result.Board);
        Assert.DoesNotContain(Self, Request().ToString());
        Assert.DoesNotContain("TW2_", Request().ToString());
    }

    [Fact]
    public async Task ExactMatchProjectsOnlyTheRequestedPlayerAndPreservesDuplicateUnitsAndItems()
    {
        using var handler = new FixtureHandler(Payload());
        using var history = Fixture(handler);
        var result = await history.LookupAsync(Request(), Catalog(), default);

        Assert.Equal(TftRiotMatchStatus.Ready, result.Status);
        var board = Assert.IsType<TftRiotFinalBoard>(result.Board);
        Assert.Equal(19, board.SetNumber);
        Assert.Equal(TftRiotBoardSource.RiotMatchV1, board.Source);
        Assert.Equal(new[] { Unit, Unit }, board.Units.Select(unit => unit.ChampionId));
        Assert.Equal(new[] { 2, 4 }, board.Units.Select(unit => unit.Stars));
        Assert.Equal(new[] { Item, Item }, board.Units[0].ItemIds);
        Assert.Empty(board.Units[1].ItemIds);
        Assert.DoesNotContain(Self, System.Text.Json.JsonSerializer.Serialize(board), StringComparison.Ordinal);
        Assert.Single(handler.Calls);
        Assert.Equal("https://sea.api.riotgames.com/tft/match/v1/matches/TW2_7521536451", handler.Calls[0].Uri);
        Assert.Equal(HttpMethod.Get, handler.Calls[0].Method);
        Assert.Equal("RGAPI-test-fixture", handler.Calls[0].Key);
    }

    [Theory]
    [InlineData("NA1", (int)TftRiotMatchRegion.Americas, "americas")]
    [InlineData("EUW1", (int)TftRiotMatchRegion.Europe, "europe")]
    [InlineData("ME1", (int)TftRiotMatchRegion.Europe, "europe")]
    [InlineData("KR", (int)TftRiotMatchRegion.Asia, "asia")]
    [InlineData("TW2", (int)TftRiotMatchRegion.Sea, "sea")]
    public async Task ResolvesOnlyExplicitOfficialPlatformRoutes(string platform, int route, string host)
    {
        var id = $"{platform}_{NumericId}";
        using var handler = new FixtureHandler(Payload(id));
        using var history = Fixture(handler);
        var result = await history.LookupAsync(Request() with { MatchId = id, Region = (TftRiotMatchRegion)route }, Catalog(), default);
        Assert.Equal(TftRiotMatchStatus.Ready, result.Status);
        Assert.Equal($"https://{host}.api.riotgames.com/tft/match/v1/matches/{id}", Assert.Single(handler.Calls).Uri);
    }

    [Theory]
    [InlineData("unknown-final-board")]
    [InlineData("wrong-platform-region")]
    [InlineData("unknown-region")]
    [InlineData("unqualified-id")]
    [InlineData("path-injection")]
    [InlineData("query-injection")]
    [InlineData("unsupported-platform")]
    [InlineData("bad-puuid")]
    [InlineData("not-completed")]
    [InlineData("unknown-placement")]
    [InlineData("double-up")]
    [InlineData("unknown-set")]
    public async Task IneligibleLookupDoesNotTouchTheTransportOrReadAnyCredentials(string invalid)
    {
        var request = invalid switch
        {
            "unknown-final-board" => Request() with { ConfirmedLocalFinalBoardMissing = false },
            "wrong-platform-region" => Request() with { Region = TftRiotMatchRegion.Asia },
            "unknown-region" => Request() with { Region = (TftRiotMatchRegion)99 },
            "unqualified-id" => Request() with { MatchId = "7521536451" },
            "path-injection" => Request() with { MatchId = "TW2_5/a" },
            "query-injection" => Request() with { MatchId = "TW2_5?key=x" },
            "unsupported-platform" => Request() with { MatchId = "PBE1_5" },
            "bad-puuid" => Request() with { SelfPuuid = "player-name" },
            "not-completed" => Request() with { VerifiedSelfFinishedAtUtc = Now.AddMinutes(1) },
            "unknown-placement" => Request() with { Placement = 0 },
            "double-up" => Request() with { QueueId = 1160 },
            _ => Request() with { SetNumber = 18 }
        };
        using var handler = new FixtureHandler(Payload());
        var secretsRead = 0;
        using var history = TftRiotMatchHistory.CreateFixtureTransport(handler,
            _ => { secretsRead++; return ValueTask.FromResult<string?>("RGAPI-test-fixture"); }, new FixtureClock());
        var result = await history.LookupAsync(request, Catalog(), default);
        Assert.Equal(TftRiotMatchStatus.NotEligible, result.Status);
        Assert.Null(result.Board);
        Assert.Equal(0, secretsRead);
        Assert.Empty(handler.Calls);
    }

    [Theory]
    [InlineData("another-match")]
    [InlineData("wrong-game-id")]
    [InlineData("wrong-snake-game-id")]
    [InlineData("wrong-player")]
    [InlineData("duplicate-player")]
    [InlineData("lowercase-self")]
    [InlineData("another-set")]
    [InlineData("another-core-name")]
    [InlineData("wrong-queue")]
    [InlineData("conflicting-queue")]
    [InlineData("wrong-placement")]
    [InlineData("not-final")]
    [InlineData("missing-termination")]
    [InlineData("wrong-window")]
    [InlineData("timestamp-not-ms")]
    [InlineData("future-match")]
    [InlineData("inconsistent-creation")]
    [InlineData("no-champions")]
    [InlineData("unknown-champion")]
    [InlineData("invalid-star")]
    [InlineData("unknown-item")]
    [InlineData("legacy-item-without-id")]
    [InlineData("numeric-equipment-conflict")]
    [InlineData("old-roster-schema")]
    public async Task InconsistentOrUnconfirmedUpstreamDataNeverProducesABoard(string invalid)
    {
        var root = Payload();
        var metadata = root["metadata"]!.AsObject();
        var info = root["info"]!.AsObject();
        var players = info["participants"]!.AsArray();
        var me = players[3]!.AsObject();
        var unit = me["units"]![0]!.AsObject();
        var request = Request();
        switch (invalid)
        {
            case "another-match": metadata["match_id"] = "TW2_42"; break;
            case "wrong-game-id": info["gameId"] = NumericId + 1; break;
            case "wrong-snake-game-id": info["game_id"] = NumericId + 1; break;
            case "wrong-player": me["puuid"] = new string('E', 78); break;
            case "duplicate-player": players[1]!["puuid"] = Self; break;
            case "lowercase-self": metadata["participants"]![3] = Self.ToLowerInvariant(); me["puuid"] = Self.ToLowerInvariant(); break;
            case "another-set": info["tft_set_number"] = 18; break;
            case "another-core-name": info["tft_set_core_name"] = "TFTSet18"; break;
            case "wrong-queue": info["queue_id"] = 1090; break;
            case "conflicting-queue": info["queueId"] = 1090; break;
            case "wrong-placement": me["placement"] = 6; break;
            case "not-final": info["endOfGameResult"] = "Abort_TooFewPlayers"; break;
            case "missing-termination": info.Remove("endOfGameResult"); break;
            case "wrong-window": request = request with { VerifiedSelfFinishedAtUtc = MatchEnded.AddHours(-3) }; break;
            case "timestamp-not-ms": info["game_datetime"] = MatchEnded.ToUnixTimeSeconds(); break;
            case "future-match": info["game_datetime"] = Now.AddMinutes(5).ToUnixTimeMilliseconds(); break;
            case "inconsistent-creation": info["gameCreation"] = MatchEnded.ToUnixTimeMilliseconds(); break;
            case "no-champions": me["units"] = new JsonArray(); break;
            case "unknown-champion": unit["character_id"] = "DA_SomeNewName19"; break;
            case "invalid-star": unit["tier"] = 0; break;
            case "unknown-item": unit["itemNames"] = new JsonArray("NotInSameSet"); break;
            case "legacy-item-without-id": unit.Remove("itemNames"); break;
            case "numeric-equipment-conflict": unit["itemNames"] = new JsonArray(); break;
            case "old-roster-schema": metadata["data_version"] = "1"; break;
        }
        using var handler = new FixtureHandler(root);
        using var history = Fixture(handler);
        var result = await history.LookupAsync(request, Catalog(), default);
        Assert.Equal(TftRiotMatchStatus.Unverified, result.Status);
        Assert.Null(result.Board);
        Assert.Single(handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, (int)TftRiotMatchStatus.NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests, (int)TftRiotMatchStatus.RateLimited)]
    [InlineData(HttpStatusCode.Forbidden, (int)TftRiotMatchStatus.Unauthorized)]
    [InlineData(HttpStatusCode.BadGateway, (int)TftRiotMatchStatus.Unavailable)]
    [InlineData(HttpStatusCode.Redirect, (int)TftRiotMatchStatus.Unverified)]
    public async Task ErrorsAndRedirectsHaveNoBoardAndNeverTriggerRetries(HttpStatusCode status, int expected)
    {
        using var handler = new FixtureHandler(Payload()) { Code = status };
        using var history = Fixture(handler);
        var result = await history.LookupAsync(Request(), Catalog(), default);
        Assert.Equal((TftRiotMatchStatus)expected, result.Status);
        Assert.Null(result.Board);
        Assert.Single(handler.Calls);
    }

    [Fact]
    public async Task BoundedResponsesTimeoutAndHonorCallerCancellation()
    {
        using var handler = new FixtureHandler(Payload()) { Oversize = true };
        using var history = Fixture(handler);
        Assert.Equal(TftRiotMatchStatus.Unverified, (await history.LookupAsync(Request(), Catalog(), default)).Status);

        using var delayed = new FixtureHandler(Payload()) { Stall = true };
        using var shortClient = TftRiotMatchHistory.CreateFixtureTransport(delayed,
            _ => ValueTask.FromResult<string?>("RGAPI-test-fixture"), new FixtureClock(), TimeSpan.FromMilliseconds(40));
        Assert.Equal(TftRiotMatchStatus.TimedOut, (await shortClient.LookupAsync(Request(), Catalog(), default)).Status);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shortClient.LookupAsync(Request(), Catalog(), canceled.Token));
    }

    [Fact]
    public async Task InvalidKeyAndNetworkPayloadsAreNeverUsedAsProof()
    {
        using var handler = new FixtureHandler(Payload());
        using var unconfigured = TftRiotMatchHistory.CreateFixtureTransport(handler,
            _ => ValueTask.FromResult<string?>(null), new FixtureClock());
        Assert.Equal(TftRiotMatchStatus.Disabled, (await unconfigured.LookupAsync(Request(), Catalog(), default)).Status);
        Assert.Empty(handler.Calls);

        using var malformed = new FixtureHandler(Payload()) { RawBody = "{ invalid }" };
        using var malformedClient = Fixture(malformed);
        Assert.Equal(TftRiotMatchStatus.Unverified, (await malformedClient.LookupAsync(Request(), Catalog(), default)).Status);

        using var spoofed = new FixtureHandler(Payload()) { FinalUri = new Uri("https://example.invalid/substitute") };
        using var spoofedClient = Fixture(spoofed);
        Assert.Equal(TftRiotMatchStatus.Unverified, (await spoofedClient.LookupAsync(Request(), Catalog(), default)).Status);
        Assert.Single(spoofed.Calls);
    }

    private static TftRiotMatchLookup Request() =>
        new(TftRiotMatchRegion.Sea, $"TW2_{NumericId}", Self, 1100, 19, 4, MatchEnded.AddSeconds(-200), true);
    private static TftRiotMatchCatalog Catalog() => new(19, "TFTSet19", [Unit], [Item]);
    private static TftRiotMatchHistory Fixture(HttpMessageHandler handler) =>
        TftRiotMatchHistory.CreateFixtureTransport(handler, _ => ValueTask.FromResult<string?>("RGAPI-test-fixture"), new FixtureClock());

    private static JsonObject Payload(string? id = null)
    {
        var identities = new JsonArray();
        var players = new JsonArray();
        for (var i = 0; i < 8; i++)
        {
            var puuid = i == 3 ? Self : new string((char)('A' + i), 78);
            identities.Add(puuid);
            players.Add(new JsonObject
            {
                ["puuid"] = puuid,
                ["placement"] = i + 1,
                ["last_round"] = 33,
                ["time_eliminated"] = 1977.827,
                ["units"] = i == 3
                    ? new JsonArray(
                        new JsonObject { ["character_id"] = Unit, ["tier"] = 2, ["itemNames"] = new JsonArray(Item, Item), ["items"] = new JsonArray(2, 2) },
                        new JsonObject { ["character_id"] = Unit, ["tier"] = 4, ["itemNames"] = new JsonArray() })
                    : new JsonArray(new JsonObject { ["character_id"] = "NeverExposeOpponent" })
            });
        }
        return new()
        {
            ["metadata"] = new JsonObject { ["match_id"] = id ?? Request().MatchId, ["data_version"] = "5", ["participants"] = identities },
            ["info"] = new JsonObject
            {
                ["gameId"] = NumericId,
                ["gameCreation"] = MatchEnded.AddSeconds(-2226).ToUnixTimeMilliseconds(),
                ["game_datetime"] = MatchEnded.ToUnixTimeMilliseconds(), ["game_length"] = 2177.827,
                ["queue_id"] = 1100, ["queueId"] = 1100, ["tft_set_number"] = 19, ["tft_set_core_name"] = "TFTSet19",
                ["endOfGameResult"] = "GameComplete", ["participants"] = players
            }
        };
    }

    private sealed class FixtureClock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }

    private sealed class FixtureHandler(JsonObject body) : HttpMessageHandler
    {
        internal List<(string Uri, HttpMethod Method, string Key)> Calls { get; } = [];
        internal HttpStatusCode Code { get; init; } = HttpStatusCode.OK;
        internal bool Oversize { get; init; }
        internal bool Stall { get; init; }
        internal string? RawBody { get; init; }
        internal Uri? FinalUri { get; init; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add((request.RequestUri!.AbsoluteUri, request.Method, request.Headers.GetValues("X-Riot-Token").Single()));
            if (Stall) await Task.Delay(Timeout.Infinite, cancellationToken);
            return new(Code)
            {
                Content = new StringContent(Oversize ? new string(' ', 600_000) : RawBody ?? body.ToJsonString(), Encoding.UTF8, "application/json"),
                RequestMessage = FinalUri is null ? null : new HttpRequestMessage(HttpMethod.Get, FinalUri)
            };
        }
    }
}
