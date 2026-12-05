using System.Runtime.InteropServices;
using OwlRec.Core.Capture;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public class SettingsAndAudioTests
{
    [Fact]
    public void AppSettings_DefaultsMatchV101Requirements()
    {
        var s = new AppSettings();
        s.Normalize();

        Assert.Equal("F8", s.Hotkeys.SaveReplay);
        Assert.Equal("Ctrl+F4", s.Hotkeys.ToggleRecording);
        Assert.Equal("F9", s.Hotkeys.AddBookmark);
        Assert.Equal(100, s.UiZoomPercent);
        Assert.Equal(CloseWindowBehavior.Ask, s.CloseBehavior);
        Assert.False(s.Audio.CaptureGameAudioOnly);
        Assert.Equal("Kaice1119/OWLREC", s.GitHubRepo);
        Assert.Equal(2, s.SettingsSchemaVersion);
    }

    [Fact]
    public void Normalize_ClampsZoomEnforcesRepoAndMigratesUntouchedV1Hotkeys()
    {
        var s = new AppSettings
        {
            SettingsSchemaVersion = 0,
            UiZoomPercent = 138,
            GitHubRepo = "other/repo",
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
        Assert.Equal(2, s.SettingsSchemaVersion);
    }

    [Fact]
    public void Normalize_PreservesCustomHotkeysDuringMigrationAndClampsZoomBounds()
    {
        var s = new AppSettings
        {
            SettingsSchemaVersion = 1,
            UiZoomPercent = 450,
            Hotkeys = new HotkeySettings
            {
                SaveReplay = "F10",
                ToggleRecording = "F11",
                AddBookmark = "F12"
            }
        };

        s.Normalize();

        Assert.Equal(300, s.UiZoomPercent);
        Assert.Equal("F10", s.Hotkeys.SaveReplay);
        Assert.Equal("F11", s.Hotkeys.ToggleRecording);
        Assert.Equal("F12", s.Hotkeys.AddBookmark);
        Assert.Equal(2, s.SettingsSchemaVersion);
    }

    [Fact]
    public void ProcessLoopbackCapture_ComStructSizesMatchWin64Abi()
    {
        Assert.Equal(16, Marshal.SizeOf<ProcessLoopbackCapture.AUDIOCLIENT_ACTIVATION_PARAMS>());
        Assert.Equal(24, Marshal.SizeOf<ProcessLoopbackCapture.PROPVARIANT>());
    }
}
