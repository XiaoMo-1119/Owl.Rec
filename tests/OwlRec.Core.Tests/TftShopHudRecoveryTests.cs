using OwlRec.Core.Games;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftShopHudRecoveryTests
{
    [Theory]
    [InlineData(" 7 ", 7)]
    [InlineData("0", 0)]
    [InlineData("136", 136)]
    [InlineData("e 7", null)]
    [InlineData("2 1", null)]
    [InlineData("01", null)]
    [InlineData("1/8", null)]
    [InlineData("-2", null)]
    [InlineData("1234", null)]
    public void RetryAcceptsOnlyAnUnambiguousBalance(string text, int? expected) =>
        Assert.Equal(expected, TftShopReviewer.ParseStandaloneGold(text));

    [Theory]
    [InlineData(" 2 / 68 ", 2, 68)]
    [InlineData("0/68", 0, 68)]
    [InlineData("2168", -1, -1)]
    [InlineData("2 68", -1, -1)]
    [InlineData("2/68 4", -1, -1)]
    [InlineData("2/68/9", -1, -1)]
    [InlineData("69/68", -1, -1)]
    public void SecondaryEngineMustReadTheCompleteExperienceFraction(string text, int cur, int max) =>
        Assert.Equal(cur < 0 ? ((int,int)?)null : (cur,max), TftShopReviewer.ParseStandaloneXp(text));

    [Fact]
    public void EarlyUnreadableHudCannotConsumeTheBudgetForLateShopActions()
    {
        var budget = new TftShopReviewer.HudRecoveryBudget(400, [15, 115, 215, 315]);
        for (var t = 0; t < 400; t += 100)
        {
            for (var i = 0; i < 4; i++) Assert.True(budget.Spend(t + 5));
            Assert.False(budget.Spend(t + 5));
            for (var i = 0; i < 12; i++) Assert.True(budget.Spend(t + 16));
            Assert.False(budget.Spend(t + 15));
        }
        Assert.False(budget.Spend(500));
        Assert.False(budget.Spend(double.NaN));
    }
}
