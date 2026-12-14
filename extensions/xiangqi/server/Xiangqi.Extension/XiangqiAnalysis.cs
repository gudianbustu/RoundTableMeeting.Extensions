using System.Text;
using System.Text.Json.Serialization;
using static Xiangqi.Extension.XiangqiMatch;
using static Xiangqi.Extension.XiangqiRules;

namespace Xiangqi.Extension;

// 仅供行棋待办与私下推演使用。合法着法沿用棋规的遍历顺序。
internal sealed record XiangqiAnalysis(string BoardText, IReadOnlyList<CurrentThreat> Threats, IReadOnlyList<AnalyzedMove> Legal)
{
    internal static XiangqiAnalysis Create(XiangqiSnapshot state)
    {
        string board = state.Board;
        string text = Diagram(board);
        if (state.Turn is not string side || state.Request != null) return new(text, [], []);

        var legal = state.Legal.Select(move => AnalyzeMove(board, side, move)).ToArray();
        var threats = new List<CurrentThreat>();
        foreach (var attack in XiangqiRules.Legal(board, Opposite(side)))
        {
            if (attack.Captured == null) continue;
            var capture = Capture(board, side, attack, Apply(board, attack.From, attack.To));
            // 棋子自己移动时要跟踪新位置。换了攻击者仍能吃到它，也不算解围。
            var defenses = legal.Where(move => !move.ThreatsAfterMove.Any(t =>
                    t.Position == (move.From == attack.To ? move.To : attack.To)))
                .Select(move => move.Notation).ToArray();
            threats.Add(new(capture.Piece, attack.To, attack.From, attack.Notation,
                CannonScreen(board, attack), capture.Recaptures, defenses));
        }
        return new(text, threats, legal);
    }

    private static AnalyzedMove AnalyzeMove(string board, string side, LegalMove move)
    {
        string next = Apply(board, move.From, move.To);
        var replies = XiangqiRules.Legal(next, Opposite(side));
        var threats = new List<CaptureThreat>();
        var wins = new List<WinningReply>();
        foreach (var reply in replies)
        {
            string after = Apply(next, reply.From, reply.To);
            if (reply.Captured != null) threats.Add(Capture(next, side, reply, after));
            // 即使没有将军，对方也可能通过困毙获胜。
            if (!HasLegalMove(after, side)) wins.Add(new(reply.Notation, reply.Check ? "将死" : "困毙"));
        }
        return new(move.From, move.To, move.Notation, move.Captured, move.Check,
            replies.Count == 0 ? (move.Check ? "将死" : "困毙") : null, wins, threats);
    }

    private static CaptureThreat Capture(string board, string side, LegalMove attack, string after) =>
        new(Name(side) + Piece(board[attack.To]), attack.To, attack.Notation,
            [.. XiangqiRules.Recaptures(after, side, attack.To)]);

    private static int? CannonScreen(string board, LegalMove attack)
    {
        if (board[attack.From] is not ('C' or 'c')) return null;
        int step = Math.Sign(attack.To - attack.From) * (attack.From % 9 == attack.To % 9 ? 9 : 1);
        for (int i = attack.From + step; i != attack.To; i += step)
            if (board[i] != '.') return i;
        return null;
    }

    private static char Piece(char code) => code switch
    {
        'r' => '車', 'n' => '馬', 'b' => '象', 'a' => '士', 'k' => '將', 'c' => '砲', 'p' => '卒',
        'R' => '车', 'N' => '马', 'B' => '相', 'A' => '仕', 'K' => '帅', 'C' => '炮', 'P' => '兵',
        _ => '·'
    };

    private static string Diagram(string board)
    {
        var text = new StringBuilder("黑 １ ２ ３ ４ ５ ６ ７ ８ ９\n");
        for (int start = 0; start < board.Length; start += 9)
        {
            if (start == 45) text.Append("   ───── 楚河汉界 ─────\n");
            text.Append(start.ToString("D2"));
            for (int i = start; i < start + 9; i++) text.Append(' ').Append(Piece(board[i]));
            text.Append('\n');
        }
        return text.Append("红 九 八 七 六 五 四 三 二 一").ToString();
    }
}

internal record CaptureThreat(string Piece, int Position, string OpponentMove, string[] Recaptures)
{
    public bool CanRecapture => Recaptures.Length != 0;
}

internal sealed record CurrentThreat(string Piece, int Position, int From, string OpponentMove, int? Screen,
    string[] Recaptures, string[] Defenses) : CaptureThreat(Piece, Position, OpponentMove, Recaptures);

internal sealed record WinningReply(string Notation, string Reason);

internal sealed record AnalyzedMove(int From, int To, string Notation, string? Captured, bool Check,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WinReason,
    IReadOnlyList<WinningReply> WinningReplies, IReadOnlyList<CaptureThreat> ThreatsAfterMove)
{
    public bool Win => WinReason != null;
    public bool OpponentCanWin => WinningReplies.Count != 0;
    public bool MovedPieceCanBeCaptured => ThreatsAfterMove.Any(t => t.Position == To);
}
