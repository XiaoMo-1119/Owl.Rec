using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

public sealed record TftLiveClientFrame(
    string? PlayerName,
    ClipMetadata Metadata,
    MatchInfo? MatchStarted,
    MatchResultInfo? MatchEnded,
    IReadOnlyList<DetectedGameEvent>? Events = null);

public sealed class TftEventParser
{
    internal const string Id = "tft";
    internal const string Name = "聯盟戰棋";
    internal const int RegionStage = 0;
    internal const int RegionCenterBanner = 1;
    internal const int RegionLevelHud = 2;
    internal const int RegionRightFeed = 3;
    internal const int RegionChatFeed = 4;
    internal const int RegionScoreboard = 5;

    private const RegexOptions LogOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Placement = new(@"\b(?:final\s*)?(?:rank|placement)\s*[:=#]?\s*([1-8])\b", LogOptions);
    private static readonly Regex WinStreak = new(@"\bwin[\s_-]*streak\s*[:=]?\s*(\d+)\b", LogOptions);
    private static readonly Regex Stage = new(@"\b(?:stage|round)\s*[:=]?\s*(\d+\s*[-–—]\s*\d+)\b", LogOptions);
    private static readonly Regex LevelUpLog = new(@"\b(?:level(?:ed)?[\s_-]*up|player[\s_-]*level)\s*[:=]?\s*([1-9]|10)\b", LogOptions);
    private static readonly Regex RiotLogPrefix = new(@"^\s*[0-9]+(?:\.[0-9]+)?\s*\|\s*[A-Z]+\s*\|\s*", LogOptions);
    private static readonly Regex StarUpgrade = new(
        @"^(?<player>.{1,64}?)(?:\s+(?:has\s+)?upgraded\s+(?<unit>(?:(?!\bupgraded\b).){1,128}?)\s+to\b|\s*(?:已)?[將将]\s*(?<unit>[^\s:：]{1,64})\s*(?:升[級级]?[至為为]|合成)|\s*(?:已)?合成)(?<target>.*)$",
        LogOptions);
    private static readonly Regex ThreeStar = new(@"^\s*(?:a\s+)?(?:3[\s_-]*star\b|三星|3\s*[星★]|★★★(?!★))", LogOptions);
    private static readonly Regex TwoStar = new(@"^\s*(?:a\s+)?(?:2[\s_-]*star\b|[二兩两]星|2\s*[星★]|★★(?!★))", LogOptions);
    private static readonly Regex Objective = new(@"\b(carousel|augment)\b", LogOptions);
    private static readonly Regex RoundLoss = new(@"\bround[\s:_-]*(?:loss|lost|defeat)\b|\b(?:lost|lose)\s+(?:the\s+)?round\b", LogOptions);
    private static readonly Regex RoundWin = new(@"\bround[\s:_-]*(?:win|won|victory)\b|\bwon\s+(?:the\s+)?round\b|\bplayer[\s:_-]*eliminat(?:ed|ion)\b", LogOptions);
    private static readonly Regex GameStart = new(@"\b(?:game|match)[\s:_-]*start(?:ed)?\b", LogOptions);

    private static readonly Regex HudStage = new(@"(?<!\d)([1-8])\s*[-–—]\s*([1-7])(?!\d)", LogOptions);
    private static readonly Regex HudLevel = new(@"(?:Lv\.?|Lvl\.?|等級|等级)\s*([1-9]|10)\b", LogOptions);
    private static readonly Regex HudCarousel = new(@"\bCAROUSEL\b|共同[選选]秀|[選选]秀", LogOptions);
    private static readonly Regex HudAugment = new(@"\bAUGMENT\b|增幅[裝装]置|海克斯[強强]化|[強强]化符文|[選选][擇择](?:海克斯|增幅|符文)", LogOptions);
    private static readonly Regex HudWinStreak = new(@"(\d+)\s*(?:WIN[\s_-]*STREAK|[連连][勝胜])|(?:[連连][勝胜]|WIN[\s_-]*STREAK)\s*[:：]?\s*(\d+)", LogOptions);
    private static readonly Regex HudPlacementRank = new(@"\b([1-8])(?:ST|ND|RD|TH)\b(?:\s*PLACE)?|第\s*([1-8一二三四五六七八])\s*名", LogOptions);
    private static readonly Regex HudPersonalElimination = new(@"\bYOU\s+(?:WERE|ARE|HAVE\s+BEEN)\s+ELIMINATED\b|(?:你|您)(?:已[經经]?)?(?:被)?淘汰", LogOptions);
    private static readonly Regex HudMatchResult = new(@"\b(?:YOU\s+(?:PLACED|FINISHED)|KEEP\s+WATCHING|CONTINUE\s+SPECTATING|(?:EXIT|LEAVE)\s+(?:THE\s+)?(?:GAME|MATCH))\b|[離离][開开](?:[對对]局|[遊游][戲戏])|[繼继][續续][觀观][戰战]|返回大[廳厅]", LogOptions);
    private static readonly Regex HudRoundLoss = new(@"\b(?:ROUND[\s_-]*LOSS|DEFEAT|YOU\s+WERE\s+ELIMINATED|ELIMINATED)\b|回合失利|[敗败]北|失[敗败]|已被淘汰", LogOptions);
    private static readonly Regex HudRoundWin = new(@"\b(?:ROUND[\s_-]*WIN|VICTORY)\b|回合[勝胜]利|[勝胜]利", LogOptions);
    private static readonly Regex ScoreboardHpToken = new(@"\b(1[0-2]\d|[1-9]?\d)\b", LogOptions);

    private readonly Dictionary<string, DateTimeOffset> _hudCooldowns = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(int Stage, int Round)> _markedPhaseStages = [];
    private (int Stage, int Round)? _lastConfirmedStage;
    private (int Stage, int Round)? _pendingStage;
    private int _pendingStageConfirmations;
    private DateTimeOffset? _lastStageConfirmedUtc;
    private string? _lastStageSeen;
    private string? _activePlayerName;
    private string? _upgradeRiotId;
    private string? _upgradeDisplayName;
    private int? _lastPlayerLevel;
    private int? _pendingHudLevel;
    private int _pendingLevelConfirmations;
    private bool _hasObservedHealth;
    private bool _hasApiHealth;
    private double _lastPlayerHealth;
    private int? _pendingScoreboardHp;
    private int _pendingScoreboardConfirmations;
    private bool _lostCurrentRound;
    private int _consecutivePvpWins;
    private double? _lastGameTime;
    private bool _started;
    private bool _ended;
    private readonly Func<ITftCaptureExtras?>? _extras;

    public TftEventParser() { }
    internal TftEventParser(Func<ITftCaptureExtras?> extras) => _extras = extras;

    private void ResetMatchState()
    {
        _hudCooldowns.Clear();
        _markedPhaseStages.Clear();
        _lastConfirmedStage = null;
        _pendingStage = null;
        _pendingStageConfirmations = 0;
        _lastStageConfirmedUtc = null;
        _lastStageSeen = null;
        _activePlayerName = null;
        _upgradeRiotId = null;
        _upgradeDisplayName = null;
        _lastPlayerLevel = null;
        _pendingHudLevel = null;
        _pendingLevelConfirmations = 0;
        _hasObservedHealth = false;
        _hasApiHealth = false;
        _lastPlayerHealth = 0;
        _pendingScoreboardHp = null;
        _pendingScoreboardConfirmations = 0;
        _lostCurrentRound = false;
        _consecutivePvpWins = 0;
        _started = false;
        _ended = false;
    }

    internal void MarkMatchEnded() => _ended = true;

    internal void ResetForLogStart()
    {
        ResetMatchState();
        // The Live Client can still be serving the previous match while the new log is opening.
        _ended = _lastGameTime.HasValue;
    }

    public TftLiveClientFrame? ParseLiveClientJson(string json, DateTimeOffset timestampUtc)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var gameData = RiotLocalClient.Property(root, "gameData");
            var mode = RiotLocalClient.Text(gameData, "gameMode");
            if (mode is not null && !mode.StartsWith("TFT", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var gameTime = RiotLocalClient.Number(gameData, "gameTime");
            if (gameTime < 0 || gameTime > TimeSpan.FromDays(1).TotalSeconds) gameTime = null;
            if (gameTime.HasValue && _lastGameTime.HasValue && gameTime.Value < _lastGameTime.Value - 5)
            {
                ResetMatchState();
            }
            if (_ended) return null;
            _lastGameTime = gameTime ?? _lastGameTime;

            var activePlayer = RiotLocalClient.Property(root, "activePlayer");
            var playerName = RiotLocalClient.Text(activePlayer, "riotId") ??
                             RiotLocalClient.Text(activePlayer, "summonerName") ??
                             RiotLocalClient.Text(activePlayer, "riotIdGameName");
            if (!string.IsNullOrWhiteSpace(playerName))
            {
                _activePlayerName = playerName;
                UpdateUpgradeOwner(activePlayer, RiotLocalClient.Property(root, "allPlayers"), playerName);
            }

            var liveEvents = new List<DetectedGameEvent>();

            var level = RiotLocalClient.Integer(activePlayer, "level");
            if (level is not (> 0 and <= 10))
            {
                level = FindPlayerLevelInAllPlayers(root, activePlayer);
            }
            if (level is >= 1 and <= 10)
            {
                if (_lastPlayerLevel is null)
                {
                    _lastPlayerLevel = level.Value;
                }
                else if (level.Value > _lastPlayerLevel.Value)
                {
                    _lastPlayerLevel = level.Value;
                    _pendingHudLevel = null;
                    _pendingLevelConfirmations = 0;
                    liveEvents.Add(new DetectedGameEvent(
                        Id,
                        TimelineEventType.Assist,
                        $"升級 (Lv.{level.Value})",
                        timestampUtc,
                        GameTimeSeconds: gameTime));
                }
            }

            var champStats = RiotLocalClient.Property(activePlayer, "championStats");
            var hp = RiotLocalClient.Number(champStats, "currentHealth") ??
                     RiotLocalClient.Number(activePlayer, "currentHealth");
            if (hp is >= 0 and <= 125)
            {
                _hasApiHealth = true;
                ApplyObservedHealth(hp.Value, timestampUtc, gameTime, liveEvents);
            }

            var metadata = new ClipMetadata { GameMode = mode, MatchDurationSeconds = gameTime };
            var events = RiotLocalClient.Property(RiotLocalClient.Property(root, "events"), "Events");
            var hasStart = false;
            JsonElement gameEnd = default;
            if (events.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in events.EnumerateArray())
                {
                    switch (RiotLocalClient.Text(entry, "EventName"))
                    {
                        case "GameStart":
                            hasStart = true;
                            break;
                        case "GameEnd":
                            gameEnd = entry;
                            break;
                    }
                }
            }

            MatchInfo? start = null;
            MatchResultInfo? end = null;
            if (!_started && !_ended && gameEnd.ValueKind != JsonValueKind.Object && (hasStart || gameTime > 0))
            {
                _started = true;
                start = new MatchInfo(Id, Name, $"{Name} 對局", metadata, timestampUtc, gameTime);
            }

            if (!_ended && gameEnd.ValueKind == JsonValueKind.Object)
            {
                _ended = true;
                var result = RiotLocalClient.Text(gameEnd, "Result");
                var gameEndTime = RiotLocalClient.Number(gameEnd, "EventTime") ?? gameTime;
                var endMetadata = new ClipMetadata { GameMode = mode, MatchDurationSeconds = gameEndTime, Result = result };
                end = new MatchResultInfo(Id, Name, $"{Name} 對局", endMetadata, timestampUtc, gameEndTime);
            }

            return new TftLiveClientFrame(playerName, metadata, start, end, liveEvents);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public DetectedGameEvent? ParseLogLine(string line, DateTimeOffset timestampUtc)
    {
        var placement = Placement.Match(line);
        if (placement.Success)
        {
            var rank = placement.Groups[1].Value[0] - '0';
            return CreatePlacementEvent(rank, timestampUtc);
        }

        var streak = WinStreak.Match(line);
        if (streak.Success && int.TryParse(streak.Groups[1].Value, out var wins) && wins >= 5)
            return new DetectedGameEvent(Id, TimelineEventType.Multikill, $"{wins} 連勝", timestampUtc);
        var lvl = LevelUpLog.Match(line);
        if (lvl.Success)
            return new DetectedGameEvent(Id, TimelineEventType.Assist, $"升級 (Lv.{lvl.Groups[1].Value})", timestampUtc);
        if (ParseOwnedStarUpgrade(RiotLogPrefix.Replace(line, string.Empty), timestampUtc, "ownedLog") is { } upgrade) return upgrade;
        if (RoundLoss.IsMatch(line))
            return new DetectedGameEvent(Id, TimelineEventType.Death, "回合失利", timestampUtc);
        if (RoundWin.IsMatch(line))
            return new DetectedGameEvent(Id, TimelineEventType.Kill, "回合勝利", timestampUtc);

        var stage = Stage.Match(line);
        if (stage.Success)
        {
            var normalized = stage.Groups[1].Value.Replace(" ", "").Replace('–', '-').Replace('—', '-');
            var parts = normalized.Split('-');
            if (int.TryParse(parts[0], out var stageNumber) && int.TryParse(parts[1], out var roundNumber))
            {
                return ParseStageMarker(stageNumber, roundNumber, timestampUtc);
            }
            return new DetectedGameEvent(Id, TimelineEventType.Objective, $"Stage {normalized}", timestampUtc);
        }
        var objective = Objective.Match(line);
        if (objective.Success)
        {
            var label = objective.Value.Equals("Carousel", StringComparison.OrdinalIgnoreCase) ? "選秀" : "增幅裝置";
            return new DetectedGameEvent(Id, TimelineEventType.Objective, label, timestampUtc);
        }

        return GameStart.IsMatch(line)
            ? new DetectedGameEvent(Id, TimelineEventType.MissionStart, "對局開始", timestampUtc)
            : null;
    }

    public IReadOnlyList<DetectedGameEvent> ParseHudRegion(
        int regionIndex,
        string text,
        DateTimeOffset timestampUtc,
        double? elapsedSeconds = null,
        bool isUnchanged = false,
        bool requireMatchResultContext = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];

        return regionIndex switch
        {
            RegionStage => ParseStageRegion(text, timestampUtc, elapsedSeconds),
            RegionLevelHud => ParseLevelRegion(text, timestampUtc),
            RegionCenterBanner => isUnchanged ? [] : ParseBannerRegion(text, timestampUtc, requireMatchResultContext),
            RegionRightFeed => isUnchanged ? [] : ParseFeedRegion(text, timestampUtc, trustedUpgradeSource: true),
            RegionChatFeed => isUnchanged ? [] : ParseFeedRegion(text, timestampUtc),
            RegionScoreboard => ParseScoreboardRegion(text, timestampUtc, elapsedSeconds),
            _ => isUnchanged ? [] : ParseHudText(text, timestampUtc)
        };
    }

    private void ApplyObservedHealth(
        double hp,
        DateTimeOffset timestampUtc,
        double? gameTime,
        List<DetectedGameEvent> output)
    {
        if (!_hasObservedHealth && hp >= 1)
        {
            _hasObservedHealth = true;
            _lastPlayerHealth = hp;
        }
        else if (_hasObservedHealth)
        {
            var drop = _lastPlayerHealth - hp;
            if (drop >= 1.0)
            {
                _lastPlayerHealth = hp;
                _lostCurrentRound = true;
                _consecutivePvpWins = 0;
                if (AllowHudEvent("round", timestampUtc, 12))
                {
                    var dmg = (int)Math.Round(drop);
                    output.Add(new DetectedGameEvent(
                        Id,
                        TimelineEventType.Death,
                        $"回合失利 (-{dmg} HP)",
                        timestampUtc,
                        GameTimeSeconds: gameTime));
                }
            }
            else if (hp > _lastPlayerHealth)
            {
                _lastPlayerHealth = hp;
            }
        }
    }

    private static int? FindPlayerLevelInAllPlayers(JsonElement root, JsonElement activePlayer)
    {
        var allPlayers = RiotLocalClient.Property(root, "allPlayers");
        if (allPlayers.ValueKind != JsonValueKind.Array) return null;

        var activeRiotId = RiotLocalClient.Text(activePlayer, "riotId");
        var activeGameName = RiotLocalClient.Text(activePlayer, "riotIdGameName");
        var activeSummoner = RiotLocalClient.Text(activePlayer, "summonerName");

        foreach (var entry in allPlayers.EnumerateArray())
        {
            var rId = RiotLocalClient.Text(entry, "riotId");
            var gName = RiotLocalClient.Text(entry, "riotIdGameName");
            var sName = RiotLocalClient.Text(entry, "summonerName");
            var match =
                (!string.IsNullOrWhiteSpace(activeRiotId) && string.Equals(rId, activeRiotId, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(activeGameName) && string.Equals(gName, activeGameName, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(activeSummoner) && string.Equals(sName, activeSummoner, StringComparison.OrdinalIgnoreCase));
            if (match)
            {
                var lvl = RiotLocalClient.Integer(entry, "level");
                if (lvl is >= 1 and <= 10) return lvl;
            }
        }

        return null;
    }

    public IReadOnlyList<DetectedGameEvent> ParseHudText(string text, DateTimeOffset timestampUtc)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var events = new List<DetectedGameEvent>();

        var bannerEvents = ParseBannerRegion(text, timestampUtc);
        events.AddRange(bannerEvents);
        if (events.Any(e => e.EventType == TimelineEventType.MissionEnd))
        {
            return events;
        }

        events.AddRange(ParseFeedRegion(text, timestampUtc));
        events.AddRange(ParseStageRegion(text, timestampUtc, elapsedSeconds: null, requireTwoFrameConfirmation: false));
        return events;
    }

    private IReadOnlyList<DetectedGameEvent> ParseStageRegion(
        string text,
        DateTimeOffset timestampUtc,
        double? elapsedSeconds,
        bool requireTwoFrameConfirmation = true)
    {
        var events = new List<DetectedGameEvent>();
        if (ReadUnambiguousHudStage(text) is not { } observed)
        {
            // A conflicting normal/enhanced OCR result is not an observation.
            _pendingStage = null;
            _pendingStageConfirmations = 0;
            return events;
        }

        var (stage, round) = observed;

        // Reject OCR misreads jumping straight to Stage 2+ within the first 90 seconds before Stage 1 completes.
        if (_lastConfirmedStage is null && elapsedSeconds is >= 0 and < 90 && stage >= 2)
        {
            return events;
        }

        if (_lastConfirmedStage is { } prev)
        {
            var sameStageForward = stage == prev.Stage && round > prev.Round && round <= prev.Round + 2;
            var sinceLast = _lastStageConfirmedUtc.HasValue
                ? (timestampUtc - _lastStageConfirmedUtc.Value).TotalSeconds
                : double.MaxValue;
            var nextStageForward = stage == prev.Stage + 1 && round <= 2 &&
                ((prev.Stage == 1 && (prev.Round >= 3 || (elapsedSeconds ?? 0) >= 60 || sinceLast >= 20)) ||
                 (prev.Stage >= 2 && (prev.Round >= 5 || sinceLast >= 20)));
            if (!sameStageForward && !nextStageForward)
            {
                return events;
            }
        }

        var candidate = (Stage: stage, Round: round);
        if (requireTwoFrameConfirmation)
        {
            if (_pendingStage != candidate)
            {
                _pendingStage = candidate;
                _pendingStageConfirmations = 1;
                return events;
            }

            _pendingStageConfirmations++;
            if (_pendingStageConfirmations < 2)
            {
                return events;
            }
        }

        var stageKey = $"{stage}-{round}";
        if (string.Equals(stageKey, _lastStageSeen, StringComparison.OrdinalIgnoreCase))
        {
            return events;
        }

        // Entering the next round after a PvP round without HP drop indicates a round victory.
        if (_lastConfirmedStage is { } completed &&
            completed.Stage >= 2 &&
            completed.Round is 1 or 2 or 3 or 5 or 6 &&
            _hasObservedHealth &&
            !_lostCurrentRound &&
            AllowHudEvent("round", timestampUtc, 12))
        {
            events.Add(new DetectedGameEvent(Id, TimelineEventType.Kill, "回合勝利", timestampUtc));
            _consecutivePvpWins++;
            if (_consecutivePvpWins >= 5 && AllowHudEvent($"streak:{_consecutivePvpWins}", timestampUtc, 25))
            {
                events.Add(new DetectedGameEvent(Id, TimelineEventType.Multikill, $"{_consecutivePvpWins} 連勝", timestampUtc));
            }
        }

        _lostCurrentRound = false;
        _lastConfirmedStage = candidate;
        _lastStageConfirmedUtc = timestampUtc;
        _lastStageSeen = stageKey;
        _pendingStage = null;
        _pendingStageConfirmations = 0;

        if (ParseStageMarker(stage, round, timestampUtc) is { } marker) events.Add(marker);

        return events;
    }

    internal string? VerifiedPvpRound(string currentStageText, DateTimeOffset now)
    {
        if (_lastConfirmedStage is not { Stage: >= 2, Round: 1 or 2 or 3 or 5 or 6 } confirmed ||
            _lastStageConfirmedUtc is not { } confirmedAt || now - confirmedAt < TimeSpan.FromSeconds(2))
            return null;
        // OCR can repeat the very same badge in its normal and contrast reads.
        // Distinct badges are ambiguous and cannot anchor a result.
        return ReadUnambiguousHudStage(currentStageText) == confirmed
            ? $"Stage {confirmed.Stage}-{confirmed.Round}" : null;
    }

    internal (int Stage, int Round)? VerifiedActiveHudStage(string? text, DateTimeOffset now)
    {
        if (text is null || _lastConfirmedStage is not { Stage: >= 2 } confirmed ||
            _lastStageConfirmedUtc is not { } at || now < at || now - at > TimeSpan.FromSeconds(12))
            return null;
        return ReadUnambiguousHudStage(text) == confirmed ? confirmed : null;
    }

    internal static (int Stage, int Round)? ReadUnambiguousHudStage(string text)
    {
        (int Stage, int Round)? found = null;
        var normalized = text.Normalize(System.Text.NormalizationForm.FormKC);
        foreach (Match badge in HudStage.Matches(normalized))
        {
            var candidate = (Stage: badge.Groups[1].Value[0] - '0', Round: badge.Groups[2].Value[0] - '0');
            if (candidate is { Stage: 1, Round: > 4 } || found is { } previous && previous != candidate)
                return null;
            found = candidate;
        }
        return found;
    }

    private static bool IsCarouselRound(int stage, int round) =>
        (stage == 1 && round == 1) || (stage >= 2 && round == 4);

    private static bool IsAugmentRound(int stage, int round) => (stage, round) is (2, 1) or (3, 2) or (4, 2);

    private DetectedGameEvent? ParseStageMarker(int stage, int round, DateTimeOffset timestampUtc)
    {
        var label = $"Stage {stage}-{round}";
        var phase = IsCarouselRound(stage, round) ? "選秀" : IsAugmentRound(stage, round) ? "增幅裝置" : null;
        if (phase is not null)
        {
            if (!_markedPhaseStages.Add((stage, round))) return null;
            if (phase == "增幅裝置") _hudCooldowns["augment"] = timestampUtc;
            label = $"{phase} ({label})";
        }

        return new DetectedGameEvent(Id, TimelineEventType.Objective, label, timestampUtc);
    }

    private IReadOnlyList<DetectedGameEvent> ParseScoreboardRegion(string text, DateTimeOffset timestampUtc, double? elapsedSeconds)
    {
        if (_hasApiHealth || string.IsNullOrWhiteSpace(_activePlayerName))
        {
            return [];
        }

        var token = _activePlayerName.Split('#')[0].Trim();
        if (token.Length < 2)
        {
            return [];
        }

        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int? matchedHp = null;
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            var candidateText = i + 1 < lines.Length ? $"{lines[i]} {lines[i + 1]}" : lines[i];
            var m = ScoreboardHpToken.Match(candidateText);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var parsed) && parsed is >= 0 and <= 125)
            {
                matchedHp = parsed;
                break;
            }
        }

        if (matchedHp is null)
        {
            return [];
        }

        if (_pendingScoreboardHp != matchedHp)
        {
            _pendingScoreboardHp = matchedHp;
            _pendingScoreboardConfirmations = 1;
            return [];
        }

        _pendingScoreboardConfirmations++;
        if (_pendingScoreboardConfirmations < 2)
        {
            return [];
        }

        var events = new List<DetectedGameEvent>();
        ApplyObservedHealth(matchedHp.Value, timestampUtc, elapsedSeconds, events);
        return events;
    }

    private IReadOnlyList<DetectedGameEvent> ParseLevelRegion(string text, DateTimeOffset timestampUtc)
    {
        var match = HudLevel.Match(text);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var lvl) || lvl is < 1 or > 10)
        {
            return [];
        }

        if (_pendingHudLevel != lvl)
        {
            _pendingHudLevel = lvl;
            _pendingLevelConfirmations = 1;
            return [];
        }

        _pendingLevelConfirmations++;
        if (_pendingLevelConfirmations < 2)
        {
            return [];
        }

        if (_lastPlayerLevel is null)
        {
            _lastPlayerLevel = lvl;
            return [];
        }

        if (lvl > _lastPlayerLevel.Value && lvl <= _lastPlayerLevel.Value + 2)
        {
            _lastPlayerLevel = lvl;
            _pendingHudLevel = null;
            _pendingLevelConfirmations = 0;
            return [new DetectedGameEvent(Id, TimelineEventType.Assist, $"升級 (Lv.{lvl})", timestampUtc)];
        }

        return [];
    }

    internal static DetectedGameEvent CreatePlacementEvent(int rank, DateTimeOffset timestampUtc)
    {
        var label = rank <= 4 ? $"第 {rank} 名 · 前四勝出" : $"第 {rank} 名";
        var metadata = new ClipMetadata { Result = rank <= 4 ? "Win" : "Lose" };
        return new DetectedGameEvent(Id, TimelineEventType.MissionEnd, label, timestampUtc, metadata);
    }

    private IReadOnlyList<DetectedGameEvent> ParseBannerRegion(string text, DateTimeOffset timestampUtc,
        bool requireMatchResultContext = false)
    {
        var events = new List<DetectedGameEvent>();

        var personalElimination = HudPersonalElimination.IsMatch(text);
        var rankMatch = HudPlacementRank.Match(text);
        if (rankMatch.Success && (!requireMatchResultContext || personalElimination || HudMatchResult.IsMatch(text)) &&
            AllowHudEvent("placement", timestampUtc, 30))
        {
            var rawRank = rankMatch.Groups[1].Success ? rankMatch.Groups[1].Value : rankMatch.Groups[2].Value;
            var rank = rawRank switch
            {
                "一" => 1,
                "二" => 2,
                "三" => 3,
                "四" => 4,
                "五" => 5,
                "六" => 6,
                "七" => 7,
                "八" => 8,
                _ => int.TryParse(rawRank, out var n) ? n : 0
            };
            if (rank is >= 1 and <= 8)
            {
                return [CreatePlacementEvent(rank, timestampUtc)];
            }
        }

        if (personalElimination && AllowHudEvent("placement", timestampUtc, 30))
        {
            return [new DetectedGameEvent(Id, TimelineEventType.MissionEnd, "對局結束", timestampUtc,
                new ClipMetadata { Result = "Lose" })];
        }

        if (HudCarousel.IsMatch(text) && AllowHudEvent("carousel", timestampUtc, 35))
        {
            events.Add(new DetectedGameEvent(Id, TimelineEventType.Objective, "選秀", timestampUtc));
        }

        if (HudAugment.IsMatch(text) &&
            !(_lastConfirmedStage is { } stage && IsAugmentRound(stage.Stage, stage.Round)) &&
            AllowHudEvent("augment", timestampUtc, 30))
        {
            events.Add(new DetectedGameEvent(Id, TimelineEventType.Objective, "增幅裝置", timestampUtc));
        }

        if (HudRoundLoss.IsMatch(text))
        {
            if (AllowHudEvent("round", timestampUtc, 12))
            {
                _lostCurrentRound = true;
                _consecutivePvpWins = 0;
                events.Add(new DetectedGameEvent(Id, TimelineEventType.Death, "回合失利", timestampUtc));
            }
        }
        else if (HudRoundWin.IsMatch(text) && AllowHudEvent("round", timestampUtc, 12))
        {
            events.Add(new DetectedGameEvent(Id, TimelineEventType.Kill, "回合勝利", timestampUtc));
        }

        return events;
    }

    private IReadOnlyList<DetectedGameEvent> ParseFeedRegion(string text, DateTimeOffset timestampUtc,
        bool trustedUpgradeSource = false)
    {
        var events = new List<DetectedGameEvent>();

        var streakMatch = HudWinStreak.Match(text);
        if (streakMatch.Success)
        {
            var digits = streakMatch.Groups[1].Success ? streakMatch.Groups[1].Value : streakMatch.Groups[2].Value;
            if (int.TryParse(digits, out var streak) && streak >= 5 && AllowHudEvent("streak", timestampUtc, 25))
            {
                events.Add(new DetectedGameEvent(Id, TimelineEventType.Multikill, $"{streak} 連勝", timestampUtc));
            }
        }

        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (ParseOwnedStarUpgrade(line, timestampUtc, trustedUpgradeSource ? "ownedHudFeed" : null) is { } upgrade) events.Add(upgrade);
        }

        return events;
    }

    private void UpdateUpgradeOwner(JsonElement activePlayer, JsonElement roster, string playerName)
    {
        _upgradeRiotId = playerName.Contains('#') ? NormalizeRiotId(playerName) : null;
        _upgradeDisplayName = null;
        if (roster.ValueKind != JsonValueKind.Array) return;

        var displayName = RiotLocalClient.Text(activePlayer, "riotIdGameName") ?? playerName.Split('#')[0].Trim();
        var matchingPlayers = 0;
        foreach (var player in roster.EnumerateArray())
        {
            var riotId = RiotLocalClient.Text(player, "riotId") ?? RiotLocalClient.Text(player, "summonerName");
            var name = RiotLocalClient.Text(player, "riotIdGameName") ?? riotId?.Split('#')[0].Trim();
            if (!string.Equals(name, displayName, StringComparison.OrdinalIgnoreCase)) continue;

            if (++matchingPlayers > 1 ||
                (_upgradeRiotId is not null && riotId?.Contains('#') == true &&
                 !string.Equals(NormalizeRiotId(riotId), _upgradeRiotId, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }
        }

        if (matchingPlayers == 1) _upgradeDisplayName = displayName;
    }

    private static string NormalizeRiotId(string name)
    {
        var tagIndex = name.IndexOf('#');
        return tagIndex < 0 ? name.Trim() : $"{name[..tagIndex].Trim()}#{name[(tagIndex + 1)..].Trim()}";
    }

    private DetectedGameEvent? ParseOwnedStarUpgrade(string line, DateTimeOffset timestampUtc, string? source)
    {
        if (_upgradeRiotId is null && _upgradeDisplayName is null) return null;

        line = line.Trim();
        // WinRT inserts spaces between Han words. Only normalize the *message*, after an
        // exact known owner on this same system-feed line. Never compact player names/chat.
        if (source == "ownedHudFeed" && line.Length <= 160 && line.Contains('升') && line.Contains(' '))
        {
            foreach (var owner in new[] { _upgradeRiotId, _upgradeDisplayName })
            {
                if (string.IsNullOrWhiteSpace(owner) || !line.StartsWith(owner, StringComparison.OrdinalIgnoreCase))
                    continue;
                var body = Regex.Match(line[owner.Length..],
                    @"^[ \t]*[:：]?[ \t]*(?:已[ \t]*)?[將将][ \t]*(?<unit>[\u3400-\u9fff](?:[ \t]*[\u3400-\u9fff]){0,15}?)[ \t]*升[ \t]*[級级]?[ \t]*[至為为][ \t]*(?<tier>[二兩两三23])[ \t]*(?:星|★)[ \t]*[!！。]?$",
                    RegexOptions.CultureInvariant);
                if (!body.Success) continue;
                var name = Regex.Replace(body.Groups["unit"].Value, @"[ \t]+", string.Empty);
                line = $"{owner} 將 {name} 升至 {body.Groups["tier"].Value}星";
                break;
            }
        }
        var match = StarUpgrade.Match(line);
        if (!match.Success) return null;

        var player = NormalizeRiotId(match.Groups["player"].Value.TrimEnd(' ', '\t', ':', '：'));
        var expectedName = player.Contains('#') ? _upgradeRiotId : _upgradeDisplayName;
        if (!string.Equals(player, expectedName, StringComparison.OrdinalIgnoreCase)) return null;

        var target = match.Groups["target"].Value;
        var hasExplicitUnit = match.Groups["unit"].Success;
        var unit = hasExplicitUnit ? match.Groups["unit"].Value.Trim() : target.Trim();
        var cleanUnit = hasExplicitUnit
            ? Regex.Replace(unit, @"[★☆*\d\-\(\)（）\[\]【】!！。.,，:：]+$", "").Trim()
            : string.Empty;
        var isGenericPlaceholder =
            string.IsNullOrWhiteSpace(cleanUnit) ||
            cleanUnit.Equals("unit", StringComparison.OrdinalIgnoreCase) ||
            cleanUnit.Equals("a unit", StringComparison.OrdinalIgnoreCase) ||
            cleanUnit.Equals("champion", StringComparison.OrdinalIgnoreCase) ||
            cleanUnit.Equals("a champion", StringComparison.OrdinalIgnoreCase) ||
            cleanUnit is "英雄" or "單位" or "单位" or "棋子";
        var unitSuffix = !isGenericPlaceholder && cleanUnit.Length is >= 1 and <= 24
            ? $" · {cleanUnit}"
            : string.Empty;
        if (ThreeStar.IsMatch(target)) return Emit(3, $"三星升級{unitSuffix}", 10);
        return TwoStar.IsMatch(target) ? Emit(2, $"二星升級{unitSuffix}", 8) : null;

        DetectedGameEvent? Emit(int stars, string label, double cooldown)
        {
            var key = $"{stars}star:{unit}";
            var extras = _extras?.Invoke();
            var verified = extras is not null && unitSuffix.Length > 0 && source is not null;
            if (verified && !AllowHudEvent("owned:" + key, timestampUtc, cooldown)) return null;
            var firstNotification = AllowHudEvent(key, timestampUtc, cooldown);
            // Chat may have appeared first; don't let its cooldown swallow the
            // first independently verified owner record, nor beep twice.
            if (!verified && !firstNotification) return null;
            var ev = new DetectedGameEvent(Id, TimelineEventType.Multikill, label, timestampUtc,
                SuppressNotification: !firstNotification);
            try { if (verified) extras!.WriteOwnedUpgrade(ev, cleanUnit, stars, source!); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"TFT optional upgrade annotation failed: {ex.Message}");
                if (!firstNotification) return null;
            }
            return ev;
        }
    }

    private bool AllowHudEvent(string key, DateTimeOffset now, double cooldownSeconds)
    {
        if (_hudCooldowns.TryGetValue(key, out var last) && (now - last).TotalSeconds < cooldownSeconds)
        {
            return false;
        }
        _hudCooldowns[key] = now;
        return true;
    }
}

internal sealed class TeamfightTacticsIntegration : ITftLiveGameIntegration
{
    private const string Endpoint = "https://127.0.0.1:2999/liveclientdata/allgamedata";
    private const string StandaloneTeamBuilderResource = "for resource 'teambuilder/v1/tbdGameDtoV1/tft' service 'teambuilder' payload '";
    private enum StandaloneBoundary { None, EnteredMatch, LeftMatch }
    private sealed record StandaloneMatchIdentity(long GameId, int QueueId, string Puuid, bool HasExplicitLocalSlot,
        DateTimeOffset? LoggedAtUtc);
    private sealed record CompletedStandaloneMatch(StandaloneMatchIdentity Identity, DateTimeOffset StartedAtUtc,
        DateTimeOffset EndedAtUtc, ITftCaptureExtras Extras);
    // Standalone TFT may continue spectating for several minutes after a local elimination.
    private static readonly TimeSpan LateStandaloneBoardWindow = TimeSpan.FromMinutes(12);

    private static readonly IReadOnlyList<NormalizedRect> HudRegions =
    [
        new NormalizedRect(0.38, 0.00, 0.11, 0.05) { RetryDimTftStageBadge = true }, // 0: Stage badge only
        new NormalizedRect(0.24, 0.14, 0.52, 0.28), // 1: Center-upper Placement / Victory / Defeat / Carousel / Augment banners
        new NormalizedRect(0.13, 0.77, 0.15, 0.08), // 2: Bottom-left Tactician Level HUD (Lv. 4, 等級 5)
        new NormalizedRect(0.68, 0.12, 0.31, 0.48) { PreserveLines = true }, // 3: Mid-right star-up & streak feed
        new NormalizedRect(0.01, 0.50, 0.32, 0.26) { PreserveLines = true }, // 4: Bottom-left chat/system notices (star-up, streaks)
        new NormalizedRect(0.84, 0.16, 0.16, 0.64)  // 5: Right scoreboard roster & player Tactician HP
    ];

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly HttpClient _http = RiotLocalClient.CreateHttpClient();
    private readonly RiotMonitoringTask _monitor = new();
    private readonly ScreenHudOcrScanner _ocr = new(regionCount: 6);
    private readonly TftRoundOutcomeTracker _roundOutcomes = new();
    private readonly TftRoundHudOutcomeTracker _roundIcons = new();
    private static readonly NormalizedRect RoundIconRail = new(0.32, 0, 0.36, 0.045);
    private TftEventParser _parser;
    private ITftCaptureExtras? _captureExtras;
    private readonly bool _automaticHighlights;
    private int _processId;
    private CancellationToken _captureToken;
    private DateTimeOffset? _matchStartUtc;
    private readonly HashSet<string> _standaloneUnlockCues = new(StringComparer.Ordinal);
    private ClipMetadata? _metadata;
    private MatchResultInfo? _pendingEnd;
    private readonly PhaseMarker _carouselMarker = new("選秀", TimeSpan.FromSeconds(35));
    private readonly PhaseMarker _augmentMarker = new("增幅裝置", TimeSpan.FromSeconds(30));
    private bool _hasLiveMatchClock;
    private bool _inStandaloneMatch;
    private StandaloneMatchIdentity? _queuedStandaloneMatch;
    private StandaloneMatchIdentity? _activeStandaloneMatch;
    private CompletedStandaloneMatch? _completedStandaloneMatch;
    private TftLocalMatchObservation? _confirmedStandaloneLink;
    private TftLocalMatchObservation? _provisionalStandaloneLink;
    private string? _confirmedStandaloneQueueMode;
    private (long GameId, int QueueId, DateTimeOffset TimestampUtc)? _standaloneEntryEvidence;
    private bool _ambiguousStandaloneEntry;
    private DateTime _lastStandaloneStatsWriteUtc;
    private bool _matchEnded;
    private bool _disposed;

    private Func<(string RerollKey, string BuyXpKey)>? _shopHotkeyProvider;

    internal TeamfightTacticsIntegration(ITftCaptureExtras? extras = null, bool automaticHighlights = true)
    {
        _captureExtras = extras;
        _automaticHighlights = automaticHighlights;
        _parser = CreateParser();
    }

    private ITftCaptureExtras? GetCaptureExtras() => Volatile.Read(ref _captureExtras);
    internal bool HasCaptureExtras => GetCaptureExtras() is not null;
    private T? ReadOptional<T>(Func<ITftCaptureExtras, T> read)
    {
        if (GetCaptureExtras() is not { } extras) return default;
        try { return read(extras); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"TFT optional capture data unavailable: {ex.Message}");
            return default;
        }
    }

    private static async Task DisposeExtrasAsync(ITftCaptureExtras? extras)
    {
        if (extras is null) return;
        try { await extras.DisposeAsync(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"TFT optional observer teardown failed: {ex.Message}"); }
    }
    private TftEventParser CreateParser() => new(GetCaptureExtras);

    internal async Task<bool> TryEnableCaptureExtrasAsync(Func<ITftCaptureExtras?> create, CancellationToken ct)
    {
        await _lifecycleGate.WaitAsync(ct);
        try
        {
            if (_disposed || _matchStartUtc.HasValue) return false;
            if (GetCaptureExtras() is not null) return true;
            if (create() is not { } extras) return false;
            try
            {
                if (_processId > 0) extras.Start(_processId, CurrentGameTime, _captureToken, _shopHotkeyProvider);
                Volatile.Write(ref _captureExtras, extras);
                return true;
            }
            catch (Exception ex)
            {
                await DisposeExtrasAsync(extras);
                if (ct.IsCancellationRequested) throw;
                System.Diagnostics.Debug.WriteLine($"TFT optional observer could not start: {ex.Message}");
                return false;
            }
        }
        finally { _lifecycleGate.Release(); }
    }

    internal async Task RemoveCaptureExtrasAsync()
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            var extras = Interlocked.Exchange(ref _captureExtras, null);
            _confirmedStandaloneLink = null;
            _provisionalStandaloneLink = null;
            ClearStandaloneEntryEvidence();
            await DisposeExtrasAsync(extras);
        }
        finally { _lifecycleGate.Release(); }
    }

    private double? CurrentGameTime(DateTimeOffset now) => _matchStartUtc.HasValue ? Elapsed(now) : null;

    public string GameId => TftEventParser.Id;
    public MatchResultInfo? LastMatchResult { get; private set; }
    public IReadOnlyList<TftAugmentClickHint> GetClickHints(DateTimeOffset start, double duration,
        double? chapterOffset, IReadOnlyList<TimelineEvent>? clipEvents) =>
        ReadOptional(extras => extras.GetClickHints(start, duration, chapterOffset, clipEvents)) ?? [];
    public IReadOnlyList<TftShopActionHint> GetShopActions(DateTimeOffset start, double duration, double? chapterOffset) =>
        ReadOptional(extras => extras.GetShopActions(start, duration, chapterOffset)) ?? [];
    public event Action<MatchInfo>? MatchStarted;
    public event Action<MatchResultInfo>? MatchEnded;
    public event Action<DetectedGameEvent>? GameEventDetected;
    internal event Action<TeamfightTacticsIntegration, TftLateFinalBoard>? StandaloneFinalBoardAvailable;

    public Task StartMonitoringAsync(int processId, CancellationToken ct = default) =>
        StartMonitoringAsync(processId, executablePath: null, standaloneClient: false, ct);

    public Task StartMonitoringAsync(int processId, string? executablePath, bool standaloneClient,
        Func<(string RerollKey, string BuyXpKey)> hotkeys, CancellationToken cancellationToken)
    {
        _shopHotkeyProvider = hotkeys;
        return StartMonitoringAsync(processId, executablePath, standaloneClient, cancellationToken);
    }

    internal async Task StartMonitoringAsync(int processId, string? executablePath, bool standaloneClient, CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct);
        try
        {
            if (_disposed) return;
            await StopMonitoringCoreAsync();
            _parser = CreateParser();
            _ocr.Reset();
            ResetExtras();
            _metadata = null;
            _matchEnded = false;
            _inStandaloneMatch = false;
            _queuedStandaloneMatch = null;
            _activeStandaloneMatch = null;
            _confirmedStandaloneLink = null;
            _provisionalStandaloneLink = null;
            ClearStandaloneEntryEvidence();
            LastMatchResult = null;
            var standaloneLog = standaloneClient
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TFT", "Saved", "Logs", "TFT.log")
                : null;
            _processId = processId;
            _captureToken = ct;
            try { GetCaptureExtras()?.Start(processId, CurrentGameTime, ct, _shopHotkeyProvider); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"TFT optional observer could not start: {ex.Message}");
                await DisposeExtrasAsync(Interlocked.Exchange(ref _captureExtras, null));
            }
            _monitor.Start(token => PollAsync(processId, executablePath, standaloneLog, new RiotLogTail(processId), token), ct);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopMonitoringAsync()
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            await StopMonitoringCoreAsync();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task StopMonitoringCoreAsync()
    {
        try
        {
            await _monitor.StopAsync();
        }
        finally
        {
            _processId = 0;
            _captureToken = default;
            try { if (GetCaptureExtras() is { } extras) await extras.StopAsync(); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"TFT optional observer could not stop: {ex.Message}");
                await DisposeExtrasAsync(Interlocked.Exchange(ref _captureExtras, null));
            }
            _ocr.ReleaseCaptureResources();
            if (_matchStartUtc.HasValue)
                CompleteMatch(_pendingEnd ?? BuildExitResult(DateTimeOffset.UtcNow));
            _completedStandaloneMatch = null;
        }
    }

    private async Task PollAsync(int processId, string? executablePath, string? standaloneLog, RiotLogTail tail, CancellationToken ct)
    {
        var logDirectories = standaloneLog is null ? GetLogDirectories(executablePath) : [];
        var standaloneStats = standaloneLog is null ? null : Path.Combine(Path.GetDirectoryName(standaloneLog)!, "TFTEoGStats.json");
        if (standaloneLog is not null)
            await RestoreStandaloneMatchAsync(new FileInfo(standaloneLog), tail, ct);

        while (!ct.IsCancellationRequested)
        {
            if (standaloneLog is null)
            {
                try
                {
                    var json = await _http.GetStringAsync(Endpoint, ct);
                    ProcessLiveClientSnapshot(json, DateTimeOffset.UtcNow);
                }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }

                await tail.ReadNewLinesAsync(FindLatestLog(logDirectories), line => ProcessLogLine(line, DateTimeOffset.UtcNow), ct);
            }
            else
            {
                await ReadStandaloneStatsAsync(standaloneStats!, ct);
                await tail.ReadNewLinesAsync(new FileInfo(standaloneLog), line => ProcessStandaloneLogLine(line, DateTimeOffset.UtcNow),
                    ct, readExistingFile: true);
            }

            try
            {
                var now = DateTimeOffset.UtcNow;
                if ((_automaticHighlights || GetCaptureExtras() is not null) && !_matchEnded &&
                    (standaloneLog is null || _inStandaloneMatch))
                {
                    TftRoundHudIcons.Frame? rail = null;
                    var scanRoundIcons = CanReadLocalRoundResult;
                    var hudRegions = await _ocr.ScanProcessRegionsIndexedAsync(processId, HudRegions, ct,
                        scanRoundIcons ? RoundIconRail : null,
                        scanRoundIcons ? (pixels, width, height, clientHeight) =>
                            rail = new TftRoundHudIcons.Frame(pixels, width, height, clientHeight) : null);
                    ProcessHudScan(hudRegions, now, rail);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }

            var phaseMarkerTime = DateTimeOffset.UtcNow;
            EmitPendingPhaseMarker(_carouselMarker, phaseMarkerTime);
            EmitPendingPhaseMarker(_augmentMarker, phaseMarkerTime);

            // Give the log a moment to supply a placement after the live client announces GameEnd.
            if (standaloneLog is null && _pendingEnd is { } end && DateTimeOffset.UtcNow >= end.TimestampUtc.AddSeconds(4))
            {
                GameEventDetected?.Invoke(new DetectedGameEvent(
                    GameId, TimelineEventType.MissionEnd, "對局結束", end.TimestampUtc, end.Metadata, end.GameTimeSeconds));
                CompleteMatch(end);
            }

            try
            {
                await Task.Delay(450, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    internal async Task RestoreStandaloneMatchAsync(FileInfo file, RiotLogTail tail, CancellationToken ct)
    {
        // The client reuses TFT.log across matches, and its creation time can predate this process.
        // Recover only the current match from log boundaries written since this process started.
        var cutoff = tail.ProcessStartUtc.AddSeconds(-2);
        var latestBoundary = StandaloneBoundary.None;
        string? latestLine = null;
        StandaloneMatchIdentity? queuedMatch = null;
        StandaloneMatchIdentity? currentMatch = null;
        await tail.ReadNewLinesAsync(file, line =>
        {
            var boundary = ReadStandaloneBoundary(line);
            var isTeamBuilder = line.Contains(StandaloneTeamBuilderResource, StringComparison.Ordinal);
            if (boundary == StandaloneBoundary.None && !isTeamBuilder) return;
            if (ReadStandaloneLogTime(line) is not { } timestamp || timestamp < cutoff) return;
            if (isTeamBuilder && ReadStandaloneMatchIdentity(line) is { } identity) queuedMatch = identity;
            if (boundary == StandaloneBoundary.None || boundary == latestBoundary) return;
            latestBoundary = boundary;
            latestLine = line;
            if (boundary == StandaloneBoundary.EnteredMatch)
            {
                currentMatch = queuedMatch;
                queuedMatch = null;
            }
        }, ct, readExistingFile: true);
        if (latestBoundary == StandaloneBoundary.EnteredMatch)
        {
            _queuedStandaloneMatch = currentMatch;
            ProcessStandaloneLogLine(latestLine!, DateTimeOffset.UtcNow);
        }
        _queuedStandaloneMatch = queuedMatch;
    }

    private static StandaloneBoundary ReadStandaloneBoundary(string line)
    {
        if (line.Contains("LogGlobalStatus: UPendingNetGame::TravelCompleted Pending net game travel completed", StringComparison.Ordinal))
            return StandaloneBoundary.EnteredMatch;

        if (TftStandaloneLobbyEvidence.ReadLobbyState(line) is TftStandaloneLobbyEvidence.LobbyState.EndOfGameSummary or
            TftStandaloneLobbyEvidence.LobbyState.SocialMode ||
            line.Contains("LogLoad: LoadMap: /Mode_Bootstrap/Bootstrap", StringComparison.Ordinal) ||
            (line.Contains("TFT: [Client] TFTLobbySubsystem_", StringComparison.Ordinal) &&
             line.EndsWith(": Successfully left game", StringComparison.Ordinal)))
            return StandaloneBoundary.LeftMatch;

        return StandaloneBoundary.None;
    }

    internal void ProcessStandaloneLogLine(string line, DateTimeOffset now)
    {
        if (line.Contains("_Unlock_Cue]", StringComparison.Ordinal))
        {
            if (CanReadLocalRoundResult && _matchStartUtc is { } start &&
                ReadStandaloneLogTime(line) is { } stamp && stamp >= start && stamp <= now &&
                now - stamp <= TimeSpan.FromSeconds(30) && TftReplayAnnotations.ReadUnlockCue(line) is { } unit &&
                _standaloneUnlockCues.Add(unit))
                GameEventDetected?.Invoke(new DetectedGameEvent(GameId, TimelineEventType.TftUnlockCue,
                    unit, stamp, GameTimeSeconds: Elapsed(stamp), SuppressNotification: true));
            return;
        }
        if (ReadStandaloneMatchIdentity(line) is { } identity)
        {
            _queuedStandaloneMatch = identity;
            if (!_inStandaloneMatch)
            {
                if (_standaloneEntryEvidence is { } earlier && (earlier.GameId != identity.GameId || earlier.QueueId != identity.QueueId))
                    _ambiguousStandaloneEntry = true;
                if (identity.HasExplicitLocalSlot && ReadStandaloneLogTime(line) is { } observed && observed <= now &&
                    (_standaloneEntryEvidence is not { } existing || observed >= existing.TimestampUtc))
                    _standaloneEntryEvidence = (identity.GameId, identity.QueueId, observed);
                else if (!identity.HasExplicitLocalSlot || ReadStandaloneLogTime(line) is not { } stamp || stamp > now)
                    _ambiguousStandaloneEntry = true;
            }
        }
        else if (!_inStandaloneMatch && line.Contains(StandaloneTeamBuilderResource, StringComparison.Ordinal))
            _ambiguousStandaloneEntry = true;

        var boundary = ReadStandaloneBoundary(line);
        if (boundary == StandaloneBoundary.LeftMatch) ClearStandaloneEntryEvidence();
        switch (boundary)
        {
            case StandaloneBoundary.EnteredMatch when !_inStandaloneMatch:
                _inStandaloneMatch = true;
                _completedStandaloneMatch = null;
                _activeStandaloneMatch = _queuedStandaloneMatch;
                _queuedStandaloneMatch = null;
                _confirmedStandaloneLink = null;
                _provisionalStandaloneLink = null;
                _lastStandaloneStatsWriteUtc = default;
                _parser = CreateParser();
                var startedAt = ReadStandaloneLogTime(line) is { } loggedStart && loggedStart <= now ? loggedStart : now;
                StartMatch(new MatchInfo(GameId, TftEventParser.Name, $"{TftEventParser.Name} 對局",
                    new ClipMetadata { GameMode = "TFT" }, now, (now - startedAt).TotalSeconds));
                // With no final stats, keep a numeric lead only for an unambiguous
                // timestamped live entry. Restoring an already-running game does
                // not reconstruct this provisional evidence from old log records.
                if (GetCaptureExtras() is not null && !_ambiguousStandaloneEntry && _standaloneEntryEvidence is { } log &&
                    _activeStandaloneMatch is { HasExplicitLocalSlot: true } active &&
                    active.GameId == log.GameId && active.QueueId == log.QueueId &&
                    ReadStandaloneLogTime(line) is { } enter && enter <= now &&
                    enter >= log.TimestampUtc && enter - log.TimestampUtc <= TimeSpan.FromMinutes(2) &&
                    _matchStartUtc is { } clockStart)
                    _provisionalStandaloneLink = new TftLocalMatchObservation(clockStart, log.GameId, log.QueueId,
                        confirmedFromStats: false);
                ClearStandaloneEntryEvidence();
                break;
            case StandaloneBoundary.LeftMatch when _inStandaloneMatch:
                _inStandaloneMatch = false;
                if (_matchStartUtc.HasValue)
                {
                    var endedAt = ReadStandaloneLogTime(line) is { } loggedEnd && loggedEnd <= now ? loggedEnd : now;
                    // No confirmed placement available. A verified return/result screen
                    // still gives Highlights an end marker and a bounded final clip.
                    var result = BuildExitResult(endedAt);
                    GameEventDetected?.Invoke(new DetectedGameEvent(GameId, TimelineEventType.MissionEnd,
                        "對局結束", endedAt, result.Metadata, result.GameTimeSeconds));
                    CompleteMatch(result);
                }
                _activeStandaloneMatch = null;
                break;
        }
    }

    private void ClearStandaloneEntryEvidence()
    {
        _standaloneEntryEvidence = null;
        _ambiguousStandaloneEntry = false;
    }

    private static StandaloneMatchIdentity? ReadStandaloneMatchIdentity(string line)
    {
        var marker = line.IndexOf(StandaloneTeamBuilderResource, StringComparison.Ordinal);
        if (marker < 0) return null;
        var payloadStart = line.IndexOf('{', marker + StandaloneTeamBuilderResource.Length);
        var payloadEnd = line.LastIndexOf('}');
        if (payloadStart < 0 || payloadEnd <= payloadStart) return null;

        try
        {
            using var doc = JsonDocument.Parse(line.AsMemory(payloadStart, payloadEnd - payloadStart + 1));
            var root = doc.RootElement;
            if (RiotLocalClient.Integer(root, "queueId") is not { } queueId || queueId <= 0 ||
                !TryReadStandaloneGameId(root, out var gameId)) return null;

            var selection = RiotLocalClient.Property(root, "championSelectState");
            var spectating = RiotLocalClient.Property(selection, "isSpectating").ValueKind;
            if (spectating == JsonValueKind.True ||
                RiotLocalClient.Integer(selection, "localPlayerCellId") is not { } localCell) return null;

            var team = RiotLocalClient.Property(RiotLocalClient.Property(selection, "cells"), "alliedTeam");
            if (team.ValueKind != JsonValueKind.Array) return null;
            foreach (var player in team.EnumerateArray())
            {
                if (RiotLocalClient.Integer(player, "cellId") == localCell &&
                    RiotLocalClient.Text(player, "puuid") is { Length: > 0 } puuid)
                    return new StandaloneMatchIdentity(gameId, queueId, puuid, spectating == JsonValueKind.False && localCell >= 0 &&
                        team.EnumerateArray().Count(member => RiotLocalClient.Integer(member, "cellId") == localCell) == 1,
                        ReadStandaloneLogTime(line));
            }
        }
        catch (JsonException) { }

        return null;
    }

    internal async Task ReadStandaloneStatsAsync(string path, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (_completedStandaloneMatch is { } completed &&
            (now - completed.EndedAtUtc > LateStandaloneBoardWindow || !ReferenceEquals(completed.Extras, GetCaptureExtras())))
            _completedStandaloneMatch = null;
        var startedAt = _activeStandaloneMatch is not null && _matchStartUtc is { } activeStart
            ? activeStart
            : _completedStandaloneMatch?.EndedAtUtc;
        if (startedAt is null) return;

        try
        {
            var lastWriteUtc = File.GetLastWriteTimeUtc(path);
            if (lastWriteUtc <= _lastStandaloneStatsWriteUtc || lastWriteUtc < startedAt.Value.UtcDateTime) return;

            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, useAsync: true));
            var json = await reader.ReadToEndAsync(ct);
            // The game writes the file in place. Don't attribute a changing snapshot to the older timestamp.
            if (File.GetLastWriteTimeUtc(path) != lastWriteUtc) return;
            now = DateTimeOffset.UtcNow;
            var observedAt = new DateTimeOffset(lastWriteUtc, TimeSpan.Zero);
            if (ProcessStandaloneStatsSnapshot(json, observedAt < now ? observedAt : now))
                _lastStandaloneStatsWriteUtc = lastWriteUtc;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal bool ProcessStandaloneStatsSnapshot(string json, DateTimeOffset timestampUtc)
    {
        var completed = _matchStartUtc is null ? _completedStandaloneMatch : null;
        var match = completed?.Identity ?? _activeStandaloneMatch;
        var startedAt = completed?.StartedAtUtc ?? _matchStartUtc;
        if (match is null || startedAt is null || timestampUtc < startedAt ||
            completed is not null && (timestampUtc < completed.EndedAtUtc ||
                timestampUtc - completed.EndedAtUtc > LateStandaloneBoardWindow ||
                !ReferenceEquals(completed.Extras, GetCaptureExtras())))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!TryReadStandaloneGameId(root, out var gameId) ||
                RiotLocalClient.Integer(root, "queueId") is not { } knownQueue || knownQueue <= 0) return true;
            if (gameId != match.GameId || knownQueue != match.QueueId)
            {
                if (completed is null)
                    _provisionalStandaloneLink = null; // Fresh local stats disagree with the log-only suggestion.
                return true;
            }

            var stats = RiotLocalClient.Property(root, "statsBlock");
            var roster = RiotLocalClient.Property(stats, "players");
            if (roster.ValueKind != JsonValueKind.Array) return true;

            bool IsLocalPlayer(JsonElement player) =>
                string.Equals(RiotLocalClient.Text(player, "PUUID"), match.Puuid, StringComparison.OrdinalIgnoreCase);
            if (roster.EnumerateArray().Count(IsLocalPlayer) == 1)
            {
                var player = roster.EnumerateArray().First(IsLocalPlayer);
                // Same live capture: the fresh local result independently confirmed both
                // numbers and the same local slot. The transient PUUID never leaves here.
                var setCoreName = RiotLocalClient.Text(stats, "setCoreName");
                if (completed is null && match.HasExplicitLocalSlot)
                    _confirmedStandaloneQueueMode = TftQueueMode.FromRiotQueue(knownQueue);
                if (completed is null && GetCaptureExtras() is not null)
                    _confirmedStandaloneLink = new TftLocalMatchObservation(startedAt.Value, gameId, match.QueueId,
                        ReadOptional(extras => extras.ReadSetNumber(setCoreName)));
                if (RiotLocalClient.Integer(player, "partnerGroupId") is > 0 ||
                    RiotLocalClient.Integer(player, "ffaStanding") is not { } rank || rank is < 1 or > 8 ||
                    RiotLocalClient.Number(player, "health") is not { } health) return true;

                // A live standings snapshot can rank a player before their placement is final.
                var placementIsFinal = rank == 1
                    ? roster.GetArrayLength() > 1 && roster.EnumerateArray().All(other =>
                        string.Equals(RiotLocalClient.Text(other, "PUUID"), match.Puuid, StringComparison.OrdinalIgnoreCase) ||
                        RiotLocalClient.Number(other, "health") is <= 0)
                    : health <= 0;
                if (!placementIsFinal) return true;
                var board = ReadOptional(extras => extras.ReadFinalBoard(player, setCoreName));
                if (board is not null)
                    board = board with { GamePatch = RecordedTftGamePatch.Read(root, stats, board.SetNumber) };
                if (completed is null)
                    EmitDetectedEvent(TftEventParser.CreatePlacementEvent(rank, timestampUtc), board);
                else if (board is { Units.Count: > 0 } && ReferenceEquals(completed.Extras, GetCaptureExtras()))
                {
                    _completedStandaloneMatch = null;
                    var link = new TftLocalMatchLink(gameId, knownQueue, null, board.SetNumber);
                    StandaloneFinalBoardAvailable?.Invoke(this,
                        new TftLateFinalBoard(completed.StartedAtUtc, completed.EndedAtUtc, board, link));
                }
                return true;
            }

            if (completed is null && roster.GetArrayLength() > 0 && roster.EnumerateArray().All(player =>
                    RiotLocalClient.Text(player, "PUUID") is { Length: > 0 }))
                _provisionalStandaloneLink = null;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadStandaloneGameId(JsonElement source, out long gameId)
    {
        var value = RiotLocalClient.Property(source, "gameId");
        gameId = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out gameId) && gameId > 0;
    }

    private static DateTimeOffset? ReadStandaloneLogTime(string line) =>
        line.Length > 24 && line[0] == '[' && line[24] == ']' &&
        DateTimeOffset.TryParseExact(line.AsSpan(1, 23), "yyyy.MM.dd-HH.mm.ss:fff", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var time) ? time : null;

    internal void ProcessLiveClientSnapshot(string json, DateTimeOffset now)
    {
        var frame = _parser.ParseLiveClientJson(json, now);
        if (frame is null) return;

        if (frame.MatchStarted is { } start)
        {
            if (_matchStartUtc.HasValue && (_hasLiveMatchClock || _pendingEnd is not null))
            {
                // A reset game clock can be the first signal that the previous match was left.
                CompleteMatch(_pendingEnd ?? BuildExitResult(now.AddSeconds(-(start.GameTimeSeconds ?? 0))),
                    liveClientAlreadyStartedAnotherMatch: true);
            }
            StartMatch(start);
        }
        if (!_matchStartUtc.HasValue) return;

        _metadata = frame.Metadata;
        _hasLiveMatchClock |= frame.Metadata.MatchDurationSeconds.HasValue;
        _pendingEnd ??= frame.MatchEnded;
        if (frame.Events is { Count: > 0 })
        {
            foreach (var ev in frame.Events) EmitDetectedEvent(ev);
        }
    }

    internal void ProcessLogLine(string line, DateTimeOffset now)
    {
        var detected = _parser.ParseLogLine(line, now);
        if (detected is null) return;
        if (_matchEnded && detected.EventType == TimelineEventType.MissionStart)
        {
            _parser.ResetForLogStart();
            StartMatch(new MatchInfo(GameId, TftEventParser.Name, $"{TftEventParser.Name} 對局", null, now));
        }
        EmitDetectedEvent(detected);
    }

    private bool CanReadLocalRoundResult => !_matchEnded && _inStandaloneMatch && _matchStartUtc is not null &&
        _activeStandaloneMatch is { HasExplicitLocalSlot: true, QueueId: 1090 or 1100 };

    internal void ProcessHudScan(IReadOnlyList<(int RegionIndex, string Text, bool Unchanged)> regions, DateTimeOffset now,
        TftRoundHudIcons.Frame? rail = null)
    {
        foreach (var (regionIndex, text, unchanged) in regions)
        {
            if (_matchEnded) break;
            ProcessHudObservation(regionIndex, text, now, unchanged);
        }

        // A normal/ranked local player's verified standalone session is the
        // only mode for which the PvP stage pattern is admitted here.
        if (!CanReadLocalRoundResult) return;
        var stage = regions.FirstOrDefault(region => region.RegionIndex == TftEventParser.RegionStage).Text;
        var (_, banner, cached) = regions.FirstOrDefault(region => region.RegionIndex == TftEventParser.RegionCenterBanner);
        var round = stage is not null ? _parser.VerifiedPvpRound(stage, now) : null;
        if (_roundOutcomes.Observe(round, hasStageSample: round is not null, banner, freshlyRead: !cached, now) is { } result)
            EmitDetectedEvent(new DetectedGameEvent(GameId, result, round!, now, SuppressNotification: true));

        var current = _parser.VerifiedActiveHudStage(stage, now);
        if (current is { } active && rail is { } pixels)
        {
            var read = TftRoundHudIcons.ReadPrevious(pixels, active.Stage, active.Round);
            if (_roundIcons.Observe(active.Stage, active.Round, read, now) is { } icon)
                EmitDetectedEvent(new DetectedGameEvent(GameId, icon, $"Stage {active.Stage}-{active.Round - 1}", now,
                    SuppressNotification: true));
        }
        else
            _roundIcons.Observe(0, 0, null, now);
    }

    internal void ProcessHudObservation(int regionIndex, string hudText, DateTimeOffset now, bool unchanged = false)
    {
        if (_matchEnded) return;
        var elapsed = _matchStartUtc.HasValue ? Elapsed(now) : _metadata?.MatchDurationSeconds;
        foreach (var hudEv in _parser.ParseHudRegion(regionIndex, hudText, now, elapsed,
                     isUnchanged: unchanged, requireMatchResultContext: _inStandaloneMatch))
            EmitDetectedEvent(hudEv);
    }

    private void EmitDetectedEvent(DetectedGameEvent detected, TftFinalBoard? finalBoard = null)
    {
        var now = detected.TimestampUtc;
        if (_matchEnded) return;
        if (detected.EventType == TimelineEventType.MissionStart && _matchStartUtc.HasValue) return;

        if (!_matchStartUtc.HasValue)
            StartMatch(new MatchInfo(GameId, TftEventParser.Name, $"{TftEventParser.Name} 對局", _metadata, now));

        if (detected.EventType == TimelineEventType.Objective &&
            (_carouselMarker.ShouldSuppress(detected) || _augmentMarker.ShouldSuppress(detected))) return;

        var gameTime = _pendingEnd?.GameTimeSeconds ?? detected.GameTimeSeconds ?? Elapsed(now);
        var metadata = BuildMetadata(detected.MetadataSnapshot?.Result, now);
        if (detected.EventType == TimelineEventType.MissionEnd) metadata.TftFinalBoard = finalBoard;
        GameEventDetected?.Invoke(detected with { MetadataSnapshot = metadata, GameTimeSeconds = gameTime });
        if (detected.EventType == TimelineEventType.MissionEnd)
        {
            var result = new MatchResultInfo(GameId, TftEventParser.Name,
                $"{TftEventParser.Name} 對局", metadata, now, gameTime);
            CompleteMatch(result);
        }
    }

    private double Elapsed(DateTimeOffset now) => Math.Max(0, (now - (_matchStartUtc ?? now)).TotalSeconds);

    private MatchResultInfo BuildExitResult(DateTimeOffset now)
    {
        var duration = Elapsed(now);
        var metadata = BuildMetadata(_pendingEnd?.Metadata?.Result, now);
        metadata.MatchDurationSeconds = duration;
        return new MatchResultInfo(GameId, TftEventParser.Name, _pendingEnd?.TitleHint ?? $"{TftEventParser.Name} 對局",
            metadata, now, duration);
    }

    private sealed class PhaseMarker(string label, TimeSpan cooldown)
    {
        private DetectedGameEvent? _pending;
        private DateTimeOffset? _lastMarkerUtc;
        private bool _lastMarkerHadStage;

        public bool ShouldSuppress(DetectedGameEvent detected)
        {
            if (detected.Label == label)
            {
                // Wait briefly for the round number so the banner and round share one marker.
                if (_lastMarkerUtc is null || detected.TimestampUtc - _lastMarkerUtc >= cooldown)
                    _pending ??= detected;
                return true;
            }
            if (!detected.Label.StartsWith($"{label} (Stage ", StringComparison.Ordinal)) return false;

            _pending = null;
            if (!_lastMarkerHadStage && detected.TimestampUtc - _lastMarkerUtc < cooldown) return true;
            _lastMarkerUtc = detected.TimestampUtc;
            _lastMarkerHadStage = true;
            return false;
        }

        public DetectedGameEvent? TakePending(DateTimeOffset? now)
        {
            if (_pending is not { } pending || now < pending.TimestampUtc.AddSeconds(5)) return null;
            _pending = null;
            _lastMarkerUtc = pending.TimestampUtc;
            _lastMarkerHadStage = false;
            return pending;
        }

        public void Reset()
        {
            _pending = null;
            _lastMarkerUtc = null;
            _lastMarkerHadStage = false;
        }
    }

    private void EmitPendingPhaseMarker(PhaseMarker phase, DateTimeOffset? now = null)
    {
        if (phase.TakePending(now) is not { } marker) return;
        GameEventDetected?.Invoke(marker with
        {
            MetadataSnapshot = BuildMetadata(null, marker.TimestampUtc),
            GameTimeSeconds = Elapsed(marker.TimestampUtc)
        });
    }

    private ClipMetadata BuildMetadata(string? result, DateTimeOffset now) => new()
    {
        GameMode = _metadata?.GameMode,
        MatchDurationSeconds = _pendingEnd?.GameTimeSeconds ?? Math.Max(_metadata?.MatchDurationSeconds ?? 0, Elapsed(now)),
        Result = result
    };

    private void StartMatch(MatchInfo start)
    {
        if (_matchStartUtc.HasValue)
        {
            if (start.GameTimeSeconds.HasValue) _matchStartUtc = start.TimestampUtc.AddSeconds(-start.GameTimeSeconds.Value);
            return;
        }

        _ocr.Reset();
        _roundOutcomes.Reset();
        _roundIcons.Reset();
        _standaloneUnlockCues.Clear();
        ResetExtras();
        _matchEnded = false;
        LastMatchResult = null;
        _confirmedStandaloneQueueMode = null;
        _metadata = start.Metadata;
        _matchStartUtc = start.TimestampUtc.AddSeconds(-(start.GameTimeSeconds ?? 0));
        MatchStarted?.Invoke(start);
    }

    private void ResetExtras() => _ = ReadOptional(extras => { extras.Reset(); return true; });

    private void CompleteMatch(MatchResultInfo end, bool liveClientAlreadyStartedAnotherMatch = false)
    {
        EmitPendingPhaseMarker(_carouselMarker);
        EmitPendingPhaseMarker(_augmentMarker);
        _carouselMarker.Reset();
        _augmentMarker.Reset();
        // Keep the public category independent of optional analyzers, but pass
        // it to storage only as proof for clips tracked in this live match.
        end = end with { ConfirmedTftQueueMode = _confirmedStandaloneQueueMode };
        _confirmedStandaloneQueueMode = null;
        if (GetCaptureExtras() is { } extras)
        {
            if ((_confirmedStandaloneLink ?? _provisionalStandaloneLink) is { } link)
                end = end with { TftLocalMatch = link };
            // HUD or the result screen may end capture before the official write.
            // Retain only the immediately preceding, explicitly identified local match.
            if (end.Metadata?.TftFinalBoard is null && _matchStartUtc is { } start && end.TimestampUtc > start &&
                _activeStandaloneMatch is { HasExplicitLocalSlot: true, LoggedAtUtc: { } logged } match &&
                logged <= start && start - logged <= TimeSpan.FromMinutes(2))
                _completedStandaloneMatch = new(match, start, end.TimestampUtc, extras);
        }
        _confirmedStandaloneLink = null;
        _provisionalStandaloneLink = null;
        _matchStartUtc = null;
        _pendingEnd = null;
        _metadata = null;
        _hasLiveMatchClock = false;
        _matchEnded = true;
        if (!liveClientAlreadyStartedAnotherMatch) _parser.MarkMatchEnded();
        LastMatchResult = end;
        MatchEnded?.Invoke(end);
    }

    private static string[] GetLogDirectories(string? executablePath)
    {
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        })
        {
            if (root.Length == 0) continue;
            var product = Path.Combine(root, "Riot Games", "Teamfight Tactics");
            directories.Add(Path.Combine(product, "Saved", "Logs"));
            directories.Add(Path.Combine(product, "Logs"));
        }

        var install = Path.GetDirectoryName(executablePath);
        for (var depth = 0; depth <= 4 && !string.IsNullOrEmpty(install); depth++)
        {
            directories.Add(Path.Combine(install, "Logs", "GameLogs"));
            directories.Add(Path.Combine(install, "Saved", "Logs"));
            directories.Add(Path.Combine(install, "Logs"));
            if (Path.GetFileName(install).Equals("Teamfight Tactics", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(install).Equals("League of Legends", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
            install = Path.GetDirectoryName(install);
        }

        return directories.ToArray();
    }

    private static FileInfo? FindLatestLog(IEnumerable<string> directories)
    {
        FileInfo? newest = null;
        foreach (var directory in directories)
        {
            if (!Directory.Exists(directory)) continue;
            try
            {
                var dirInfo = new DirectoryInfo(directory);
                foreach (var file in dirInfo.EnumerateFiles("*.log", SearchOption.TopDirectoryOnly)
                    .Concat(dirInfo.EnumerateFiles("*r3dlog.txt", SearchOption.AllDirectories)))
                {
                    if (newest is null || file.LastWriteTimeUtc > newest.LastWriteTimeUtc ||
                        (file.LastWriteTimeUtc == newest.LastWriteTimeUtc && file.CreationTimeUtc > newest.CreationTimeUtc))
                        newest = file;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return newest;
    }

    public async ValueTask DisposeAsync()
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                await StopMonitoringCoreAsync();
            }
            finally
            {
                await DisposeExtrasAsync(Interlocked.Exchange(ref _captureExtras, null));
                _ocr.Dispose();
                _http.Dispose();
            }
        }
        finally
        {
            _lifecycleGate.Release();
            _lifecycleGate.Dispose();
        }
    }
}
