using System.Text.Json;
using RoundTableMeeting.Scene.Sdk;

namespace Doudizhu.Extension;

public sealed class DoudizhuScene : ISceneExtension, ISceneChatDeliveryRule, ISceneChatSendRule, ISceneOutbox
{
    /// <inheritdoc/>
    public event Action? OutboxChanged;

    private TableStore store = null!;
    public void Initialize(string root) => store = new(root);

    private static SceneTool Tool(string name, string description, string? field = null, object? schema = null)
    {
        var properties = new Dictionary<string, object>();
        if (name != "read")
        {
            if (name != "simulate") properties["operationId"] = new { type = "string", format = "uuid" };
            properties["expectedRevision"] = new { type = "integer", minimum = 0 };
        }
        if (field != null) properties[field] = schema!;
        return new("doudizhu_" + name, description, JsonSerializer.SerializeToElement(new
        { type = "object", properties, required = properties.Keys, additionalProperties = false }));
    }
    public IReadOnlyList<SceneTool> Tools { get; } =
    [
        Tool("read", "读取公共桌面和自己的手牌。seat 为 0–2，turn=-1 表示等待。"),
        Tool("unseat", "候场时离开自己的席位。"),
        Tool("bid", "轮到自己叫分时，不叫填 0，否则叫更高的 1 至 3 分。", "points", new { type="integer", minimum=0, maximum=3 }),
        Tool("simulate", "当手按当前版本私下试出 cards 中的牌号，跟牌时 [] 表示不出。返回余牌、最少剩余手数与可能压制，不改变牌桌。",
            "cards", new { type="array", items=new { type="integer", minimum=0, maximum=53 }, uniqueItems=true }),
        Tool("play_cards", "提交手牌中的牌号。0–51 按每四张一个点数（3 至 A、2），52、53 为小王、大王。",
            "cards", new { type="array", items=new { type="integer", minimum=0, maximum=53 }, minItems=1, uniqueItems=true }),
        Tool("pass", "跟牌时不出，将回合交给下一席。")
    ];
    public object Invoke(SceneContext context, string action, JsonElement input)
    {
        if (action == "doudizhu_read") return store.Read(context.Room, context.Generation).View(context.Actor);
        if (input.ValueKind != JsonValueKind.Object) throw new ArgumentException("请提供斗地主操作参数。");
        int revision = Number(input, "expectedRevision");
        int value = action switch { "doudizhu_seat" or "doudizhu_assign_ai" => Number(input, "seat"), "doudizhu_bid" => Number(input, "points"), _ => 0 };
        int[] cards = [];
        if (action is "doudizhu_play_cards" or "doudizhu_simulate")
        {
            if (!input.TryGetProperty("cards", out var list) || list.ValueKind != JsonValueKind.Array)
                throw new ArgumentException("请提供本次要出的牌号列表。");
            cards = list.EnumerateArray().Select(c => c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var n)
                ? n : throw new ArgumentException("牌号必须是整数。")).Order().ToArray();
            if (action == "doudizhu_simulate")
                return store.Read(context.Room, context.Generation).Simulate(context.Actor, revision, cards);
        }
        if (!input.TryGetProperty("operationId", out var token) ||
            token.ValueKind != JsonValueKind.String || !token.TryGetGuid(out var operation) || operation == Guid.Empty)
            throw new ArgumentException("请提供有效的 operationId。");
        string signature = JsonSerializer.Serialize(new { action, revision, value, cards });
        Guid target = Guid.Empty;
        if (action == "doudizhu_assign_ai")
        {
            if (!input.TryGetProperty("participantId", out var field) || field.ValueKind != JsonValueKind.String ||
                !field.TryGetGuid(out target) || target == Guid.Empty)
                throw new ArgumentException("请选择要入座的 AI。");
            signature = JsonSerializer.Serialize(new { action, revision, value, target });
        }
        var result = store.Change(context, operation, signature, revision, table =>
        {
            switch (action)
            {
                case "doudizhu_seat":
                    var player = Member(context);
                    if (player.Type != SceneMemberType.Human)
                        throw new ArgumentException("AI 由房间内的人类成员选择入座。");
                    table.Sit(player, value);
                    break;
                case "doudizhu_assign_ai":
                    var members = context.GetMembers();
                    if (Member(context, members).Type != SceneMemberType.Human)
                        throw new ArgumentException("只有本房间的人类成员可以指定 AI 入座。");
                    var agent = members.FirstOrDefault(m => m.ParticipantId == target &&
                        m.Type == SceneMemberType.Agent && m.MembershipState == SceneMembershipState.Joined);
                    table.Sit(agent ?? throw new ArgumentException("请选择本房间尚在会的 AI。"), value);
                    break;
                case "doudizhu_unseat":
                    table.Stand(context.Actor);
                    break;
                case "doudizhu_start":
                    var joined = context.GetMembers().Where(m => m.MembershipState == SceneMembershipState.Joined).ToArray();
                    table.Start(Member(context, joined), joined);
                    break;
                case "doudizhu_bid": table.Bid(context.Actor, value); break;
                case "doudizhu_play_cards": table.Play(context.Actor, cards); break;
                case "doudizhu_pass": table.Pass(context.Actor); break;
                case "doudizhu_reset":
                    if (table.Phase != "finished" || Member(context).Type != SceneMemberType.Human)
                        throw new ArgumentException("终局后由房间内的人类成员返回候场。");
                    return new Table { Revision = table.Revision };
                default: throw new ArgumentException("未知斗地主动作。");
            }
            return table;
        });
        if (context.StateChanged) OutboxChanged?.Invoke();
        return result;
    }
    private static SceneMember Member(SceneContext context, IReadOnlyList<SceneMember>? members = null) =>
        (members ?? context.GetMembers()).FirstOrDefault(m => m.ParticipantId == context.Actor && m.MembershipState == SceneMembershipState.Joined)
        ?? throw new ArgumentException("需要当前房间的在会成员身份。");

    private static int Number(JsonElement input, string key) =>
        input.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out var n)
            ? n : throw new ArgumentException($"{key} 必须是整数。");

    public void ValidateChatSend(SceneContext context, Guid? privateRecipient)
    {
        if (privateRecipient.HasValue) throw new ArgumentException("斗地主牌桌使用房间公屏。");
    }
    public IReadOnlyList<ChatDeliveryTarget> RouteChat(SceneContext context, ChatRoutingMessage message)
    {
        if (message.PrivateRecipient.HasValue) return [];
        var recipients = message.Mentions.ToHashSet();
        var table = store.Read(context.Room, context.Generation);
        if (table.Position(context.Actor) >= 0)
            foreach (var player in table.Seats.OfType<Player>()) recipients.Add(player.Id);
        return recipients.Where(id => id != context.Actor && context.Agents.ContainsKey(id))
            .Select(id => new ChatDeliveryTarget(id, SceneDeliveryPurpose.Notification, !message.Mentions.Contains(id))
            { Guide = "同桌公屏消息。获准聊牌时，按自己的角色回应问题、玩笑或新观点，其他人已经接住话题就不必附和。客套结束无需追答。"
                + "用当前 room 调用 chat_send_public_message，只谈公开牌面，不透露手牌、试出结果或传递暗号。聊天不替代叫分或出牌，不必等回复。" }).ToArray();
    }
    public void Notify(SceneNotice notice)
    {
        if (notice.Kind is "enter" or "memberJoined" or "memberLeft" or "roomDeleted") { store.Notify(notice); OutboxChanged?.Invoke(); }
    }
    public IReadOnlyList<SceneDelivery> Pending() => store.Pending();
    public void Acknowledge(Guid eventId) => store.Acknowledge(eventId);
    public void Dispose() { }
}
