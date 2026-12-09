using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public class TftSmitchPlannerTests
{
    private static TftPlanUnit U(string key, int cost, int slots = 1, bool locked = false, params int[] traits) =>
        new(key, key, key, cost, slots, locked, traits);
    private static TftPlanTrait T(string name, int min = 1) => new(name, name, min);
    private static string Code(params int[] ids) =>
        "02" + string.Concat(ids.Concat(Enumerable.Repeat(0, 10 - ids.Length)).Select(i => i.ToString("X3"))) + "TFTSet19";

    [Theory]
    [InlineData("https://app.owlrec.local/index.html", null, true)]
    [InlineData("http://app.owlrec.local/index.html", null, false)]
    [InlineData("https://app.owlrec.local:1234/index.html", null, false)]
    [InlineData("https://app.owlrec.local.example/index.html", null, false)]
    [InlineData("https://other@app.owlrec.local/index.html", null, false)]
    [InlineData("https://app.owlrec.local/assets/script.js", null, false)]
    [InlineData("http://localhost:5173/", "http://localhost:5173", true)]
    [InlineData("http://localhost:5172/", "http://localhost:5173", false)]
    [InlineData("https://example.com/", "https://example.com", false)]
    public void ClipboardBridgeOnlyAcceptsOwnedPageOrConfiguredLoopback(string url, string? dev, bool expected) =>
        Assert.Equal(expected, OwlRec.Core.Plugins.DesktopCompanionPermission.IsTrustedPage(url, dev));

    [Fact]
    public void DefaultsToSingleF10ButObeysStoredOffAndOtherOwlRecShortcuts()
    {
        var settings = System.Text.Json.JsonSerializer.Deserialize<OwlRec.Core.Models.AppSettings>("{}")!;
        Assert.Equal("F10", settings.TftDesktopPlannerShortcut);
        Assert.False(OwlRec.App.Services.GlobalHotkeyService.ConflictsWithDesktopPlanner("F10", settings.Hotkeys, "D", "F"));
        Assert.True(OwlRec.App.Services.GlobalHotkeyService.ConflictsWithDesktopPlanner("F8", settings.Hotkeys, "D", "F"));
        Assert.True(OwlRec.App.Services.GlobalHotkeyService.ConflictsWithDesktopPlanner("F9", settings.Hotkeys, "D", "F"));
        Assert.True(OwlRec.App.Services.GlobalHotkeyService.ConflictsWithDesktopPlanner("F10", settings.Hotkeys, "F10", "F"));
        var off = System.Text.Json.JsonSerializer.Deserialize<OwlRec.Core.Models.AppSettings>("{\"TftDesktopPlannerShortcut\":\"\"}")!;
        Assert.Equal("", off.TftDesktopPlannerShortcut);
        Assert.False(OwlRec.App.Services.GlobalHotkeyService.IsDesktopPlannerShortcut(off.TftDesktopPlannerShortcut));
        Assert.True(OwlRec.App.Services.TftBridgePolicy.RequiresPlugin("tft-augments:openDesktopPlanner"));
        Assert.Equal(false, OwlRec.App.Services.TftBridgePolicy.UnavailableResult("tft-augments:openDesktopPlanner"));
    }

    [Theory]
    [InlineData("TFTClient-Win64-Shipping", null, true)]
    [InlineData("League of Legends", "tft", true)]
    [InlineData("League of Legends", "lol", false)]
    [InlineData("LeagueClientUx", null, false)]
    [InlineData("chrome", "tft", false)]
    public void ForegroundRecognitionDoesNotReserveKeysForUnrelatedApps(string process, string? game, bool expected) =>
        Assert.Equal(expected, OwlRec.App.Services.DesktopForegroundScope.IsEligibleGame(process, game));

    [Fact]
    public void ReadPermissionIsAbsentInAMatchAndIsSingleUseWhenPregame()
    {
        var pregame = false;
        var reads = 0;
        string Read() { reads++; return "synthetic"; }
        Assert.Null(OwlRec.Core.Plugins.DesktopCompanionPermission.CreateClipboardReader(() => pregame, Read));
        pregame = true;
        var allowed = OwlRec.Core.Plugins.DesktopCompanionPermission.CreateClipboardReader(() => pregame, Read)!;
        Assert.Equal(0, reads);
        Assert.Equal("synthetic", allowed());
        Assert.Throws<OperationCanceledException>(() => allowed());
        var race = OwlRec.Core.Plugins.DesktopCompanionPermission.CreateClipboardReader(() => pregame, Read)!;
        pregame = false;
        Assert.Throws<OperationCanceledException>(() => race());
        Assert.Equal(1, reads);
    }

    [Fact]
    public void AllowsOnlyCompleteS19CodesAndRejectsUncertainUnits()
    {
        var a = U("Ahri", 4, traits: [0]);
        var b = U("Bard", 2, traits: [1]);
        var catalog = new TftPlanCatalog([a, b], [T("A"), T("B")], new() { [1001] = [a], [1012] = [b], [1097] = [a, b] });
        Assert.Equal(new[] { a, b }, TftSmitchPlannerLogic.Import(Code(1001, 1012, 1001), catalog).Units);
        Assert.Equal(TftPlanImportError.None, TftSmitchPlannerLogic.Import(" " + Code(1001) + "\r\n", catalog).Error);
        Assert.Equal(TftPlanImportError.Invalid, TftSmitchPlannerLogic.Import("my notes\n" + Code(1001), catalog).Error);
        Assert.Equal(TftPlanImportError.Invalid, TftSmitchPlannerLogic.Import(Code(), catalog).Error);
        Assert.Equal(TftPlanImportError.Invalid, TftSmitchPlannerLogic.Import("http://x/" + Code(1001), catalog).Error);
        Assert.Equal(TftPlanImportError.Invalid, TftSmitchPlannerLogic.Import("01" + Code(1001)[2..], catalog).Error);
        Assert.Equal(TftPlanImportError.Invalid, TftSmitchPlannerLogic.Import(Code(1001) + " junk", catalog).Error);
        Assert.Equal(TftPlanImportError.WrongSet, TftSmitchPlannerLogic.Import(Code(1001).Replace("TFTSet19", "TFTSet18"), catalog).Error);
        Assert.Equal(TftPlanImportError.UnknownUnit, TftSmitchPlannerLogic.Import(Code(4095), catalog).Error);
        Assert.Equal(TftPlanImportError.AmbiguousUnit, TftSmitchPlannerLogic.Import(Code(1097), catalog).Error);
    }

    [Fact]
    public void NoSelfUnlockNoLockedSuggestionNoDoubleSlotOverflowAndCheaperChangesFirst()
    {
        var start = U("A", 1, traits: [0]);
        var smitch = U("Smeech", 7, traits: [1]);
        var bonus = U("One", 1, traits: [1]);
        var expensive = U("Five", 5, traits: [1]);
        var locked = U("Locked", 1, locked: true, traits: [1]);
        var doubleSlot = U("Double", 1, 2, traits: [1]);
        var catalog = new TftPlanCatalog([start, smitch, bonus, expensive, locked, doubleSlot], [T("A"), T("B")], []);
        var result = TftSmitchPlannerLogic.Find(catalog, [start, smitch], default, required: 2, level: 2);
        Assert.True(result.RemovedTarget);
        Assert.False(result.BudgetReached);
        Assert.Equal(2, result.Options.Length);
        Assert.Equal(new[] { bonus }, result.Options[0].Added);
        Assert.Equal(new[] { expensive }, result.Options[1].Added);
        Assert.All(result.Options, x => Assert.Equal(2, x.Units.Sum(u => u.Slots)));
    }

    [Fact]
    public void RespectsFirstBreakpointAndAkaliMutualExclusion()
    {
        var first = U("AkaliKDA", 4, traits: [0]);
        var second = U("AkaliTrueDamage", 4, traits: [1]);
        var other = U("B", 3, traits: [0]);
        var collab = U("C", 2, traits: [1]);
        var catalog = new TftPlanCatalog([first, second, other, collab], [T("A", 2), T("B")], []);
        var result = TftSmitchPlannerLogic.Find(catalog, [first, second, other], default, required: 2, level: 3);
        var match = Assert.Single(result.Options);
        Assert.Equal(new[] { collab }, match.Added);
        Assert.Equal(new[] { second }, match.Removed);
    }

    [Fact]
    public void PublishedNineTraitExampleNeedsNoChanges()
    {
        var traits = new[] { T("Jazz", 2), T("ILLBEATS", 2), T("Frontman", 2), T("Bodyguard", 2), T("Encore", 2),
            T("Hitmaker", 2), T("Swiftstriker", 2), T("Heartsteel"), T("RAndB"), T("EDM", 2), T("TrueDamage", 3), T("Arcanist", 2) };
        var codes = new Dictionary<int, TftPlanUnit[]>
        {
            [0x400] = [U("Galio", 3, traits: [0, 2])], [0x405] = [U("Illaoi", 2, traits: [1, 2])],
            [0x407] = [U("Jax", 2, traits: [3, 6, 9])], [0x411] = [U("KSante", 3, traits: [3, 7])],
            [0x415] = [U("Lucian", 2, traits: [0, 4, 5])], [0x3f4] = [U("Bard", 3, traits: [0, 6])],
            [0x426] = [U("Senna", 3, traits: [5, 10])], [0x441] = [U("Yuumi", 4, traits: [1, 4])],
            [0x419] = [U("Mel", 4, traits: [8, 11])]
        };
        var catalog = new TftPlanCatalog(codes.Values.SelectMany(v => v).ToArray(), traits, codes);
        const string team = "024004054074114153f4426441419000TFTSet19";
        var imported = TftSmitchPlannerLogic.Import(team, catalog);
        Assert.Equal(TftPlanImportError.None, imported.Error);
        var plan = Assert.Single(TftSmitchPlannerLogic.Find(catalog, imported.Units, default).Options);
        Assert.Equal(traits.Take(9), plan.Traits);
        Assert.Empty(plan.Added);
        Assert.Empty(plan.Removed);
        var withoutMel = TftSmitchPlannerLogic.Import(team.Replace("419000", "000000"), catalog);
        var corrected = Assert.Single(TftSmitchPlannerLogic.Find(catalog, withoutMel.Units, default).Options);
        Assert.Equal("Mel", Assert.Single(corrected.Added).Key);
        Assert.Empty(corrected.Removed);
    }

    [Theory]
    [InlineData(true, true, true)] // Recall stays nonactivating even if preparation would be allowed.
    [InlineData(false, true, false)] // Settings preparation may take focus, but never on creation.
    [InlineData(false, false, true)] // A preparation permission change defaults to no activation.
    public void TransparentPopupCreatesAndClosesItsHiddenHwndWithTheExpectedActivationStyle(
        bool isRecall, bool canPrepare, bool noActivate)
    {
        const int extendedStyle = -20, toolWindow = 0x00000080, layered = 0x00080000, noActivateFlag = 0x08000000;
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var preparationChecks = 0;
                var panel = new TftSmitchPlannerWindow(new TftSmitchPlannerPortraits("unused", "unused"),
                    () => { preparationChecks++; return canPrepare; }, isRecall: isRecall);
                nint handle = 0;
                try
                {
                    panel.Populate(0, "prepare", null, 0, key => TftSmitchPlannerExtension.Text(key, 0), null);
                    Assert.False(panel.ShowActivated);
                    Assert.True(panel.AllowsTransparency);
                    Assert.False(panel.IsVisible);
                    Assert.False(panel.ShowInTaskbar);
                    Assert.Equal("斯米奇解鎖規劃", panel.Title);
                    handle = new WindowInteropHelper(panel).EnsureHandle(); // Initialize without Show/Activate.
                    Assert.NotEqual(0, handle);
                    Assert.True(IsWindow(handle));
                    var style = GetWindowLong(handle, extendedStyle);
                    Assert.NotEqual(0, style & toolWindow);
                    Assert.NotEqual(0, style & layered);
                    Assert.Equal(noActivate, (style & noActivateFlag) != 0);
                    Assert.Equal(isRecall ? 0 : 1, preparationChecks);
                    Assert.False(IsWindowVisible(handle));
                    Assert.NotEqual(handle, GetForegroundWindow());
                }
                finally { panel.Close(); }
                Assert.False(IsWindow(handle));
            }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The hidden WPF window did not initialize and close within 30 seconds.");
        error?.Throw();
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", ExactSpelling = true)]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [Fact]
    public void RejectsStaleDataAndHandlesBudgetOrCancellationExplicitly()
    {
        var input = U("Keep", 1, traits: [0]);
        var catalog = new TftPlanCatalog([input], [T("A")], []);
        Assert.Throws<System.IO.InvalidDataException>(() => TftPlanCatalog.Read("""{"patch":{"set":19,"patch":"19.2"}}"""));
        Assert.True(TftSmitchPlannerLogic.Find(catalog, [input], default, budget: 0).BudgetReached);
        Assert.Throws<OperationCanceledException>(() =>
            TftSmitchPlannerLogic.Find(catalog, [input], new CancellationToken(canceled: true)));
    }
}
