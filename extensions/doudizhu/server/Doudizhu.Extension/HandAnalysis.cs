using System.Numerics;
using static Doudizhu.Extension.Combination;

namespace Doudizhu.Extension;

public sealed record PlayOption(int[] Cards, Combination Shape, string Ranks, bool CanFinish,
    int MinimumPlays, string[] Breaks, bool CanBeBeaten);

// 只接收本席手牌、公开的已打出张数和另外两席的最大手牌张数。
public sealed class HandAnalysis
{
    private sealed record Play(int[] Cards, Combination Shape, ulong Counts);
    private readonly ulong hand;
    private readonly Play[] plays;
    private readonly Play[] structures;
    private readonly List<Play>[] byRank = Enumerable.Range(0, 15).Select(_ => new List<Play>()).ToArray();
    private readonly Dictionary<ulong, int> minimum = new() { [0] = 0 };
    private readonly OutsideCards outside;

    public HandAnalysis(int[] cards, int[] playedByRank, int largestOtherHand)
    {
        hand = Counts(cards);
        plays = Combinations(cards).DistinctBy(Counts)
            .Select(c => new Play(c, Parse(c), Counts(c))).ToArray();
        foreach (var play in plays)
            foreach (int rank in play.Cards.Select(RankOf).Distinct())
                byRank[rank].Add(play);

        // 同一段连续牌只报告最长区间，避免把其中每个子区间都报成一次拆牌。
        structures = plays.Where(p => p.Shape.Name is "顺子" or "连对" or "飞机" or "炸弹" or "火箭")
            .Where(p => !plays.Any(q => q.Shape.Name == p.Shape.Name && q.Cards.Length > p.Cards.Length
                && Contains(q.Counts, p.Counts))).ToArray();
        outside = new(cards, playedByRank, largestOtherHand);
    }

    public int MinimumPlays => Minimum(hand);
    public IReadOnlyList<PlayOption> Legal(Combination? previous) => plays
        .Where(p => previous == null || p.Shape.Beats(previous))
        .Select(p => Option(p.Cards, p.Shape)).ToArray();

    internal object ForTurn(Trick? last) => new
    {
        canPass = last != null, MinimumPlays, outside = outside.Summary(), legal = Legal(last?.Shape)
    };

    internal PlayOption Option(int[] cards, Combination shape)
    {
        ulong used = Counts(cards);
        ulong remaining = hand - used;
        var breaks = structures.Where(p => !Contains(remaining, p.Counts)
            && !(Contains(used, p.Counts) && (shape.Name == p.Shape.Name ||
                p.Shape.Name == "飞机" && shape.Name.StartsWith("飞机", StringComparison.Ordinal))))
            .Select(p => p.Shape.Name + " " + Ranks(p.Cards)).ToArray();
        return new(cards, shape, Ranks(cards), remaining == 0, Minimum(remaining), breaks,
            remaining != 0 && outside.MayBeat(shape));
    }

    internal static string Ranks(IEnumerable<int> cards) =>
        string.Join(" ", cards.Order().Select(c => Table.RankName(RankOf(c))));

    // 每个点数用四位存张数（0..4），最高位预留给逐位比较，减法不会跨点数借位。
    private const ulong Guards = 0x0888888888888888UL;
    private static ulong Counts(int[] cards)
    {
        ulong result = 0;
        foreach (int card in cards) result += 1UL << (RankOf(card) * 4);
        return result;
    }
    private static bool Contains(ulong available, ulong needed) =>
        (((available | Guards) - needed) & Guards) == Guards;

    private int Minimum(ulong remaining)
    {
        if (minimum.TryGetValue(remaining, out int known)) return known;
        // 每种拆法必须包含最小点数。固定先打包含它的那一组，避免穷举同一拆法的出牌顺序。
        int rank = BitOperations.TrailingZeroCount(remaining) / 4;
        int best = int.MaxValue;
        foreach (var p in byRank[rank])
        {
            if (!Contains(remaining, p.Counts)) continue;
            if (remaining == p.Counts) { best = 1; break; }
            best = Math.Min(best, 1 + Minimum(remaining - p.Counts));
        }
        return minimum[remaining] = best;
    }

    // 每个点数取固定的花色代表，主牌与带牌按点数分离。所有结果再经正式牌规 Parse 判型。
    private static IEnumerable<int[]> Combinations(int[] cards, int? length = null)
    {
        var lookup = cards.Order().ToLookup(RankOf);
        var groups = Enumerable.Range(0, 15).Select(r => lookup[r].ToArray()).ToArray();
        bool Fits(int size) => length == null || size == length;

        IEnumerable<int[]> Wings(int low, int high, int need, int unit, int start = 0)
        {
            if (need == 0) { yield return []; yield break; }
            for (int rank = start; rank < groups.Length; rank++)
            {
                if (rank >= low && rank <= high) continue;
                // 单翼可同点；对翼要求各对点数不同。
                var group = groups[rank];
                int max = unit == 2 ? Math.Min(1, group.Length / 2) : Math.Min(need, group.Length);
                for (int take = 1; take <= max; take++)
                    foreach (var tail in Wings(low, high, need - take, unit, rank + 1))
                        yield return [.. group[..(take * unit)], .. tail];
            }
        }

        if (Fits(2) && groups[13].Length != 0 && groups[14].Length != 0) yield return [52, 53];
        for (int rank = 0; rank < groups.Length; rank++)
        {
            for (int n = 1; n <= groups[rank].Length; n++)
            {
                var core = groups[rank][..n];
                if (Fits(n)) yield return core;
                if (n < 3) continue;
                for (int unit = 1; unit <= 2; unit++)
                    if (Fits(n + (n - 2) * unit))
                        foreach (var wings in Wings(rank, rank, n - 2, unit))
                            yield return [.. core, .. wings];
            }
        }

        for (int unit = 1; unit <= 3; unit++)
        for (int low = 0; low <= 11; low++)
        {
            var core = new List<int>();
            for (int high = low; high <= 11 && groups[high].Length >= unit; high++)
            {
                core.AddRange(groups[high].Take(unit));
                int width = high - low + 1;
                if (width < (unit == 1 ? 5 : unit == 2 ? 3 : 2)) continue;
                if (Fits(core.Count)) yield return [.. core];
                if (unit != 3) continue;
                for (int wing = 1; wing <= 2; wing++)
                    if (Fits(core.Count + width * wing))
                        foreach (var wings in Wings(low, high, width, wing))
                            yield return [.. core, .. wings];
            }
        }
    }

    private sealed class OutsideCards
    {
        private readonly int[] counts;
        private readonly int capacity;
        private readonly int[] bombs;
        private readonly bool rocket;
        private readonly Dictionary<Combination, bool> answers = [];

        internal OutsideCards(int[] hand, int[] played, int capacity)
        {
            this.capacity = capacity;
            counts = played.Select((n, rank) => (rank < 13 ? 4 : 1) - n).ToArray();
            foreach (int card in hand) counts[RankOf(card)]--;
            bombs = Enumerable.Range(0, 13).Where(r => capacity >= 4 && counts[r] == 4).ToArray();
            rocket = capacity >= 2 && counts[13] == 1 && counts[14] == 1;
        }

        internal object Summary()
        {
            string? Highest(int count) => capacity >= count && Array.FindLastIndex(counts, n => n >= count) is >= 0 and var r
                ? Table.RankName(r) : null;
            return new
            {
                byRank = Enumerable.Range(0, 15).ToDictionary(Table.RankName, r => counts[r]),
                highestSingle = Highest(1), highestPair = Highest(2),
                possibleBombs = bombs.Select(Table.RankName), possibleRocket = rocket
            };
        }

        internal bool MayBeat(Combination shape)
        {
            if (shape.Name == "火箭") return false;
            if (rocket || bombs.Any(r => shape.Name != "炸弹" || r > shape.Rank)) return true;
            if (shape.Name == "炸弹" || shape.Length > capacity) return false;
            if (answers.TryGetValue(shape, out bool known)) return known;
            // 用未见点数构造虚拟牌号，不接触其他席位真实手牌。这里只判断可能性。
            var pool = counts.SelectMany((n, r) => Enumerable.Range(r < 13 ? r * 4 : r + 39, n)).ToArray();
            return answers[shape] = Combinations(pool, shape.Length).Any(c => Parse(c).Beats(shape));
        }
    }
}
