using System.Numerics;

namespace Gomoku.Extension;

public sealed record Pattern(string Kind, string[] Stones, string[] Extensions);
public sealed record Fork(string Position, string Kind);
public sealed record SideAnalysis(Pattern[] Patterns, Fork[] Forks, string[] WinningPoints);
public sealed record MoveEffect(string Position, int X, int Y, bool Win, bool Draw,
    string[] CreatedPatterns, string[] BlockedPatterns, string[] WinningPoints, string[] OpponentWinningPoints)
{
    public bool OpponentCanWin => OpponentWinningPoints.Length != 0;
}

public sealed record GomokuAnalysis(SideAnalysis Black, SideAnalysis White, string[] MustBlock,
    MoveEffect[] Moves, string[] Events)
{
    private const int Size = 15;
    private static readonly int[][] Tracks = BuildTracks().ToArray();
    private static int Index(int x, int y) => (y - 1) * Size + x - 1;
    private static string Label(int index) => $"{GameSnapshot.BoardColumns[index % Size]}{index / Size + 1}";

    private static IEnumerable<int[]> BuildTracks()
    {
        static bool Inside(int x, int y) => x is >= 1 and <= Size && y is >= 1 and <= Size;
        foreach (var (dx, dy) in new[] { (1, 0), (0, 1), (1, 1), (1, -1) })
        for (int y = 1; y <= Size; y++)
        for (int x = 1; x <= Size; x++)
        {
            if (Inside(x - dx, y - dy)) continue;
            var track = new List<int>();
            for (int i = x, j = y; Inside(i, j); i += dx, j += dy) track.Add(Index(i, j));
            if (track.Count >= 5) yield return track.ToArray();
        }
    }

    // 同一条线中按己方棋子集合合并相邻窗口，活四的两个成五点属于同一个棋形。
    private sealed record Shape(int Track, string Kind, int[] Stones, int[] Extensions, int DefenseMask)
    {
        public bool Four => Stones.Length == 4;
        public bool LiveThree => Kind is "活三" or "跳三";
    }

    private static IEnumerable<Shape> Scan(int track, int own, int other)
    {
        if (BitOperations.PopCount((uint)own) < 2) yield break;
        var cells = Tracks[track];
        var gains = new Dictionary<int, int>();
        var live = new Dictionary<int, (int Extensions, int Required)>();
        for (int i = 0; i + 5 <= cells.Length; i++)
        {
            int five = 0b11111 << i;
            if ((five & other) != 0) continue;
            int stones = five & own;
            int count = BitOperations.PopCount((uint)stones);
            if (count is 3 or 4)
                gains[stones] = gains.GetValueOrDefault(stones) | (five ^ stones);

            // 两端空、中间四格可补成活四。贴边和被堵的一端均不能当作空位。
            if (i + 6 > cells.Length || ((own | other) & (0b100001 << i)) != 0) continue;
            if (count is 2 or 3)
            {
                // 封住所有可成活四窗口都依赖的空点（包括跳三的两翼），也会破坏该棋形。
                var (extensions, required) = live.GetValueOrDefault(stones, (0, -1));
                live[stones] = (extensions | ((0b011110 << i) ^ stones), required & ((0b111111 << i) ^ stones));
            }
        }

        int[] Points(int bits) => cells.Where((_, j) => (bits & (1 << j)) != 0).ToArray();
        foreach (int stones in gains.Keys.Union(live.Keys))
        {
            // 连四中包含的三子，以及三子的一部分，不能再次计为独立威胁。
            if (gains.Keys.Any(group => group != stones && (group & stones) == stones)) continue;
            int count = BitOperations.PopCount((uint)stones);
            bool gap = BitOperations.Log2((uint)stones) - BitOperations.TrailingZeroCount(stones) + 1 > count;
            bool open = live.TryGetValue(stones, out var window);
            int extensions = open ? window.Extensions : gains[stones];
            var kind = count switch
            {
                4 => BitOperations.PopCount((uint)extensions) > 1 ? "活四" : gap ? "跳四" : "冲四",
                3 => !open ? "眠三" : gap ? "跳三" : "活三",
                _ => "活二"
            };
            yield return new(track, kind, Points(stones), Points(extensions), extensions | window.Required);
        }
    }

    private static IEnumerable<Fork> ForksAt(int cell, Shape[] shapes)
    {
        var fours = shapes.Where(s => s.Four).ToArray();
        var threes = shapes.Where(s => s.LiveThree).ToArray();
        if (threes.Select(s => s.Track).Distinct().Count() > 1) yield return new(Label(cell), "双三");
        if (fours.Any(f => fours.Any(g => !f.Extensions.Intersect(g.Extensions).Any())))
            yield return new(Label(cell), "双四");
        if (fours.Any(f => threes.Any(t => t.Track != f.Track))) yield return new(Label(cell), "四三");
    }

    private static SideAnalysis Describe(List<Shape> shapes)
    {
        var forks = shapes.Where(s => s.Four || s.LiveThree).SelectMany(s => s.Stones.Select(p => (p, s)))
            .GroupBy(x => x.p, x => x.s).SelectMany(g => ForksAt(g.Key, g.ToArray()));
        return new(shapes.Select(s => new Pattern(s.Kind, s.Stones.Select(Label).ToArray(),
                s.Extensions.Select(Label).ToArray())).ToArray(), forks.ToArray(),
            shapes.Where(s => s.Four).SelectMany(s => s.Extensions).Distinct().Order().Select(Label).ToArray());
    }

    public static GomokuAnalysis From(Game game)
    {
        var cells = new string?[Size * Size];
        foreach (var stone in game.Moves) cells[Index(stone.X, stone.Y)] = stone.Color;
        var mine = new List<Shape>();
        var theirs = new List<Shape>();
        var created = new Dictionary<int, List<Shape>>();
        var blocked = new Dictionary<int, HashSet<string>>();
        var events = new HashSet<string>();
        var last = game.Moves.LastOrDefault();
        int previous = last == null ? -1 : Index(last.X, last.Y);
        for (int t = 0; t < Tracks.Length; t++)
        {
            var track = Tracks[t];
            int own = 0, other = 0;
            for (int j = 0; j < track.Length; j++)
            {
                string? color = cells[track[j]];
                if (color == null) continue;
                if (color == game.Turn) own |= 1 << j;
                else other |= 1 << j;
            }
            var ours = Scan(t, own, other).ToArray();
            var opponents = Scan(t, other, own).ToArray();
            mine.AddRange(ours);
            theirs.AddRange(opponents);
            for (int j = 0; j < track.Length; j++)
            {
                int cell = track[j], bit = 1 << j;
                if (cell == previous)
                {
                    foreach (var old in Scan(t, own, other ^ bit))
                        if ((old.DefenseMask & bit) != 0 && old.Kind != "活二")
                            events.Add($"对方在 {Label(cell)} 封住了你的{old.Kind}延伸路线。");
                }
                if (cells[cell] != null) continue;
                // 候选落子只会改变穿过它的线，无需为每个空点重算整盘。
                foreach (var shape in Scan(t, own | bit, other))
                {
                    if (!shape.Stones.Contains(cell)) continue;
                    if (!created.TryGetValue(cell, out var list)) created[cell] = list = [];
                    list.Add(shape);
                }
                foreach (var found in opponents)
                {
                    if ((found.DefenseMask & bit) == 0) continue;
                    if (!blocked.TryGetValue(cell, out var kinds)) blocked[cell] = kinds = [];
                    kinds.Add(found.Kind);
                }
            }
        }

        var us = Describe(mine);
        var them = Describe(theirs);
        if (last != null)
        {
            string pos = Label(previous);
            var kinds = them.Patterns.Where(s => s.Kind != "活二" && s.Stones.Contains(pos)).Select(s => s.Kind)
                .Concat(them.Forks.Where(f => f.Position == pos).Select(f => f.Kind)).Distinct().ToArray();
            if (kinds.Length > 0) events.Add($"对方在 {pos} 形成了{string.Join("、", kinds)}。");
        }

        var moves = new List<MoveEffect>();
        for (int cell = 0; cell < cells.Length; cell++)
        {
            if (cells[cell] != null) continue;
            string pos = Label(cell);
            bool win = us.WinningPoints.Contains(pos);
            bool draw = !win && game.Moves.Count == cells.Length - 1;
            if (!win && !draw && !created.ContainsKey(cell) && !blocked.ContainsKey(cell)) continue;
            var shapes = created.GetValueOrDefault(cell)?.ToArray() ?? [];
            var patterns = shapes.Select(s => s.Kind).Concat(ForksAt(cell, shapes).Select(f => f.Kind)).Distinct().ToArray();
            // 无禁手规则下，另一方已有的成五点只会因该点被占或已终局而消失。
            moves.Add(new(pos, cell % Size + 1, cell / Size + 1, win, draw,
                win ? ["成五"] : patterns, [.. blocked.GetValueOrDefault(cell) ?? []],
                win || draw ? [] : us.WinningPoints.Concat(shapes.Where(s => s.Four)
                    .SelectMany(s => s.Extensions).Select(Label)).Distinct().ToArray(),
                win || draw ? [] : them.WinningPoints.Where(p => p != pos).ToArray()));
        }
        var required = us.WinningPoints.Length == 0 && them.WinningPoints.Length == 1 ? them.WinningPoints : [];
        return new(game.Turn == "black" ? us : them, game.Turn == "white" ? us : them,
            required, moves.ToArray(), events.ToArray());
    }
}
