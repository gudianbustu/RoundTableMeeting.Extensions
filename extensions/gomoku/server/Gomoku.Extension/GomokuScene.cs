using System.Text.Json;
using RoundTableMeeting.Scene.Sdk;

namespace Gomoku.Extension;

public sealed class GomokuScene : ISceneExtension, ISceneChatDeliveryRule, ISceneChatSendRule, ISceneOutbox
{
    /// <inheritdoc/>
    public event Action? OutboxChanged;

    private GameStore store = null!;
    public IReadOnlyList<SceneTool> Tools { get; } =
    [
        new("gomoku_read", "按需核对当前棋局、双方、棋步和版本。", JsonSerializer.SerializeToElement(new
        { type="object", properties=new {}, additionalProperties=false })),
        new("gomoku_simulate", "当手棋手从实盘开始，按 H8、I8、H9 等坐标交替试走。结果仅本人可见，不落子。", JsonSerializer.SerializeToElement(new
        {
            type="object", properties=new {
                expectedRevision=new { type="integer", minimum=0 },
                moves=new { type="array", items=new { type="string", pattern="^[A-O]([1-9]|1[0-5])$" } }
            }, required=new[] { "expectedRevision", "moves" }, additionalProperties=false
        })),
        new("gomoku_resign", "执棋者本人投降，立即结束当前对局，对手获胜。", JsonSerializer.SerializeToElement(new
        {
            type="object", properties=new { expectedRevision=new { type="integer", minimum=0 } },
            required=new[] { "expectedRevision" }, additionalProperties=false
        })),
        new("gomoku_move", "按当前版本落一子。左上为 (1,1)，向右 x 增大，向下 y 增大。", JsonSerializer.SerializeToElement(new
        {
            type="object", properties=new {
                operationId=new { type="string", format="uuid" }, expectedRevision=new { type="integer", minimum=0 },
                x=new { type="integer", minimum=1, maximum=15 }, y=new { type="integer", minimum=1, maximum=15 }
            }, required=new[] { "operationId","expectedRevision","x","y" }, additionalProperties=false
        }))
    ];

    public void Initialize(string root) => store = new GameStore(root);

    public void ValidateChatSend(SceneContext context, Guid? privateRecipient)
    {
        if (privateRecipient.HasValue) throw new ArgumentException("五子棋只支持公屏交流，请将消息发送到房间公屏。");
    }

    public IReadOnlyList<ChatDeliveryTarget> RouteChat(SceneContext context, ChatRoutingMessage message)
    {
        if (message.PrivateRecipient.HasValue) return [];

        var recipients = message.Mentions.ToHashSet();
        var game = store.Read(context.Room, context.Generation);
        var opponent = game.Black?.ParticipantId == context.Actor ? game.White
            : game.White?.ParticipantId == context.Actor ? game.Black : null;
        if (opponent != null && context.Agents.ContainsKey(opponent.ParticipantId))
            recipients.Add(opponent.ParticipantId);

        return recipients.Where(id => id != context.Actor && context.Agents.ContainsKey(id))
            .Select(id => new ChatDeliveryTarget(id, SceneDeliveryPurpose.Notification, !message.Mentions.Contains(id))
            {
                Guide = "本局获准发言时，用当前 room 调用 chat_send_public_message 主动回应提问、新观点和有趣的玩笑。只聊公开棋局，不透露私下推演或下一手。纯客套或话题已结束无需再回。接话不必等轮到自己，行棋也无需等回复。"
            }).ToArray();
    }

    public object Invoke(SceneContext context, string action, JsonElement input)
    {
        if (action == "gomoku_read") return GameSnapshot.From(store.Read(context.Room, context.Generation), context.Generation);
        if (action == "gomoku_simulate") return Simulate(context, input);
        var game = action switch
        {
            "gomoku_seat" => SeatPlayer(context, input),
            "gomoku_unseat" => LeaveSeat(context, input),
            "gomoku_start" => Start(context),
            "gomoku_reset" => Reset(context, Number(input,"expectedRevision")),
            "gomoku_resign" => Resign(context, Number(input,"expectedRevision")),
            "gomoku_move" => store.Move(context, Id(input,"operationId"), Number(input,"expectedRevision"), Number(input,"x"), Number(input,"y")),
            _ => throw new ArgumentException("未知五子棋动作。")
        };
        context.MarkStateChanged();
        OutboxChanged?.Invoke();
        return GameSnapshot.From(game, context.Generation);
    }

    private GameSnapshot Simulate(SceneContext context, JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty("moves", out var moves) ||
            moves.ValueKind != JsonValueKind.Array || moves.GetArrayLength() == 0)
            throw new ArgumentException("请提供要推演的坐标数组 moves。");
        int revision = Number(input, "expectedRevision");
        // Read 反序列化出独立副本。首手由实际调用者提交，之后按副本上的轮次交替试走。
        var game = store.Read(context.Room, context.Generation);
        Guid actor = context.Actor;
        int step = 0;
        foreach (var item in moves.EnumerateArray())
        {
            step++;
            if (game.Phase != "playing") throw new ArgumentException($"当前局面不能推演第 {step} 手。");
            string? label = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (label is not { Length: 2 or 3 } || label[0] is < 'A' or > 'O' || label[1] is < '1' or > '9' ||
                (label.Length == 3 && (label[1] != '1' || label[2] is < '0' or > '5')))
                throw new ArgumentException($"推演第 {step} 手应为 A1 到 O15 的交点。");
            try { game.Place(actor, revision, label[0] - 'A' + 1, int.Parse(label.AsSpan(1))); }
            catch (ArgumentException e) { throw new ArgumentException($"推演第 {step} 手 {label} 无效。{e.Message}", e); }
            if (game.CurrentPlayer() is Guid next) actor = next;
        }
        return GameSnapshot.From(game, context.Generation) with
        {
            Simulation = true,
            Analysis = game.Phase == "playing" ? GomokuAnalysis.From(game) : null
        };
    }

    private static Guid Id(JsonElement input, string name) =>
        input.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String &&
        field.TryGetGuid(out var id) && id != Guid.Empty ? id : throw new ArgumentException($"缺少有效的 {name}。");

    private static int Number(JsonElement input, string name) =>
        input.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.Number &&
        field.TryGetInt32(out var value) ? value : throw new ArgumentException($"{name} 必须是整数。");

    private static SceneMember[] MembersForSetup(SceneContext context)
    {
        var joined = context.GetMembers().Where(m => m.MembershipState == SceneMembershipState.Joined).ToArray();
        if (!joined.Any(m => m.ParticipantId == context.Actor && m.Type == SceneMemberType.Human))
            throw new ArgumentException("需要当前房间的人类参会者操作。");
        return joined;
    }

    private Game SeatPlayer(SceneContext context, JsonElement input)
    {
        var id = Id(input,"participantId");
        var color = input.TryGetProperty("color", out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        if (color is not ("black" or "white")) throw new ArgumentException("请选择黑方或白方。");
        return store.Change(context.Room, context.Generation, (game, _, _) =>
        {
            var joined = MembersForSetup(context);
            if (game.Phase != "setup") throw new ArgumentException("开局后棋位已锁定。");
            var member = joined.SingleOrDefault(m => m.ParticipantId == id);
            if (member == null || (id != context.Actor && member.Type != SceneMemberType.Agent))
                throw new ArgumentException("只能选择自己或在会 AI。");
            if ((color == "black" ? game.Black : game.White) != null) throw new ArgumentException("该棋位已有人。");
            if (game.Black?.ParticipantId == id || game.White?.ParticipantId == id) throw new ArgumentException("该成员已经入场。");
            var seat = new Seat(id, member.DisplayName);
            if (color == "black") game.Black = seat;
            else game.White = seat;
            return true;
        });
    }

    private Game LeaveSeat(SceneContext context, JsonElement input)
    {
        var player = Id(input, "participantId");
        var revision = Number(input, "expectedRevision");
        return store.Change(context.Room, context.Generation, (game, _, _) =>
        {
            var members = MembersForSetup(context);
            if (game.Phase != "setup") throw new ArgumentException("开局后棋位已锁定。");
            if (game.Revision != revision) throw new ArgumentException("棋位已变化，请重新选择。");
            if (player != context.Actor && !members.Any(m => m.ParticipantId == player && m.Type == SceneMemberType.Agent))
                throw new ArgumentException("只能退出自己的棋位或移出在会 AI。");
            if (game.Black?.ParticipantId == player) game.Black = null;
            else if (game.White?.ParticipantId == player) game.White = null;
            else throw new ArgumentException("该成员未入座。");
            return true;
        });
    }

    private Game Start(SceneContext context) => store.Change(context.Room, context.Generation, (game, _, _) =>
    {
        var members = MembersForSetup(context);
        if (game.Phase != "setup") return false;
        if (!members.Any(m => m.ParticipantId == game.Black?.ParticipantId) ||
            !members.Any(m => m.ParticipantId == game.White?.ParticipantId))
            throw new ArgumentException("双方均须入场。");
        game.Phase = "playing";
        game.Turn = "black";
        return true;
    }, context.Agents);

    private Game Resign(SceneContext context, int revision) => store.Change(context.Room, context.Generation, (game, db, tx) =>
    {
        if (game.Phase != "playing" || game.Revision != revision)
            throw new ArgumentException("只能在当前对局中投降，请刷新棋局。");
        if (game.Black?.ParticipantId == context.Actor) game.Resigned = "black";
        else if (game.White?.ParticipantId == context.Actor) game.Resigned = "white";
        else throw new ArgumentException("只有本局棋手可以投降。");
        game.Result = game.Resigned == "black" ? "white" : "black";
        game.Phase = "finished";
        game.Turn = null;
        using var clear = GameStore.Command(db, tx,
            "DELETE FROM game_events WHERE room=$r AND generation=$g AND actionable=1",
            ("$r",context.Room), ("$g",context.Generation));
        clear.ExecuteNonQuery();
        return true;
    }, context.Agents);

    private Game Reset(SceneContext context, int revision) => store.Change(context.Room, context.Generation, (game, db, tx) =>
    {
        MembersForSetup(context);
        if (game.Phase != "finished" || game.Revision != revision)
            throw new ArgumentException("只能从当前终局返回开局，请刷新棋局。");
        using var clear = GameStore.Command(db, tx,
            "DELETE FROM moves WHERE room=$r AND generation=$g; DELETE FROM game_events WHERE room=$r AND generation=$g AND actionable=1",
            ("$r",context.Room), ("$g",context.Generation));
        clear.ExecuteNonQuery();
        game.Phase = "setup";
        game.Black = game.White = null;
        game.Turn = game.Result = game.Resigned = null;
        game.Moves.Clear();
        game.Lines.Clear();
        return true;
    });

    public void Notify(SceneNotice notice)
    {
        if (notice.Kind is "enter" or "memberJoined") { store.Welcome(notice); OutboxChanged?.Invoke(); }
        if (notice.Kind == "roomDeleted") store.DeleteRoom(notice.Room);
        if (notice.Kind == "memberLeft" && notice.Member is Guid member)
            store.Change(notice.Room, notice.Generation, (game, _, _) =>
            {
                if (game.Phase != "setup") return false;
                if (game.Black?.ParticipantId == member) game.Black = null;
                else if (game.White?.ParticipantId == member) game.White = null;
                else return false;
                return true;
            });
    }

    public IReadOnlyList<SceneDelivery> Pending() => store.Pending();
    public void Acknowledge(Guid eventId) => store.Acknowledge(eventId);
    public void Dispose() { }
}
