using System.Text;
using System.Text.Json.Serialization;

namespace Gomoku.Extension;

public sealed record Players(Seat? Black, Seat? White);
public sealed record Stones(Point[] Black, Point[] White);
public sealed record LastMove(int Ply, string Color, int X, int Y);
public sealed record Board(string Columns, IReadOnlyList<string> Rows);
public sealed record MoveInput(Guid OperationId, int ExpectedRevision);
public sealed record MoveAction(Guid SceneGeneration, string Name, MoveInput Input);

public sealed record GameSnapshot(Guid SceneGeneration, string Phase, Players Players, string? Turn,
    int Revision, string? Result, LastMove? LastMove, IReadOnlyList<Stone> Moves, Stones Stones,
    Board Board, IReadOnlyList<Line> Lines)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MoveAction? Action { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GomokuAnalysis? Analysis { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Simulation { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Resigned { get; init; }

    internal const string BoardColumns = "ABCDEFGHIJKLMNO";

    public static GameSnapshot From(Game game, Guid generation)
    {
        var last = game.Moves.LastOrDefault();
        var rows = new List<string>(15);
        var cells = new char[16,16];
        foreach (var stone in game.Moves)
            cells[stone.X,stone.Y] = stone.Color == "black" ? 'X' : 'O';
        var columns = " y " + string.Concat(BoardColumns.Select(column => $"{column,3}"));
        for (int y=1; y<=15; y++)
        {
            var row = new StringBuilder($"{y,2} ");
            for (int x=1; x<=15; x++)
                row.Append("  ").Append(cells[x,y] == '\0' ? '.' : cells[x,y]);
            rows.Add(row.ToString());
        }
        Point[] Coordinates(string color) => game.Moves.Where(m => m.Color == color)
            .Select(m => new Point(m.X,m.Y)).ToArray();
        return new(generation, game.Phase, new(game.Black, game.White), game.Turn, game.Revision,
            game.Result, last == null ? null : new(game.Moves.Count,last.Color,last.X,last.Y),
            game.Moves.ToArray(), new(Coordinates("black"), Coordinates("white")), new(columns,rows),
            game.Lines.ToArray()) { Resigned = game.Resigned };
    }
}
