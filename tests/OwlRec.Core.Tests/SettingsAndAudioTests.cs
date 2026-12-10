using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using NAudio.Wave;
using OwlRec.Core.Capture;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public class SettingsAndAudioTests
{
    [Fact]
    public void SettingsStore_DefaultsToDualAudioAndPreservesExplicitSingleTrack()
    {
        var root = Directory.CreateTempSubdirectory("owlrec-track-default-");
        try
        {
            var paths = new AppPaths(root.FullName);
            var store = new SettingsStore(paths);
            var settings = store.Load();
            Assert.Equal(AudioTrackMode.DualTrack, settings.Audio.TrackMode);
            settings.Audio.TrackMode = AudioTrackMode.SingleMixed;
            store.Save(settings);

            Assert.Equal(AudioTrackMode.SingleMixed, new SettingsStore(paths).Load().Audio.TrackMode);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void WasapiAudioSource_KeepsFramesContinuousAcrossBatchedCallbacks()
    {
        var capture = new TestAudioCapture();
        using var source = WasapiAudioPipeMixer.AudioSourceStream.FromCapture(capture, 1f);
        var frame = new float[WasapiAudioPipeMixer.SampleRate * WasapiAudioPipeMixer.Channels / 50];

        capture.Push(40, 0.25f);
        Assert.Equal(0, source.ReadScaledSamples(frame, frame.Length));
        capture.Push(40, 0.25f);

        for (var batch = 0; batch < 5; batch++)
        {
            for (var tick = 0; tick < 2; tick++)
            {
                Assert.Equal(frame.Length, source.ReadScaledSamples(frame, frame.Length));
                Assert.All(frame, sample => Assert.Equal(0.25f, sample));
            }
            capture.Push(40, 0.25f);
        }
    }

    [Fact]
    public void WasapiAudioSource_OnlyDiscardsOldestAudioWhenTheBufferOverflows()
    {
        var capture = new TestAudioCapture();
        using var source = WasapiAudioPipeMixer.AudioSourceStream.FromCapture(capture, 1f);
        var frame = new float[WasapiAudioPipeMixer.SampleRate * WasapiAudioPipeMixer.Channels / 50];

        capture.Push(80, 0.25f);
        capture.Push(180, 0.5f);

        for (var tick = 0; tick < 12; tick++)
        {
            var expected = tick < 3 ? 0.25f : 0.5f;
            Assert.Equal(frame.Length, source.ReadScaledSamples(frame, frame.Length));
            Assert.All(frame, sample => Assert.Equal(expected, sample));
        }
        Assert.Equal(0, source.ReadScaledSamples(frame, frame.Length));
    }

    private sealed class TestAudioCapture : IWaveIn
    {
        public WaveFormat WaveFormat { get; set; } = WaveFormat.CreateIeeeFloatWaveFormat(
            WasapiAudioPipeMixer.SampleRate, WasapiAudioPipeMixer.Channels);

        public event EventHandler<WaveInEventArgs>? DataAvailable;
        public event EventHandler<StoppedEventArgs>? RecordingStopped;

        public void Push(int milliseconds, float sample)
        {
            var bytes = new byte[WaveFormat.ConvertLatencyToByteSize(milliseconds)];
            MemoryMarshal.Cast<byte, float>(bytes).Fill(sample);
            DataAvailable?.Invoke(this, new WaveInEventArgs(bytes, bytes.Length));
        }

        public void StartRecording() { }
        public void StopRecording() => RecordingStopped?.Invoke(this, new StoppedEventArgs());
        public void Dispose() { }
    }

    [Fact]
    public async Task SavingRecordingModeUpdatesTheAlreadyDetectedGame()
    {
        var root = Directory.CreateTempSubdirectory("owlrec-active-mode-");
        var paths = new AppPaths(root.FullName);
        try
        {
            var store = new SettingsStore(paths);
            var settings = store.Load();
            settings.GameProfiles.RemoveAll(p => p.GameId == "lol");
            var profile = new GameProfile
            {
                GameId = "lol", DisplayName = "League of Legends", ProcessNames = ["League of Legends"],
                RecordingMode = RecordingMode.Disabled, ModeConfirmed = true
            };
            settings.GameProfiles.Add(profile);
            settings.DisclaimerAccepted = false;
            store.Save(settings);

            await using var app = new OwlRec.Core.Services.OwlRecOrchestrator(paths);
            var onGameStarted = app.GetType().GetMethod("OnGameStarted",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            onGameStarted.Invoke(app, [new ActiveGameProcess(profile, 1234, "League of Legends", IntPtr.Zero)]);
            Assert.Equal("lol", app.GetStatusSnapshot().ActiveGameId);
            Assert.Equal(RecordingMode.Disabled, app.GetStatusSnapshot().RecordingMode);

            var changed = new SettingsStore(paths).Load();
            changed.GameProfiles.Single(p => p.GameId == "lol").RecordingMode = RecordingMode.ManualOnly;
            await app.SaveSettingsAsync(changed);

            Assert.Equal("lol", app.GetStatusSnapshot().ActiveGameId);
            Assert.Equal(RecordingMode.ManualOnly, app.GetStatusSnapshot().RecordingMode);
        }
        finally
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = paths.DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = true
            }.ToString());
            SqliteConnection.ClearPool(connection);
            root.Delete(recursive: true);
        }
    }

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
        Assert.Equal(13, s.SettingsSchemaVersion);
        Assert.Equal(CaptureSourceMode.GameWindowWgc, s.CaptureSource);
        Assert.False(s.OutputDirectoryIsCustom);
        Assert.False(s.DisclaimerAccepted);
        Assert.True(s.EnableManualToastOverlay);
        Assert.True(s.EnableDetectionToast);
        Assert.True(s.EnableAutoEventToast);
        Assert.True(s.EnableAutoToastOverlay);
        Assert.Equal(100, s.NotificationScalePercent);
        Assert.False(s.Audio.CaptureGameAndDiscordAudio);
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
        Assert.Equal(13, s.SettingsSchemaVersion);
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
        Assert.Equal(13, s.SettingsSchemaVersion);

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

        var settings = new AppSettings { Resolution = VideoResolutionPreset.P2160, CaptureSource = CaptureSourceMode.AutoGameMonitorDxgi };
        var args = UnifiedSegmentRecorder.BuildFfmpegArguments(
            settings, "libx264", 0, dimensions.Width, dimensions.Height, null,
            useZeroCopyGpu: false, useGdigrabFallback: false,
            "PIPE_VIDEO", null, Path.GetTempPath());
        Assert.Contains("scale=3840:2160", args);
    }

    [Fact]
    public void ProcessLoopbackCapture_ComStructSizesMatchWin64Abi()
    {
        Assert.Equal(12, Marshal.SizeOf<ProcessLoopbackCapture.AUDIOCLIENT_ACTIVATION_PARAMS>());
        Assert.Equal(24, Marshal.SizeOf<ProcessLoopbackCapture.PROPVARIANT>());
    }

    [Fact]
    public async Task GameOnlyAudio_WithoutTargetWritesSilence()
    {
        await using var mixer = new WasapiAudioPipeMixer();
        mixer.Start(new AudioSettings
        {
            CaptureSystemAudio = true,
            CaptureGameAudioOnly = true,
            CaptureMicrophone = false,
        });

        Assert.NotNull(mixer.SystemPipePath);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", Path.GetFileName(mixer.SystemPipePath),
            System.IO.Pipes.PipeDirection.In, System.IO.Pipes.PipeOptions.Asynchronous);
        await pipe.ConnectAsync(timeout.Token);
        var pcm = new byte[3840];
        await pipe.ReadExactlyAsync(pcm, timeout.Token);
        Assert.All(pcm, sample => Assert.Equal((byte)0, sample));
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
    public async Task ResetSettings_IgnoresLegacyGridPreferenceAndPreservesDisclaimerConsent()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_rst_{Guid.NewGuid():N}");
        try
        {
            var paths = new AppPaths(root);
            paths.EnsureDirectories();
            await File.WriteAllTextAsync(paths.SettingsPath,
                """{"libraryViewMode":"grid","disclaimerAccepted":true}""");
            await using var orchestrator = new OwlRec.Core.Services.OwlRecOrchestrator(paths);
            Assert.True(orchestrator.CurrentSettings.DisclaimerAccepted);

            var reset = await orchestrator.ResetSettingsToDefaultsAsync();
            Assert.True(reset.DisclaimerAccepted);
            Assert.DoesNotContain("libraryViewMode", await File.ReadAllTextAsync(paths.SettingsPath));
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
                new GameProfile { GameId = "steam_1245620", DisplayName = "ELDEN RING", RecordingMode = RecordingMode.ReplayBufferAndHighlights },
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
        Assert.Equal(RecordingMode.FullGame, s.GameProfiles.First(g => g.GameId == "steam_1245620").RecordingMode);
        Assert.Equal(RecordingMode.FullGame, s.GameProfiles.First(g => g.GameId == "generic").RecordingMode);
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

        Assert.Equal(13, settings.SettingsSchemaVersion);
        Assert.DoesNotContain(settings.GameProfiles, g => g.GameId is "auto_krita" or "steam_280680");
        Assert.Contains(settings.GameProfiles, g => g.GameId == "custom_krita_manual");
        Assert.Contains(settings.GameProfiles, g => g.GameId == "steam_1245620");
    }

    [Fact]
    public void V9Migration_CanonicalizesLolCleanupsChatGptAndSplitsNotifications()
    {
        var settings = new AppSettings
        {
            SettingsSchemaVersion = 8,
            EnableAutoToastOverlay = false,
            NotificationScalePercent = 138,
            Audio = new AudioSettings
            {
                CaptureGameAudioOnly = true,
                CaptureGameAndDiscordAudio = true
            },
            GameProfiles =
            [
                new GameProfile
                {
                    GameId = "auto_chatgpt",
                    DisplayName = "ChatGPT",
                    ProcessNames = ["ChatGPT"],
                    ExecutablePath = @"C:\Program Files\WindowsApps\OpenAI.ChatGPT-Desktop_1.0\ChatGPT.exe"
                },
                new GameProfile
                {
                    GameId = "auto_leagueclientux",
                    DisplayName = "LeagueClientUx",
                    ProcessNames = ["LeagueClientUx"]
                },
                new GameProfile
                {
                    GameId = "auto_league_of_legends",
                    DisplayName = "League of Legends",
                    ProcessNames = ["League of Legends"],
                    RecordingMode = RecordingMode.FullMatch,
                    ModeConfirmed = true,
                    ExecutablePath = @"D:\Riot Games\League of Legends\Game\League of Legends.exe"
                },
                new GameProfile
                {
                    GameId = "lol",
                    DisplayName = "英雄聯盟",
                    ProcessNames = ["League of Legends"],
                    RecordingMode = RecordingMode.ReplayBufferAndHighlights,
                    ModeConfirmed = false
                }
            ]
        };

        settings.Normalize();

        Assert.Equal(13, settings.SettingsSchemaVersion);
        Assert.False(settings.EnableDetectionToast);
        Assert.False(settings.EnableAutoEventToast);
        Assert.Equal(150, settings.NotificationScalePercent);
        Assert.False(settings.Audio.CaptureGameAudioOnly);
        Assert.True(settings.Audio.CaptureGameAndDiscordAudio);

        Assert.DoesNotContain(settings.GameProfiles, g => g.GameId is "auto_chatgpt" or "auto_leagueclientux" or "auto_league_of_legends");
        var lol = Assert.Single(settings.GameProfiles, g => g.GameId == "lol");
        Assert.True(lol.ModeConfirmed);
        Assert.Equal(RecordingMode.FullMatch, lol.RecordingMode);
        Assert.Equal(@"D:\Riot Games\League of Legends\Game\League of Legends.exe", lol.ExecutablePath);
        Assert.True(GameProfile.SupportsAutoEvents(lol));
    }

    [Fact]
    public void GameDetection_ExcludesChatGptAndPreemptsStickyAutoWithKnownGame()
    {
        Assert.True(GameDetectionManager.IsExcludedGenericFullscreenProcess(
            "ChatGPT", @"C:\Program Files\WindowsApps\OpenAI.ChatGPT-Desktop_1.2.3\ChatGPT.exe"));
        Assert.True(GameDetectionManager.IsExcludedGenericFullscreenProcess(
            "LeagueClientUx", @"D:\Riot Games\League of Legends\LeagueClientUx.exe"));

        var lolProfile = new GameProfile
        {
            GameId = "lol",
            DisplayName = "英雄聯盟",
            ProcessNames = ["League of Legends"],
            RecordingMode = RecordingMode.ReplayBufferAndHighlights,
            ModeConfirmed = true
        };
        var someAutoProfile = new GameProfile
        {
            GameId = "auto_custom_viewer",
            DisplayName = "SomeViewer",
            ProcessNames = ["SomeViewer"],
            RecordingMode = RecordingMode.FullMatch,
            ModeConfirmed = false
        };
        var settings = new AppSettings
        {
            GameProfiles = [lolProfile, someAutoProfile]
        };
        settings.Normalize();

        var sticky = new ActiveGameProcess(someAutoProfile, 100, "SomeViewer", IntPtr.Zero);
        List<GameDetectionManager.ProcessSnapshot> snapshots =
        [
            new(100, "SomeViewer", IntPtr.Zero),
            new(200, "ChatGPT", IntPtr.Zero, @"C:\Program Files\WindowsApps\OpenAI.ChatGPT-Desktop\ChatGPT.exe"),
            new(300, "League of Legends", new IntPtr(1234), @"D:\Riot Games\League of Legends\Game\League of Legends.exe")
        ];

        int pendingPid = 0, pendingHits = 0;
        var detected = GameDetectionManager.DetectFromSnapshots(
            settings,
            snapshots,
            sticky,
            IntPtr.Zero,
            null,
            ref pendingPid,
            ref pendingHits);

        Assert.NotNull(detected);
        Assert.Equal("lol", detected.Profile.GameId);
        Assert.Equal(300, detected.ProcessId);

        // When sticky IS actively in fullscreen foreground (fgFullscreenPid == sticky.ProcessId), do NOT preempt unnecessarily
        var stickyInForeground = GameDetectionManager.DetectFromSnapshots(
            settings,
            snapshots,
            sticky,
            new IntPtr(999),
            100,
            ref pendingPid,
            ref pendingHits);
        Assert.NotNull(stickyInForeground);
        Assert.Equal(100, stickyInForeground.ProcessId);
    }

    [Fact]
    public async Task Orchestrator_ResetSectionPreservesOtherTabsAndResolvesLolCanonically()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_sec_{Guid.NewGuid():N}");
        try
        {
            await using var orchestrator = new OwlRec.Core.Services.OwlRecOrchestrator(new AppPaths(root));
            var s = orchestrator.CurrentSettings;
            s.DisclaimerAccepted = true;
            s.UiZoomPercent = 150;
            s.NotificationScalePercent = 125;
            s.Fps = 120;
            s.Audio.CaptureGameAndDiscordAudio = true;
            s.MaxStorageGb = 120;
            s.GameProfiles.Add(new GameProfile
            {
                GameId = "steam_1245620",
                DisplayName = "ELDEN RING",
                ProcessNames = ["eldenring"],
                RecordingMode = RecordingMode.FullMatch,
                ModeConfirmed = true
            });
            await orchestrator.SaveSettingsAsync(s);

            // Reset ONLY General -> must keep Recording FPS/Audio, Storage MaxStorageGb, and GameProfiles
            var afterGeneral = await orchestrator.ResetSettingsSectionAsync("general");
            Assert.Equal(100, afterGeneral.UiZoomPercent);
            Assert.Equal(100, afterGeneral.NotificationScalePercent);
            Assert.Equal(120, afterGeneral.Fps);
            Assert.True(afterGeneral.Audio.CaptureGameAndDiscordAudio);
            Assert.Equal(120, afterGeneral.MaxStorageGb);
            Assert.Contains(afterGeneral.GameProfiles, g => g.GameId == "steam_1245620" && g.ModeConfirmed);

            // Reset ONLY Recording -> keeps Storage & GameProfiles
            var afterRec = await orchestrator.ResetSettingsSectionAsync("recording");
            Assert.Equal(60, afterRec.Fps);
            Assert.False(afterRec.Audio.CaptureGameAndDiscordAudio);
            Assert.Equal(120, afterRec.MaxStorageGb);
            Assert.Contains(afterRec.GameProfiles, g => g.GameId == "steam_1245620" && g.ModeConfirmed);

            // Canonical LoL resolution via ResolveOrRegisterProfile supports AutoEvents
            var genericIncoming = new GameProfile { GameId = "generic", DisplayName = "League of Legends", ProcessNames = ["League of Legends"] };
            var lolResolved = orchestrator.ResolveOrRegisterProfile(
                new ActiveGameProcess(genericIncoming, 555, "League of Legends", new IntPtr(10), @"D:\Riot Games\League of Legends\Game\League of Legends.exe"),
                out var added);
            Assert.True(added);
            Assert.Equal("lol", lolResolved.GameId);
            Assert.True(GameProfile.SupportsAutoEvents(lolResolved));

            // Full reset via "system" resets everything while preserving DisclaimerAccepted
            var afterSystem = await orchestrator.ResetSettingsSectionAsync("system");
            Assert.Equal(30.0, afterSystem.MaxStorageGb);
            Assert.DoesNotContain(afterSystem.GameProfiles, g => g.GameId == "steam_1245620");
            Assert.True(afterSystem.DisclaimerAccepted);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void WasapiAudioPipeMixer_SelectTreeRootPids_ExcludesChildSubprocesses()
    {
        var procs = new (int Pid, int ParentPid, string Name)[]
        {
            (100, 10, "Discord.exe"),
            (101, 100, "Discord.exe"),
            (102, 101, "Discord.exe"),
            (200, 10, "DiscordPTB.exe"),
            (300, 10, "chrome.exe")
        };
        var targets = new HashSet<string>(["Discord", "DiscordPTB", "DiscordCanary"], StringComparer.OrdinalIgnoreCase);

        var roots = WasapiAudioPipeMixer.SelectTreeRootPids(procs, targets);

        Assert.Equal([100, 200], roots);
    }

    [Fact]
    public void NotificationScalePercent_ClampsFrom50To300Percent()
    {
        var low = new AppSettings { NotificationScalePercent = 20 };
        low.Normalize();
        Assert.Equal(50, low.NotificationScalePercent);

        var fifty = new AppSettings { NotificationScalePercent = 50 };
        fifty.Normalize();
        Assert.Equal(50, fifty.NotificationScalePercent);

        var high = new AppSettings { NotificationScalePercent = 420 };
        high.Normalize();
        Assert.Equal(300, high.NotificationScalePercent);

        var threeHundred = new AppSettings { NotificationScalePercent = 300 };
        threeHundred.Normalize();
        Assert.Equal(300, threeHundred.NotificationScalePercent);
    }

    [Fact]
    public void V10Migration_TracksInstallDirVideosWhenDefaultAndPreservesCustomDirectory()
    {
        var oldPerUserVideos = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "Owl.Rec",
            "Videos");

        var migratedDefault = new AppSettings
        {
            SettingsSchemaVersion = 9,
            OutputDirectory = oldPerUserVideos
        };
        migratedDefault.Normalize();
        Assert.Equal(13, migratedDefault.SettingsSchemaVersion);
        Assert.False(migratedDefault.OutputDirectoryIsCustom);
        Assert.Equal(AppSettings.GetDefaultOutputDirectory(), migratedDefault.OutputDirectory);

        const string customDir = @"D:\MyGameRecordings";
        var migratedCustom = new AppSettings
        {
            SettingsSchemaVersion = 9,
            OutputDirectory = customDir
        };
        migratedCustom.Normalize();
        Assert.True(migratedCustom.OutputDirectoryIsCustom);
        Assert.Equal(customDir, migratedCustom.OutputDirectory);

        // When OutputDirectoryIsCustom is false, any stale directory always re-binds to <InstallDir>\Videos
        var dynamicDefault = new AppSettings
        {
            SettingsSchemaVersion = 10,
            OutputDirectoryIsCustom = false,
            OutputDirectory = @"E:\OldLocation\Videos"
        };
        dynamicDefault.Normalize();
        Assert.Equal(AppSettings.GetDefaultOutputDirectory(), dynamicDefault.OutputDirectory);
    }

    [Fact]
    public void AppPaths_And_FfmpegProvisioner_PreferInstallDirToolsFfmpeg()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_fftest_{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(root, "AppData");
        var fakeInstallFfmpegDir = Path.Combine(root, "InstallDir", "tools", "ffmpeg");
        try
        {
            var paths = new AppPaths(dataRoot, fakeInstallFfmpegDir);
            paths.EnsureDirectories();

            Assert.Equal(fakeInstallFfmpegDir, paths.BundledFfmpegDir);
            Assert.Equal(fakeInstallFfmpegDir, paths.UserFfmpegDir);
            Assert.False(Directory.Exists(Path.Combine(dataRoot, "tools", "ffmpeg")));

            Directory.CreateDirectory(fakeInstallFfmpegDir);
            var fakeExe = Path.Combine(fakeInstallFfmpegDir, "ffmpeg.exe");
            File.WriteAllBytes(fakeExe, [0x4D, 0x5A]);

            var provisioner = new FfmpegProvisioner(paths);
            var loc = provisioner.Resolve();
            Assert.True(loc.IsReady);
            Assert.Equal(fakeExe, loc.FfmpegPath);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void V11Migration_UpgradesDefaultPreRoll15To30AndPreservesCustomPreRoll()
    {
        var defaults = new AppSettings();
        Assert.Equal(13, defaults.SettingsSchemaVersion);
        Assert.Equal(30, Assert.Single(defaults.GameProfiles).PreRollSeconds);
        Assert.Equal(30, new EventCoalescer().PreRollSeconds);

        var settings = new AppSettings
        {
            SettingsSchemaVersion = 10,
            GameProfiles =
            [
                new GameProfile { GameId = "lol", DisplayName = "LoL", PreRollSeconds = 15, PostRollSeconds = 8 },
                new GameProfile { GameId = "tft", DisplayName = "TFT", PreRollSeconds = 25, PostRollSeconds = 8 },
            ]
        };

        settings.Normalize();

        Assert.Equal(13, settings.SettingsSchemaVersion);
        Assert.Equal(30, Assert.Single(settings.GameProfiles, g => g.GameId == "lol").PreRollSeconds);
        Assert.Equal(25, Assert.Single(settings.GameProfiles, g => g.GameId == "tft").PreRollSeconds);
    }

    [Fact]
    public void PreRollAndPostRoll_ClampBetweenMinAnd180Seconds()
    {
        var settings = new AppSettings
        {
            GameProfiles =
            [
                new GameProfile { GameId = "low", DisplayName = "Low", PreRollSeconds = 1, PostRollSeconds = 1 },
                new GameProfile { GameId = "max", DisplayName = "Max", PreRollSeconds = 180, PostRollSeconds = 180 },
                new GameProfile { GameId = "over", DisplayName = "Over", PreRollSeconds = 500, PostRollSeconds = 500 }
            ]
        };

        settings.Normalize();

        var low = Assert.Single(settings.GameProfiles, g => g.GameId == "low");
        Assert.Equal(5, low.PreRollSeconds);
        Assert.Equal(3, low.PostRollSeconds);

        var max = Assert.Single(settings.GameProfiles, g => g.GameId == "max");
        Assert.Equal(180, max.PreRollSeconds);
        Assert.Equal(180, max.PostRollSeconds);

        var over = Assert.Single(settings.GameProfiles, g => g.GameId == "over");
        Assert.Equal(180, over.PreRollSeconds);
        Assert.Equal(180, over.PostRollSeconds);
    }

    [Fact]
    public async Task V12Migration_WindowBounds_And_FfmpegFallbackProbing_WorkCleanly()
    {
        var s = new AppSettings
        {
            SettingsSchemaVersion = 11,
            WindowWidth = 200,
            WindowHeight = 99999,
            WindowMaximized = true,
            GameProfiles =
            [
                new GameProfile { GameId = "lol", DisplayName = "LoL", RecordingMode = RecordingMode.FullMatch },
                new GameProfile { GameId = "darktide", DisplayName = "Darktide", RecordingMode = RecordingMode.FullMatch },
                new GameProfile { GameId = "steam_1245620", DisplayName = "ELDEN RING", RecordingMode = RecordingMode.FullMatch },
                new GameProfile { GameId = "generic", DisplayName = "Generic", RecordingMode = RecordingMode.FullMatch },
            ]
        };

        s.Normalize();

        Assert.Equal(13, s.SettingsSchemaVersion);
        Assert.Equal(CaptureSourceMode.GameWindowWgc, s.CaptureSource);
        var customMon = new AppSettings { SettingsSchemaVersion = 12, CaptureSource = CaptureSourceMode.SpecificMonitorDxgi };
        customMon.Normalize();
        Assert.Equal(13, customMon.SettingsSchemaVersion);
        Assert.Equal(CaptureSourceMode.SpecificMonitorDxgi, customMon.CaptureSource);
        Assert.Equal(600, s.WindowWidth);
        Assert.Equal(4320, s.WindowHeight);
        Assert.True(s.WindowMaximized);
        Assert.Equal(RecordingMode.FullMatch, s.GameProfiles.First(g => g.GameId == "lol").RecordingMode);
        Assert.Equal(RecordingMode.FullMatch, s.GameProfiles.First(g => g.GameId == "darktide").RecordingMode);
        Assert.Equal(RecordingMode.FullGame, s.GameProfiles.First(g => g.GameId == "steam_1245620").RecordingMode);
        Assert.Equal(RecordingMode.FullGame, s.GameProfiles.First(g => g.GameId == "generic").RecordingMode);

        // FFmpeg stderr duration & HEVC parsing fallback without ffprobe.exe
        const string sampleStderr = """
            Input #0, mov,mp4,m4a,3gp,3g2,mj2, from 'clip.mp4':
              Duration: 00:02:15.42, start: 0.000000, bitrate: 12000 kb/s
              Stream #0:0[0x1](und): Video: hevc (Main) (hvc1 / 0x31637668), yuv420p(tv), 1920x1080, 60 fps
            """;
        Assert.Equal(135.42, ClipExporter.ParseDurationFromFfmpegStderr(sampleStderr), 2);
        Assert.True(ClipExporter.ParseIsHevcFromFfmpegStderr(sampleStderr));
        Assert.False(ClipExporter.ParseIsHevcFromFfmpegStderr("Stream #0:0: Video: h264 (High), yuv420p"));

        // SaveSettingsAsync must preserve user window bounds while SaveWindowBounds persists them
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_win_{Guid.NewGuid():N}");
        try
        {
            await using var orchestrator = new OwlRec.Core.Services.OwlRecOrchestrator(new AppPaths(root));
            orchestrator.SaveWindowBounds(1600, 920, maximized: true);
            var incomingFromUi = new AppSettings { UiZoomPercent = 125 };
            var saved = await orchestrator.SaveSettingsAsync(incomingFromUi);
            Assert.Equal(1600, saved.WindowWidth);
            Assert.Equal(920, saved.WindowHeight);
            Assert.True(saved.WindowMaximized);

            var reloaded = new SettingsStore(new AppPaths(root)).Load();
            Assert.Equal(1600, reloaded.WindowWidth);
            Assert.Equal(920, reloaded.WindowHeight);
            Assert.True(reloaded.WindowMaximized);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
