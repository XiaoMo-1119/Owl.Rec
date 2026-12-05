using System.Text.Json;
using System.Text.Json.Serialization;

namespace OwlRec.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RecordingMode
{
    Disabled,
    ReplayBufferAndHighlights,
    FullMatch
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
    Native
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
    Custom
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
);

public sealed record HighlightChapter(
    string Id,
    string Label,
    double StartSeconds,
    double EndSeconds,
    double? GameStartSeconds = null,
    double? GameEndSeconds = null
);

public sealed class ClipMetadata
{
    public string? ChampionName { get; set; }
    public string? ChampionId { get; set; }
    public int? Kills { get; set; }
    public int? Deaths { get; set; }
    public int? Assists { get; set; }
    public string? Result { get; set; }
    public string? GameMode { get; set; }
    public string? MissionName { get; set; }
    public string? Outcome { get; set; }
    public int AudioTrackCount { get; set; } = 1;
    public string? EncoderUsed { get; set; }
    public string? Resolution { get; set; }
    public int Fps { get; set; }
    public string? SessionId { get; set; }
    public double? MatchDurationSeconds { get; set; }
    public List<HighlightChapter> Chapters { get; set; } = [];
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
    public ClipMetadata? Metadata { get; set; }
    public List<TimelineEvent> Events { get; set; } = [];
}

public sealed class GameEventFilter
{
    public bool RecordKills { get; set; } = true;
    public bool RecordDeaths { get; set; } = true;
    public bool RecordAssists { get; set; } = false;
    public bool RecordMultikills { get; set; } = true;
    public bool RecordObjectives { get; set; } = true;

    public bool IsEnabled(TimelineEventType eventType) => eventType switch
    {
        TimelineEventType.Kill => RecordKills,
        TimelineEventType.Death => RecordDeaths,
        TimelineEventType.Assist => RecordAssists,
        TimelineEventType.Multikill => RecordMultikills,
        TimelineEventType.Objective => RecordObjectives,
        _ => true
    };
}

public sealed class GameProfile
{
    public string GameId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public List<string> ProcessNames { get; set; } = [];
    public RecordingMode RecordingMode { get; set; } = RecordingMode.ReplayBufferAndHighlights;
    public bool IsBuiltIn { get; set; }
    public GameEventFilter EventFilter { get; set; } = new();
    public int PreRollSeconds { get; set; } = 15;
    public int PostRollSeconds { get; set; } = 8;
    public string? ExecutablePath { get; set; }

    public static List<GameProfile> CreateDefaultProfiles() =>
    [
        new GameProfile
        {
            GameId = "lol",
            DisplayName = "英雄聯盟",
            ProcessNames = ["League of Legends"],
            RecordingMode = RecordingMode.ReplayBufferAndHighlights,
            IsBuiltIn = true,
            EventFilter = new GameEventFilter
            {
                RecordKills = true,
                RecordDeaths = true,
                RecordAssists = false,
                RecordMultikills = true,
                RecordObjectives = true
            },
            PreRollSeconds = 15,
            PostRollSeconds = 8
        },
        new GameProfile
        {
            GameId = "generic",
            DisplayName = "通用遊戲",
            ProcessNames = [],
            RecordingMode = RecordingMode.ReplayBufferAndHighlights,
            IsBuiltIn = true,
            EventFilter = new GameEventFilter(),
            PreRollSeconds = 15,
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
    public string SystemDeviceId { get; set; } = string.Empty;
    public double SystemVolume { get; set; } = 1.0;
    public bool CaptureMicrophone { get; set; } = true;
    public string MicrophoneDeviceId { get; set; } = string.Empty;
    public double MicrophoneVolume { get; set; } = 1.0;
    public AudioTrackMode TrackMode { get; set; } = AudioTrackMode.SingleMixed;
}

public sealed class AppSettings
{
    public static string GetDefaultOutputDirectory() =>
        Path.Combine(AppContext.BaseDirectory, "Videos");

    public int SettingsSchemaVersion { get; set; } = 3;
    public string Language { get; set; } = "zh-TW";
    public CaptureSourceMode CaptureSource { get; set; } = CaptureSourceMode.AutoGameMonitorDxgi;
    public int MonitorIndex { get; set; } = 0;
    public VideoResolutionPreset Resolution { get; set; } = VideoResolutionPreset.P1080;
    public int Fps { get; set; } = 60;
    public int VideoBitrateKbps { get; set; } = 12000;
    public int ReplayBufferSeconds { get; set; } = 60;
    public EncoderPreference EncoderPreference { get; set; } = EncoderPreference.Auto;
    public AudioSettings Audio { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();
    public string OutputDirectory { get; set; } = GetDefaultOutputDirectory();
    public double MaxStorageGb { get; set; } = 30.0;
    public bool AutoCleanStorage { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public bool StartMinimizedToTray { get; set; } = true;
    public bool EnableSoundFeedback { get; set; } = true;
    public bool EnableToastOverlay { get; set; } = true;
    public bool AutoDetectFullscreenGames { get; set; } = true;
    public string CustomFfmpegPath { get; set; } = string.Empty;
    public string GitHubRepo { get; set; } = "Kaice1119/OWLREC";
    public bool AutoCheckUpdates { get; set; } = true;
    public int UiZoomPercent { get; set; } = 100;
    public CloseWindowBehavior CloseBehavior { get; set; } = CloseWindowBehavior.Ask;
    public List<GameProfile> GameProfiles { get; set; } = GameProfile.CreateDefaultProfiles();

    public void Normalize()
    {
        ReplayBufferSeconds = Math.Clamp(ReplayBufferSeconds, 15, 300);
        Fps = Fps <= 30 ? 30 : 60;
        VideoBitrateKbps = Math.Clamp(VideoBitrateKbps, 2000, 60000);
        MaxStorageGb = Math.Clamp(MaxStorageGb, 2.0, 2000.0);
        UiZoomPercent = Math.Clamp((int)(Math.Round(UiZoomPercent / 25.0) * 25), 100, 300);
        Language = Language switch
        {
            "zh-CN" => "zh-CN",
            "en" => "en",
            _ => "zh-TW"
        };
        Audio ??= new AudioSettings();
        Audio.SystemVolume = Math.Clamp(Audio.SystemVolume, 0.0, 2.0);
        Audio.MicrophoneVolume = Math.Clamp(Audio.MicrophoneVolume, 0.0, 2.0);
        Hotkeys ??= new HotkeySettings();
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

        if (string.IsNullOrWhiteSpace(OutputDirectory))
        {
            OutputDirectory = GetDefaultOutputDirectory();
        }

        // Enforce locked release repository
        GitHubRepo = "Kaice1119/OWLREC";

        GameProfiles ??= [];
        foreach (var builtIn in GameProfile.CreateDefaultProfiles())
        {
            if (GameProfiles.All(g => !string.Equals(g.GameId, builtIn.GameId, StringComparison.OrdinalIgnoreCase)))
            {
                GameProfiles.Add(builtIn);
            }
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
    public double BufferDurationSeconds { get; set; }
    public double MatchElapsedSeconds { get; set; }
    public bool IsManualRecording { get; set; }
    public string? LastError { get; set; }
    public bool FfmpegReady { get; set; }
    public string FfmpegPath { get; set; } = string.Empty;
    public List<string> AvailableEncoders { get; set; } = [];
    public int WebhookPort { get; set; }
}

public sealed record AudioDeviceInfo(string Id, string Name, bool IsDefault);

public sealed record MonitorInfo(int Index, string Name, int Width, int Height, bool IsPrimary);

public sealed record DownloadProgress(double Percent, long BytesReceived, long? TotalBytes, string StatusText);

public sealed record DarktideDiagnosticEntry(DateTimeOffset TimestampUtc, string Line, string MatchedRule, string Action);

public sealed class ClipQueryFilter
{
    public string? GameId { get; set; }
    public ClipType? ClipType { get; set; }
    public bool FavoritesOnly { get; set; }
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
