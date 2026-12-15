namespace Moonharbor.Puzzle;

/// <summary>生成结果：飞船用 0 起的内部编号，Scrambled 是损坏日志顺序，Truth 是真实顺序。</summary>
public sealed record GeneratedPuzzle(
    IReadOnlyList<string> ShipNames,
    IReadOnlyList<int> Scrambled,
    IReadOnlyList<int> Truth,
    IReadOnlyList<GeneratedClue> Clues);

/// <summary>出题器：把随机真相划成连续链，链内紧跟、邻链代表船先后，线性线索数直接构造唯一解。</summary>
public static class Generator
{
    /// <summary>飞船数始终为在会成员数加 3，没有人数上限。</summary>
    public static int ShipCountFor(int memberCount) => memberCount + 3;

    public static GeneratedPuzzle Generate(int memberCount, Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        if (memberCount < 1) throw new ArgumentOutOfRangeException(nameof(memberCount));
        var n = ShipCountFor(memberCount);
        var truth = Enumerable.Range(0, n).ToArray();
        Shuffle(truth, random);
        var names = ShipNames.Pick(n, random);

        // 随机分成 2..n-1 条连续链：至少保留一条紧跟线索和一对邻链先后线索。
        var chainCount = random.Next(2, n);
        var gaps = Enumerable.Range(0, n - 1).ToArray();
        Shuffle(gaps, random);
        var cuts = gaps.Take(chainCount - 1).OrderBy(i => i).ToArray();
        var chains = new List<int[]>();
        var start = 0;
        foreach (var cut in cuts)
        {
            chains.Add(truth[start..(cut + 1)]);
            start = cut + 1;
        }
        chains.Add(truth[start..]);

        var clues = new List<GeneratedClue>(n - 1);
        foreach (var chain in chains)
        {
            for (var i = 0; i + 1 < chain.Length; i++)
            {
                var earlier = chain[i];
                var later = chain[i + 1];
                clues.Add(NewClue(ClueKind.ImmediatelyAfter, later, earlier, names));
            }
        }
        for (var i = 0; i + 1 < chains.Count; i++)
        {
            var left = chains[i];
            var right = chains[i + 1];
            var earlier = left[random.Next(left.Length)];
            var later = right[random.Next(right.Length)];
            // 邻链随机选代表船，随机用「早于」或镜像的「晚于」表达。
            clues.Add(random.Next(2) == 0
                ? NewClue(ClueKind.Before, earlier, later, names)
                : NewClue(ClueKind.After, later, earlier, names));
        }

        // 打散线索顺序并轮流分配：总线索数 = 船数 - 1 = 成员数 + 2；每人至少一条，成员数 >= 2 时每人至多两条。
        Shuffle(clues, random);
        var assigned = new List<GeneratedClue>(clues.Count);
        for (var i = 0; i < clues.Count; i++)
            assigned.Add(clues[i] with { HolderIndex = i % memberCount });

        if (Solver.Classify(n, assigned.Select(ToConstraint).ToList()) != SolutionKind.Unique)
            throw new InvalidOperationException("生成线索未唯一确定顺序。");
        if (memberCount >= 2)
        {
            for (var member = 0; member < memberCount; member++)
            {
                var own = assigned.Where(c => c.HolderIndex == member).Select(ToConstraint).ToList();
                if (Solver.Classify(n, own) != SolutionKind.Multiple)
                    throw new InvalidOperationException("生成器产生了可由单人独解的线索子集。");
            }
        }

        var scrambled = Enumerable.Range(0, n).ToArray();
        Shuffle(scrambled, random);
        if (scrambled.SequenceEqual(truth)) (scrambled[0], scrambled[1]) = (scrambled[1], scrambled[0]);
        return new GeneratedPuzzle(names, scrambled, truth, assigned);
    }

    private static GeneratedClue NewClue(ClueKind kind, int a, int b, IReadOnlyList<string> names) =>
        new(Guid.NewGuid().ToString("N"), kind, a, b, Text(kind, a, b, names), 0);

    public static Constraint ToConstraint(GeneratedClue c) => Solver.Normalize(c.Kind, c.A, c.B);

    public static string Text(ClueKind kind, int a, int b, IReadOnlyList<string>? names)
    {
        var an = names is null ? (a + 1).ToString() : names[a];
        var bn = names is null ? (b + 1).ToString() : names[b];
        return kind switch
        {
            ClueKind.ImmediatelyAfter => $"「{an}」紧跟「{bn}」靠港",
            ClueKind.Before => $"「{an}」比「{bn}」早靠港",
            _ => $"「{an}」比「{bn}」晚靠港"
        };
    }

    private static void Shuffle<T>(IList<T> items, Random random)
    {
        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }
}

public static class ShipNames
{
    public static readonly string[] Pool =
    [
        "白鲸", "飞燕", "北斗", "星火", "远望", "青鸟", "长庚", "沧海", "凌云", "望舒",
        "天枢", "流萤", "惊鸿", "曜石", "银河", "鲲鹏", "玉衡", "逐光", "扶摇", "朔风"
    ];

    /// <summary>任意人数都返回互不相同的名字；超出基础词表后追加不冲突的编号后缀。</summary>
    public static IReadOnlyList<string> Pick(int count, Random random)
    {
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        ArgumentNullException.ThrowIfNull(random);
        var pool = Pool.ToArray();
        for (var i = pool.Length - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }
        var names = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            if (i < pool.Length) names.Add(pool[i]);
            else names.Add($"{pool[i % pool.Length]}·{i / pool.Length + 1}");
        }
        return names;
    }
}
