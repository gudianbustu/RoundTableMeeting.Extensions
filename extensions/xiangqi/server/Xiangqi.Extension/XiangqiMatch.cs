using RoundTableMeeting.Scene.Sdk;

namespace Xiangqi.Extension;

public sealed record Seat(Guid ParticipantId, string DisplayName);
public sealed record Ply(string Color, int From, int To, string Notation, string? Captured, bool Check);
public sealed record Proposal(string Kind, string Color, int UndoCount);
internal sealed record PendingAction(Guid Id, Guid Recipient, long Epoch);

public sealed record XiangqiSnapshot(Guid SceneGeneration, int Revision, string Phase, Seat? Red, Seat? Black,
    string? Turn, string Initial, string Board, IReadOnlyList<Ply> Moves, IReadOnlyList<LegalMove> Legal,
    bool InCheck, bool Repeated, Proposal? Request, string? Result, string? Reason, string? Notice);

internal sealed class XiangqiMatch
{
    public int Revision { get; set; }
    public string Phase { get; set; } = "setup";
    public Seat? Red { get; set; }
    public Seat? Black { get; set; }
    public string? Turn { get; set; }
    public string? Result { get; set; }
    public string? Reason { get; set; }
    public string? Notice { get; set; }
    public Proposal? Request { get; set; }
    public List<Ply> Moves { get; set; } = [];
    public List<string> Positions { get; set; } = [XiangqiRules.Initial];
    public Dictionary<Guid, long> SeatedAgents { get; set; } = [];
    public PendingAction? Pending { get; set; }

    internal string Board => Positions[^1];
    internal static string Opposite(string color) => color == "red" ? "black" : "red";
    internal static string Name(string color) => color == "red" ? "红方" : "黑方";
    internal string? ColorOf(Guid id) => Red?.ParticipantId == id ? "red" : Black?.ParticipantId == id ? "black" : null;
    internal Seat? Player(string color) => color == "red" ? Red : Black;

    internal void RefreshNames(IReadOnlyList<SceneMember> members)
    {
        Seat? Current(Seat? seat) => seat != null && members.FirstOrDefault(m => m.ParticipantId == seat.ParticipantId) is { } member
            ? seat with { DisplayName = member.DisplayName } : seat;
        Red = Current(Red);
        Black = Current(Black);
    }

    internal XiangqiSnapshot Snapshot(Guid generation)
    {
        // 同一行棋方的局面相隔偶数着。悔棋已同步截断局面历史。
        bool repeated = false;
        for (int i = Positions.Count - 3; i >= 0; i -= 2)
            if (Board == Positions[i]) { repeated = true; break; }

        return new(generation, Revision, Phase, Red, Black, Turn, XiangqiRules.Initial, Board, Moves,
            Turn != null && Request == null ? XiangqiRules.Legal(Board, Turn) : [],
            Moves.LastOrDefault()?.Check == true, repeated, Request, Result, Reason, Notice);
    }

    internal void Apply(SceneContext context, XiangqiCommand command)
    {
        if (Revision != command.ExpectedRevision) throw new ArgumentException("棋局已变化，请查看最新棋局后再操作。");
        var members = context.GetMembers().Where(m => m.MembershipState == SceneMembershipState.Joined).ToArray();
        var actor = members.SingleOrDefault(m => m.ParticipantId == context.Actor)
            ?? throw new ArgumentException("请先加入房间。");
        RefreshNames(members);
        Notice = null;
        if (command.Name is "seat" or "unseat" or "start" or "reset")
        {
            if (actor.Type != SceneMemberType.Human) throw new ArgumentException("由在会人类安排棋位和开局。");
            Setup(command, actor, members, context.Agents);
            return;
        }

        if (Phase != "playing") throw new ArgumentException("当前没有进行中的对局。");
        var color = ColorOf(context.Actor) ?? throw new ArgumentException("只有本局棋手可以操作。");
        if (!BothPresent(members)) throw new ArgumentException("棋手已离场，请刷新棋局。");
        switch (command.Name)
        {
            case "resign":
                Finish(Opposite(color), Name(color) + "认输");
                break;
            case "move":
                RequireActive();
                if (Turn != color) throw new ArgumentException("还没轮到你行棋。");
                Move(color, command.From, command.To);
                break;
            case "draw":
            case "undo":
                RequireActive();
                int count = 0;
                if (command.Name == "undo")
                {
                    int index = Moves.FindLastIndex(m => m.Color == color);
                    if (index < 0) throw new ArgumentException("你还没有走过棋，无法悔棋。");
                    count = Moves.Count - index;
                }
                Request = new(command.Name, color, count);
                break;
            case "accept":
            case "decline":
            case "withdraw":
                Respond(color, command.Name);
                break;
            default:
                throw new ArgumentException("未知中国象棋操作。");
        }
    }

    private bool BothPresent(SceneMember[] members) =>
        members.Any(m => m.ParticipantId == Red?.ParticipantId) && members.Any(m => m.ParticipantId == Black?.ParticipantId);

    private void Setup(XiangqiCommand command, SceneMember actor, SceneMember[] members, IReadOnlyDictionary<Guid, long> agents)
    {
        if (command.Name == "reset")
        {
            if (Phase is not ("finished" or "aborted")) throw new ArgumentException("对局结束或中止后才能返回开局。");
            Phase = "setup";
            Red = Black = null;
            Result = Reason = null;
            Moves.Clear();
            Positions = [XiangqiRules.Initial];
            SeatedAgents.Clear();
            return;
        }
        if (Phase != "setup") throw new ArgumentException("开局后棋位已锁定。");
        if (command.Name == "start")
        {
            if (!BothPresent(members)) throw new ArgumentException("请先安排红黑双方入座。");
            SeatedAgents = agents.Where(a => ColorOf(a.Key) != null).ToDictionary();
            Turn = "red";
            Phase = "playing";
            return;
        }

        string color = command.Color!;
        var current = Player(color);
        Seat? replacement = null;
        if (command.Name == "seat")
        {
            if (current != null) throw new ArgumentException("该棋位已有人。");
            var member = members.SingleOrDefault(m => m.ParticipantId == command.ParticipantId);
            if (member == null || member.ParticipantId != actor.ParticipantId && member.Type != SceneMemberType.Agent)
                throw new ArgumentException("只能选择自己或在会 AI 入座。");
            if (ColorOf(member.ParticipantId) != null) throw new ArgumentException("同一成员不能同时执红黑两方。");
            replacement = new(member.ParticipantId, member.DisplayName);
        }
        else if (current == null || current.ParticipantId != actor.ParticipantId &&
                 !members.Any(m => m.ParticipantId == current.ParticipantId && m.Type == SceneMemberType.Agent))
            throw new ArgumentException("只能退出自己的棋位或移出在会 AI。");
        if (color == "red") Red = replacement;
        else Black = replacement;
    }

    private void RequireActive()
    {
        if (Request != null) throw new ArgumentException("请先处理当前申请。");
    }

    private void Move(string color, int from, int to)
    {
        var choice = XiangqiRules.Legal(Board, color).SingleOrDefault(m => m.From == from && m.To == to)
            ?? throw new ArgumentException(XiangqiRules.Explain(Board, color, from, to));
        Play(color, choice);
    }

    private void Play(string color, LegalMove choice)
    {
        Positions.Add(XiangqiRules.Apply(Board, choice.From, choice.To));
        Moves.Add(new(color, choice.From, choice.To, choice.Notation, choice.Captured, choice.Check));
        Turn = Opposite(color);
        if (XiangqiRules.Legal(Board, Turn).Count == 0)
            Finish(color, Name(Turn) + (choice.Check ? "被将死" : "被困毙"));
    }

    internal XiangqiSnapshot Simulate(SceneContext context, int expectedRevision, IEnumerable<string> moves)
    {
        if (Revision != expectedRevision) throw new ArgumentException("棋局已变化，请按最新版本重新推演。");
        if (Phase != "playing" || Turn == null) throw new ArgumentException("当前没有进行中的对局。");
        RequireActive();
        if (ColorOf(context.Actor) != Turn) throw new ArgumentException("只有当前行棋方可以推演。");

        // 保留历史局面供重复判断，推演棋谱从第一着假设走法开始。
        var line = new XiangqiMatch { Phase = Phase, Revision = Revision, Turn = Turn, Positions = [.. Positions] };
        foreach (var notation in moves)
        {
            int ply = line.Moves.Count + 1;
            if (line.Turn is not string color) throw new ArgumentException($"推演已结束，不能继续第{ply}着。");
            var choice = XiangqiRules.Legal(line.Board, color).SingleOrDefault(m => m.Notation == notation)
                ?? throw new ArgumentException($"推演第{ply}着不合法，请使用{Name(color)}的合法中文记谱。");
            line.Play(color, choice);
        }
        return line.Snapshot(context.Generation);
    }

    private void Respond(string color, string reply)
    {
        var request = Request ?? throw new ArgumentException("当前没有待处理的申请。");
        if ((reply == "withdraw") != (request.Color == color))
            throw new ArgumentException("申请人只能撤回申请，对方才能同意或拒绝。");
        Request = null;
        var kind = request.Kind == "undo" ? "悔棋" : "求和";
        if (reply != "accept")
        {
            Notice = Name(color) + (reply == "withdraw" ? "撤回了" : "拒绝了") + kind + "申请";
            return;
        }
        if (request.Kind == "draw")
        {
            Finish("draw", "双方同意和棋");
            return;
        }
        Moves.RemoveRange(Moves.Count - request.UndoCount, request.UndoCount);
        Positions.RemoveRange(Positions.Count - request.UndoCount, request.UndoCount);
        Turn = request.Color;
        Notice = $"{Name(color)}同意悔棋，已撤销{request.UndoCount}着，轮到{Name(Turn)}重走";
    }

    private void Finish(string? result, string reason)
    {
        Phase = result == null ? "aborted" : "finished";
        Result = result;
        Reason = reason;
        Request = null;
        Turn = Notice = null;
    }

    internal bool Leave(Guid participant)
    {
        var color = ColorOf(participant);
        if (color == null || Phase is not ("setup" or "playing")) return false;
        if (Phase == "playing")
        {
            SeatedAgents.Remove(participant);
            Finish(null, Name(color) + "离场，本局中止，不计胜负");
        }
        else if (color == "red") Red = null;
        else Black = null;
        return true;
    }
}
