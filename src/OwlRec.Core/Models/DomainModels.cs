using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OwlRec.Core.Games;
using OwlRec.Core.Storage;

namespace OwlRec.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RecordingMode
{
    Disabled,
    ReplayBufferAndHighlights,
    FullMatch,
    FullGame,
    ManualOnly
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VideoCodec
{
    H264,
    H265
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CaptureSourceMode
{
    AutoGameMonitorDxgi,
    SpecificMonitorDxgi,
    GameWindowWgc
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AudioTrackMode
{
    SingleMixed,
    DualTrack
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VideoResolutionPreset
{
    P720,
    P1080,
    P1440,
    Native,
    P2160
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EncoderPreference
{
    Auto,
    Nvenc,
    Amf,
    Qsv,
    X264
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClipType
{
    ManualReplay,
    AutoHighlight,
    FullMatch,
    TrimmedExport
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TimelineEventType
{
    Kill,
    Death,
    Assist,
    Multikill,
    Objective,
    Bookmark,
    MissionStart,
    MissionEnd,
    Custom,
    Victory,
    TftRoundWin,
    TftRoundLoss,
    TftRoundHudWin,
    TftRoundNonWin,
    TftRoundDraw,
    ValorantRoundWin,
    ValorantRoundLoss,
    TftUnlockCue
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RecorderState
{
    Idle,
    Buffering,
    RecordingMatch,
    Error
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CloseWindowBehavior
{
    Ask,
    HideToTray,
    ExitApp
}

public sealed record TimelineEvent(
    string Id,
    string ClipId,
    TimelineEventType EventType,
    string Label,
    double OffsetSeconds,
    DateTimeOffset TimestampUtc,
    double? GameTimeSeconds = null
)
{
    [JsonIgnore]
    public TftOwnedUpgradeObservation? TftOwnedUpgrade { get; init; }
}

// Owner checked at capture. This is a detection timestamp, not a backdated exact upgrade time.
public sealed record TftOwnedUpgradeObservation(string UnitName, int StarLevel, string Source);

public sealed record HighlightChapter(
    string Id,
    string Label,
    double StartSeconds,
    double EndSeconds,
    double? GameStartSeconds = null,
    double? GameEndSeconds = null,
    DateTimeOffset? RecordedAtUtc = null
);

public sealed record TftAugmentClickHint(
    int Slot,
    double OffsetSeconds,
    DateTimeOffset TimestampUtc,
    double? GameTimeSeconds = null
);

public sealed record TftShopActionHint(
    double OffsetSeconds,
    DateTimeOffset TimestampUtc,
    string Action,
    string Source,
    double? GameTimeSeconds = null
);

public sealed class ClipMetadata
{
    public RecordingMode? RecordingMode { get; set; }
    public string? ChampionName { get; set; }
    public string? CharacterName { get; set; }
    public string? ChampionId { get; set; }
    public int? Kills { get; set; }
    public int? Deaths { get; set; }
    public int? Assists { get; set; }
    public string? Result { get; set; }
    public string? GameMode { get; set; }
    // A public display category, never a Riot queue, game ID, or player ID.
    public string? TftQueueMode { get; set; }
    public string? MissionName { get; set; }
    public string? Outcome { get; set; }
    public int AudioTrackCount { get; set; } = 1;
    public string? EncoderUsed { get; set; }
    public string? Resolution { get; set; }
    public int Fps { get; set; }
    public string? SessionId { get; set; }
    public string? GameSessionId { get; set; }
    public RecordingMode? GameSessionRecordingMode { get; set; }
    public DateTimeOffset? GameSessionStartedAtUtc { get; set; }
    public DateTimeOffset? MatchStartedAtUtc { get; set; }
    public DateTimeOffset? RecordedAtUtc { get; set; }
    public double? MatchDurationSeconds { get; set; }
    public double? RecordingStartGameSeconds { get; set; }
    public List<HighlightChapter> Chapters { get; set; } = [];
    public List<TftAugmentClickHint>? TftClickHints { get; set; }
    public List<TftShopActionHint>? TftShopActionHints { get; set; }
    public string? TftAutoCompTitle { get; set; }
    public bool TftTitleManuallyEdited { get; set; }
    public TftFinalBoard? TftFinalBoard { get; set; }
    public double? ShareTargetMb { get; set; }
    public bool HasRebasedChapters { get; set; }

    internal ClipMetadata Copy() => (ClipMetadata)MemberwiseClone();

    internal void ApplyLeagueMatchStats(ClipMetadata? stats)
    {
        if (stats is null) return;
        ChampionName = stats.ChampionName ?? ChampionName;
        ChampionId = stats.ChampionId ?? ChampionId;
        Kills = stats.Kills ?? Kills;
        Deaths = stats.Deaths ?? Deaths;
        Assists = stats.Assists ?? Assists;
        GameMode = stats.GameMode ?? GameMode;
        Result = stats.Result ?? Result;
    }

    internal ClipMetadata ForVideoRange(double startSeconds, double endSeconds)
    {
        var metadata = Copy();
        metadata.Chapters = [];
        metadata.HasRebasedChapters = true;
        metadata.RecordingStartGameSeconds += startSeconds;
        metadata.RecordedAtUtc = RecordedAtUtc?.AddSeconds(startSeconds);

        foreach (var chapter in Chapters ?? [])
        {
            var start = Math.Max(chapter.StartSeconds, startSeconds);
            var end = Math.Min(chapter.EndSeconds, endSeconds);
            if (end <= start) continue;

            var span = chapter.EndSeconds - chapter.StartSeconds;
            var gameSpan = chapter.GameEndSeconds - chapter.GameStartSeconds;
            metadata.Chapters.Add(chapter with
            {
                StartSeconds = start - startSeconds,
                EndSeconds = end - startSeconds,
                GameStartSeconds = chapter.GameStartSeconds + gameSpan * ((start - chapter.StartSeconds) / span),
                GameEndSeconds = chapter.GameStartSeconds + gameSpan * ((end - chapter.StartSeconds) / span),
                RecordedAtUtc = chapter.RecordedAtUtc?.AddSeconds(start - chapter.StartSeconds)
            });
        }

        if (TftClickHints is { Count: > 0 })
        {
            var rebasedHints = new List<TftAugmentClickHint>();
            foreach (var hint in TftClickHints)
            {
                if (hint.OffsetSeconds >= startSeconds && hint.OffsetSeconds <= endSeconds)
                {
                    rebasedHints.Add(hint with { OffsetSeconds = hint.OffsetSeconds - startSeconds });
                }
            }
            metadata.TftClickHints = rebasedHints.Count > 0 ? rebasedHints : null;
        }

        if (TftShopActionHints is { Count: > 0 })
        {
            var rebasedShopHints = new List<TftShopActionHint>();
            foreach (var hint in TftShopActionHints)
            {
                if (hint.OffsetSeconds >= startSeconds && hint.OffsetSeconds <= endSeconds)
                {
                    rebasedShopHints.Add(hint with { OffsetSeconds = hint.OffsetSeconds - startSeconds });
                }
            }
            metadata.TftShopActionHints = rebasedShopHints.Count > 0 ? rebasedShopHints : null;
        }

        return metadata;
    }
}

public sealed class ClipRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GameId { get; set; } = "generic";
    public string GameName { get; set; } = "通用遊戲";
    public string Title { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string ThumbnailPath { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public double DurationSeconds { get; set; }
    public long FileSizeBytes { get; set; }
    public ClipType ClipType { get; set; } = ClipType.ManualReplay;
    public bool IsFavorite { get; set; }
    public bool FileMissing { get; set; }
    public DateTimeOffset? DeletedAtUtc { get; set; }
    public ClipMetadata? Metadata { get; set; }
    public List<TimelineEvent> Events { get; set; } = [];
}

public sealed class GameEventFilter
{
    public bool RecordKills { get; set; } = true;
    public bool RecordDeaths { get; set; } = true;
    public bool RecordAssists { get; set; } = true;
    public bool RecordMultikills { get; set; } = true;
    public bool RecordVictory { get; set; } = true;
    public bool RecordObjectives { get; set; } = true;

    public bool IsEnabled(TimelineEventType eventType) => eventType switch
    {
        TimelineEventType.Kill or TimelineEventType.ValorantRoundWin => RecordKills,
        TimelineEventType.Death or TimelineEventType.ValorantRoundLoss => RecordDeaths,
        TimelineEventType.Assist => RecordAssists,
        TimelineEventType.Multikill => RecordMultikills,
        TimelineEventType.Victory => RecordVictory,
        TimelineEventType.Objective => RecordObjectives,
        _ => true
    };
}

public sealed class GameProfile
{
    public string GameId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public List<string> ProcessNames { get; set; } = [];
    public RecordingMode RecordingMode { get; set; } = RecordingMode.FullMatch;
    public bool IsBuiltIn { get; set; }
    public bool ModeConfirmed { get; set; }
    public GameEventFilter EventFilter { get; set; } = new();
    public int PreRollSeconds { get; set; } = 30;
    public int PostRollSeconds { get; set; } = 8;
    public string? ExecutablePath { get; set; }
    public DateTimeOffset? LastOpenedUtc { get; set; }

    public bool IsEventEnabled(TimelineEventType eventType) =>
        EventFilter.IsEnabled(eventType == TimelineEventType.Multikill &&
            string.Equals(GameId, "lol", StringComparison.OrdinalIgnoreCase)
                ? TimelineEventType.Kill
                : eventType);

    public static bool SupportsAutoEvents(string? gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId)) return false;
        return gameId.Equals("lol", StringComparison.OrdinalIgnoreCase) ||
               gameId.Equals("tft", StringComparison.OrdinalIgnoreCase) ||
               gameId.Equals("riot_valorant", StringComparison.OrdinalIgnoreCase) ||
               gameId.Equals("riot_lor", StringComparison.OrdinalIgnoreCase) ||
               gameId.Equals("apex_legends", StringComparison.OrdinalIgnoreCase) ||
               gameId.Equals("overwatch2", StringComparison.OrdinalIgnoreCase) ||
               gameId.Equals("cs2", StringComparison.OrdinalIgnoreCase) ||
               gameId.Equals("pubg", StringComparison.OrdinalIgnoreCase) ||
               gameId.Equals("r6_siege", StringComparison.OrdinalIgnoreCase);
    }

    public static bool SupportsAutoEvents(GameProfile? profile)
    {
        if (profile is null) return false;
        if (SupportsAutoEvents(profile.GameId)) return true;
        if (TryResolveCanonicalGame(null, profile.ExecutablePath) is not null) return true;
        return profile.ProcessNames.Any(p => TryResolveCanonicalGame(p, null) is not null);
    }

    public static bool SupportsFullGameRecording(string? gameId) =>
        !string.Equals(gameId, "tft", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(gameId, "auto_tft", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(gameId, "riot_teamfight_tactics", StringComparison.OrdinalIgnoreCase) &&
        gameId?.StartsWith("auto_tft_", StringComparison.OrdinalIgnoreCase) != true &&
        gameId?.StartsWith("riot_teamfight_tactics_", StringComparison.OrdinalIgnoreCase) != true;

    public static bool SupportsHighlightsRecording(string? gameId) =>
        !string.Equals(gameId, "riot_valorant", StringComparison.OrdinalIgnoreCase);

    internal static RecordingMode ResolveSupportedRecordingMode(string? gameId, RecordingMode proposed, RecordingMode? previous = null)
    {
        if (proposed == RecordingMode.ReplayBufferAndHighlights && !SupportsHighlightsRecording(gameId))
            return RecordingMode.FullMatch;

        return proposed != RecordingMode.FullGame || SupportsFullGameRecording(gameId) ? proposed :
            previous is { } retained && retained != RecordingMode.FullGame ? retained : RecordingMode.ReplayBufferAndHighlights;
    }


    // For these games, current standalone signals can mark highlights but cannot reliably start an entire match.
    internal static bool HasUnverifiedFullMatchBoundaries(string? gameId) =>
        gameId?.ToLowerInvariant() is "apex_legends" or "pubg" or "r6_siege";

    internal static bool HasUnverifiedFullMatchBoundaries(GameProfile profile) =>
        HasUnverifiedFullMatchBoundaries(profile.GameId) ||
        HasUnverifiedFullMatchBoundaries(TryResolveCanonicalGame(null, profile.ExecutablePath)?.GameId) ||
        profile.ProcessNames.Any(p => HasUnverifiedFullMatchBoundaries(TryResolveCanonicalGame(p, null)?.GameId));

    public static bool SupportsMatchBoundaries(string? gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId) || HasUnverifiedFullMatchBoundaries(gameId)) return false;
        return SupportsAutoEvents(gameId) ||
               gameId.Equals("darktide", StringComparison.OrdinalIgnoreCase);
    }

    public static bool SupportsMatchBoundaries(GameProfile? profile)
    {
        if (profile is null || HasUnverifiedFullMatchBoundaries(profile)) return false;
        return SupportsMatchBoundaries(profile.GameId) || SupportsAutoEvents(profile);
    }

    public static (string GameId, string DisplayName, string[] CanonicalProcesses)? TryResolveCanonicalGame(
        string? processName,
        string? executablePath = null)
    {
        foreach (var candidate in new[] { processName, executablePath })
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            var clean = Path.GetFileNameWithoutExtension(candidate.Trim().Trim('"'));
            if (clean.Equals("League of Legends", StringComparison.OrdinalIgnoreCase))
            {
                return ("lol", "英雄聯盟", ["League of Legends"]);
            }
            if (clean.Equals("TFTClient-Win64-Shipping", StringComparison.OrdinalIgnoreCase))
            {
                return ("tft", "聯盟戰棋", ["TFTClient-Win64-Shipping"]);
            }
            if (clean.Equals("VALORANT-Win64-Shipping", StringComparison.OrdinalIgnoreCase))
            {
                return ("riot_valorant", "特戰英豪 (VALORANT)", ["VALORANT-Win64-Shipping"]);
            }
            if (clean.Equals("LoR", StringComparison.OrdinalIgnoreCase))
            {
                return ("riot_lor", "符文大地傳說 (LoR)", ["LoR"]);
            }
            if (clean.Equals("r5apex", StringComparison.OrdinalIgnoreCase) ||
                clean.Equals("r5apex_dx12", StringComparison.OrdinalIgnoreCase))
            {
                return ("apex_legends", "Apex Legends", ["r5apex", "r5apex_dx12"]);
            }
            if (clean.Equals("Overwatch", StringComparison.OrdinalIgnoreCase))
            {
                return ("overwatch2", "鬥陣特攻 2 (Overwatch 2)", ["Overwatch"]);
            }
            if (clean.Equals("cs2", StringComparison.OrdinalIgnoreCase))
            {
                return ("cs2", "Counter-Strike 2", ["cs2"]);
            }
            if (clean.Equals("TslGame", StringComparison.OrdinalIgnoreCase))
            {
                return ("pubg", "PUBG: BATTLEGROUNDS", ["TslGame"]);
            }
            if (clean.Equals("RainbowSix", StringComparison.OrdinalIgnoreCase) ||
                clean.Equals("RainbowSix_DX11", StringComparison.OrdinalIgnoreCase) ||
                clean.Equals("RainbowSix_Vulkan", StringComparison.OrdinalIgnoreCase))
            {
                return ("r6_siege", "Rainbow Six Siege", ["RainbowSix", "RainbowSix_DX11", "RainbowSix_Vulkan"]);
            }
        }

        return null;
    }

    public static (string GameId, string DisplayName, string CanonicalProcess)? TryResolveCanonicalRiotGame(
        string? processName,
        string? executablePath = null)
    {
        if (TryResolveCanonicalGame(processName, executablePath) is { } match &&
            match.GameId is "lol" or "tft" or "riot_valorant" or "riot_lor")
        {
            return (match.GameId, match.DisplayName, match.CanonicalProcesses[0]);
        }

        return null;
    }

    public static List<GameProfile> CreateDefaultProfiles() =>
    [
        new GameProfile
        {
            GameId = "generic",
            DisplayName = "通用遊戲",
            ProcessNames = [],
            RecordingMode = RecordingMode.FullGame,
            IsBuiltIn = true,
            ModeConfirmed = true,
            EventFilter = new GameEventFilter(),
            PreRollSeconds = 30,
            PostRollSeconds = 5
        }
    ];
}

public sealed class HotkeySettings
{
    public string SaveReplay { get; set; } = "F8";
    public string ToggleRecording { get; set; } = "Ctrl+F4";
    public string AddBookmark { get; set; } = "F9";
}

public sealed class AudioSettings
{
    public bool CaptureSystemAudio { get; set; } = true;
    public bool CaptureGameAudioOnly { get; set; } = false;
    public bool CaptureGameAndDiscordAudio { get; set; } = false;
    public string SystemDeviceId { get; set; } = string.Empty;
    public double SystemVolume { get; set; } = 1.0;
    public bool CaptureMicrophone { get; set; } = true;
    public string MicrophoneDeviceId { get; set; } = string.Empty;
    public double MicrophoneVolume { get; set; } = 1.0;
    public AudioTrackMode TrackMode { get; set; } = AudioTrackMode.DualTrack;
}

public sealed class AppSettings
{
    public static string GetDefaultOutputDirectory() =>
        GetDefaultOutputDirectory(AppContext.BaseDirectory);

    internal static string GetDefaultOutputDirectory(string programDirectory) =>
        Path.Combine(InstallationLayout.ResolveInstallRoot(programDirectory), "Videos");

    public static string DetectDefaultLanguage(CultureInfo? culture = null)
    {
        var name = (culture ?? CultureInfo.CurrentUICulture).Name;
        if (string.IsNullOrWhiteSpace(name)) return "en";
        if (name.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-MO", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase))
        {
            return "zh-TW";
        }
        if (name.StartsWith("zh-CN", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-SG", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "zh", StringComparison.OrdinalIgnoreCase))
        {
            return "zh-CN";
        }
        return "en";
    }

    public int SettingsSchemaVersion { get; set; } = 13;
    public string Language { get; set; } = DetectDefaultLanguage();
    public string TftCompSource { get; set; } = "chokomkp";
    public string TftCompTitleLanguage { get; set; } = "auto";
    public string TftDesktopPlannerShortcut { get; set; } = DesktopPlannerShortcut.Default;
    public bool TftOpponentLensPinned { get; set; }
    public bool TftOpponentLensEnabled { get; set; }
    public string TftPlannerPosition { get; set; } = "underOsd";
    public bool TftAugmentReviewEnabled { get; set; }
    public bool TftPluginPromptDismissed { get; set; }
    public string TftRerollHotkey { get; set; } = "D";
    public string TftBuyXpHotkey { get; set; } = "F";
    public CaptureSourceMode CaptureSource { get; set; } = CaptureSourceMode.GameWindowWgc;
    public int MonitorIndex { get; set; } = 0;
    public VideoResolutionPreset Resolution { get; set; } = VideoResolutionPreset.P1080;
    public int Fps { get; set; } = 60;
    public int VideoBitrateKbps { get; set; } = 12000;
    public int ReplayBufferSeconds { get; set; } = 30;
    public int ReplayPostSeconds { get; set; } = 5;
    public VideoCodec VideoCodec { get; set; } = VideoCodec.H264;
    public EncoderPreference EncoderPreference { get; set; } = EncoderPreference.Auto;
    public AudioSettings Audio { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();
    public string OutputDirectory { get; set; } = GetDefaultOutputDirectory();
    public bool OutputDirectoryIsCustom { get; set; } = false;
    public double MaxStorageGb { get; set; } = 30.0;
    public int TrashRetentionDays { get; set; } = 7;
    public bool AutoCleanStorage { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public bool StartMinimizedToTray { get; set; } = true;
    public bool ReleaseWebViewOnTray { get; set; } = false;
    public bool AutoHideToTrayOnRecording { get; set; } = false;
    public bool AutoRestoreMainOnGameEnd { get; set; } = true;
    public bool EnableMiniDashboard { get; set; } = true;
    public int MiniDashboardMonitorIndex { get; set; } = -1;
    public double? MiniDashboardLeft { get; set; }
    public double? MiniDashboardTop { get; set; }
    public bool EnableSoundFeedback { get; set; } = true;
    public double SoundFeedbackVolume { get; set; } = 0.8;
    public bool EnableToastOverlay { get; set; } = true;
    public bool EnableManualToastOverlay { get; set; } = true;
    public bool EnableAutoToastOverlay { get; set; } = true;
    public bool EnableDetectionToast { get; set; } = true;
    public bool EnableAutoEventToast { get; set; } = true;
    public int NotificationScalePercent { get; set; } = 100;
    public bool AutoDetectFullscreenGames { get; set; } = true;
    public string CustomFfmpegPath { get; set; } = string.Empty;
    public string GitHubRepo { get; set; } = "XiaoMo-1119/Owl.Rec";
    public bool AutoCheckUpdates { get; set; } = true;
    public int UiZoomPercent { get; set; } = 100;
    public bool DisclaimerAccepted { get; set; } = false;
    public CloseWindowBehavior CloseBehavior { get; set; } = CloseWindowBehavior.Ask;
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    public string LastAutoScannedVersion { get; set; } = string.Empty;
    public List<GameProfile> GameProfiles { get; set; } = GameProfile.CreateDefaultProfiles();

    public void Normalize()
    {
        ReplayBufferSeconds = Math.Clamp(ReplayBufferSeconds, 5, 300);
        ReplayPostSeconds = Math.Clamp(ReplayPostSeconds, 0, 300);
        TrashRetentionDays = Math.Clamp(TrashRetentionDays, 0, 30);
        SoundFeedbackVolume = double.IsFinite(SoundFeedbackVolume)
            ? Math.Clamp(SoundFeedbackVolume, 0.0, 1.0)
            : 0.8;
        Fps = Fps switch
        {
            <= 30 => 30,
            <= 60 => 60,
            <= 120 => 120,
            _ => 144
        };
        VideoBitrateKbps = Math.Clamp(VideoBitrateKbps, 2000, 80000);
        MaxStorageGb = Math.Clamp(MaxStorageGb, 2.0, 2000.0);
        UiZoomPercent = Math.Clamp((int)(Math.Round(UiZoomPercent / 25.0) * 25), 50, 300);
        Language = Language switch
        {
            "zh-CN" => "zh-CN",
            "en" => "en",
            _ => "zh-TW"
        };
        Audio ??= new AudioSettings();
        if (Audio.CaptureGameAudioOnly && Audio.CaptureGameAndDiscordAudio)
        {
            Audio.CaptureGameAudioOnly = false;
        }
        Audio.SystemVolume = Math.Clamp(Audio.SystemVolume, 0.0, 2.0);
        Audio.MicrophoneVolume = Math.Clamp(Audio.MicrophoneVolume, 0.0, 2.0);
        Hotkeys ??= new HotkeySettings();
        TftDesktopPlannerShortcut = DesktopPlannerShortcut.Normalize(TftDesktopPlannerShortcut);
        TftPlannerPosition = TftPlannerPosition switch
        {
            "topLeft" => "topLeft",
            "bottomRight" => "bottomRight",
            "bottomLeft" => "bottomLeft",
            _ => "underOsd"
        };
        GameProfiles ??= [];

        if (SettingsSchemaVersion < 2)
        {
            if (string.Equals(Hotkeys.SaveReplay, "Alt+F10", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Hotkeys.ToggleRecording, "Alt+F9", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Hotkeys.AddBookmark, "Alt+B", StringComparison.OrdinalIgnoreCase))
            {
                Hotkeys.SaveReplay = "F8";
                Hotkeys.ToggleRecording = "Ctrl+F4";
                Hotkeys.AddBookmark = "F9";
            }
        }

        if (SettingsSchemaVersion < 3)
        {
            var legacyDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                "OWLREC");
            if (string.IsNullOrWhiteSpace(OutputDirectory) ||
                string.Equals(OutputDirectory.TrimEnd('\\', '/'), legacyDir.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                OutputDirectory = GetDefaultOutputDirectory();
            }

            GameProfiles.RemoveAll(g =>
                string.Equals(g.GameId, "darktide", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(g.ExecutablePath));

            SettingsSchemaVersion = 3;
        }

        if (SettingsSchemaVersion < 4)
        {
            GameProfiles.RemoveAll(g =>
                string.Equals(g.GameId, "lol", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(g.ExecutablePath));

            SettingsSchemaVersion = 4;
        }

        if (SettingsSchemaVersion < 5)
        {
            var comparer = StringComparer.OrdinalIgnoreCase;
            string[] riotClientNames = ["Riot Client", "RiotClientServices", "RiotClientUx"];
            const string tftProcess = "TFTClient-Win64-Shipping";

            GameProfiles.RemoveAll(g =>
                comparer.Equals(g.GameId, "riot_live") || comparer.Equals(g.GameId, "riot_riot_client") ||
                g.ProcessNames?.Any(p => riotClientNames.Contains(Path.GetFileNameWithoutExtension(p), comparer)) == true ||
                g.ExecutablePath?.Contains("RiotClientServices", StringComparison.OrdinalIgnoreCase) == true);

            var tftProfiles = GameProfiles.Where(g =>
                comparer.Equals(g.GameId, "tft") || comparer.Equals(g.GameId, "riot_teamfight_tactics") ||
                g.ProcessNames?.Any(p => comparer.Equals(Path.GetFileNameWithoutExtension(p), tftProcess)) == true).ToList();
            var tft = tftProfiles.FirstOrDefault(g => comparer.Equals(g.GameId, "tft")) ?? tftProfiles.FirstOrDefault();
            if (tft is not null)
            {
                if (string.IsNullOrWhiteSpace(tft.ExecutablePath))
                {
                    tft.ExecutablePath = tftProfiles.Select(g => g.ExecutablePath).FirstOrDefault(p =>
                        comparer.Equals(Path.GetFileNameWithoutExtension(p), tftProcess));
                }
                tft.GameId = "tft";
                tft.DisplayName = "聯盟戰棋";
                tft.ProcessNames = [tftProcess];
                GameProfiles.RemoveAll(g => g != tft && tftProfiles.Contains(g));
            }

            GameProfiles = GameProfiles.DistinctBy(g => g.GameId, comparer).ToList();
            SettingsSchemaVersion = 5;
        }

        if (SettingsSchemaVersion < 6)
        {
            EnableManualToastOverlay = EnableToastOverlay;
            EnableAutoToastOverlay = EnableToastOverlay;

            foreach (var lol in GameProfiles.Where(g => string.Equals(g.GameId, "lol", StringComparison.OrdinalIgnoreCase)))
            {
                lol.EventFilter ??= new GameEventFilter();
                lol.EventFilter.RecordAssists = true;
            }

            // Clean up previously auto-scanned Steam non-game utility profiles while preserving manual custom_* entries.
            GameProfiles.RemoveAll(g =>
                g.GameId.StartsWith("steam_", StringComparison.OrdinalIgnoreCase) &&
                SteamAppFilter.IsExcludedProfile(g.GameId, g.DisplayName));

            SettingsSchemaVersion = 6;
        }

        if (SettingsSchemaVersion < 7)
        {
            if (ReplayBufferSeconds == 60)
            {
                ReplayBufferSeconds = 30;
            }
            if (ReplayPostSeconds < 0)
            {
                ReplayPostSeconds = 5;
            }
            foreach (var profile in GameProfiles)
            {
                if (string.Equals(profile.GameId, "generic", StringComparison.OrdinalIgnoreCase))
                {
                    profile.ModeConfirmed = true;
                }
                if (!GameProfile.SupportsAutoEvents(profile.GameId) &&
                    profile.RecordingMode == RecordingMode.ReplayBufferAndHighlights)
                {
                    profile.RecordingMode = RecordingMode.FullMatch;
                }
            }
            SettingsSchemaVersion = 7;
        }

        if (SettingsSchemaVersion < 8)
        {
            // Remove previously auto-scanned/auto-detected creative tools like Krita while preserving manual custom_* entries.
            GameProfiles.RemoveAll(g =>
                (g.GameId.StartsWith("steam_", StringComparison.OrdinalIgnoreCase) ||
                 g.GameId.StartsWith("auto_", StringComparison.OrdinalIgnoreCase)) &&
                (SteamAppFilter.IsExcludedProfile(g.GameId, g.DisplayName) ||
                 GameDetectionManager.IsExcludedGenericFullscreenProcess(g.ProcessNames.FirstOrDefault() ?? g.DisplayName, g.ExecutablePath)));
            SettingsSchemaVersion = 8;
        }

        if (SettingsSchemaVersion < 9)
        {
            EnableDetectionToast = EnableAutoToastOverlay;
            EnableAutoEventToast = EnableAutoToastOverlay;
            if (NotificationScalePercent < 75 || NotificationScalePercent > 200)
            {
                NotificationScalePercent = 100;
            }

            GameProfiles.RemoveAll(g =>
                (g.GameId.StartsWith("steam_", StringComparison.OrdinalIgnoreCase) ||
                 g.GameId.StartsWith("auto_", StringComparison.OrdinalIgnoreCase)) &&
                (SteamAppFilter.IsExcludedProfile(g.GameId, g.DisplayName) ||
                 GameDetectionManager.IsExcludedGenericFullscreenProcess(g.ProcessNames.FirstOrDefault() ?? g.DisplayName, g.ExecutablePath)));

            SettingsSchemaVersion = 9;
        }

        if (SettingsSchemaVersion < 10)
        {
            var defaultDir = GetDefaultOutputDirectory().TrimEnd('\\', '/');
            var localAppPrograms = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs");
            var legacyMyVideos = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                "OWLREC");
            var pf86Videos = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Owl.Rec",
                "Videos");

            string[] knownDefaultDirs =
            [
                defaultDir,
                Path.Combine(localAppPrograms, "OWLREC", "Videos"),
                Path.Combine(localAppPrograms, "Owl.Rec", "Videos"),
                legacyMyVideos,
                pf86Videos
            ];

            var trimmedOut = (OutputDirectory ?? string.Empty).Trim().TrimEnd('\\', '/');
            var isKnownDefault = string.IsNullOrWhiteSpace(trimmedOut) ||
                knownDefaultDirs.Any(d => string.Equals(trimmedOut, d.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));

            if (isKnownDefault)
            {
                OutputDirectoryIsCustom = false;
                OutputDirectory = GetDefaultOutputDirectory();
            }
            else
            {
                OutputDirectoryIsCustom = true;
            }

            SettingsSchemaVersion = 10;
        }

        if (SettingsSchemaVersion < 11)
        {
            foreach (var profile in GameProfiles)
            {
                if (profile.PreRollSeconds == 15)
                {
                    profile.PreRollSeconds = 30;
                }
            }

            SettingsSchemaVersion = 11;
        }

        if (SettingsSchemaVersion < 12)
        {
            foreach (var profile in GameProfiles)
            {
                if (!GameProfile.SupportsMatchBoundaries(profile) &&
                    profile.RecordingMode == RecordingMode.FullMatch)
                {
                    profile.RecordingMode = GameProfile.HasUnverifiedFullMatchBoundaries(profile) ? RecordingMode.ManualOnly : RecordingMode.FullGame;
                }
            }

            SettingsSchemaVersion = 12;
        }

        if (SettingsSchemaVersion < 13)
        {
            if (CaptureSource == CaptureSourceMode.AutoGameMonitorDxgi)
            {
                CaptureSource = CaptureSourceMode.GameWindowWgc;
            }

            SettingsSchemaVersion = 13;
        }

        WindowWidth = WindowWidth is { } ww && double.IsFinite(ww) && ww > 0
            ? Math.Clamp(ww, 600, 7680)
            : null;
        WindowHeight = WindowHeight is { } wh && double.IsFinite(wh) && wh > 0
            ? Math.Clamp(wh, 400, 4320)
            : null;
        MiniDashboardMonitorIndex = MiniDashboardMonitorIndex < -1 ? -1 : MiniDashboardMonitorIndex;
        MiniDashboardLeft = MiniDashboardLeft is { } mdl && double.IsFinite(mdl) && Math.Abs(mdl) <= 32768
            ? mdl
            : null;
        MiniDashboardTop = MiniDashboardTop is { } mdt && double.IsFinite(mdt) && Math.Abs(mdt) <= 32768
            ? mdt
            : null;

        NotificationScalePercent = Math.Clamp((int)(Math.Round(NotificationScalePercent / 25.0) * 25), 50, 300);
        EnableAutoToastOverlay = EnableDetectionToast || EnableAutoEventToast;
        EnableToastOverlay = EnableManualToastOverlay || EnableAutoToastOverlay;

        NormalizeCanonicalRiotProfiles();

        if (!OutputDirectoryIsCustom || string.IsNullOrWhiteSpace(OutputDirectory))
        {
            OutputDirectory = GetDefaultOutputDirectory();
        }

        // Enforce locked release repository
        GitHubRepo = "XiaoMo-1119/Owl.Rec";

        GameProfiles ??= [];
        foreach (var builtIn in GameProfile.CreateDefaultProfiles())
        {
            if (GameProfiles.All(g => !string.Equals(g.GameId, builtIn.GameId, StringComparison.OrdinalIgnoreCase)))
            {
                GameProfiles.Add(builtIn);
            }
        }
        foreach (var profile in GameProfiles)
        {
            profile.RecordingMode = GameProfile.ResolveSupportedRecordingMode(profile.GameId, profile.RecordingMode);
            profile.PreRollSeconds = Math.Clamp(profile.PreRollSeconds, 5, 180);
            profile.PostRollSeconds = Math.Clamp(profile.PostRollSeconds, 3, 180);
            if (string.Equals(profile.GameId, "generic", StringComparison.OrdinalIgnoreCase))
            {
                profile.ModeConfirmed = true;
            }
            if (!GameProfile.SupportsAutoEvents(profile) &&
                profile.RecordingMode == RecordingMode.ReplayBufferAndHighlights)
            {
                profile.RecordingMode = GameProfile.SupportsMatchBoundaries(profile)
                    ? RecordingMode.FullMatch
                    : RecordingMode.FullGame;
            }
            if (!GameProfile.SupportsMatchBoundaries(profile) &&
                profile.RecordingMode == RecordingMode.FullMatch)
            {
                profile.RecordingMode = GameProfile.HasUnverifiedFullMatchBoundaries(profile) ? RecordingMode.ManualOnly : RecordingMode.FullGame;
            }
        }
    }

    private void NormalizeCanonicalRiotProfiles()
    {
        if (GameProfiles.Count == 0) return;
        const StringComparison comp = StringComparison.OrdinalIgnoreCase;
        var comparer = StringComparer.OrdinalIgnoreCase;

        string[] riotLauncherClients = ["leagueclient", "leagueclientux", "leagueclientuxrender", "riotclientservices", "riotclientux", "riotclientuxrender", "riot client"];
        GameProfiles.RemoveAll(g =>
            g.GameId.StartsWith("auto_leagueclient", comp) ||
            g.GameId.StartsWith("auto_riotclient", comp) ||
            (g.GameId.StartsWith("auto_", comp) && g.ProcessNames.Any(pn => riotLauncherClients.Contains(Path.GetFileNameWithoutExtension(pn), comparer))));

        (string Id, string Name, string[] Procs, string[] ExtraIdPrefixes)[] canonicalSpecs =
        [
            ("lol", "英雄聯盟", ["League of Legends"], ["auto_league_of_legends", "riot_league_of_legends", "riot_lol"]),
            ("tft", "聯盟戰棋", ["TFTClient-Win64-Shipping"], ["auto_tft", "riot_teamfight_tactics"]),
            ("riot_valorant", "特戰英豪 (VALORANT)", ["VALORANT-Win64-Shipping"], ["auto_valorant"]),
            ("riot_lor", "符文大地傳說 (LoR)", ["LoR"], ["auto_lor", "lor"]),
            ("apex_legends", "Apex Legends", ["r5apex", "r5apex_dx12"], ["steam_1172470", "auto_r5apex", "auto_r5apex_dx12"]),
            ("overwatch2", "鬥陣特攻 2 (Overwatch 2)", ["Overwatch"], ["steam_2357570", "auto_overwatch"]),
            ("cs2", "Counter-Strike 2", ["cs2"], ["steam_730", "auto_cs2"]),
            ("pubg", "PUBG: BATTLEGROUNDS", ["TslGame"], ["steam_578080", "auto_tslgame"]),
            ("r6_siege", "Rainbow Six Siege", ["RainbowSix", "RainbowSix_DX11", "RainbowSix_Vulkan"], ["steam_359550", "auto_rainbowsix", "auto_rainbowsix_dx11", "auto_rainbowsix_vulkan"])
        ];

        var canonicalIds = canonicalSpecs.Select(c => c.Id).ToHashSet(comparer);

        foreach (var (canonId, canonDisplay, canonProcs, extraPrefixes) in canonicalSpecs)
        {
            var matches = GameProfiles.Where(g =>
                string.Equals(g.GameId, canonId, comp) ||
                (!canonicalIds.Contains(g.GameId) &&
                 (extraPrefixes.Any(prefix => string.Equals(g.GameId, prefix, comp) || g.GameId.StartsWith(prefix + "_", comp)) ||
                  string.Equals(GameProfile.TryResolveCanonicalGame(null, g.ExecutablePath)?.GameId, canonId, comp) ||
                  g.ProcessNames.Any(pn => string.Equals(GameProfile.TryResolveCanonicalGame(pn, null)?.GameId, canonId, comp)))))
                .ToList();

            if (matches.Count == 0) continue;

            var confirmed = matches.FirstOrDefault(m => m.ModeConfirmed);
            var survivor = confirmed
                ?? matches.FirstOrDefault(m => string.Equals(m.GameId, canonId, comp) && !string.IsNullOrWhiteSpace(m.ExecutablePath))
                ?? matches.FirstOrDefault(m => string.Equals(m.GameId, canonId, comp))
                ?? matches.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m.ExecutablePath))
                ?? matches[0];

            var bestExePath = matches
                .Select(m => m.ExecutablePath)
                .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) &&
                                     !riotLauncherClients.Contains(Path.GetFileNameWithoutExtension(p), comparer))
                ?? matches.Select(m => m.ExecutablePath).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));

            var wasCanonicalId = string.Equals(survivor.GameId, canonId, comp);
            survivor.GameId = canonId;
            if (string.IsNullOrWhiteSpace(survivor.DisplayName) ||
                !wasCanonicalId ||
                canonProcs.Any(p => string.Equals(survivor.DisplayName, p, comp)))
            {
                survivor.DisplayName = canonDisplay;
            }
            survivor.ProcessNames = [.. canonProcs];
            if (!string.IsNullOrWhiteSpace(bestExePath))
            {
                survivor.ExecutablePath = bestExePath;
            }
            if (confirmed is not null)
            {
                survivor.ModeConfirmed = true;
                survivor.RecordingMode = confirmed.RecordingMode;
                survivor.EventFilter = confirmed.EventFilter ?? new GameEventFilter();
                survivor.PreRollSeconds = confirmed.PreRollSeconds;
                survivor.PostRollSeconds = confirmed.PostRollSeconds;
            }

            GameProfiles.RemoveAll(g => !ReferenceEquals(g, survivor) && matches.Contains(g));
        }
    }
}

public sealed class RecorderStatusSnapshot
{
    public RecorderState State { get; set; } = RecorderState.Idle;
    public string ActiveGameId { get; set; } = string.Empty;
    public string ActiveGameName { get; set; } = string.Empty;
    public RecordingMode RecordingMode { get; set; } = RecordingMode.Disabled;
    public string ActiveEncoder { get; set; } = string.Empty;
    public string? PendingEncoder { get; set; }
    public double BufferDurationSeconds { get; set; }
    public double MatchElapsedSeconds { get; set; }
    public double RecordingElapsedSeconds { get; set; }
    public bool IsManualRecording { get; set; }
    public bool IsSavingReplay { get; set; }
    public string? LastError { get; set; }
    public bool FfmpegReady { get; set; }
    public string FfmpegPath { get; set; } = string.Empty;
    public List<string> AvailableEncoders { get; set; } = [];
    public int WebhookPort { get; set; }
}

public sealed record AudioDeviceInfo(string Id, string Name, bool IsDefault);

public sealed record MonitorInfo(
    int Index,
    string Name,
    int Width,
    int Height,
    bool IsPrimary,
    string DeviceName = "",
    string ModelName = "");

public sealed record DownloadProgress(double Percent, long BytesReceived, long? TotalBytes, string StatusText);

public sealed record DarktideDiagnosticEntry(DateTimeOffset TimestampUtc, string Line, string MatchedRule, string Action);

public sealed record GameModePromptEvent(string GameId, string GameName, bool SupportsAutoEvents, bool SupportsMatchBoundaries = false);

public sealed class ClipQueryFilter
{
    public string? GameId { get; set; }
    public ClipType? ClipType { get; set; }
    public bool FavoritesOnly { get; set; }
    public bool TrashOnly { get; set; }
    public string? Search { get; set; }
}

public static class OwlJsonOptions
{
    public static readonly JsonSerializerOptions Default = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}
