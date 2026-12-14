using Xunit;
using Xiangqi.Extension;
using static Xiangqi.Extension.XiangqiRules;

namespace Xiangqi.Tests;

public class XiangqiRulesTests
{
    private static string Position(params (int Index, char Piece)[] pieces)
    {
        var board = new string('.', 90).ToCharArray();
        foreach (var (index, piece) in pieces) board[index] = piece;
        return new string(board);
    }

    private static LegalMove Find(string board, string side, int from, int to) =>
        Assert.Single(Legal(board, side), move => move.From == from && move.To == to);

    [Fact]
    public void InitialPositionPerft()
    {
        var red = Legal(Initial, "red");
        Assert.Equal(44, red.Count);
        int second = 0, third = 0;
        foreach (var opening in red)
        {
            string board = Apply(Initial, opening.From, opening.To);
            var replies = Legal(board, "black");
            second += replies.Count;
            foreach (var reply in replies)
                third += Legal(Apply(board, reply.From, reply.To), "red").Count;
        }
        Assert.Equal(1920, second);
        Assert.Equal(79666, third);
    }

    [Fact]
    public void CentralCannonUsesFriendlyPawnAndCanBeRecaptured()
    {
        Assert.Equal(new LegalMove(70, 67, "炮二平五", null, false), Find(Initial, "red", 70, 67));
        string first = Apply(Initial, 70, 67);
        Assert.Equal(new LegalMove(7, 24, "马８进７", null, false), Find(first, "black", 7, 24));
        string second = Apply(first, 7, 24);
        Assert.Equal(new LegalMove(67, 31, "炮五进四", "p", false), Find(second, "red", 67, 31));
        string third = Apply(second, 67, 31);
        Assert.Equal(new LegalMove(24, 31, "马７进５", "C", false), Find(third, "black", 24, 31));
        Assert.Equal('P', third[58]);
        Assert.Equal('p', second[31]);
    }

    [Theory]
    [InlineData(-1, 7, "超出棋盘")]
    [InlineData(70, 90, "超出棋盘")]
    [InlineData(7, 24, "己方棋子")]
    [InlineData(54, 54, "相同")]
    [InlineData(81, 82, "己方棋子")]
    [InlineData(81, 45, "越过")]
    [InlineData(70, 25, "炮架")]
    [InlineData(70, 16, "越子")]
    [InlineData(54, 55, "过河前")]
    [InlineData(54, 63, "不能后退")]
    [InlineData(84, 74, "九宫")]
    [InlineData(85, 67, "九宫")]
    public void InvalidMoveIsExplainedAndNotOffered(int from, int to, string reason)
    {
        Assert.Contains(reason, Explain(Initial, "red", from, to));
        Assert.DoesNotContain(Legal(Initial, "red"), m => m.From == from && m.To == to);
    }

    [Fact]
    public void HorseLegElephantEyeAndCannonScreenCheckBothColors()
    {
        Assert.Equal("马八进九", Find(Initial, "red", 82, 63).Notation);
        Assert.Equal("相七进九", Find(Initial, "red", 83, 63).Notation);
        Assert.Equal("n", Find(Initial, "red", 70, 7).Captured);
        foreach (char blocker in "Pp")
        {
            var board = Initial.ToCharArray();
            board[73] = blocker;
            board[52] = blocker;
            Assert.Contains("马腿", Explain(new(board), "red", 82, 63));
            Assert.Contains("象眼", Explain(new(board), "red", 83, 63));
            Assert.Contains("炮架", Explain(new(board), "red", 70, 7));
        }
    }

    [Fact]
    public void RiverAndPalaceAreRelativeToTheSide()
    {
        string board = Position((3, 'k'), (84, 'K'), (45, 'B'), (44, 'b'), (36, 'P'), (53, 'p'), (39, 'N'));
        Assert.Contains("过河", Explain(board, "red", 45, 29));
        Assert.Contains("过河", Explain(board, "black", 44, 60));
        Assert.Contains("九宫", Explain(board, "red", 84, 83));
        Assert.Contains("九宫", Explain(board, "black", 3, 2));
        Assert.Equal("兵九平八", Find(board, "red", 36, 37).Notation);
        Assert.Equal("卒９平８", Find(board, "black", 53, 52).Notation);
    }

    [Fact]
    public void OnlyRepliesThatResolveAllAttacksAreOffered()
    {
        string pinned = Position((4, 'k'), (85, 'K'), (40, 'N'));
        Assert.Contains("照面", Explain(pinned, "red", 40, 57));
        Assert.DoesNotContain(Legal(pinned, "red"), m => m.From == 40);
        string check = Position((3, 'k'), (85, 'K'), (49, 'r'), (55, 'R'));
        Assert.True(InCheck(check, "red"));
        Assert.Contains("应将", Explain(check, "red", 55, 56));
        Assert.Equal("车八平五", Find(check, "red", 55, 58).Notation);
        Assert.All(Legal(check, "red"), m => Assert.False(InCheck(Apply(check, m.From, m.To), "red")));
    }

    [Fact]
    public void RemovingTheOnlyCannonScreenResolvesCheck()
    {
        string board = Position((3, 'k'), (85, 'K'), (40, 'c'), (58, 'R'));
        Assert.True(InCheck(board, "red"));
        Assert.Contains("应将", Explain(board, "red", 58, 67));
        Assert.True(Find(board, "red", 58, 57).Check);
        Assert.False(InCheck(Apply(board, 58, 57), "red"));
    }

    [Fact]
    public void CheckmateAndStalemateBothHaveNoLegalReply()
    {
        string stalemate = Position((4, 'k'), (84, 'K'), (14, 'R'));
        Assert.False(InCheck(stalemate, "black"));
        Assert.Empty(Legal(stalemate, "black"));
        string mate = Position((4, 'k'), (84, 'K'), (14, 'R'), (13, 'R'));
        Assert.True(InCheck(mate, "black"));
        Assert.Empty(Legal(mate, "black"));
        Assert.DoesNotContain(Legal(mate, "red"), m => m.To == 4);
    }

    [Fact]
    public void StackedPiecesUseTheMovingSidesForwardDirection()
    {
        string board = Position((3, 'k'), (85, 'K'), (27, 'R'), (54, 'R'), (26, 'c'), (44, 'c'));
        Assert.Equal("前车平八", Find(board, "red", 27, 28).Notation);
        Assert.Equal("后车平八", Find(board, "red", 54, 55).Notation);
        Assert.Equal("前炮平８", Find(board, "black", 44, 43).Notation);
        Assert.Equal("后炮平８", Find(board, "black", 26, 25).Notation);
        string stacked = Position((3, 'k'), (85, 'K'), (18, 'P'), (27, 'P'), (36, 'P'), (20, 'P'), (29, 'P'));
        Assert.Equal("中兵九平八", Find(stacked, "red", 27, 28).Notation);
        Assert.Equal("前兵七平八", Find(stacked, "red", 20, 19).Notation);
        Assert.Equal("前兵九平八", Find(stacked, "red", 18, 19).Notation);
    }
}
