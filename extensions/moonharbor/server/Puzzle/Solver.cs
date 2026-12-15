namespace Moonharbor.Puzzle;

/// <summary>约束集合的解空间类别。</summary>
public enum SolutionKind
{
    /// <summary>无解：环、矛盾或非法相邻约束。</summary>
    Unsat,
    /// <summary>恰好一个解。</summary>
    Unique,
    /// <summary>至少两个解。</summary>
    Multiple
}

/// <summary>
/// 排列约束求解器：先把「紧跟」收缩为连续链，再把先后约束映射到链 DAG，
/// 用拓扑排序判无解、唯一、多解；按上限枚举时只展开链拓扑序，避免阶乘级暴力与 32 位掩码。
/// </summary>
public static class Solver
{
    public static Constraint Normalize(ClueKind kind, int a, int b) => kind switch
    {
        ClueKind.ImmediatelyAfter => new Constraint(ConstraintKind.Adjacent, a, b),
        ClueKind.Before => new Constraint(ConstraintKind.Before, a, b),
        ClueKind.After => new Constraint(ConstraintKind.Before, b, a),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    /// <summary>分类约束解空间：O(船数+约束数)，不随解的数量增长。</summary>
    public static SolutionKind Classify(int n, IReadOnlyList<Constraint> constraints)
    {
        if (n < 1) return SolutionKind.Unsat;
        var graph = BuildGraph(n, constraints);
        if (graph is null) return SolutionKind.Unsat;
        var indegree = (int[])graph.Indegree.Clone();
        var zero = new List<int>();
        for (var i = 0; i < graph.Chains.Count; i++)
            if (indegree[i] == 0) zero.Add(i);
        var processed = 0;
        var multiple = false;
        while (zero.Count > 0)
        {
            if (zero.Count > 1) multiple = true;
            var node = zero[^1];
            zero.RemoveAt(zero.Count - 1);
            processed++;
            foreach (var next in graph.Out[node])
            {
                indegree[next]--;
                if (indegree[next] == 0) zero.Add(next);
            }
        }
        if (processed != graph.Chains.Count) return SolutionKind.Unsat;
        return multiple ? SolutionKind.Multiple : SolutionKind.Unique;
    }

    /// <summary>统计满足全部约束的排列数，达到 limit 即返回 limit。</summary>
    public static int CountSolutions(int n, IReadOnlyList<Constraint> constraints, int limit)
    {
        if (n < 1 || limit < 1) return 0;
        if (limit <= 2)
        {
            return Classify(n, constraints) switch
            {
                SolutionKind.Unsat => 0,
                SolutionKind.Unique => 1,
                _ => limit
            };
        }
        return FindSolutions(n, constraints, limit).Count;
    }

    /// <summary>列出满足全部约束的排列（飞船内部编号按位置排列），最多 limit 个。</summary>
    public static IReadOnlyList<int[]> FindSolutions(int n, IReadOnlyList<Constraint> constraints, int limit)
    {
        if (n < 1 || limit < 1) return [];
        var graph = BuildGraph(n, constraints);
        if (graph is null) return [];
        var found = new List<int[]>();
        var indegree = (int[])graph.Indegree.Clone();
        var available = new List<int>();
        for (var i = 0; i < graph.Chains.Count; i++)
            if (indegree[i] == 0) available.Add(i);
        var chosen = new int[graph.Chains.Count];

        void Dfs(int depth, List<int> avail)
        {
            if (found.Count >= limit) return;
            if (depth == chosen.Length)
            {
                var expanded = new int[n];
                var p = 0;
                foreach (var chain in chosen)
                foreach (var ship in graph.Chains[chain])
                    expanded[p++] = ship;
                found.Add(expanded);
                return;
            }
            var current = avail.Count;
            for (var i = 0; i < current && found.Count < limit; i++)
            {
                var node = avail[i];
                chosen[depth] = node;
                var next = new List<int>(avail.Count - 1 + graph.Out[node].Length);
                for (var j = 0; j < avail.Count; j++)
                    if (j != i) next.Add(avail[j]);
                foreach (var to in graph.Out[node])
                {
                    indegree[to]--;
                    if (indegree[to] == 0) next.Add(to);
                }
                Dfs(depth + 1, next);
                foreach (var to in graph.Out[node]) indegree[to]++;
            }
        }

        Dfs(0, available);
        return found;
    }

    private sealed record Graph(List<int[]> Chains, int[][] Out, int[] Indegree);

    /// <summary>收缩相邻链并构造 DAG；非法编号、自环、矛盾相邻或链内先后矛盾返回 null。</summary>
    private static Graph? BuildGraph(int n, IReadOnlyList<Constraint> constraints)
    {
        foreach (var c in constraints)
        {
            if (c.X < 0 || c.X >= n || c.Y < 0 || c.Y >= n || c.X == c.Y) return null;
            if (c.Kind is not ConstraintKind.Before and not ConstraintKind.Adjacent) return null;
        }

        // Adjacent(x, y): x 紧跟 y，即链内 y 的下一个是 x。
        var next = Enumerable.Repeat(-1, n).ToArray();
        var prev = Enumerable.Repeat(-1, n).ToArray();
        foreach (var c in constraints)
        {
            if (c.Kind != ConstraintKind.Adjacent) continue;
            if (next[c.Y] != -1 && next[c.Y] != c.X) return null;
            if (prev[c.X] != -1 && prev[c.X] != c.Y) return null;
            next[c.Y] = c.X;
            prev[c.X] = c.Y;
        }

        var chainOf = Enumerable.Repeat(-1, n).ToArray();
        var indexInChain = new int[n];
        var chains = new List<int[]>();
        for (var ship = 0; ship < n; ship++)
        {
            if (prev[ship] != -1) continue;
            var chain = new List<int>();
            for (var cur = ship; cur != -1; cur = next[cur])
            {
                if (chainOf[cur] != -1) return null;
                chainOf[cur] = chains.Count;
                indexInChain[cur] = chain.Count;
                chain.Add(cur);
            }
            chains.Add([.. chain]);
        }
        if (chains.Sum(c => c.Length) != n) return null; // 相邻关系成环

        var edges = new HashSet<int>[chains.Count];
        for (var i = 0; i < edges.Length; i++) edges[i] = [];
        foreach (var c in constraints)
        {
            if (c.Kind != ConstraintKind.Before) continue;
            var cx = chainOf[c.X];
            var cy = chainOf[c.Y];
            if (cx == cy)
            {
                if (indexInChain[c.X] >= indexInChain[c.Y]) return null;
                continue;
            }
            edges[cx].Add(cy);
        }

        var indegree = new int[chains.Count];
        var outEdges = new int[chains.Count][];
        for (var i = 0; i < chains.Count; i++) outEdges[i] = [.. edges[i]];
        foreach (var list in outEdges)
            foreach (var to in list) indegree[to]++;
        return new Graph(chains, outEdges, indegree);
    }

    /// <summary>判断一条线索在给定顺序（飞船内部编号的排列）下是否成立。</summary>
    public static bool Satisfied(ClueKind kind, int a, int b, IReadOnlyList<int> order)
    {
        var pos = new int[order.Count];
        for (var i = 0; i < order.Count; i++) pos[order[i]] = i;
        return kind switch
        {
            ClueKind.ImmediatelyAfter => pos[a] == pos[b] + 1,
            ClueKind.Before => pos[a] < pos[b],
            ClueKind.After => pos[a] > pos[b],
            _ => false
        };
    }
}
