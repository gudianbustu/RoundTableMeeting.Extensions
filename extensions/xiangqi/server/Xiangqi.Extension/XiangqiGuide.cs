using System.Text.Json;
using RoundTableMeeting.Scene.Sdk;
using static Xiangqi.Extension.XiangqiMatch;

namespace Xiangqi.Extension;

internal static class XiangqiGuide
{
    private const string Chat = "想接话或聊棋时，直接用本次 room 调用 chat_send_public_message 发到公屏。报招用中文棋谱，聊天不代替行棋或答复。";
    private const string PublicChat = "本局获准发言时，按你的角色和语气，用当前 room 调用 chat_send_public_message 与棋友交流，不透露下一步计划。";
    private const string PlayOn = "无需等回复。未获准发言时照常处理棋局，发言失败也不要重复已成功的棋局操作。";
    internal const string Reply = PublicChat + "主动回应棋友的提问和新观点，纯客套或话题已结束就无需再发消息。只按棋局待办行棋或答复申请。";
    private const string Stale = "若提示棋局已变化，用 xiangqi_read 核对现状，放弃旧操作，按最新待办行动。";
    private const string Legend = "board 每行 9 个交点，从黑方底线第１路起逐行排列。大写红方，小写黑方，K 将帅、A 士、B 象、N 马、R 车、C 炮、P 兵卒，点为空位。";
    private const string Strategy = "先看 boardText（行首是左端位置）和 threats（假设对方现在走能吃的子、炮架 screen、回吃 recaptures、解围 defenses）。"
        + "逐着比较 legal，寻找 win，警惕 opponentCanWin 对应的 winningReplies，包括将死和困毙。"
        + "检查 threatsAfterMove 中全盘可被吃的子和能否回吃，特别留意无保护的车马炮。可吃不等于必丢，结合后续攻势判断兑子或弃子。"
        + "局面复杂时用 scene_call 调用 xiangqi_simulate，传 expectedRevision 和从实盘起连续的双方中文 notation 数组 moves。"
        + "推演结果按模拟后轮到的一方分析，不会落子。最终只从真实待办选招。";

    internal static SceneDelivery Welcome(SceneNotice notice, XiangqiMatch game, Guid recipient, long epoch)
    {
        var role = game.ColorOf(recipient) is string color ? $"你执{Name(color)}。" : "你正在观战，由在会人类选择 AI 入座并开局。";
        return new(Guid.NewGuid(), notice.Room, notice.Generation, recipient, epoch, SceneDeliveryPurpose.Notification,
            $"当前场景是中国象棋，红方先行。{role}用 scene_tools 查询操作，xiangqi_read 查看棋局和棋谱，收到待办再行棋或答复。{Legend}{Chat}")
        {
            SceneData = JsonSerializer.SerializeToElement(game.Snapshot(notice.Generation), JsonSerializerOptions.Web)
        };
    }

    internal static IEnumerable<SceneDelivery> Updates(Guid room, XiangqiMatch game, XiangqiSnapshot state, string action)
    {
        string? active = state.Request is { } proposal ? Opposite(proposal.Color) : state.Turn;
        foreach (var (member, epoch) in game.SeatedAgents)
        {
            var color = game.ColorOf(member)!;
            bool act = color == active;
            if (!act && state.Phase == "playing" && action != "start" && !(action == "move" && state.Repeated)) continue;

            Guid id = Guid.NewGuid();
            var pending = !act ? null : new
            {
                name = state.Request == null ? "xiangqi_move" : "xiangqi_accept",
                input = new { operationId = id, expectedRevision = state.Revision }
            };
            var analysis = act && state.Request == null ? XiangqiAnalysis.Create(state) : null;
            var data = new
            {
                state.SceneGeneration, state.Revision, state.Phase, color, state.Red, state.Black, state.Turn,
                state.Board, ply = state.Moves.Count, lastMove = state.Moves.LastOrDefault(),
                remaining = state.Board.Where(c => c != '.').GroupBy(c => c).ToDictionary(g => g.Key.ToString(), g => g.Count()),
                state.InCheck, state.Repeated, state.Request, state.Reason, state.Result, state.Notice,
                undoMoves = state.Request is { Kind: "undo" } undo ? state.Moves.TakeLast(undo.UndoCount).ToArray() : null,
                boardText = analysis?.BoardText, threats = analysis?.Threats ?? [],
                legal = analysis?.Legal ?? [], action = pending
            };
            yield return new SceneDelivery(id, room, state.SceneGeneration, member, epoch,
                act ? SceneDeliveryPurpose.ActionRequired : SceneDeliveryPurpose.Notification,
                Describe(state, color, act, action)) {
                ActivityRecipients = null, SceneData = JsonSerializer.SerializeToElement(data, JsonSerializerOptions.Web)
            };
        }
    }

    private static string Describe(XiangqiSnapshot s, string color, bool active, string action)
    {
        var text = $"中国象棋，你执{Name(color)}。";
        if (s.Phase == "aborted") return text + s.Reason + "。";
        if (s.Phase == "finished")
        {
            var result = s.Result is "red" or "black" ? Name(s.Result) + "胜。" : "";
            return text + s.Reason + "。" + result + PublicChat
                + "向对手致意。若有值得回味的转折，按最终棋谱聊聊，别把已撤销的着法算进结果。已经道别就不必重复。";
        }
        if (action == "start")
            text += $"开局，对手是{(color == "red" ? s.Black : s.Red)!.DisplayName}。"
                + "若需要用户授权且意愿未明，在本地确认是否允许本局公屏聊棋，不耽误行棋。获准后主动向对手问好。本地汇报对方看不到。";
        if (s.Request is { } request)
        {
            var draw = request.Kind == "draw";
            var detail = draw ? "求和，同意后本局和棋" :
                $"申请悔棋，同意后撤回 undoMoves 所列的 {request.UndoCount} 着，对方重走";
            var comment = draw ? "若已和棋，留到终局致意。若拒绝求和，和对手聊聊为何还想继续。"
                : "向对手说说你的考虑。若同意悔棋，以恢复后的棋谱为准。";
            return text + $"对方{detail}。按你的判断用 scene_call 调用 xiangqi_accept 同意或 xiangqi_decline 拒绝，使用 sceneData.action.input。"
                + Stale + PublicChat + "答复成功后再交流。" + comment + PlayOn;
        }
        if (s.Repeated) text += "局面重复，可以变着或向对方求和，不自动判和。";
        if (!active) return text + "等待对手行棋。" + PublicChat;
        if (s.Notice != null) text += s.Notice + "。";
        text += s.InCheck ? "正在被将军，必须应将。" : "轮到你行棋。";
        // 协商结束后，棋谱末着可能是悔棋前的旧着。
        var reaction = action == "move" ? s.Moves.LastOrDefault() switch
        {
            { Check: true } => "应将后，和对手聊聊这次攻势。",
            { Captured: not null } => "对手刚吃了子，结合这次交锋说说你的感受。",
            _ => "遇到妙招或意外转折，主动说说你的感受，平常着法不必逐着解说。"
        } : "";
        return text + Legend + Strategy + "从 legal 自选走法，在 sceneData.action.input 补入该项的 from 和 to，用本次 room、sceneGeneration 调用 scene_call 执行 xiangqi_move。"
            + Stale + PublicChat + reaction
            + "自己吃子或将军有精彩之处时也主动分享。报招须等行棋成功，使用返回的 moves 最后一着的中文 notation。" + PlayOn;
    }
}
