namespace Moonharbor.Puzzle;

/// <summary>线索句式。晚于是早于的镜像说法，规范化后是同一种约束。</summary>
public enum ClueKind
{
    /// <summary>甲紧跟乙靠港：pos[甲] = pos[乙] + 1。</summary>
    ImmediatelyAfter,
    /// <summary>甲比乙早靠港：pos[甲] &lt; pos[乙]。</summary>
    Before,
    /// <summary>甲比乙晚靠港：pos[甲] &gt; pos[乙]。</summary>
    After
}

/// <summary>规范化约束：Before(x, y) 表示 x 早于 y；Adjacent(x, y) 表示 x 紧跟 y。</summary>
public readonly record struct Constraint(ConstraintKind Kind, int X, int Y);

public enum ConstraintKind
{
    Before,
    Adjacent
}

public sealed record Ship(int Id, string Name);

/// <summary>生成阶段的一条线索，飞船用 0 起的内部编号；Id 是独立随机不透明标识。</summary>
public sealed record GeneratedClue(string Id, ClueKind Kind, int A, int B, string Text, int HolderIndex);
