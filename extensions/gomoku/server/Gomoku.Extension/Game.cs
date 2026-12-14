namespace Gomoku.Extension;

public sealed record Seat(Guid ParticipantId, string DisplayName);
public sealed record Stone(string Color, int X, int Y);
public sealed record Point(int X, int Y);
public sealed record Line(Point Start, Point End);

public sealed class Game
{
    public string Phase { get; set; } = "setup";
    public Seat? Black { get; set; }
    public Seat? White { get; set; }
    public string? Turn { get; set; }
    public string? Result { get; set; }
    public string? Resigned { get; set; }
    public int Revision { get; set; }
    public List<Stone> Moves { get; set; } = [];
    public List<Line> Lines { get; set; } = [];

    public Guid? CurrentPlayer() => Turn switch
    {
        "black" => Black?.ParticipantId, "white" => White?.ParticipantId, _ => null
    };

    public void Place(Guid actor, int revision, int x, int y)
    {
        if (Phase != "playing") throw new ArgumentException("当前棋局不能落子。");
        if (revision != Revision) throw new ArgumentException("棋局版本已变化，请刷新棋局。");
        if (CurrentPlayer() != actor) throw new ArgumentException("当前不是你的回合。");
        if (x is < 1 or > 15 || y is < 1 or > 15) throw new ArgumentException("坐标应在 1 至 15 之间。");
        if (Moves.Any(m => m.X == x && m.Y == y)) throw new ArgumentException("该交点已有棋子。");
        Moves.Add(new Stone(Turn!, x, y));
        var stones = Moves.Where(m => m.Color == Turn).Select(m => (m.X, m.Y)).ToHashSet();
        foreach (var (dx, dy) in new[] { (1,0), (0,1), (1,1), (1,-1) })
        {
            int before = 0, after = 0;
            while (stones.Contains((x - (before + 1) * dx, y - (before + 1) * dy))) before++;
            while (stones.Contains((x + (after + 1) * dx, y + (after + 1) * dy))) after++;
            if (1 + before + after >= 5)
                Lines.Add(new Line(new Point(x - before * dx, y - before * dy), new Point(x + after * dx, y + after * dy)));
        }
        Result = Lines.Count > 0 ? Turn : Moves.Count == 225 ? "draw" : null;
        if (Result is null) Turn = Turn == "black" ? "white" : "black";
        else { Phase = "finished"; Turn = null; }
    }
}
