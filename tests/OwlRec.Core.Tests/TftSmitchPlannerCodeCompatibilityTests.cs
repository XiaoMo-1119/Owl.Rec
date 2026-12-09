using System.Text.Json;
using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftSmitchPlannerCodeCompatibilityTests
{
    [Theory]
    [InlineData("449", "Graves")]
    [InlineData("44a", "Nasus")]
    [InlineData("44b", "Mordekaiser")]
    public void ThePublishedSet19IdsResolveDespiteExactLegacyChokoCollision(string hex, string champion)
    {
        var catalog = TftPlanCatalog.Read(Sample(LegacyCodes()));
        var imported = TftSmitchPlannerLogic.Import(TeamCode(hex), catalog);
        Assert.Equal(TftPlanImportError.None, imported.Error);
        Assert.Equal(champion, Assert.Single(imported.Units).Key);
    }

    [Fact]
    public void KnownFixDoesNotGuessOtherCollisionsOrUnknownCodes()
    {
        var source = LegacyCodes();
        source[0x440] = ["Jhin", "Zac"];
        var catalog = TftPlanCatalog.Read(Sample(source));
        Assert.Equal(TftPlanImportError.AmbiguousUnit, TftSmitchPlannerLogic.Import(TeamCode("440"), catalog).Error);
        Assert.Equal(TftPlanImportError.UnknownUnit, TftSmitchPlannerLogic.Import(TeamCode("fff"), catalog).Error);
        Assert.Equal(TftPlanImportError.WrongSet, TftSmitchPlannerLogic.Import(TeamCode("449", 18), catalog).Error);
    }

    [Fact]
    public void UnexpectedOrPartiallyPopulatedCatalogIsNotOverridden()
    {
        var unknownCollision = LegacyCodes();
        unknownCollision[0x449] = ["Graves", "Mordekaiser", "Jhin"];
        var unverified = TftPlanCatalog.Read(Sample(unknownCollision));
        Assert.Equal(TftPlanImportError.AmbiguousUnit, TftSmitchPlannerLogic.Import(TeamCode("449"), unverified).Error);
        Assert.Equal(TftPlanImportError.UnknownUnit, TftSmitchPlannerLogic.Import(TeamCode("44a"), unverified).Error);

        var partial = LegacyCodes();
        partial[0x44a] = ["Jhin"];
        var mayBeNewData = TftPlanCatalog.Read(Sample(partial));
        Assert.Equal(TftPlanImportError.AmbiguousUnit, TftSmitchPlannerLogic.Import(TeamCode("449"), mayBeNewData).Error);
        Assert.Equal("Jhin", Assert.Single(TftSmitchPlannerLogic.Import(TeamCode("44a"), mayBeNewData).Units).Key);
        Assert.Equal(TftPlanImportError.UnknownUnit, TftSmitchPlannerLogic.Import(TeamCode("44b"), mayBeNewData).Error);

        partial[0x44a] = ["UnrecognizedByCatalog"];
        var malformed = TftPlanCatalog.Read(Sample(partial));
        Assert.Equal(TftPlanImportError.AmbiguousUnit, TftSmitchPlannerLogic.Import(TeamCode("449"), malformed).Error);
        Assert.Equal(TftPlanImportError.UnknownUnit, TftSmitchPlannerLogic.Import(TeamCode("44a"), malformed).Error);
    }

    [Fact]
    public void AlreadyCorrectCatalogStaysValidAndDifferentVersionStaysUnsupported()
    {
        var known = LegacyCodes();
        known[0x449] = ["Graves"];
        known[0x44a] = ["Nasus"];
        known[0x44b] = ["Mordekaiser"];
        var catalog = TftPlanCatalog.Read(Sample(known));
        Assert.Equal("Graves", Assert.Single(catalog.Codes[0x449]).Key);
        Assert.Equal("Nasus", Assert.Single(catalog.Codes[0x44a]).Key);
        Assert.Equal("Mordekaiser", Assert.Single(catalog.Codes[0x44b]).Key);
        Assert.Throws<InvalidDataException>(() => TftPlanCatalog.Read(Sample(known, "19.2")));
    }

    private static Dictionary<int, string[]> LegacyCodes() => new()
    {
        [0x449] = ["Graves", "Mordekaiser", "Nasus"],
        [0x408] = ["Jhin"],
        [0x442] = ["Zac"]
    };

    private static string TeamCode(string code, int set = 19) => $"02{code}{new string('0', 27)}TFTSet{set}";

    private static string Sample(Dictionary<int, string[]> codes, string patchName = "19.1") => JsonSerializer.Serialize(new
    {
        patch = new { set = 19, patch = patchName },
        codeTable19 = new { set = "TFTSet19", codes },
        gamedata = new
        {
            traits = Enumerable.Range(0, 9).Select(i => new { key = $"t{i}", kind = "class", breakpoints = new[] { 1 }, en = $"Trait {i}", zh = $"Trait {i}" }),
            champions = new[] { "Graves", "Nasus", "Mordekaiser", "Jhin", "Zac" }.Select((unit, i) =>
                new { key = unit, en = unit, zh = unit, cost = i + 1, slots = 1, traits = new[] { $"t{i}" } })
        }
    });
}
