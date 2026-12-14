using Doudizhu.Extension;
using Xunit;

namespace Doudizhu.Tests;

public class RulesTests
{
    private static int[] Cards(params int[] ranks) =>
        ranks.GroupBy(r => r).SelectMany(g => Enumerable.Range(g.Key * 4, g.Count())).ToArray();

    [Fact]
    public void ClassifiesClassicHandsAndComparesEqualShapes()
    {
        (string Name, int[] Cards)[] cases = [
            ("单张", [53]), ("对子", Cards(0,0)), ("三张", Cards(0,0,0)),
            ("三带一", Cards(0,0,0,1)), ("三带二", Cards(0,0,0,1,1)),
            ("顺子", Cards(7,8,9,10,11)), ("连对", Cards(0,0,1,1,2,2)),
            ("飞机", Cards(1,1,1,2,2,2)), ("飞机带单", Cards(1,1,1,2,2,2,5,7)),
            ("飞机带对", Cards(1,1,1,2,2,2,5,5,7,7)), ("四带二", Cards(1,1,1,1,6,7)),
            ("四带两对", Cards(1,1,1,1,6,6,7,7)), ("炸弹", Cards(1,1,1,1)), ("火箭", [52,53])
        ];
        foreach (var (name, cards) in cases) Assert.Equal(name, Combination.Parse(cards).Name);
        Assert.Throws<ArgumentException>(() => Combination.Parse(Cards(8,9,10,11,12)));
        Assert.Throws<ArgumentException>(() => Combination.Parse([3,3]));
        var pair = Combination.Parse([4,5]);
        Assert.True(pair.Beats(Combination.Parse([0,1])));
        Assert.False(pair.Beats(Combination.Parse([0])));
        Assert.True(Combination.Parse([0,1,2,3]).Beats(pair));
        Assert.True(Combination.Parse([52,53]).Beats(Combination.Parse([48,49,50,51])));
        Assert.False(Combination.Parse([52,53]).Beats(Combination.Parse([52,53])));
    }
    [Fact]
    public void FollowingPairsShowsRemainingPlaysAndBrokenRuns()
    {
        var analysis = new HandAnalysis(Cards(0,0,1,1,2,2,3,3,4,4,6,6), new int[15], 17);
        var choices = analysis.Legal(new Combination("对子",2,2)).OrderBy(p => p.Shape.Rank).ToArray();
        Assert.Equal(new[] { "6 6", "7 7", "9 9" }, choices.Select(p => p.Ranks));
        Assert.Equal(new[] { 3, 2, 1 }, choices.Select(p => p.MinimumPlays));
        Assert.Contains(choices[0].Breaks, s => s.StartsWith("连对"));
        Assert.Empty(choices[2].Breaks);
        Assert.Equal(2,analysis.MinimumPlays);
    }

    [Fact]
    public void GeneratedOptionsMatchEveryValidSubsetByRank()
    {
        int[][] hands = [
            Cards(0,0,0,1,1,1,2,2,3,3,4),
            Cards(1,1,1,1,2,2,3,3,4,5,6),
            [.. Cards(7,8,9,10,11,12,12,12),52,53],
            Cards(0,0,0,1,1,1,2,2,2,3,3,3)
        ];
        static string Key(int[] cards) => string.Join(",",cards.Select(Combination.RankOf).Order());
        foreach (var hand in hands)
        {
            var expected = new HashSet<string>();
            for (int mask = 1; mask < (1 << hand.Length); mask++)
            {
                var subset = hand.Where((_,i) => (mask & (1 << i)) != 0).ToArray();
                try { Combination.Parse(subset); }
                catch (ArgumentException) { continue; }
                expected.Add(Key(subset));
            }
            var legal = new HandAnalysis(hand,new int[15],17).Legal(null);
            Assert.Equal(expected.Order(),legal.Select(p => Key(p.Cards)).Order());
            Assert.All(legal, p =>
            {
                Assert.Empty(p.Cards.Except(hand));
                Assert.Equal(Combination.Parse(p.Cards),p.Shape);
                Assert.Equal(hand.Length == p.Cards.Length,p.CanFinish);
                Assert.Equal(p.MinimumPlays == 0,p.CanFinish);
            });
        }
    }

    [Fact]
    public void TwentyCardLeadCanFinishWithAPlaneAndFourPairs()
    {
        var hand = Cards(0,0,0,1,1,1,2,2,2,3,3,3,4,4,5,5,6,6,7,7);
        var analysis = new HandAnalysis(hand,new int[15],17);
        var finish = Assert.Single(analysis.Legal(null), p=>p.CanFinish);
        Assert.Equal("飞机带对",finish.Shape.Name);
        Assert.Equal(1,analysis.MinimumPlays);
        Assert.Equal(0,finish.MinimumPlays);
        Assert.False(finish.CanBeBeaten);
        Assert.DoesNotContain(finish.Breaks, s => s.StartsWith("飞机"));
    }

    [Fact]
    public void PowerCardsAndOutsideCapacityConstrainPossibleResponses()
    {
        var hand = new HandAnalysis([0,1,2,3,52,53],new int[15],17);
        var lead = hand.Legal(null);
        Assert.Contains("炸弹 3 3 3 3",lead.Single(p=>p.Ranks=="3").Breaks);
        Assert.Contains("火箭 小王 大王",lead.Single(p=>p.Ranks=="大王").Breaks);
        Assert.Equal("火箭",Assert.Single(hand.Legal(new("炸弹",1,4))).Shape.Name);
        Assert.Empty(hand.Legal(new("火箭",14,2)));
        // 场外只剩两张 4。两家各一张时无法压对 3，即使点数合计足够。
        var played = Enumerable.Repeat(4,13).Concat([1,1]).ToArray();
        played[0] = played[1] = 2;
        played[12] = 3;
        PlayOption Pair(int capacity) => new HandAnalysis([0,1,48],played,capacity).Legal(null)
            .Single(p=>p.Shape.Name=="对子");
        Assert.False(Pair(1).CanBeBeaten);
        Assert.True(Pair(2).CanBeBeaten);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void PassesRestoreLeadAndLastCardDecidesTeam(int winner)
    {
        var players = Enumerable.Range(0,3).Select(i => new Player(Guid.NewGuid(),i.ToString())).ToArray();
        var table = new Table { Seats=players, Phase="playing", Landlord=0, Turn=winner, Hands=[[0,4],[1,5],[2,6]] };
        Assert.Throws<ArgumentException>(()=>table.Pass(players[winner].Id));
        table.Play(players[winner].Id,[winner]);
        Assert.Contains("出了单张（3", table.Situation());
        table.Pass(players[(winner+1)%3].Id);
        Assert.NotNull(table.Last);
        Assert.Contains("不出，仍需压", table.Situation());
        Assert.Contains("余1张",table.Situation());
        table.Pass(players[(winner+2)%3].Id);
        Assert.Null(table.Last);
        Assert.Equal(winner, table.Turn);
        Assert.Contains("两家已过，由你重新领出", table.Situation());
        table.Play(players[winner].Id,[winner+4]);
        Assert.Equal("finished",table.Phase);
        Assert.Equal(winner == 0 ? new[]{0} : new[]{1,2}, table.Winners);
    }
}
