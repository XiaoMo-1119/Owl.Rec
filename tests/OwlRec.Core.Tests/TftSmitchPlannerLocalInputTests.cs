using System.Globalization;
using System.Text.Json;
using OwlRec.Core.Plugins;
using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftSmitchPlannerLocalInputTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void UsesOptionalEmbeddedRuleFactsNotAListOfPreviouslyKnownLineups()
    {
        var assembly = typeof(TftSmitchPlannerBundledRules).Assembly;
        using var pack = assembly.GetManifestResourceStream(TftSmitchPlannerBundledRules.ResourceName);
        Assert.NotNull(pack);
        Assert.InRange(pack.Length, 10_000, 32_000);
        using var doc = JsonDocument.Parse(pack);
        Assert.Equal(new[] { "revision", "patch", "gamedata", "codeTable19" },
            doc.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Null(typeof(DesktopCompanionPermission).Assembly.GetManifestResourceStream(TftSmitchPlannerBundledRules.ResourceName));
        var catalog = Assert.IsType<TftPlanCatalog>(TftSmitchPlannerBundledRules.At(Now));
        Assert.Equal(94, catalog.Codes.Count);
        Assert.Equal(27, catalog.Traits.Length);
        Assert.Equal("Graves", Assert.Single(catalog.Codes[0x449]).Key);
        Assert.Equal("Nasus", Assert.Single(catalog.Codes[0x44a]).Key);
        Assert.Equal("Mordekaiser", Assert.Single(catalog.Codes[0x44b]).Key);
        Assert.Null(TftSmitchPlannerBundledRules.At(TftSmitchPlannerBundledRules.ExpiresAt));
    }

    [Fact]
    public void FirstForegroundPressSolvesACustomRosterFromFactsAndSecondMayRecallIt()
    {
        int[] ids = [0x415, 0x44b, 0x419, 0x408, 0x432, 0x400, 0x411, 0x43a, 0x42a, 0x422];
        var clipboard = new TftSmitchPlannerClipboardSession();
        var reads = 0;
        var oneShot = DesktopCompanionPermission.CreateClipboardReader(() => true, () => { reads++; return Code(ids); })!;
        var selection = TftSmitchPlannerLocalInput.ReadBundledHotkey(oneShot, () => true, clipboard, false, Now);
        Assert.Equal("workingLocal", selection.State);
        var input = Assert.IsType<TftSmitchPlannerLocalInput.PlanInput>(selection.Input);
        Assert.Equal(1, reads);
        Assert.Contains(input.Units, u => u.Key == "Mordekaiser");
        var plan = TftSmitchPlannerLogic.Find(input.Catalog, input.Units, CancellationToken.None);
        Assert.NotEmpty(plan.Options);
        Assert.All(plan.Options, option =>
        {
            Assert.True(option.Units.Sum(u => u.Slots) <= 9);
            Assert.True(option.Traits.Length >= 9);
            Assert.DoesNotContain(option.Added, u => u.Locked);
        });

        clipboard.Prepared(input.Codes);
        var recall = TftSmitchPlannerLocalInput.ReadBundledHotkey(() => Code(ids.Reverse().ToArray()), () => true, clipboard, true, Now);
        Assert.Equal("recall", recall.State);
        Assert.Null(recall.Input);
    }

    [Fact]
    public void ExplicitHotkeyReadIsBlockedBeforeOrAfterForegroundLoss()
    {
        var reads = 0;
        string Read() { reads++; return Code([0x400]); }
        var focused = false;
        var clipboard = new TftSmitchPlannerClipboardSession();
        Assert.Null(DesktopCompanionPermission.CreateClipboardReader(() => focused, Read));
        TftSmitchPlannerExtension.OpenLiveWithPlacement(Read, () => focused, "en", "underOsd",
            static (_, _, _) => throw new InvalidOperationException("Unfocused call must not open a window."));
        Assert.Equal(0, reads);
        focused = true;
        var oneShot = DesktopCompanionPermission.CreateClipboardReader(() => focused, () => { focused = false; return Read(); })!;
        var blocked = TftSmitchPlannerLocalInput.ReadBundledHotkey(oneShot, () => focused, clipboard, false, Now);
        Assert.Equal("blocked", blocked.State);
        Assert.Null(blocked.Input);
        Assert.Equal(1, reads);
    }

    [Fact]
    public void WrongUnknownAmbiguousDuplicateOrExpiredIsNeverSolvedOrRecalled()
    {
        var clipboard = new TftSmitchPlannerClipboardSession();
        clipboard.Prepared([0x400]);
        var catalog = TftSmitchPlannerBundledRules.At(Now)!;
        Assert.Equal("wrongSet", Read(Code([0x400]).Replace("Set19", "Set18", StringComparison.Ordinal)).State);
        Assert.Equal("invalid", Read("unrelated clipboard notes").State);
        Assert.Equal("unknown", Read(Code([0xfff])).State);
        Assert.Equal("duplicateUnit", Read(Code([0x400, 0x400])).State);
        Assert.Equal("rulesExpired", Read(Code([0x400]), TftSmitchPlannerBundledRules.ExpiresAt).State);
        var unknownRules = TftSmitchPlannerLocalInput.SelectForHotkey(() => Code([0x400]), () => true,
            clipboard, true, null, Now.AddHours(1), Now);
        Assert.Equal("liveCatalogMissing", unknownRules.State);
        Assert.Null(unknownRules.Input);
        var overlappingCode = new Dictionary<int, TftPlanUnit[]>(catalog.Codes)
        {
            [0xfff] = [catalog.Codes[0x44a][0], catalog.Codes[0x44b][0]]
        };
        var ambiguous = TftSmitchPlannerLocalInput.SelectForHotkey(() => Code([0xfff]), () => true, clipboard, false,
            catalog with { Codes = overlappingCode }, Now.AddHours(1), Now);
        Assert.Equal("ambiguous", ambiguous.State);
        Assert.Null(ambiguous.Input);

        TftSmitchPlannerLocalInput.Selection Read(string code, DateTimeOffset? now = null) =>
            TftSmitchPlannerLocalInput.ReadBundledHotkey(() => code, () => true, clipboard, true, now ?? Now);
    }

    private static string Code(int[] ids) => "02" +
        string.Concat(ids.Select(id => id.ToString("x3", CultureInfo.InvariantCulture))) +
        new string('0', 3 * (10 - ids.Length)) + "TFTSet19";
}
