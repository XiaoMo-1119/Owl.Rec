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

        Assert.Equal("zh-TW", s.Language);
        Assert.Equal("F8", s.Hotkeys.SaveReplay);
        Assert.Equal("Ctrl+F4", s.Hotkeys.ToggleRecording);
        Assert.Equal("F9", s.Hotkeys.AddBookmark);
        Assert.Equal(100, s.UiZoomPercent);
        Assert.Equal(CloseWindowBehavior.Ask, s.CloseBehavior);
        Assert.False(s.Audio.CaptureGameAudioOnly);
        Assert.Equal("Kaice1119/OWLREC", s.GitHubRepo);
        Assert.Equal(5, s.SettingsSchemaVersion);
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
        Assert.Equal("Kaice1119/OWLREC", s.GitHubRepo);
        Assert.Equal("F8", s.Hotkeys.SaveReplay);
        Assert.Equal("Ctrl+F4", s.Hotkeys.ToggleRecording);
        Assert.Equal("F9", s.Hotkeys.AddBookmark);
        Assert.Equal(AppSettings.GetDefaultOutputDirectory(), s.OutputDirectory);
        Assert.Equal(5, s.SettingsSchemaVersion);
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
        Assert.Equal(5, s.SettingsSchemaVersion);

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
}
