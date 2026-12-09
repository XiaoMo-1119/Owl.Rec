using OwlRec.Core.Games;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class DarktideLogParserTests
{
    [Theory]
    [InlineData("veteran", "veteran")]
    [InlineData("zealot", "zealot")]
    [InlineData("psyker", "psyker")]
    [InlineData("ogryn", "ogryn")]
    [InlineData("adamant", "adamant")]
    [InlineData("broker", "broker")]
    [InlineData("cryptic", "cryptic")]
    [InlineData("dauntless", "dauntless")]
    [InlineData("Skitarii", "cryptic")]
    [InlineData("Skitarius", "cryptic")]
    [InlineData("skitarii_alpha_primus", "cryptic")]
    [InlineData("hive_scum", "broker")]
    [InlineData("Arbitrator", "adamant")]
    [InlineData("Sisters-Novitiate", "dauntless")]
    [InlineData("unknown", null)]
    public void ReadsCanonicalArchetypeFromSelectedProfile(string supplied, string? expected)
    {
        const string own = "b01f3648-e1b2-43ee-9131-15bc0adc2139";
        const string teammate = "a494cdd5-917d-456f-a1e1-317c04ffbe54";
        var roster = $"{{ archetype = \"ogryn\", character_id = \"{teammate}\" }}" +
                     $"{{ character_id = \"{own}\", archetype = \"{supplied}\" }}";
        Assert.Equal(expected, DarktideLocalCharacter.FindArchetype(roster, own));
    }

    [Fact]
    public void ResolvesOnlyTheSelectedLocalCharactersClass()
    {
        const string self = "b01f3648-e1b2-43ee-9131-15bc0adc2139";
        const string other = "a494cdd5-917d-456f-a1e1-317c04ffbe54";
        const string settings = """
            known_characters = {
              { archetype = "psyker", character_id = "a494cdd5-917d-456f-a1e1-317c04ffbe54" },
              { character_id = "b01f3648-e1b2-43ee-9131-15bc0adc2139", archetype = "dauntless" },
              { character_id = "b01f3648-e1b2-43ee-9131-15bc0adc2139", archetype = "dauntless" },
            }
            """;
        var character = new DarktideLocalCharacter();
        character.ObserveLogLine($"[Party] Starting the game with selected character {other}");
        Assert.Null(character.SelectedId);
        character.ObserveLogLine($"[Lua] INFO [StateMainMenu] Starting the game with selected character {self}");
        Assert.Equal(self, character.SelectedId);
        Assert.Equal("dauntless", DarktideLocalCharacter.FindArchetype(settings, character.SelectedId!));
        Assert.Null(DarktideLocalCharacter.FindArchetype(settings +
            $"{{ character_id = \"{self}\", archetype = \"ogryn\" }}", self));
        Assert.Null(DarktideLocalCharacter.FindArchetype($"{{ character_id = \"{self}\" }} {{ archetype = \"psyker\" }}", self));

        character.ObserveLogLine($"[StateMainMenu] Rejoining the game with selected character {other}");
        Assert.Equal("psyker", DarktideLocalCharacter.FindArchetype(settings, character.SelectedId!));
        character.Reset();
        Assert.Null(character.SelectedId);
    }

    [Theory]
    [InlineData("true", "Win")]
    [InlineData("false", "Lose")]
    public void DetectsOneMissionFromNativeLoadingPresenceAndScoreLines(string roundWon, string result)
    {
        var parser = new DarktideLogParser(DarktidePatternConfig.LoadFromFile(
            Path.Combine(AppContext.BaseDirectory, "Config", "darktide_patterns.json")));

        Assert.False(parser.ProcessLine(
            "[Lua] INFO [StateLoading] [_start_loading] needs_load_level(true), mission_name(hub_ship)").IsMissionStart);
        Assert.False(parser.ProcessLine(
            "[Lua] INFO [PresenceManager] Activity changed loading -> hub").IsMissionStart);
        Assert.False(parser.ProcessLine(
            "[Lua] INFO [StateLoading] [_start_loading] needs_load_level(true), mission_name(km_station)").IsMissionStart);
        Assert.False(parser.ProcessLine(
            "[Lua] INFO [PresenceManager] Activity changed loading -> training_grounds").IsMissionStart);

        var start = parser.ProcessLine("[Lua] INFO [PresenceManager] Activity changed loading -> mission");
        Assert.True(start.IsMissionStart);
        Assert.Equal("km_station", start.MissionName);
        Assert.False(parser.ProcessLine("[Lua] INFO [PresenceManager] Activity changed loading -> mission").IsMissionStart);
        Assert.False(parser.ProcessLine("A log line that mentions Mourningstar or end_of_round").IsMissionEnd);
        Assert.False(parser.ProcessLine("[Lua] INFO [PresenceManager] Activity changed mission -> end_of_round").IsMissionEnd);
        Assert.False(parser.ProcessLine("[Lua] INFO [StateGameScore] _present_end_of_round_view, view_context: {").IsMissionEnd);

        var end = parser.ProcessLine($"    round_won = {roundWon},");
        Assert.True(end.IsMissionEnd);
        Assert.Equal(result, end.Outcome);
        Assert.Equal("km_station", end.MissionName);
        Assert.False(parser.ProcessLine("[Lua] INFO [PresenceManager] Activity changed end_of_round -> loading").IsMissionEnd);
        Assert.False(parser.InMission);
    }

    [Fact]
    public void EndsAbandonedMissionOnceEvenWithoutScore()
    {
        var parser = new DarktideLogParser(DarktidePatternConfig.LoadFromFile("missing-patterns.json"));
        Assert.True(parser.ProcessLine("[Lua] INFO [PresenceManager] Activity changed loading -> mission").IsMissionStart);
        var end = parser.ProcessLine("[Lua] INFO [MechanismManager] Change mechanism <none>->\"left_session\"");
        Assert.True(end.IsMissionEnd);
        Assert.Null(end.Outcome);
        Assert.False(parser.ProcessLine("[Lua] INFO [PresenceManager] Activity changed mission -> loading").IsMissionEnd);
    }

    [Fact]
    public void DetectsMissionStartAndEndWhileIgnoringHub()
    {
        var cfg = new DarktidePatternConfig
        {
            HubPatterns = ["hub_ship", "Mourningstar"],
            MissionStartPatterns = ["mission_name[:=]\\s*([\\w\\-]+)", "StateGameplay"],
            MissionEndPatterns = ["StateEndOfRound", "end_of_round", "mission_completed"],
            VictoryPatterns = ["end_result[:=]\\s*won", "mission_completed"],
            DefeatPatterns = ["end_result[:=]\\s*lost"]
        };

        var parser = new DarktideLogParser(cfg);

        // Hub transitions should not trigger mission start
        var hubLine = parser.ProcessLine("[GameModeManager] loaded level hub_ship Mourningstar");
        Assert.True(hubLine.IsHubTransition);
        Assert.False(hubLine.IsMissionStart);
        Assert.False(parser.InMission);

        // Mission start
        var startLine = parser.ProcessLine("[MissionManager] mission_name: km_station_01");
        Assert.True(startLine.IsMissionStart);
        Assert.Equal("km_station_01", startLine.MissionName);
        Assert.True(parser.InMission);

        // Mission completion
        var endLine = parser.ProcessLine("[GameModeManager] StateEndOfRound end_result: won");
        Assert.True(endLine.IsMissionEnd);
        Assert.Equal("Win", endLine.Outcome);
        Assert.False(parser.InMission);
    }
}
