using System.Text.Json;
using RoundTableMeeting.Scene.Sdk;

namespace Xiangqi.Extension;

internal sealed record XiangqiCommand(string Name, Guid OperationId, int ExpectedRevision,
    string? Color = null, Guid? ParticipantId = null, int From = 0, int To = 0)
{
    internal static XiangqiCommand Parse(string action, JsonElement input)
    {
        if (!action.StartsWith("xiangqi_", StringComparison.Ordinal) || input.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("请提交中国象棋操作及其参数。");
        Guid Id(string key) => input.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String &&
            v.TryGetGuid(out var id) && id != Guid.Empty ? id : throw new ArgumentException($"缺少有效的 {key}。");
        int Number(string key) => input.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number &&
            v.TryGetInt32(out var n) ? n : throw new ArgumentException($"{key} 必须为整数。");

        var name = action["xiangqi_".Length..];
        var command = new XiangqiCommand(name, Id("operationId"), Number("expectedRevision"));
        if (name == "move") return command with { From = Number("from"), To = Number("to") };
        if (name is "seat" or "unseat")
        {
            if (!input.TryGetProperty("color", out var color) || color.ValueKind != JsonValueKind.String ||
                color.GetString() is not ("red" or "black")) throw new ArgumentException("请选择红方或黑方。");
            return command with { Color = color.GetString(), ParticipantId = name == "seat" ? Id("participantId") : null };
        }
        return command;
    }
}

public sealed class XiangqiScene : ISceneExtension, ISceneChatDeliveryRule, ISceneChatSendRule, ISceneWebEventSource
{
    private XiangqiStore store = null!;
    public event Action? OutboxChanged;
    public void Initialize(string root) => store = new(root);
    public void Dispose() { }

    public IReadOnlyList<SceneTool> Tools { get; } =
    [
        Tool("read", "查看当前棋盘、棋谱、待处理申请、合法走法和 revision。"),
        Tool("simulate", "当前行棋方按中文记谱私下推演连续着法。返回模拟盘面、棋谱和下一方战术后果，不落子、不通知对手。"),
        Tool("move", "按本次 legal 中选定走法的 from 和 to 行棋。"),
        Tool("undo", "请求回到自己上一着之前，同时撤销对方已有的应手。"),
        Tool("draw", "向对手求和，等待对手明确同意。"),
        Tool("accept", "同意对手当前的悔棋或求和申请。"),
        Tool("decline", "拒绝对手当前的悔棋或求和申请。"),
        Tool("withdraw", "撤回自己提出的申请，按原轮次继续。"),
        Tool("resign", "本人确认认输，对手立即获胜。")
    ];

    private static SceneTool Tool(string name, string description)
    {
        var fields = new Dictionary<string, object>();
        if (name != "read")
        {
            if (name != "simulate")
                fields["operationId"] = new { type = "string", format = "uuid", description = "每次新操作使用新 UUID，重试复用。" };
            fields["expectedRevision"] = new { type = "integer", minimum = 0 };
        }
        if (name == "simulate") fields["moves"] = new
        {
            type = "array", items = new { type = "string" },
            description = "从当前局面开始，依次使用双方合法着法的 notation，例如 [\"炮二平五\",\"马８进７\",\"炮五进四\"]。"
        };
        if (name == "move") fields["from"] = fields["to"] = new { type = "integer", minimum = 0, maximum = 89 };
        return new("xiangqi_" + name, description, JsonSerializer.SerializeToElement(new
        {
            type = "object", properties = fields, required = fields.Keys, additionalProperties = false
        }));
    }

    public object Invoke(SceneContext context, string action, JsonElement input)
    {
        if (action == "xiangqi_simulate") return Simulate(context, input);
        if (action == "xiangqi_read")
        {
            var game = store.Read(context);
            if (game.Red != null || game.Black != null) game.RefreshNames(context.GetMembers());
            return game.Snapshot(context.Generation);
        }
        var snapshot = store.Execute(context, XiangqiCommand.Parse(action, input), out var changed);
        if (changed)
        {
            context.MarkStateChanged();
            OutboxChanged?.Invoke();
        }
        return snapshot;
    }

    private object Simulate(SceneContext context, JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object ||
            !input.TryGetProperty("expectedRevision", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var revision)) throw new ArgumentException("请提供当前棋局版本 expectedRevision。");
        if (!input.TryGetProperty("moves", out var moves) || moves.ValueKind != JsonValueKind.Array ||
            moves.GetArrayLength() == 0) throw new ArgumentException("请提供要推演的中文着法数组 moves。");
        var line = moves.EnumerateArray().Select((item, i) => item.ValueKind == JsonValueKind.String
            ? item.GetString()! : throw new ArgumentException($"推演第{i + 1}着必须是中文记谱。"));
        var state = store.Read(context).Simulate(context, revision, line);
        var analysis = XiangqiAnalysis.Create(state);
        return new
        {
            simulation = true, state.SceneGeneration, state.Revision, state.Phase, state.Turn,
            state.Board, analysis.BoardText, state.Moves, state.InCheck, state.Repeated,
            state.Result, state.Reason, analysis.Threats, analysis.Legal
        };
    }

    public void Notify(SceneNotice notice)
    {
        if (notice.Kind is not ("roomDeleted" or "memberLeft" or "memberJoined" or "enter")) return;
        store.Notify(notice);
        OutboxChanged?.Invoke();
    }

    public IReadOnlyList<SceneDelivery> Pending() => store.Pending();
    public IReadOnlyList<SceneWebEvent> PendingWebEvents() => store.PendingWebEvents();
    public void Acknowledge(Guid eventId) => store.Acknowledge(eventId);

    public void ValidateChatSend(SceneContext context, Guid? privateRecipient)
    {
        if (privateRecipient.HasValue) throw new ArgumentException("中国象棋只支持房间公屏交流。");
    }

    public IReadOnlyList<ChatDeliveryTarget> RouteChat(SceneContext context, ChatRoutingMessage message)
    {
        if (message.PrivateRecipient.HasValue) return [];
        var game = store.Read(context);
        var recipients = message.Mentions.ToHashSet();
        if (game.ColorOf(context.Actor) is string color &&
            game.Player(XiangqiMatch.Opposite(color)) is Seat other) recipients.Add(other.ParticipantId);
        return recipients.Where(id => id != context.Actor && context.Agents.ContainsKey(id))
            .Select(id => new ChatDeliveryTarget(id, SceneDeliveryPurpose.Notification, !message.Mentions.Contains(id))
            {
                Guide = XiangqiGuide.Reply
            }).ToArray();
    }
}
