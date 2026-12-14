using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RoundTableMeeting.Scene.Sdk;

namespace Soup.Extension;

public sealed class SoupScene : ISceneExtension, ISceneOutbox, ISceneChatDeliveryRule, ISceneChatSendRule
{
    private SoupStore store = null!;
    public event Action? OutboxChanged;
    public void Initialize(string root) => store = new SoupStore(root);
    public void Dispose() { }
    public IReadOnlyList<SceneDelivery> Pending() => store.Pending();
    public void Acknowledge(Guid eventId) => store.Remove(eventId);

    private static SceneTool Tool(string name, string description, params string[] fields)
    {
        var properties = new Dictionary<string, object>();
        var required = new List<string>();
        if (name is not ("state" or "clues")) fields = ["roundId","operationId",..fields];
        foreach (var field in fields)
        {
            string key = field.TrimEnd('?');
            if (field == key) required.Add(key);
            properties[key] = key switch
            {
                "question" or "guess" => new { type = "integer", minimum = 1 },
                "roundId" or "operationId" or "turnId" => new { type = "string", format = "uuid" },
                "answer" => new { type = "string", @enum = new[] { "是","否","无关","改问" } },
                "verdict" => new { type = "string", @enum = new[] { "成立","继续推理" } },
                _ => new { type = "string" }
            };
        }
        return new("soup_" + name, description, JsonSerializer.SerializeToElement(
            new { type = "object", properties, required, additionalProperties = false }));
    }

    public IReadOnlyList<SceneTool> Tools { get; } =
    [
        Tool("state","读取本人视图。actions 是可用动作后缀。写入携带 roundId、新 UUID operationId，轮次动作带 turnId。"),
        Tool("clues","只读本局公开问答、关联猜想和历史裁定。传 text 查找同文问题，不传则核对当前待答题。题号从 1 起。","roundId","text?"),
        Tool("host","担任主持人，需私下准备题目。"),
        Tool("join","候场时加入推理。"),
        Tool("leave","退出候场席位。"),
        Tool("prepare","私下保存标题、汤面和汤底。","title","story","truth"),
        Tool("start","题目和玩家就绪后开局。","turnId"),
        Tool("ask","提出可用是否回答的问题。","turnId","text"),
        Tool("pass","跳过当前轮次。","turnId"),
        Tool("solve","提交完整推理。","turnId","text"),
        Tool("answer","裁定当前问题，改问时必须给出 reason。","turnId","answer","reason?"),
        Tool("judge","判定当前推理，继续推理时必须给出 feedback。","turnId","verdict","feedback?"),
        Tool("guess","在共享线索板添加待验证猜想。","text"),
        Tool("pin","选取是或否的题号上板，可关联猜想序号，均从 1 起。","question","guess?"),
        Tool("reveal","主动结束并公开汤底。","turnId"),
        Tool("reset","返回候场开启新局。")
    ];

    public object Invoke(SceneContext context, string action, JsonElement input)
    {
        var actor = context.Actor;
        if (action == "soup_state")
            return store.Change(context.Room, context.Generation, g => g, read:true).View(actor);
        if (input.ValueKind != JsonValueKind.Object || !Tools.Any(t => t.Name == action))
            throw new ArgumentException("无效的海龟汤动作。");
        if (action == "soup_clues")
        {
            var roundId = Fields.Id(input, "roundId");
            var draft = input.TryGetProperty("text", out _) ? Fields.Text(input, "text") : null;
            var game = store.Read(context.Room, context.Generation);
            if (game == null || game.Id != roundId) throw new ArgumentException("本局已结束，请刷新。");
            return SoupClues.Build(game.Id, game.Revision, game.Questions, game.Guesses, game.Pins, draft);
        }
        var request = Fields.Id(input, "operationId");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(action + input.GetRawText())));
        var result = store.Change(context.Room, context.Generation, game =>
        {
            if (Fields.Id(input, "roundId") != game.Id) throw new ArgumentException("本局已结束，请刷新。");
            game.Agents = new(context.Agents);
            return game.Apply(actor, action[5..], input);
        }, actor, request, hash);
        context.MarkStateChanged();
        OutboxChanged?.Invoke();
        return result.View(actor);
    }

    public void Notify(SceneNotice notice)
    {
        if (notice.Kind == "roomDeleted") { store.Remove(notice.Room, true); return; }
        if (notice.Kind is not ("enter" or "memberJoined" or "memberLeft")) return;
        store.Change(notice.Room, notice.Generation, game =>
        {
            var responsible = game.Responsible;
            if (notice.Kind == "memberLeft" && notice.Member is Guid actor)
            {
                game.Agents.Remove(actor);
                game.Depart(actor);
            }
            else
            {
                foreach (var (id, epoch) in notice.Agents) game.Agents[id] = epoch;
                if (notice.Member is Guid member) game.Return(member);
            }
            if (responsible != game.Responsible) game.Turn = Guid.NewGuid();
            return game;
        });
        OutboxChanged?.Invoke();
    }

    public void ValidateChatSend(SceneContext context, Guid? privateRecipient)
    {
        if (privateRecipient.HasValue) throw new ArgumentException("海龟汤场景仅支持公屏讨论。");
    }

    public IReadOnlyList<ChatDeliveryTarget> RouteChat(SceneContext context, ChatRoutingMessage message)
    {
        if (message.PrivateRecipient.HasValue) return [];
        var game = store.Read(context.Room, context.Generation);
        var recipients = message.Mentions.ToHashSet();
        if (game != null && game.Phase != "setup" &&
            (game.Players.Contains(context.Actor) || game.Phase == "finished" && game.Host == context.Actor))
        {
            recipients.UnionWith(game.Players);
            if (game.Phase == "finished" && game.Host is Guid host && !game.Absent) recipients.Add(host);
        }
        var agents = context.Agents;
        return recipients.Where(id => id != context.Actor && agents.ContainsKey(id))
            .Select(id => new ChatDeliveryTarget(id, SceneDeliveryPurpose.Notification, !message.Mentions.Contains(id))
            { Guide = ChatGuide(game, id) }).ToArray();
    }

    private static string ChatGuide(SoupRound? game, Guid recipient)
    {
        if (game == null || game.Phase == "setup")
            return "公屏点名。用 soup_state 核对可用动作。受邀时可加入或主持，勿泄露题目。";
        var role = game.Phase == "finished" ? "按已揭晓的公开内容复盘。" :
            game.Host == recipient ? "你是主持人，只解释流程，不暗示猜想对错，正式裁定按待办提交。" :
            game.Players.Contains(recipient) ? "你是玩家，可引用公开题号回应新观点、修正猜想或邀请同伴验证。" :
            "你正在旁观，回应点名即可，不抢答。";
        return $"海龟汤 {game.Id} 公屏讨论。先用 soup_state 核对局号和角色，过期则忽略。{role}"
            + "获准发言时用当前 room 调用 chat_send_public_message。只谈已公开内容，不透露未采纳推理或私有反馈。"
            + "无需等待行动轮次，客套、重复或话题结束就不再接话。聊天不推进轮次。";
    }
}
