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
        Assert.Equal(3, s.SettingsSchemaVersion);
        Assert.EndsWith("Videos", s.OutputDirectory);
        Assert.DoesNotContain(s.GameProfiles, g => g.GameId == "darktide");
    }

    [Fact]
    public void Normalize_ClampsZoomEnforcesRepoAndMigratesLegacyDefaults()
    {
        var s = new AppSettings
        {
            SettingsSchemaVersion = 0,
            UiZoomPercent = 138,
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
        Assert.Equal("Kaice1119/OWLREC", s.GitHubRepo);
        Assert.Equal("F8", s.Hotkeys.SaveReplay);
        Assert.Equal("Ctrl+F4", s.Hotkeys.ToggleRecording);
        Assert.Equal("F9", s.Hotkeys.AddBookmark);
        Assert.Equal(AppSettings.GetDefaultOutputDirectory(), s.OutputDirectory);
        Assert.Equal(3, s.SettingsSchemaVersion);
    }

    [Fact]
    public void Normalize_PreservesCustomHotkeysDuringMigrationAndClampsZoomBounds()
    {
        var s = new AppSettings
        {
            SettingsSchemaVersion = 1,
            Language = "en",
            UiZoomPercent = 450,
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
        Assert.Equal("F10", s.Hotkeys.SaveReplay);
        Assert.Equal("F11", s.Hotkeys.ToggleRecording);
        Assert.Equal("F12", s.Hotkeys.AddBookmark);
        Assert.Equal(3, s.SettingsSchemaVersion);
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
