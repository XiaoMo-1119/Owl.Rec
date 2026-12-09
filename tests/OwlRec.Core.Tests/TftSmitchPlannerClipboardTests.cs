using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using OwlRec.Core.Plugins;
using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftSmitchPlannerClipboardTests
{
    private static string Code(int id) => "02" + id.ToString("x3") + new string('0', 27) + "TFTSet19";
    private static TftPlanImportError Validate(int[] ids) => TftSmitchPlannerClipboardSession.ValidatePinnedSet19(ids);

    [Fact]
    public void ForegroundOpeningReadsExactlyOnceAndRecallsOnlyTheMatchingPreparedCode()
    {
        var state = new TftSmitchPlannerClipboardSession();
        state.Prepared([0x400]);
        var reads = 0;
        var foreground = true;
        var reader = DesktopCompanionPermission.CreateClipboardReader(() => foreground,
            () => { reads++; return Code(0x400); })!;
        Assert.Equal(0, reads);
        Assert.Equal("recall", state.Recall(reader, true, Validate));
        Assert.Equal(1, reads);
        Assert.Equal("recall", state.Recall(reader, true, Validate));
        Assert.Equal(1, reads);

        var delayed = DesktopCompanionPermission.CreateClipboardReader(() => foreground,
            () => { reads++; return Code(0x400); })!;
        foreground = false;
        Assert.Equal("prepare", state.Recall(delayed, false, Validate));
        Assert.Equal(1, reads);
    }

    [Fact]
    public void NewCodeOnlyQueuesIdsAndInvalidClipboardDoesNotReplaceThem()
    {
        var state = new TftSmitchPlannerClipboardSession();
        state.Prepared([0x400]);
        Assert.Equal("queuedClipboard", state.Recall(() => Code(0x405), true, Validate));
        Assert.Equal("invalid", state.Recall(() => "Unrelated text", true, Validate));
        Assert.Equal("wrongSet", state.Recall(() => Code(0x410).Replace("TFTSet19", "TFTSet18"), true, Validate));
        Assert.Equal("ambiguous", state.Recall(() => Code(0x446), true, _ => TftPlanImportError.AmbiguousUnit));
        Assert.Equal("unknown", state.Recall(() => Code(0xfff), true, Validate));
        Assert.Equal("clipboardBusy", state.Recall(() => throw new COMException(), true, Validate));
        Assert.Equal("recall", state.Recall(() => Code(0x400), true, Validate));
        Assert.Null(state.ForPreparation(() => throw new OperationCanceledException(), Validate).Ids);
        Assert.Equal(new[] { 0x405 }, state.ForPreparation(() => "", Validate).Ids);
        Assert.Equal(new[] { 0x405 }, state.ForPreparation(() => Code(0x446), _ => TftPlanImportError.AmbiguousUnit).Ids);
        Assert.Equal(new[] { 0x410 }, state.ForPreparation(() => Code(0x410), Validate).Ids);
        state.Clear();
        Assert.Null(state.ForPreparation(() => "", Validate).Ids);
    }

    [Theory]
    [InlineData(0x449)]
    [InlineData(0x44a)]
    [InlineData(0x44b)]
    public void CorrectedSet19CodesAreValidOffline(int id)
    {
        var state = new TftSmitchPlannerClipboardSession();
        Assert.Equal("queuedClipboard", state.Recall(() => Code(id), false, Validate));
        Assert.Equal(new[] { id }, state.ForPreparation(() => "", Validate).Ids);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToggleCloseDoesNotInvokeClipboardDelegate(bool placedRecall)
    {
        Exception? error = null;
        var reads = 0;
        var thread = new Thread(() =>
        {
            var field = typeof(TftSmitchPlannerExtension).GetField("_window", BindingFlags.Static | BindingFlags.NonPublic)!;
            var popup = new TftSmitchPlannerWindow(new TftSmitchPlannerPortraits("unused", "unused"), () => false);
            var closed = false;
            popup.Closed += (_, _) => closed = true;
            try
            {
                Assert.Null(field.GetValue(null));
                field.SetValue(null, popup);
                string? Read() { reads++; return Code(0x400); }
                if (placedRecall)
                    TftSmitchPlannerExtension.OpenRecallWithPlacement(Read, null, "underOsd",
                        static (_, _, _) => throw new InvalidOperationException("Closing must not query the OSD"));
                else TftSmitchPlannerExtension.OpenRecall(Read, null);
                Assert.True(closed);
                Assert.False(popup.IsVisible);
            }
            catch (Exception ex) { error = ex; }
            finally { field.SetValue(null, null); if (!closed) popup.Close(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(error);
        Assert.Equal(0, reads);
    }

    [Theory]
    [InlineData("underOsd", -809, 189, 1)]
    [InlineData("topLeft", -1586, 54, 0)]
    [InlineData("bottomLeft", -1586, 586, 0)]
    [InlineData("bottomRight", -809, 586, 0)]
    public void ReopeningSettingsPlannerAppliesSelectedPlacementWithoutSwitchingToRecall(
        string setting, int expectedLeft, int expectedTop, int expectedOsdReads)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            var field = typeof(TftSmitchPlannerExtension).GetField("_window", BindingFlags.Static | BindingFlags.NonPublic)!;
            var popup = new TftSmitchPlannerWindow(new TftSmitchPlannerPortraits("unused", "unused"), () => true,
                isRecall: false, position: "topLeft");
            try
            {
                Assert.Null(field.GetValue(null));
                field.SetValue(null, popup);
                var reads = 0;
                var checks = 0;
                var osdReads = 0;
                var monitor = new IntPtr(5);
                var work = new Int32Rect(-1600, 40, 1600, 860);
                var osd = new Int32Rect(-700, 54, 600, 120);
                TftSmitchPlannerExtension.OpenSettingsWithPlacement(
                    () => { reads++; return "not a team code"; },
                    () => { checks++; return true; }, "en", setting,
                    (display, area, dpi) =>
                    {
                        osdReads++;
                        Assert.Equal(monitor, display);
                        Assert.Equal(work, area);
                        Assert.Equal(144u, dpi);
                        return (osd, osd);
                    });

                Assert.Same(popup, field.GetValue(null));
                Assert.False(popup.IsRecall);
                Assert.False(popup.IsVisible);
                Assert.Equal(1, reads);
                Assert.Equal(1, checks);
                var placed = popup.ResolvePlacement(monitor, work, 144);
                Assert.Equal(expectedLeft, placed.Left);
                Assert.Equal(expectedTop, placed.TopForHeight(300));
                Assert.Equal(expectedOsdReads, osdReads);
            }
            catch (Exception ex) { error = ex; }
            finally
            {
                field.SetValue(null, null);
                popup.Close();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(error);
    }
}
