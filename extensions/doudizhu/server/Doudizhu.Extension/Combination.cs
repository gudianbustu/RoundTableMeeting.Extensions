namespace Doudizhu.Extension;

// 0..51: four suits per rank, from 3 through 2. Jokers are 52 and 53.
public sealed record Combination(string Name, int Rank, int Length)
{
    public static int RankOf(int card) => card < 52 ? card / 4 : card - 39;

    public bool Beats(Combination previous) =>
        (Name == "火箭" && previous.Name != "火箭") || (Name == "炸弹" && previous.Name is not ("火箭" or "炸弹")) ||
        (Name == previous.Name && Length == previous.Length && Rank > previous.Rank);

    public static Combination Parse(int[] cards)
    {
        int n = cards.Length;
        if (n == 0 || cards.Any(c => c is < 0 or > 53) || cards.Distinct().Count() != n)
            throw new ArgumentException("请选择互不重复的有效牌。");
        var groups = cards.GroupBy(RankOf).OrderBy(g => g.Key).ToArray();
        var counts = groups.ToDictionary(g => g.Key, g => g.Count());
        var largest = groups.MaxBy(g => g.Count())!;
        Combination Shape(string name, int rank) => new(name, rank, n);

        if (n == 2 && cards.All(c => c >= 52)) return Shape("火箭", 14);
        if (groups.Length == 1)
            return Shape(new[] { "单张", "对子", "三张", "炸弹" }[n - 1], largest.Key);
        if (largest.Count() == 3 && n == 4) return Shape("三带一", largest.Key);
        if (largest.Count() == 3 && n == 5 && groups.Length == 2) return Shape("三带二", largest.Key);
        if (largest.Count() == 4 && n == 6) return Shape("四带二", largest.Key);
        if (largest.Count() == 4 && n == 8 && groups.Count(g => g.Count() == 2) == 2)
            return Shape("四带两对", largest.Key);

        var first = groups[0].Key;
        var last = groups[^1].Key;
        if (last <= 11 && last - first + 1 == groups.Length && groups.All(g => g.Count() == largest.Count()))
        {
            if (largest.Count() == 1 && n >= 5) return Shape("顺子", last);
            if (largest.Count() == 2 && n >= 6) return Shape("连对", last);
            if (largest.Count() == 3 && n >= 6) return Shape("飞机", last);
        }
        // The body is consecutive triples (3 through A); wings use other ranks.
        foreach (int wingSize in new[] { 1, 2 })
        {
            int width = n / (3 + wingSize);
            if (width < 2 || n != width * (3 + wingSize)) continue;
            for (int high = 11; high >= width - 1; high--)
            {
                int low = high - width + 1;
                if (!Enumerable.Range(low, width).All(r => counts.GetValueOrDefault(r) == 3)) continue;
                if (wingSize == 2 && groups.Any(g => (g.Key < low || g.Key > high) && g.Count() != 2)) continue;
                return Shape(wingSize == 1 ? "飞机带单" : "飞机带对", high);
            }
        }
        throw new ArgumentException("牌型不成立，请重新选牌。");
    }
}
