using System.Runtime.InteropServices;
using OwlRec.Core.Capture;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public class SettingsAndAudioTests
{
    [Fact]
    public void AppSettings_DefaultsMatchV110Requirements()
    {
        var s = new AppSettings();
        s.Normalize();

        Assert.Contains(s.Language, new[] { "zh-TW", "zh-CN", "en" });
        Assert.Equal("F8", s.Hotkeys.SaveReplay);
        Assert.Equal("Ctrl+F4", s.Hotkeys.ToggleRecording);
        Assert.Equal("F9", s.Hotkeys.AddBookmark);
        Assert.Equal(30, s.ReplayBufferSeconds);
        Assert.Equal(5, s.ReplayPostSeconds);
        Assert.Equal(7, s.TrashRetentionDays);
        Assert.Equal(0.8, s.SoundFeedbackVolume);
        Assert.Equal(VideoCodec.H264, s.VideoCodec);
        Assert.Equal(100, s.UiZoomPercent);
        Assert.Equal(CloseWindowBehavior.Ask, s.CloseBehavior);
        Assert.False(s.Audio.CaptureGameAudioOnly);
        Assert.Equal("XiaoMo-1119/Owl.Rec", s.GitHubRepo);
        Assert.Equal(8, s.SettingsSchemaVersion);
        Assert.Equal("rows", s.LibraryViewMode);
        Assert.False(s.DisclaimerAccepted);
        Assert.True(s.EnableManualToastOverlay);
        Assert.True(s.EnableAutoToastOverlay);
        Assert.True(new GameEventFilter().RecordAssists);
        Assert.EndsWith("Videos", s.OutputDirectory);
        Assert.DoesNotContain(s.GameProfiles, g => g.GameId == "lol");
        Assert.DoesNotContain(s.GameProfiles, g => g.GameId == "darktide");
    }

    [Fact]
    public void Normalize_ClampsZoomEnforcesRepoAndMigratesLegacyDefaults()
    {
        var s = new AppSettings
        {
            SettingsSchemaVersion = 0,
            UiZoomPercent = 138,
            Fps = 144,
            VideoBitrateKbps = 80000,
            GitHubRepo = "other/repo",
            OutputDirectory = "",
            Hotkeys = new HotkeySettings
            {
                SaveReplay = "Alt+F10",
                ToggleRecording = "Alt+F9",
                AddBookmark = "Alt+B"
            }
        };

        s.Normalize();

        Assert.Equal(150, s.UiZoomPercent);
        Assert.Equal(144, s.Fps);
        Assert.Equal(80000, s.VideoBitrateKbps);
        Assert.Equal("XiaoMo-1119/Owl.Rec", s.GitHubRepo);
        Assert.Equal("F8", s.Hotkeys.SaveReplay);
        Assert.Equal("Ctrl+F4", s.Hotkeys.ToggleRecording);
        Assert.Equal("F9", s.Hotkeys.AddBookmark);
        Assert.Equal(AppSettings.GetDefaultOutputDirectory(), s.OutputDirectory);
        Assert.Equal(8, s.SettingsSchemaVersion);
    }

    [Fact]
    public void Normalize_PreservesCustomHotkeysDuringMigrationAndClampsZoomBounds()
    {
        var s = new AppSettings
        {
            SettingsSchemaVersion = 1,
            Language = "en",
            UiZoomPercent = 450,
            Fps = 120,
            Hotkeys = new HotkeySettings
            {
                SaveReplay = "F10",
                ToggleRecording = "F11",
                AddBookmark = "F12"
            }
        };

        s.Normalize();

        Assert.Equal("en", s.Language);
        Assert.Equal(300, s.UiZoomPercent);
        Assert.Equal(120, s.Fps);
        Assert.Equal("F10", s.Hotkeys.SaveReplay);
        Assert.Equal("F11", s.Hotkeys.ToggleRecording);
        Assert.Equal("F12", s.Hotkeys.AddBookmark);
        Assert.Equal(8, s.SettingsSchemaVersion);

        var lowZoom = new AppSettings { UiZoomPercent = 20 };
        lowZoom.Normalize();
        Assert.Equal(50, lowZoom.UiZoomPercent);
    }

    [Fact]
    public void Normalize_RemovesUnscannedLegacyLolButPreservesScannedLolWithExePath()
    {
        var legacyUnscanned = new AppSettings
        {
            SettingsSchemaVersion = 3,
            GameProfiles =
            [
                new GameProfile { GameId = "lol", DisplayName = "英雄聯盟", ExecutablePath = null },
                new GameProfile { GameId = "generic", DisplayName = "通用遊戲", IsBuiltIn = true }
            ]
        };
        legacyUnscanned.Normalize();
        Assert.DoesNotContain(legacyUnscanned.GameProfiles, g => g.GameId == "lol");

        var scannedLol = new AppSettings
        {
            SettingsSchemaVersion = 3,
            GameProfiles =
            [
                new GameProfile { GameId = "lol", DisplayName = "英雄聯盟", ExecutablePath = @"D:\Riot Games\League of Legends\Game\League of Legends.exe" }
            ]
        };
        scannedLol.Normalize();
        Assert.Contains(scannedLol.GameProfiles, g => g.GameId == "lol");
    }

    [Fact]
    public void Normalize_V5MigratesRiotProfilesAndPreservesGeneric()
    {
        var settings = new AppSettings
        {
            SettingsSchemaVersion = 4,
            GameProfiles =
            [
                new GameProfile { GameId = "riot_live", DisplayName = "Live" },
                new GameProfile { GameId = "riot_riot_client", DisplayName = "Riot Client" },
                new GameProfile { GameId = "riot_teamfight_tactics", DisplayName = "TFT" },
                new GameProfile { GameId = "other-tft", DisplayName = "TFT Process", ProcessNames = ["TFTClient-Win64-Shipping.exe"] },
                new GameProfile { GameId = "generic", DisplayName = "通用遊戲", IsBuiltIn = true }
            ]
        };

        settings.Normalize();

        Assert.DoesNotContain(settings.GameProfiles, g => g.GameId is "riot_live" or "riot_riot_client");
        var tft = Assert.Single(settings.GameProfiles, g => g.GameId == "tft");
        Assert.Equal("聯盟戰棋", tft.DisplayName);
        Assert.Equal(1, settings.GameProfiles.Count(g => g.ProcessNames?.Contains("TFTClient-Win64-Shipping") == true));
        Assert.Contains(settings.GameProfiles, g => g.GameId == "generic");
    }

    [Fact]
    public void P2160_ResolvesAndBuildsFfmpegArgumentsAtSourceDimensions()
    {
        var dimensions = UnifiedSegmentRecorder.ResolveTargetDimensions(VideoResolutionPreset.P2160, new MonitorInfo(0, "test", 3840, 2160, true));
        Assert.Equal((3840, 2160), dimensions);

        var settings = new AppSettings { Resolution = VideoResolutionPreset.P2160 };
        var args = UnifiedSegmentRecorder.BuildFfmpegArguments(
            settings, "libx264", 0, dimensions.Width, dimensions.Height, null,
            useZeroCopyGpu: false, useGdigrabFallback: false,
            "PIPE_VIDEO", null, Path.GetTempPath());
        Assert.Contains("scale=3840:2160", args);
    }

    [Fact]
    public void ProcessLoopbackCapture_ComStructSizesMatchWin64Abi()
    {
        Assert.Equal(16, Marshal.SizeOf<ProcessLoopbackCapture.AUDIOCLIENT_ACTIVATION_PARAMS>());
        Assert.Equal(24, Marshal.SizeOf<ProcessLoopbackCapture.PROPVARIANT>());
    }

    [Fact]
    public async Task SetFavoriteBatchAsync_UpdatesMultipleClipsTransactionally()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"owlrec_test_{Guid.NewGuid():N}.db");
        try
        {
            var repo = new SqliteClipRepository(tempDb);
            var c1 = new ClipRecord { Id = "clip1", GameId = "lol", GameName = "LoL", Title = "C1", FilePath = "c1.mp4" };
            var c2 = new ClipRecord { Id = "clip2", GameId = "lol", GameName = "LoL", Title = "C2", FilePath = "c2.mp4" };
            await repo.InsertClipAsync(c1);
            await repo.InsertClipAsync(c2);

            var updated = await repo.SetFavoriteBatchAsync(["clip1", "clip2"], true);
            Assert.Equal(2, updated);

            var reloaded1 = await repo.GetClipByIdAsync("clip1");
            var reloaded2 = await repo.GetClipByIdAsync("clip2");
            Assert.True(reloaded1?.IsFavorite);
            Assert.True(reloaded2?.IsFavorite);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { if (File.Exists(tempDb)) File.Delete(tempDb); } catch { }
        }
    }

    [Theory]
    [InlineData("en-US", "en")]
    [InlineData("ja-JP", "en")]
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("zh-HK", "zh-TW")]
    [InlineData("zh-CN", "zh-CN")]
    public void DetectDefaultLanguage_MapsSystemCultureCleanly(string cultureName, string expectedLang)
    {
        var culture = System.Globalization.CultureInfo.GetCultureInfo(cultureName);
        Assert.Equal(expectedLang, AppSettings.DetectDefaultLanguage(culture));
    }

    [Fact]
    public void Normalize_V6MigratesToastsLolAssistsAndCleansSteamUtilities()
    {
        var settings = new AppSettings
        {
            SettingsSchemaVersion = 5,
            EnableToastOverlay = false,
            GameProfiles =
            [
                new GameProfile
                {
                    GameId = "lol",
                    DisplayName = "英雄聯盟",
                    EventFilter = new GameEventFilter { RecordAssists = false }
                },
                new GameProfile { GameId = "steam_431960", DisplayName = "Wallpaper Engine" },
                new GameProfile { GameId = "steam_365670", DisplayName = "Blender" },
                new GameProfile { GameId = "custom_blender_manual", DisplayName = "Blender (Manual)" },
                new GameProfile { GameId = "steam_1245620", DisplayName = "ELDEN RING" },
            ]
        };

        settings.Normalize();

        Assert.False(settings.EnableManualToastOverlay);
        Assert.False(settings.EnableAutoToastOverlay);
        var lol = Assert.Single(settings.GameProfiles, g => g.GameId == "lol");
        Assert.True(lol.EventFilter.RecordAssists);
        Assert.DoesNotContain(settings.GameProfiles, g => g.GameId is "steam_431960" or "steam_365670");
        Assert.Contains(settings.GameProfiles, g => g.GameId == "custom_blender_manual");
        Assert.Contains(settings.GameProfiles, g => g.GameId == "steam_1245620");
    }

    [Fact]
    public void SteamAppFilter_ExcludesNonGamesAndReadsAppTypes()
    {
        var appTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["730"] = "game",
            ["999000"] = "demo",
            ["999001"] = "application",
            ["999002"] = "tool"
        };

        Assert.True(SteamAppFilter.IsNonGameApp("431960", "Wallpaper Engine", "wallpaper_engine", appTypes));
        Assert.True(SteamAppFilter.IsNonGameApp("999001", "Some Utility", "utility", appTypes));
        Assert.True(SteamAppFilter.IsNonGameApp("999002", "Dev Tool", "devtool", appTypes));
        Assert.False(SteamAppFilter.IsNonGameApp("999000", "Cool Game Demo", "cool_demo", appTypes));
        Assert.False(SteamAppFilter.IsNonGameApp("730", "Counter-Strike 2", "Counter-Strike Global Offensive", appTypes));
        Assert.False(SteamAppFilter.IsNonGameApp("323190", "Frostpunk", "Frostpunk", null));
    }

    [Fact]
    public async Task MigrateClipPathsPrefixAsync_RewritesMigratedClipPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_mig_{Guid.NewGuid():N}");
        var oldVideos = Path.Combine(root, "Programs", "OWLREC", "Videos");
        var newVideos = Path.Combine(root, "Programs", "Owl.Rec", "Videos");
        var gameDir = Path.Combine(newVideos, "League of Legends");
        Directory.CreateDirectory(gameDir);

        var migratedFile = Path.Combine(gameDir, "clip1.mp4");
        await File.WriteAllBytesAsync(migratedFile, [1, 2, 3, 4]);

        var dbPath = Path.Combine(root, "owlrec.db");
        try
        {
            var repo = new SqliteClipRepository(dbPath);
            var oldClipPath = Path.Combine(oldVideos, "League of Legends", "clip1.mp4");
            await repo.InsertClipAsync(new ClipRecord
            {
                Id = "mig1",
                GameId = "lol",
                GameName = "英雄聯盟",
                Title = "Migrated Clip",
                FilePath = oldClipPath
            });

            var updated = await repo.MigrateClipPathsPrefixAsync(oldVideos, newVideos);
            Assert.Equal(1, updated);

            var reloaded = await repo.GetClipByIdAsync("mig1");
            Assert.Equal(migratedFile, reloaded?.FilePath);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void EditorProjectStore_RoundTripsAndUpdatesProjects()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_ed_{Guid.NewGuid():N}");
        try
        {
            var store = new EditorProjectStore(new AppPaths(root));
            var saved = store.SaveProject(new EditorProject
            {
                Id = "proj_1",
                Name = "LoL Highlights",
                Segments =
                [
                    new EditorSegment
                    {
                        Id = "seg_1",
                        ClipId = "clip_a",
                        ClipTitle = "Pentakill",
                        FilePath = "a.mp4",
                        SourceDurationSeconds = 20,
                        TrimStartSeconds = 2,
                        TrimEndSeconds = 12
                    }
                ]
            });

            Assert.Equal("LoL Highlights", saved.Name);
            var loaded = Assert.Single(store.LoadAll());
            Assert.Equal("seg_1", loaded.Segments[0].Id);
            Assert.Equal(2, loaded.Segments[0].TrimStartSeconds);
            Assert.Equal(12, loaded.Segments[0].TrimEndSeconds);

            Assert.True(store.DeleteProject("proj_1"));
            Assert.Empty(store.LoadAll());

            // Corrupted project file must not be overwritten by SaveProject
            var paths = new AppPaths(root);
            File.WriteAllText(paths.EditorProjectsPath, "{corrupted json");
            Assert.Throws<InvalidOperationException>(() =>
                store.SaveProject(new EditorProject { Id = "proj_2", Name = "Should Fail" }));
            Assert.Equal("{corrupted json", File.ReadAllText(paths.EditorProjectsPath));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Orchestrator_BlocksCaptureUntilDisclaimerAccepted()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_disc_{Guid.NewGuid():N}");
        try
        {
            await using var orchestrator = new OwlRec.Core.Services.OwlRecOrchestrator(new AppPaths(root));
            Assert.False(orchestrator.CurrentSettings.DisclaimerAccepted);
            var replay = await orchestrator.SaveInstantReplayAsync();
            Assert.Null(replay);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ResetSettings_NormalizesViewModeAndPreservesDisclaimerConsent()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_rst_{Guid.NewGuid():N}");
        try
        {
            await using var orchestrator = new OwlRec.Core.Services.OwlRecOrchestrator(new AppPaths(root));
            var s = orchestrator.CurrentSettings;
            s.DisclaimerAccepted = true;
            s.LibraryViewMode = "GRID";
            var saved = await orchestrator.SaveSettingsAsync(s);
            Assert.Equal("grid", saved.LibraryViewMode);
            Assert.True(saved.DisclaimerAccepted);

            var reset = await orchestrator.ResetSettingsToDefaultsAsync();
            Assert.Equal("rows", reset.LibraryViewMode);
            Assert.True(reset.DisclaimerAccepted);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData("ScreenClippingHost", @"C:\Windows\SystemApps\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\ScreenClippingHost.exe", true)]
    [InlineData("SnippingTool", @"C:\Program Files\WindowsApps\Microsoft.ScreenSketch\SnippingTool.exe", true)]
    [InlineData("StartMenuExperienceHost", null, true)]
    [InlineData("AnySystemApp", @"C:\Windows\System32\SomeOverlay.exe", true)]
    [InlineData("EldenRing", @"D:\SteamLibrary\steamapps\common\ELDEN RING\Game\eldenring.exe", false)]
    public void IsExcludedGenericFullscreenProcess_ExcludesScreenshotAndSystemOverlays(
        string processName,
        string? exePath,
        bool expectedExcluded)
    {
        Assert.Equal(expectedExcluded, GameDetectionManager.IsExcludedGenericFullscreenProcess(processName, exePath));
    }

    [Fact]
    public void SupportsAutoEvents_AllowsOnlySupportedRiotTitlesAndNormalizesOthersToFullMatch()
    {
        Assert.True(GameProfile.SupportsAutoEvents("lol"));
        Assert.True(GameProfile.SupportsAutoEvents("tft"));
        Assert.True(GameProfile.SupportsAutoEvents("riot_valorant"));
        Assert.False(GameProfile.SupportsAutoEvents("darktide"));
        Assert.False(GameProfile.SupportsAutoEvents("steam_1245620"));
        Assert.False(GameProfile.SupportsAutoEvents("generic"));

        var s = new AppSettings
        {
            ReplayBufferSeconds = 1,
            ReplayPostSeconds = 500,
            TrashRetentionDays = 45,
            GameProfiles =
            [
                new GameProfile { GameId = "lol", DisplayName = "LoL", RecordingMode = RecordingMode.ReplayBufferAndHighlights },
                new GameProfile { GameId = "steam_730", DisplayName = "CS2", RecordingMode = RecordingMode.ReplayBufferAndHighlights },
                new GameProfile { GameId = "generic", DisplayName = "通用遊戲", RecordingMode = RecordingMode.ReplayBufferAndHighlights, IsBuiltIn = true },
            ]
        };

        s.Normalize();

        Assert.Equal(5, s.ReplayBufferSeconds);
        Assert.Equal(300, s.ReplayPostSeconds);
        Assert.Equal(30, s.TrashRetentionDays);

        s.SoundFeedbackVolume = 1.8;
        s.Normalize();
        Assert.Equal(1.0, s.SoundFeedbackVolume);

        s.SoundFeedbackVolume = -0.3;
        s.Normalize();
        Assert.Equal(0.0, s.SoundFeedbackVolume);

        s.SoundFeedbackVolume = double.NaN;
        s.Normalize();
        Assert.Equal(0.8, s.SoundFeedbackVolume);
        Assert.Equal(RecordingMode.ReplayBufferAndHighlights, s.GameProfiles.First(g => g.GameId == "lol").RecordingMode);
        Assert.Equal(RecordingMode.FullMatch, s.GameProfiles.First(g => g.GameId == "steam_730").RecordingMode);
        Assert.Equal(RecordingMode.FullMatch, s.GameProfiles.First(g => g.GameId == "generic").RecordingMode);
    }

    [Fact]
    public void EncoderProber_ResolvesH264AndH265PreferencesCorrectly()
    {
        var available = new[] { "h264_nvenc", "libx264", "hevc_nvenc", "libx265" };

        Assert.Equal("h264_nvenc", EncoderProber.ResolveEncoder(EncoderPreference.Auto, VideoCodec.H264, available));
        Assert.Equal("hevc_nvenc", EncoderProber.ResolveEncoder(EncoderPreference.Auto, VideoCodec.H265, available));
        Assert.Equal("libx265", EncoderProber.ResolveEncoder(EncoderPreference.X264, VideoCodec.H265, available));
        Assert.Equal("hevc_nvenc", EncoderProber.ResolveEncoder(EncoderPreference.Nvenc, VideoCodec.H265, available));
        Assert.True(EncoderProber.IsHevcEncoder("hevc_nvenc"));
        Assert.True(EncoderProber.IsHevcEncoder("libx265"));
        Assert.False(EncoderProber.IsHevcEncoder("h264_nvenc"));
    }

    [Fact]
    public async Task Orchestrator_IdleF8DoesNotAutoStartRecording()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_idle_{Guid.NewGuid():N}");
        try
        {
            await using var orchestrator = new OwlRec.Core.Services.OwlRecOrchestrator(new AppPaths(root));
            var s = orchestrator.CurrentSettings;
            s.DisclaimerAccepted = true;
            await orchestrator.SaveSettingsAsync(s);

            var clip = await orchestrator.TriggerReplayOrBookmarkAsync();
            Assert.Null(clip);
            Assert.Equal(RecorderState.Idle, orchestrator.GetStatusSnapshot().State);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CreativeAppsLikeKrita_AreExcludedByFiltersAndCleanedInV8Migration()
    {
        Assert.True(SteamAppFilter.IsNonGameApp("280680", "Krita", "krita"));
        Assert.True(SteamAppFilter.IsExcludedProfile("steam_280680", "Krita"));
        Assert.True(GameDetectionManager.IsExcludedGenericFullscreenProcess("krita", @"C:\Program Files\Krita (x64)\bin\krita.exe"));
        Assert.True(GameDetectionManager.IsExcludedGenericFullscreenProcess("gimp-2.10.exe", @"C:\Program Files\GIMP 2\bin\gimp-2.10.exe"));
        Assert.False(GameDetectionManager.IsExcludedGenericFullscreenProcess("mygame", @"C:\WindowsGames\SteamLibrary\mygame.exe"));

        var settings = new AppSettings
        {
            SettingsSchemaVersion = 7,
            GameProfiles =
            [
                new GameProfile { GameId = "auto_krita", DisplayName = "krita", ProcessNames = ["krita"] },
                new GameProfile { GameId = "steam_280680", DisplayName = "Krita", ProcessNames = ["krita"] },
                new GameProfile { GameId = "custom_krita_manual", DisplayName = "Krita Manual", ProcessNames = ["krita"] },
                new GameProfile { GameId = "steam_1245620", DisplayName = "ELDEN RING", ProcessNames = ["eldenring"] },
            ]
        };

        settings.Normalize();

        Assert.Equal(8, settings.SettingsSchemaVersion);
        Assert.DoesNotContain(settings.GameProfiles, g => g.GameId is "auto_krita" or "steam_280680");
        Assert.Contains(settings.GameProfiles, g => g.GameId == "custom_krita_manual");
        Assert.Contains(settings.GameProfiles, g => g.GameId == "steam_1245620");
    }
}
