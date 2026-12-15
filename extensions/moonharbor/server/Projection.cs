using System.Text.Json;
using Moonharbor.Puzzle;
using Moonharbor.State;
using RoundTableMeeting.Scene.Sdk;

namespace Moonharbor;

/// <summary>按操作者投影：公开信息对所有人相同，私密线索只投影给持有人，真相只在揭晓后出现。</summary>
public static class Projection
{
    public static JsonElement Build(SceneContext context, RoomState state)
    {
        var round = state.Round;
        var phase = PhaseOf(state);
        var members = context.GetMembers();
        var me = members.FirstOrDefault(m => m.ParticipantId == context.Actor);
        var joined = me is { MembershipState: SceneMembershipState.Joined };
        var formal = round?.Members.Any(m => m.ParticipantId == context.Actor) == true;
        var role = !joined ? "left" : phase == "lobby" ? "member" : formal ? "formal" : "observer";
        var myClues = joined && phase == RoundState.Playing
            ? round!.Clues.Where(c => c.Holder == context.Actor.ToString("D")).Select(c => ClueView(round, c)).ToList()
            : new List<object>();
        return JsonUtil.ToElement(new
        {
            you = new
            {
                participantId = context.Actor,
                displayName = me?.DisplayName ?? "",
                type = me?.Type == SceneMemberType.Agent ? "agent" : "human",
                isCreator = context.IsCreator,
                membershipState = joined ? "joined" : "left",
                role,
                clueCount = myClues.Count,
                canStart = joined && context.IsCreator && phase != RoundState.Playing,
                canEdit = joined && phase == RoundState.Playing,
                canSubmit = joined && phase == RoundState.Playing && formal
            },
            phase,
            roundId = round?.Id,
            ships = round?.Ships.Select(s => new { s.Id, s.Name }).ToList(),
            board = round is null ? null : BoardView(round),
            members = members.Select(m => new
            {
                participantId = m.ParticipantId,
                m.DisplayName,
                type = m.Type == SceneMemberType.Agent ? "agent" : "human",
                membershipState = m.MembershipState == SceneMembershipState.Joined ? "joined" : "left",
                role = m.MembershipState != SceneMembershipState.Joined ? "left"
                    : phase == "lobby" ? "member"
                    : round!.Members.Any(r => r.ParticipantId == m.ParticipantId) ? "formal" : "observer",
                clueCount = round?.Members.Where(r => r.ParticipantId == m.ParticipantId).Select(r => r.ClueCount).FirstOrDefault() ?? 0
            }).ToList(),
            clues = myClues,
            review = phase == RoundState.Revealed ? Review(round!) : null,
            next = NextText(phase, role, context.IsCreator)
        });
    }

    public static string PhaseOf(RoomState state) =>
        state.Round is null ? "lobby" : state.Round.Phase == RoundState.Revealed ? RoundState.Revealed : RoundState.Playing;

    public static string NextText(string phase, string role, bool isCreator) => phase switch
    {
        RoundState.Playing when role == "formal" => "查看「我的线索」，在公屏讨论并调整调度板；全队确认后提交，一局只能提交一次。",
        RoundState.Playing when role == "observer" => "你是本局见习：可以查看调度板、讨论并调整，但不能提交；下一局开始后你会获得线索。",
        RoundState.Playing => "你已离会，重新加入后可以继续本局。",
        RoundState.Revealed => isCreator ? "本局已揭晓。查看逐条复盘后，可以开始下一局。" : "本局已揭晓。查看复盘，等待房主开始下一局。",
        _ => isCreator ? "你是房主：点击「开始新局」，程序会重新出题并把私密线索分给当前在会成员。" : "等待房主开始新局。"
    };

    public static object BoardView(RoundState round) => new
    {
        order = round.Board.Order,
        version = round.Board.Version,
        lastEditor = round.Board.LastEditorId is Guid id ? new { participantId = id, displayName = round.Board.LastEditorName } : null,
        lastEditAt = round.Board.LastEditAt
    };

    public static object ClueView(RoundState round, ClueState c) => new
    {
        c.Id,
        c.Text,
        c.Kind,
        a = new { id = c.A, name = round.Name(c.A) },
        b = new { id = c.B, name = round.Name(c.B) }
    };

    public static object Review(RoundState round) => new
    {
        roundId = round.Id,
        round.Submission!.Correct,
        submittedBy = new { participantId = round.Submission.By, displayName = round.Submission.ByName },
        submittedAt = round.Submission.At,
        submitted = round.Submission.Order.Select(round.Name).ToList(),
        truth = round.Truth.Select(round.Name).ToList(),
        submittedIds = round.Submission.Order,
        truthIds = round.Truth,
        checks = round.Submission.Checks.Select(k => new
        {
            k.ClueId,
            k.Text,
            k.Kind,
            holder = new { participantId = k.Holder, displayName = k.HolderName },
            k.Satisfied
        }).ToList()
    };

    public static ClueKind ParseKind(string kind) => kind switch
    {
        "immediately_after" => ClueKind.ImmediatelyAfter,
        "before" => ClueKind.Before,
        "after" => ClueKind.After,
        _ => throw new ArgumentException($"invalid_input: 未知线索类型 {kind}。")
    };
}
