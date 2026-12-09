using OwlRec.Core.Games;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class LorLocalDeckCharacterTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-09T00:00:00Z");
    private const string Active = """
      { "PlayerName": "local username", "OpponentName": "AI or human", "GameState": "InProgress",
        "Rectangles": [
          { "CardCode": "01IO009", "LocalPlayer": false },
          { "CardCode": "01FR009", "LocalPlayer": true }
        ] }
      """;
    private const string Menus = """{ "GameState": "Menus", "Rectangles": [] }""";
    private const string Deck = """
      { "DeckCode": "CEAAAA", "CardsInDeck": { "01DE012": 3, "01fr009": 1, "01DE002": 26,
        "01FR009": 1, "01IO009": 0, "01DE012T2": 1, "09DE034": "2", "09BC001": -3 } }
      """;

    [Fact]
    public void OnlyOwnDeckSuppliesRecognizedChampions()
    {
        var parser = new LorEventParser();
        Assert.False(parser.ParseDecklistJson(Deck));
        var started = Assert.IsType<MatchInfo>(parser.ParsePositionalRectanglesJson(Active, Start)?.MatchStarted);
        Assert.Null(started.Metadata?.CharacterName);
        Assert.Null(started.Metadata?.ChampionName);
        Assert.True(parser.ParseDecklistJson(Deck));
        Assert.Equal("Braum / Garen", parser.CharacterName);
        Assert.Null(parser.GetCharacterNameForRecording(Start.AddTicks(-1)));
        Assert.Equal("Braum / Garen", parser.GetCharacterNameForRecording(Start));
        Assert.Equal("Braum / Garen", parser.SnapshotMetadata(Start).CharacterName);
        Assert.Null(parser.SnapshotMetadata(Start).ChampionName);
        Assert.Equal("Braum / Garen", parser.EndMatch(Start.AddMinutes(3))?.Metadata?.CharacterName);
        Assert.Null(parser.CharacterName);
    }

    [Fact]
    public void EmptyOrUnavailableDeckNeverGuessesFromLocalOrOpponentCards()
    {
        var parser = new LorEventParser();
        parser.ParsePositionalRectanglesJson(Active, Start);
        Assert.False(parser.ParseDecklistJson("""{"DeckCode":null,"CardsInDeck":null}"""));
        Assert.False(parser.ParseDecklistJson("""{"DeckCode":"CEAAAA","CardsInDeck":{}}"""));
        Assert.False(parser.ParseDecklistJson("not JSON"));
        Assert.True(parser.ParseDecklistJson("""{"DeckCode":"CEAAAA","CardsInDeck":{"01DE002":3,"99AA001":1}}"""));
        Assert.Null(parser.CharacterName);
    }

    [Fact]
    public void ANewMatchAfterMenusCannotInheritThePreviousDeckEvenWithDelayedResult()
    {
        var parser = new LorEventParser();
        parser.ParsePositionalRectanglesJson(Active, Start);
        Assert.True(parser.ParseDecklistJson(Deck));
        parser.ParsePositionalRectanglesJson(Menus, Start.AddMinutes(4));
        Assert.Null(parser.CharacterName);
        Assert.False(parser.ParseDecklistJson(Deck));
        Assert.Null(parser.GetCharacterNameForRecording(Start.AddMinutes(1)));
        var next = parser.ParsePositionalRectanglesJson(Active, Start.AddMinutes(4).AddSeconds(1));
        Assert.NotNull(next?.MatchStarted);
        Assert.Null(next.MatchStarted.Metadata?.CharacterName);
        Assert.Equal("Braum / Garen", next.MatchEnded?.Metadata?.CharacterName);
        Assert.Null(parser.CharacterName);
        Assert.True(parser.ParseDecklistJson("""{"DeckCode":"CEAAAA","CardsInDeck":{"09DE034":3,"09BC001":3}}"""));
        Assert.Equal("Lux: Illuminated / Vex", parser.CharacterName);
    }

    [Fact]
    public void ActiveFrameWithoutLocalIdentityDoesNotAllowDeckAttribution()
    {
        var parser = new LorEventParser();
        parser.ParsePositionalRectanglesJson("""{"GameState":"InProgress","OpponentName":"AI","Rectangles":[]}""", Start);
        Assert.False(parser.ParseDecklistJson(Deck));
        Assert.Null(parser.CharacterName);
        parser.ParsePositionalRectanglesJson(Active, Start.AddSeconds(1));
        Assert.True(parser.ParseDecklistJson(Deck));
        Assert.Equal("Braum / Garen", parser.CharacterName);
        Assert.Null(parser.GetCharacterNameForRecording(Start.AddTicks(-1)));
        Assert.Null(parser.GetCharacterNameForRecording(Start));
        Assert.Equal("Braum / Garen", parser.GetCharacterNameForRecording(Start.AddSeconds(1)));
        parser.ParsePositionalRectanglesJson("not JSON", Start.AddSeconds(2));
        Assert.Null(parser.CharacterName);
        Assert.False(parser.ParseDecklistJson(Deck));
    }
}
