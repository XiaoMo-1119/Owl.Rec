using OwlRec.App.Services;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public class DesktopPlannerShortcutTests
{
    [Theory]
    [InlineData(" F2 ", "F2", 0, 0x71)]
    [InlineData("F24", "F24", 0, 0x87)]
    [InlineData("SHIFT + control + f11", "Ctrl+Shift+F11", 6, 0x7A)]
    [InlineData("alt + Ctrl + q", "Ctrl+Alt+Q", 3, 0x51)]
    [InlineData("Ctrl+Shift+8", "Ctrl+Shift+8", 6, 0x38)]
    [InlineData("Ctrl+NumPad8", "Ctrl+NumPad8", 2, 0x68)]
    [InlineData("Shift+Alt+Equal", "Alt+Shift+Equal", 5, 0xBB)]
    [InlineData("Ctrl+ArrowUp", "Ctrl+Up", 2, 0x26)]
    public void SupportedChordsHaveStableCanonicalWindowsKeys(string text, string canonical, int mods, int key)
    {
        Assert.True(DesktopPlannerShortcut.TryParse(text, out var result));
        Assert.Equal(canonical, result.Canonical);
        Assert.Equal((uint)mods, result.Modifiers);
        Assert.Equal((uint)key, result.VirtualKey);
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("D")] [InlineData("a")] [InlineData("4")]
    [InlineData("Shift+K")] [InlineData("Shift+Left")] [InlineData("Space")] [InlineData("Enter")]
    [InlineData("Esc")] [InlineData("Ctrl+Tab")] [InlineData("Win+F10")] [InlineData("F12")]
    [InlineData("Ctrl+F12")] [InlineData("F05")] [InlineData("Alt+F4")] [InlineData("Alt+Space")]
    [InlineData("Ctrl+Alt+Delete")] [InlineData("Ctrl+K")] [InlineData("Ctrl+V")] [InlineData("Ctrl+Enter")]
    [InlineData("Ctrl+NumPad3")] [InlineData("Ctrl+2")] [InlineData("Ctrl+Shift+V")]
    [InlineData("Ctrl++Q")] [InlineData("Ctrl+Ctrl+F2")] [InlineData("Option+F2")] [InlineData("1234")]
    public void UnsafeOrMalformedKeysNeverRegister(string? value) => Assert.False(GlobalHotkeyService.IsDesktopPlannerShortcut(value));

    [Fact]
    public void ExistingAndExplicitOffPreferencesStillRoundTrip()
    {
        foreach (var stored in new[] { "", "F7", "F8", "F9", "F10", "F11", "Ctrl+Shift+F9", "Ctrl+Shift+F10", "Ctrl+Shift+F11", "Alt+Q" })
        {
            var settings = new AppSettings { TftDesktopPlannerShortcut = stored };
            settings.Normalize();
            Assert.Equal(stored, settings.TftDesktopPlannerShortcut);
        }
        var defaults = new AppSettings();
        defaults.Normalize();
        Assert.Equal("F10", defaults.TftDesktopPlannerShortcut);
        Assert.Equal("Ctrl+Alt+Q", DesktopPlannerShortcut.Normalize("Alt + Control+q"));
    }

    [Fact]
    public void OwlAndPhysicalTftShopConflictsAreRejectedWithoutClaimingOtherChords()
    {
        var settings = new HotkeySettings { SaveReplay = "F8", ToggleRecording = "CTRL+F4", AddBookmark = "F9" };
        Assert.True(GlobalHotkeyService.ConflictsWithDesktopPlanner("F8", settings, "D", "F"));
        Assert.True(GlobalHotkeyService.ConflictsWithDesktopPlanner("Control+f4", settings, "D", "F"));
        Assert.True(GlobalHotkeyService.ConflictsWithDesktopPlanner("F9", settings, "D", "F"));
        Assert.True(GlobalHotkeyService.ConflictsWithDesktopPlanner("Ctrl+D", settings, "D", "F"));
        Assert.True(GlobalHotkeyService.ConflictsWithDesktopPlanner("Alt+Shift+F", settings, "D", "F"));
        Assert.True(GlobalHotkeyService.ConflictsWithDesktopPlanner("Ctrl+8", settings, "8", "F"));
        Assert.True(GlobalHotkeyService.ConflictsWithDesktopPlanner("F10", settings, "F10", "F"));
        Assert.False(GlobalHotkeyService.ConflictsWithDesktopPlanner("F10", settings, "D", "F"));
        Assert.False(GlobalHotkeyService.ConflictsWithDesktopPlanner("Ctrl+F8", settings, "D", "F"));
        Assert.True(TftBridgePolicy.RequiresPlugin("tft-augments:desktopPlannerShortcutCapture"));
        Assert.Equal(false, TftBridgePolicy.UnavailableResult("tft-augments:desktopPlannerShortcutCapture"));
        Assert.True(TftBridgePolicy.RequiresPlugin("tft-augments:validateDesktopPlannerShortcut"));
    }

    [Theory]
    [InlineData(true, true, "Owl.Rec", null, false)]
    [InlineData(true, true, "Owl.Rec", "tft", false)]
    [InlineData(true, true, "TFTClient-Win64-Shipping", "tft", false)]
    [InlineData(true, false, "chrome", "tft", false)]
    [InlineData(true, false, "League of Legends", "lol", false)]
    [InlineData(false, false, "TFTClient-Win64-Shipping", "tft", false)]
    [InlineData(true, false, "TFTClient-Win64-Shipping", "tft", true)]
    [InlineData(true, false, "League of Legends", "tft", true)]
    public void DefaultF10IsOnlyScopedToVerifiedTftForeground(bool listening, bool ownProcess, string image, string? activeGame, bool expected)
    {
        Assert.Equal("F10", new AppSettings().TftDesktopPlannerShortcut);
        Assert.Equal(expected, DesktopForegroundScope.IsPlannerShortcutScope(listening, ownProcess, image, activeGame));
    }

    [Theory]
    [InlineData(true, "Owl.Rec", "tft")]
    [InlineData(false, "chrome", "tft")]
    [InlineData(false, "League of Legends", "lol")]
    public void LosingTftForegroundRequestsRecallDismissalOnce(bool ownProcess, string nextProcess, string activeGame)
    {
        var foreground = new DesktopPlannerForegroundTransition();
        var tft = DesktopForegroundScope.IsPlannerShortcutScope(true, false, "TFTClient-Win64-Shipping", "tft");
        var next = DesktopForegroundScope.IsPlannerShortcutScope(true, ownProcess, nextProcess, activeGame);
        Assert.False(foreground.Update(tft));
        Assert.False(foreground.Update(tft));
        Assert.True(foreground.Update(next));
        Assert.False(foreground.Update(next));
        Assert.False(foreground.Update(tft));
    }

    [Fact]
    public void OpeningInteractiveSettingsPopupWithoutGameNeverRequestsDismissal()
    {
        var foreground = new DesktopPlannerForegroundTransition();
        Assert.False(foreground.Update(DesktopForegroundScope.IsPlannerShortcutScope(true, true, "Owl.Rec", null)));
        Assert.False(foreground.Update(DesktopForegroundScope.IsPlannerShortcutScope(true, false, "chrome", null)));
    }
}
