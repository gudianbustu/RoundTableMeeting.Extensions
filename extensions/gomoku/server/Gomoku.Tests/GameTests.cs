using Gomoku.Extension;
using Xunit;

namespace Gomoku.Tests;

public class GameTests
{
    private static Game Playing(string color = "black") => new()
    {
        Phase = "playing", Turn = color,
        Black = new(Guid.NewGuid(),"B"), White = new(Guid.NewGuid(),"W")
    };

    private static GomokuAnalysis Analyze(string black, string white = "")
    {
        var game = Playing();
        foreach (var (color, stones) in new[] { ("black", black), ("white", white) })
            foreach (var text in stones.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                game.Moves.Add(new(color, text[0] - 'A' + 1, int.Parse(text.AsSpan(1))));
        return GomokuAnalysis.From(game);
    }

    [Theory]
    [InlineData("G8 H8", "活二")]
    [InlineData("E8 F8 G8", "活三")]
    [InlineData("A8 B8 C8", "眠三")]
    [InlineData("E8 G8 H8", "跳三")]
    [InlineData("H5 H6 H7 H8", "活四")]
    [InlineData("A1 B2 C3 D4", "冲四")]
    [InlineData("E9 F8 H6 I5", "跳四")]
    public void RecognizesLineShapesWithoutCountingTheirSubsets(string stones, string expected)
    {
        var side = Analyze(stones).Black;
        Assert.Equal(expected, Assert.Single(side.Patterns).Kind);
        Assert.Empty(side.Forks);
    }

    [Theory]
    [InlineData("F8 G8 H6 H7", "双三")]
    [InlineData("E8 F8 G8 H6 H7", "四三")]
    [InlineData("E8 F8 G8 H5 H6 H7", "双四")]
    public void IntersectingThreatsAreReportedBothBeforeAndAfterPlay(string stones, string expected)
    {
        var candidate = Assert.Single(Analyze(stones).Moves, m => m.Position == "H8");
        Assert.Contains(expected, candidate.CreatedPatterns);
        Assert.Contains(new Fork("H8", expected), Analyze(stones + " H8").Black.Forks);
    }

    [Fact]
    public void JumpThreeCanAlsoBeStoppedOnEitherFlank()
    {
        var analysis = Analyze("", "E8 G8 H8");
        Assert.Equal(["F8"], Assert.Single(analysis.White.Patterns).Extensions);
        Assert.Equal(["D8", "F8", "I8"], analysis.Moves.Where(m => m.BlockedPatterns.Contains("跳三")).Select(m => m.Position));
        Assert.Contains(Analyze("E8 G8 H8", "I8").Events, e => e.Contains("封住了你的跳三"));
    }

    [Fact]
    public void ForcingAnOpenFourStillAllowsAnImmediateWinElsewhere()
    {
        var state = Analyze("E8 F8 G8", "E6 F6 H6 I6");
        Assert.Equal(["G6"], state.MustBlock);
        var open = Assert.Single(state.Moves, m => m.Position == "H8");
        Assert.Equal(["活四"], open.CreatedPatterns);
        Assert.Equal(["D8", "I8"], open.WinningPoints);
        Assert.True(open.OpponentCanWin);
        Assert.Equal(["G6"], open.OpponentWinningPoints);
        var defense = Assert.Single(state.Moves, m => m.Position == "G6");
        Assert.Equal(["跳四"], defense.BlockedPatterns);
        Assert.False(defense.OpponentCanWin);
        Assert.Empty(Analyze("A1 B1 C1 D1", "E6 F6 H6 I6").MustBlock);
    }

    [Fact]
    public void OverlineAndMultipleDirectionsMatchTheLiveRules()
    {
        var game = Playing();
        foreach (var offset in new[] { -3,-2,-1,1,2 })
        {
            game.Moves.Add(new("black", 8 + offset, 8));
            game.Moves.Add(new("black", 8, 8 + offset));
        }
        var analysis = GomokuAnalysis.From(game);
        Assert.Equal(["H8"], analysis.Black.WinningPoints);
        var win = Assert.Single(analysis.Moves, m => m.Win);
        Assert.False(win.OpponentCanWin);
        game.Place(game.Black!.ParticipantId, game.Revision, win.X, win.Y);
        Assert.Equal(2, game.Lines.Count);
    }

    [Theory]
    [InlineData(1,0)]
    [InlineData(0,1)]
    [InlineData(1,1)]
    [InlineData(1,-1)]
    public void WinsAlongEntireDirection(int dx, int dy)
    {
        foreach (var color in new[] { "black","white" })
        {
            var game = Playing(color);
            int y = dy < 0 ? 15 : 1;
            for (int i=0;i<6;i++)
                if (i != 2) game.Moves.Add(new(color,1+i*dx,y+i*dy));
            game.Place(game.CurrentPlayer()!.Value,0,1+2*dx,y+2*dy);
            Assert.Equal(color,game.Result);
            Assert.Equal(new Line(new(1,y),new(1+5*dx,y+5*dy)),Assert.Single(game.Lines));
            Assert.Null(game.Turn);
        }
    }

    [Fact]
    public void MarksBothWinningLines()
    {
        var game = Playing();
        foreach (int offset in new[]{-2,-1,1,2})
        {
            game.Moves.Add(new("black",8+offset,8));
            game.Moves.Add(new("black",8,8+offset));
        }
        game.Place(game.Black!.ParticipantId,0,8,8);
        Assert.Equal(2,game.Lines.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GapOrOpponentBreaksLine(bool occupied)
    {
        var game = Playing();
        foreach (int x in new[]{1,2,4,5}) game.Moves.Add(new("black",x,1));
        if (occupied) game.Moves.Add(new("white",3,1));
        game.Place(game.Black!.ParticipantId,0,6,1);
        Assert.Empty(game.Lines);
        Assert.Equal("white",game.Turn);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LastIntersectionChecksWinBeforeDraw(bool win)
    {
        var game = Playing();
        for (int y=1;y<=15;y++)
        for (int x=1;x<=15;x++)
        {
            if (x==3 && y==1) continue;
            bool black = (x-1+2*(y-1))%4 < 2;
            // Leave (3,1) empty. Exchange colors to keep 112 stones of each color.
            if (x==1 && y==1) black = false;
            if (win && y==1 && x is 1 or 4) black = true;
            if (win && y==15 && x is 1 or 2) black = false;
            game.Moves.Add(new(black?"black":"white",x,y));
        }
        Assert.Equal(112,game.Moves.Count(m=>m.Color=="black"));
        var replay = Playing();
        var whites = game.Moves.Where(m=>m.Color=="white").ToArray();
        foreach (var (black,white) in game.Moves.Where(m=>m.Color=="black").Zip(whites))
        {
            replay.Place(replay.Black!.ParticipantId,0,black.X,black.Y);
            replay.Place(replay.White!.ParticipantId,0,white.X,white.Y);
        }
        Assert.Equal("playing",replay.Phase);
        game.Place(game.Black!.ParticipantId,0,3,1);
        Assert.Equal(win?"black":"draw",game.Result);
        Assert.Equal("finished",game.Phase);
    }
}
