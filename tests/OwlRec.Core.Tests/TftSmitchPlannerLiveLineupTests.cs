using System.Globalization;
using System.Text.Json;
using OwlRec.App.Services;
using OwlRec.Core.Plugins;
using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftSmitchPlannerLiveLineupTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-09T00:00:00Z", CultureInfo.InvariantCulture);

    [Fact]
    public void PublishedRosterRequiresWholeLivePatchCatalogAndNeverPbeOrAPartialMatch()
    {
        var catalog = SampleCatalog();
        var expected = Enumerable.Range(0x3e9, 9).ToArray();
        var hidden = Enumerable.Range(0x3ea, 9).ToArray();
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            comps = new[]
            {
                Guide("s19_good", "ready", "19.1", "owner", expected),
                Guide("s19pbe_bad", "ready", "19.1", "owner", hidden),
                Guide("s19_bad_version", "ready", "19.2", "owner", hidden),
                Guide("s19_draft", "draft", "19.1", "owner", hidden),
                Guide("s19_bad_board", "ready", "19.1", "pbe", hidden),
                Guide("s19_missing_unit", "ready", "19.1", "owner", [.. hidden[..8], 0x777]),
            },
            shareCodes = new Dictionary<string, object>
            {
                ["s19_good"] = new { lv = 9, code = Code(expected) },
                ["s19_draft"] = new { lv = 9, code = Code(hidden) },
                ["s19_no_published_record"] = new { lv = 9, code = Code(hidden) }
            }
        }));
        var published = TftSmitchPlannerLiveLineups.ReadPublic(document.RootElement, catalog);
        Assert.Single(published);
        catalog = catalog with { PublicLineups = published };
        var registry = new TftSmitchPlannerLiveLineups();
        var clipboard = new TftSmitchPlannerClipboardSession();
        int reads = 0;
        var selected = registry.SelectForHotkey(() => { reads++; return Code(expected.Reverse().ToArray()); }, () => true,
            clipboard, false, catalog, Now.AddHours(1), Now);
        Assert.Equal(1, reads);
        Assert.Equal("workingLocal", selected.State);
        var lineup = Assert.IsType<TftSmitchPlannerLiveLineups.Lineup>(selected.Approved);
        Assert.Same(published[TftSmitchPlannerLiveLineups.Key(expected)], lineup.Units);
        var plan = TftSmitchPlannerLogic.Find(lineup.Catalog, lineup.Units, CancellationToken.None);
        Assert.Equal(9, Assert.Single(plan.Options).Traits.Length);
        Assert.Null(registry.Find(hidden, catalog, Now.AddHours(1), Now));
        Assert.Null(registry.Find(expected[..8], catalog, Now.AddHours(1), Now));
        Assert.Null(registry.Find([.. expected, expected[0]], catalog, Now.AddHours(1), Now));
        Assert.Null(registry.Find(expected, catalog, Now, Now));
    }

    [Fact]
    public void ForegroundRaceAndInvalidInputNeverAdmitAPlanAndOldRecallStillWorks()
    {
        var catalog = SampleCatalog();
        var registry = new TftSmitchPlannerLiveLineups();
        var clipboard = new TftSmitchPlannerClipboardSession();
        var ids = Enumerable.Range(0x3e9, 9).ToArray();
        var planUnits = TftSmitchPlannerLogic.Resolve(ids, catalog).Units;
        registry.Register(ids, catalog, planUnits, Now.AddHours(1));
        var reads = 0;
        var focused = false;
        string Read() { reads++; return Code(ids); }
        var before = registry.SelectForHotkey(Read, () => focused, clipboard, false, catalog, Now.AddHours(1), Now);
        Assert.Equal("blocked", before.State);
        Assert.Equal(0, reads);
        focused = true;
        var oneShot = DesktopCompanionPermission.CreateClipboardReader(() => focused, () => { focused = false; return Read(); })!;
        var race = registry.SelectForHotkey(oneShot, () => focused, clipboard, false, catalog, Now.AddHours(1), Now);
        Assert.Equal("blocked", race.State);
        Assert.Equal(1, reads);
        Assert.Null(race.Approved);

        var selected = registry.SelectForHotkey(Read, () => true, clipboard, false, null, Now, Now);
        Assert.Equal("workingLocal", selected.State); // explicit registration is already trusted, even with no ambient catalog
        Assert.NotNull(selected.Approved);
        clipboard.Prepared(ids);
        Assert.Equal("recall", registry.SelectForHotkey(Read, () => true, clipboard, true, null, Now, Now).State);
        Assert.Equal("invalidRecall", registry.SelectForHotkey(() => "clipboard notes", () => true, clipboard, true, catalog, Now.AddHours(1), Now).State);
        Assert.Equal("wrongSet", registry.SelectForHotkey(() => Code(ids).Replace("Set19", "Set18"), () => true,
            clipboard, false, catalog, Now.AddHours(1), Now).State);
        Assert.Throws<OperationCanceledException>(() => TftSmitchPlannerLogic.Find(catalog, planUnits, new CancellationToken(true)));
        registry.Clear();
        Assert.Null(registry.Find(ids, catalog, Now.AddHours(1), Now));
    }

    [Fact]
    public void ColdOrUnseenClipboardDoesNotBecomeARegisteredPlan()
    {
        var catalog = SampleCatalog();
        var registry = new TftSmitchPlannerLiveLineups();
        var clipboard = new TftSmitchPlannerClipboardSession();
        int[] unseen = [0x3e9, 0x3ea, 0x3ec, 0x3ed];
        var cold = registry.SelectForHotkey(() => Code(unseen), () => true, clipboard, false, null, Now, Now);
        Assert.Equal("liveCatalogMissing", cold.State);
        Assert.Null(cold.Approved);
        var warm = registry.SelectForHotkey(() => Code(unseen), () => true, clipboard, false, catalog, Now.AddHours(1), Now);
        Assert.Equal("liveCodeNotRegistered", warm.State);
        Assert.Null(warm.Approved);
        Assert.Null(registry.Find(unseen, catalog, Now.AddHours(1), Now));
        Assert.Null(clipboard.ForRegistration(() => "").Ids); // pending live code cannot be silently registered
        const string command = "tft-augments:registerDesktopPlannerCode";
        Assert.True(TftBridgePolicy.RequiresPlugin(command));
        Assert.Equal(false, TftBridgePolicy.UnavailableResult(command));
    }

    private static TftPlanCatalog SampleCatalog()
    {
        var units = Enumerable.Range(0, 10).Select(i => new TftPlanUnit($"Unit{i + 0x3e9}", $"Unit {i}", $"棋子 {i}", 1, 1,
            false, [Math.Min(i, 8)])).ToArray();
        var traits = Enumerable.Range(0, 9).Select(i => new TftPlanTrait($"Trait {i}", $"羈絆 {i}", 1)).ToArray();
        return new(units, traits, Enumerable.Range(0x3e9, 10).ToDictionary(id => id, id => new[] { units[id - 0x3e9] }));
    }

    private static object Guide(string id, string status, string version, string source, int[] ids) => new
    {
        id, status, statsMeta = new { version },
        boards = new { lv9 = new { status = "ok", source, units = ids.Select(id => new { key = $"Unit{id}" }) } }
    };

    private static string Code(int[] ids) => "02" + string.Concat(ids.Select(id => id.ToString("x3", CultureInfo.InvariantCulture))) +
        new string('0', 3 * (10 - ids.Length)) + "TFTSet19";
}
