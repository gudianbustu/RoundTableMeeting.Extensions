namespace Xiangqi.Extension;

public sealed record LegalMove(int From, int To, string Notation, string? Captured, bool Check);

public static class XiangqiRules
{
    // 从黑方底线、黑方 1 路开始逐行存放。红方大写，黑方小写。
    public static string Initial { get; } =
        "rnbakabnr" +
        "........." +
        ".c.....c." +
        "p.p.p.p.p" +
        "........." +
        "........." +
        "P.P.P.P.P" +
        ".C.....C." +
        "........." +
        "RNBAKABNR";

    public static List<LegalMove> Legal(string board, string color)
    {
        bool red = IsRed(color);
        var moves = new List<LegalMove>();
        for (int from = 0; from < board.Length; from++)
        {
            if (!Own(board[from], red)) continue;
            for (int to = 0; to < board.Length; to++)
            {
                if (Rejection(board, red, from, to, out string next) != null) continue;
                moves.Add(new(from, to, Notation(board, from, to, red),
                    board[to] == '.' ? null : board[to].ToString(), Threat(next, !red) != null));
            }
        }
        return moves;
    }

    // 推演对方的每个应手时，只要找到任一合法着法就能排除将死和困毙。
    internal static bool HasLegalMove(string board, string color)
    {
        bool red = IsRed(color);
        for (int from = 0; from < board.Length; from++)
        {
            if (!Own(board[from], red)) continue;
            for (int to = 0; to < board.Length; to++)
                if (Rejection(board, red, from, to, out _) == null) return true;
        }
        return false;
    }

    internal static IEnumerable<string> Recaptures(string board, string color, int target)
    {
        bool red = IsRed(color);
        for (int from = 0; from < board.Length; from++)
            if (Rejection(board, red, from, target, out _) == null)
                yield return Notation(board, from, target, red);
    }

    public static string Explain(string board, string color, int from, int to) =>
        Rejection(board, IsRed(color), from, to, out _) ?? "";

    public static bool InCheck(string board, string color) => Threat(board, IsRed(color)) != null;

    public static string Apply(string board, int from, int to) =>
        string.Create(board.Length, (board, from, to), static (result, move) =>
        {
            move.board.AsSpan().CopyTo(result);
            result[move.to] = move.board[move.from];
            result[move.from] = '.';
        });

    private static bool IsRed(string color) => color switch
    {
        "red" => true,
        "black" => false,
        _ => throw new ArgumentException("执棋方必须是红方或黑方。")
    };

    private static bool Own(char piece, bool red) => piece != '.' && char.IsAsciiLetterUpper(piece) == red;

    private static string? Rejection(string board, bool red, int from, int to, out string next)
    {
        next = board;
        if ((uint)from >= board.Length || (uint)to >= board.Length) return "起点或终点超出棋盘。";
        if (!Own(board[from], red)) return "请选择己方棋子。";
        if (from == to) return "起点和终点不能相同。";
        if (Own(board[to], red)) return "落点已有己方棋子。";
        if (board[to] is 'K' or 'k') return "将死即胜，不能直接吃将或帅。";
        string? error = PathError(board, from, to, red);
        if (error != null) return error;
        next = Apply(board, from, to);
        return Threat(next, red);
    }

    // 检查受攻时只检查对方棋路，不能递归枚举对方的合法走法。
    private static string? Threat(string board, bool red)
    {
        int king = board.IndexOf(red ? 'K' : 'k');
        int opponent = board.IndexOf(red ? 'k' : 'K');
        if (king < 0 || opponent < 0) throw new ArgumentException("棋盘缺少将或帅。");
        if (king % 9 == opponent % 9 && Between(board, king, opponent) == 0)
            return "走后将帅照面。";
        for (int pos = 0; pos < board.Length; pos++)
            if (Own(board[pos], !red) && PathError(board, pos, king, !red) == null)
                return "此着会使己方将帅受到攻击，请先应将或改走其他着法。";
        return null;
    }

    private static int Between(string board, int from, int to)
    {
        int step = Math.Sign(to - from) * (from % 9 == to % 9 ? 9 : 1);
        int count = 0;
        for (int pos = from + step; pos != to; pos += step)
            if (board[pos] != '.') count++;
        return count;
    }

    private static string? PathError(string board, int from, int to, bool red)
    {
        int x = to % 9, y = to / 9;
        int dx = x - from % 9, dy = y - from / 9;
        int horizontal = Math.Abs(dx), vertical = Math.Abs(dy);
        bool home = red ? y >= 5 : y < 5;
        bool palace = x is >= 3 and <= 5 && (red ? y >= 7 : y <= 2);
        switch (char.ToUpperInvariant(board[from]))
        {
            case 'K':
                return palace && horizontal + vertical == 1 ? null : "将帅只能在己方九宫内横走或直走一格。";
            case 'A':
                return palace && horizontal == 1 && vertical == 1 ? null : "仕士只能沿己方九宫斜线走一格。";
            case 'B':
                if (!home) return "相象不能过河。";
                if (horizontal != 2 || vertical != 2) return "相象要斜走两格。";
                return board[(from + to) / 2] == '.' ? null : "象眼被塞住。";
            case 'N':
                if (horizontal * vertical != 2) return "马走日字。";
                int leg = from + (horizontal == 2 ? dx / 2 : 9 * (dy / 2));
                return board[leg] == '.' ? null : "马腿被蹩住。";
            case 'R':
                if (dx != 0 && dy != 0) return "车只能沿直线走。";
                return Between(board, from, to) == 0 ? null : "车不能越过其他棋子。";
            case 'C':
                if (dx != 0 && dy != 0) return "炮只能沿直线走。";
                int screens = Between(board, from, to);
                if (board[to] == '.') return screens == 0 ? null : "炮不吃子时不能越子。";
                return screens == 1 ? null : "炮吃子时必须恰好隔着一枚棋子作为炮架。";
            case 'P':
                if (dx == 0 && dy == (red ? -1 : 1)) return null;
                if (dy == 0 && horizontal == 1) return home ? "兵卒过河前不能横走。" : null;
                return "兵卒只能前进一格，过河后也可横走一格，不能后退。";
            default:
                throw new ArgumentException("棋盘包含未知棋子。");
        }
    }

    private static string Notation(string board, int from, int to, bool red)
    {
        const string chinese = "一二三四五六七八九";
        string digits = red ? chinese : "１２３４５６７８９";
        char File(int index) => digits[red ? 8 - index % 9 : index % 9];
        char piece = board[from];
        char name = piece switch
        {
            'K' => '帅', 'k' => '将', 'A' => '仕', 'a' => '士', 'B' => '相', 'b' => '象',
            'P' => '兵', 'p' => '卒', 'C' or 'c' => '炮', 'N' or 'n' => '马', _ => '车'
        };
        int count = 0, ahead = 0;
        for (int pos = from % 9; pos < board.Length; pos += 9)
        {
            if (board[pos] != piece) continue;
            count++;
            if (red ? pos < from : pos > from) ahead++;
        }
        string origin;
        if (count == 1)
            origin = $"{name}{File(from)}";
        else
        {
            char order = ahead == 0 ? '前' : ahead == count - 1 ? '后' : count == 3 ? '中' : chinese[ahead];
            origin = $"{order}{name}";
            // 多路同时叠兵时，需要写出路数才能唯一确定起点。
            if (piece is 'P' or 'p' && AnotherStack(board, piece, from % 9))
                origin += File(from);
        }
        int dy = to / 9 - from / 9;
        char direction = dy == 0 ? '平' : (dy < 0) == red ? '进' : '退';
        char target = from % 9 == to % 9 ? digits[Math.Abs(dy) - 1] : File(to);
        return $"{origin}{direction}{target}";
    }

    private static bool AnotherStack(string board, char piece, int file)
    {
        for (int x = 0; x < 9; x++)
        {
            if (x == file) continue;
            int count = 0;
            for (int pos = x; pos < board.Length; pos += 9)
                if (board[pos] == piece && ++count == 2) return true;
        }
        return false;
    }
}
