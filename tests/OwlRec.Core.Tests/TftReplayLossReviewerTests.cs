using OwlRec.Core.Games;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftReplayLossReviewerTests
{
    private static byte[] Board(int local, int winners, bool localWin = false, int missing = -1)
    {
        var pixels = new byte[200 * 760 * 3];
        for (int row = 0; row < 8; row++)
        {
            if (row == missing) continue;
            int x = row == local ? 102 : 121;
            int y = 80 * row + (row == local ? 85 : row < local ? 68 : 80);
            bool green = row == local ? localWin : winners-- > 0;
            for (int dy = -3; dy <= 3; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                int i = ((y + dy) * 200 + x + dx) * 3;
                pixels[i + (green ? 1 : 0)] = 190;
                pixels[i + 2] = 60;
            }
        }
        return pixels;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(7)]
    public void SettlementNeedsLocalCrossAndAllFourWinningOpponents(int local)
    {
        Assert.NotEqual(0, TftReplayLossReviewer.SettledBoard(Board(local, 4)));
        Assert.Equal(0, TftReplayLossReviewer.SettledBoard(Board(local, 3, localWin: true)));
        Assert.Equal(0, TftReplayLossReviewer.SettledBoard(Board(local, 3)));
        Assert.Equal(0, TftReplayLossReviewer.SettledBoard(Board(local, 4, missing: 5)));
        Assert.Equal(0, TftReplayLossReviewer.SettledBoard([]));
    }
}
