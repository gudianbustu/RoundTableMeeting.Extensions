using System.Text.Json;
using Moonharbor.Puzzle;
using Moonharbor.State;
using RoundTableMeeting.Scene.Sdk;

namespace Moonharbor;

/// <summary>月港调度室：程序出题、保管真相、校验与揭晓；讨论与决策全部由成员自己完成。</summary>
public sealed class MoonharborScene : ISceneExtension, ISceneWebEventSource, ISceneChatDeliveryRule
{
    public const string ChangedEvent = "moonharbor.changed";

    private StateStore _store = StateStore.Empty;

    public void Initialize(string root) => _store = new StateStore(Path.Combine(root, "data"));

    public IReadOnlyList<SceneTool> Tools { get; } =
    [
        new("state",
            "读取月港调度台当前局面：阶段、靠港序列调度板、成员名单，以及只属于你的私密线索（其他人看不到）。进行中不会返回答案；揭晓后返回逐条复盘。",
            JsonUtil.Schema("无需参数。", new { }, [])),
        new("start_round",
            "在会房主开始新一局：程序重新出题，并把私密线索分给当前在会成员。上一局揭晓后才能开始。必须传 expectedRoundId 绑定你在 state 看到的局号：首次开局传 0，之后传上一局揭晓时的 roundId；局号过期会被拒绝。requestId 用新的 UUID，同一局内重试复用同一 requestId 与 expectedRoundId；请求号在同房间同代次内跨动作共用，用于不同动作/输入/主体或改填新局号会被拒绝。跨局或延迟抵达的旧开局请求会被拒绝，不会返回旧局私密线索。",
            JsonUtil.Schema("开始新局。", new
            {
                expectedRoundId = JsonUtil.Int("读取 state 时看到的局号；首次开局为 0，上一局结束后为上一局 roundId"),
                requestId = JsonUtil.Str("本次请求的 UUID，重试复用", "uuid")
            }, ["expectedRoundId", "requestId"])),
        new("board_set",
            "整体设置调度板的靠港序列。roundId 和 expectedVersion 填读取 state 时得到的 roundId 与 board.version；order 必须包含全部飞船 id 且各一次。版本过期会被拒绝，请重新读取。是否调整由你自己决定。",
            JsonUtil.Schema("整体替换调度板。", new
            {
                roundId = JsonUtil.Int("读取时的 roundId"),
                expectedVersion = JsonUtil.Int("读取时的 board.version"),
                order = JsonUtil.Arr("全部飞船 id 的新顺序"),
                requestId = JsonUtil.Str("本次请求的 UUID，重试复用", "uuid")
            }, ["roundId", "expectedVersion", "order", "requestId"])),
        new("board_move",
            "移动一艘飞船：必须且只能传 direction（up 前移一位或 down 后移一位）或 toPosition（目标位置，从 1 起）之一；同时传或都不传会被拒绝。roundId、expectedVersion 填读取 state 时的值。版本过期会被拒绝，请重新读取。",
            JsonUtil.Schema("移动一艘飞船。", new
            {
                roundId = JsonUtil.Int("读取时的 roundId"),
                expectedVersion = JsonUtil.Int("读取时的 board.version"),
                shipId = JsonUtil.Int("要移动的飞船 id"),
                direction = JsonUtil.Str("up 或 down；与 toPosition 必须且只能传一个"),
                toPosition = JsonUtil.Int("目标位置，从 1 起；与 direction 必须且只能传一个"),
                requestId = JsonUtil.Str("本次请求的 UUID，重试复用", "uuid")
            }, ["roundId", "expectedVersion", "shipId", "requestId"])),
        new("submit",
            "把当前调度板作为全队的最终靠港序列提交，一局只能提交一次，提交后立即揭晓并给出逐条复盘。只有开局时在会、持有本局线索的成员可以提交。提交前不会有任何正确性提示，请先在公屏讨论确认。roundId 与 expectedVersion 填读取 state 时的值。",
            JsonUtil.Schema("提交本局答案。", new
            {
                roundId = JsonUtil.Int("读取时的 roundId"),
                expectedVersion = JsonUtil.Int("读取时的 board.version"),
                requestId = JsonUtil.Str("本次请求的 UUID，重试复用", "uuid")
            }, ["roundId", "expectedVersion", "requestId"]))
    ];

    public object Invoke(SceneContext context, string action, JsonElement input) => action switch
    {
        "state" => _store.WithLock(context.Room, context.Generation, state => Projection.Build(context, state), save: false),
        "start_round" => Mutate(context, state => StartRound(context, state, input)),
        "board_set" => Mutate(context, state => EditBoard(context, state, input, set: true)),
        "board_move" => Mutate(context, state => EditBoard(context, state, input, set: false)),
        "submit" => Mutate(context, state => Submit(context, state, input)),
        _ => throw new ArgumentException($"unknown_action: 未知的场景操作 {action}。")
    };

    public void Notify(SceneNotice notice)
    {
        switch (notice.Kind)
        {
            case "enter":
                _store.WithLock(notice.Room, notice.Generation, state =>
                {
                    if (state.Entered) return false;
                    state.Entered = true;
                    foreach (var (agent, epoch) in notice.Agents)
                        Deliver(state, agent, epoch, "你已进入月港调度室。用 state 读取当前局面；新局开始、调度板更新、揭晓和公屏发言都会提醒你。");
                    return true;
                }, commitWhen: changed => changed);
                NotifyOutbox(notice.Room, notice.Generation);
                break;
            case "memberJoined":
                if (notice.Member is Guid member && notice.Agents.TryGetValue(member, out var joinEpoch))
                {
                    _store.WithLock(notice.Room, notice.Generation, state =>
                    {
                        if (!state.GuidedJoins.Add($"{member:N}:{joinEpoch}")) return false;
                        var round = state.Round;
                        var text = round?.Phase == RoundState.Playing
                            ? round.Members.Any(m => m.ParticipantId == member)
                                ? $"你重新回到了第 {round.Id} 局，原有线索仍属于你，用 state 读取后继续。"
                                : $"你以见习身份加入第 {round.Id} 局：本局没有你的线索，可以查看调度板、在公屏讨论并调整调度板，但不能提交；下一局你将获得线索。"
                            : round?.Phase == RoundState.Revealed
                                ? "本局已揭晓。用 state 查看复盘；房主开始下一局后你将获得线索。"
                                : "你已加入月港调度室，等待房主开局。用 state 了解当前局面。";
                        Deliver(state, member, joinEpoch, text);
                        return true;
                    }, commitWhen: changed => changed);
                    NotifyOutbox(notice.Room, notice.Generation);
                }
                break;
            case "memberLeft":
            case "exit":
            case "agent.activity":
                break;
            case "roomDeleted":
                _store.DeleteRoom(notice.Room);
                break;
        }
    }

    public IReadOnlyList<ChatDeliveryTarget> RouteChat(SceneContext context, ChatRoutingMessage message)
    {
        var targets = new List<ChatDeliveryTarget>();
        var joined = context.GetMembers()
            .Where(m => m.MembershipState == SceneMembershipState.Joined && m.ParticipantId != context.Actor)
            .Select(m => m.ParticipantId)
            .ToHashSet();
        if (message.PrivateRecipient is Guid peer)
        {
            if (context.Agents.ContainsKey(peer) && joined.Contains(peer))
                targets.Add(new ChatDeliveryTarget(peer, SceneDeliveryPurpose.Notification, false) { Guide = "收到一条私聊消息。用 chat_history（peer 为对方）读取后自行决定如何回应。" });
            return targets;
        }

        foreach (var (agent, _) in context.Agents)
        {
            if (!joined.Contains(agent)) continue;
            var addressed = message.GroupMention || message.Mentions.Contains(agent);
            if (!addressed && !message.FreeDiscussion) continue;
            targets.Add(addressed
                ? new ChatDeliveryTarget(agent, SceneDeliveryPurpose.Notification, false) { Guide = "公屏有人点名你。用 chat_history 读取后自行决定如何回应。" }
                : new ChatDeliveryTarget(agent, SceneDeliveryPurpose.Notification, true) { Guide = "公屏有新发言。可用 chat_history 读取，是否回应由你决定。" });
        }
        return targets;
    }

    public event Action? OutboxChanged;

    public IReadOnlyList<SceneDelivery> Pending() => _store.PendingDeliveries();

    public IReadOnlyList<SceneWebEvent> PendingWebEvents() => _store.PendingWebEvents();

    public void Acknowledge(Guid eventId) => _store.Acknowledge(eventId);

    public void Dispose() { }

    private sealed record SceneOutcome(JsonElement Result, bool Changed);

    /// <summary>写入在隔离候选落盘成功后发布内存；随后才标记状态变化并通知发件箱。</summary>
    private JsonElement Mutate(SceneContext context, Func<RoomState, SceneOutcome> body)
    {
        var outcome = _store.WithLock(context.Room, context.Generation, state => body(state), save: true, commitWhen: result => result.Changed);
        if (outcome.Changed) context.MarkStateChanged();
        NotifyOutbox(context.Room, context.Generation);
        return outcome.Result;
    }

    private void NotifyOutbox(Guid room, Guid generation)
    {
        if (_store.TakePendingNotify(room, generation)) OutboxChanged?.Invoke();
    }

    private SceneOutcome StartRound(SceneContext context, RoomState state, JsonElement input)
    {
        // 先核实操作者是在会且由宿主确认的房主，再处理输入与幂等重放。
        var actor = context.GetMembers().FirstOrDefault(m => m.ParticipantId == context.Actor);
        if (!context.IsCreator || actor is null || actor.MembershipState != SceneMembershipState.Joined)
            throw new ArgumentException("not_creator: 只有在会且经宿主确认为房主的成员可以开始新局。");

        var requestId = JsonUtil.RequireGuid(input, "requestId").ToString("N");
        var expectedRoundId = JsonUtil.RequireInt(input, "expectedRoundId");
        if (expectedRoundId < 0)
            throw new ArgumentException("invalid_input: 参数 expectedRoundId 不能为负数。");
        const string action = "start_round";
        var fingerprint = $"{action}:{expectedRoundId}";
        var currentRoundId = state.Round?.Id ?? 0;

        if (state.Requests.TryGetValue(requestId, out var replay))
        {
            EnsureReuse(replay, context.Actor, action, fingerprint);
            if (state.Round is null || state.Round.Id != replay.RoundId)
                throw new ArgumentException("stale_round: 该开局请求属于旧局，不能重放旧局私密线索；请重新读取当前局面后再开局。");
            if (string.IsNullOrEmpty(replay.ResultJson))
                throw new InvalidDataException("当前局开局请求结果缺失。");
            return new SceneOutcome(JsonUtil.Parse(replay.ResultJson), false);
        }
        if (expectedRoundId != currentRoundId)
            throw new ArgumentException($"stale_round: 开局请求基于第 {expectedRoundId} 局，但当前局面是第 {currentRoundId} 局，请重新读取 state 后再试。");
        if (state.Round is { Phase: RoundState.Playing })
            throw new ArgumentException("round_in_progress: 本局仍在进行，揭晓后才能开始下一局。");

        var joined = context.GetMembers().Where(m => m.MembershipState == SceneMembershipState.Joined).ToList();
        if (joined.Count == 0) throw new ArgumentException("no_members: 房间里没有在会成员，无法出题。");

        var puzzle = Generator.Generate(joined.Count, Random.Shared);
        var round = new RoundState
        {
            Id = state.RoundCounter + 1,
            Phase = RoundState.Playing,
            StartedAt = DateTimeOffset.UtcNow,
            Scrambled = [.. puzzle.Scrambled.Select(i => i + 1)],
            Truth = [.. puzzle.Truth.Select(i => i + 1)],
            Ships = [.. puzzle.Scrambled.Select(i => new ShipState { Id = i + 1, Name = puzzle.ShipNames[i] })],
            Board = new BoardState { Order = [.. puzzle.Scrambled.Select(i => i + 1)], Version = 1 }
        };
        round.Clues = puzzle.Clues.Select(c => new ClueState
        {
            Id = c.Id,
            Kind = c.Kind switch { ClueKind.ImmediatelyAfter => "immediately_after", ClueKind.Before => "before", _ => "after" },
            A = c.A + 1,
            B = c.B + 1,
            Text = c.Text,
            Holder = joined[c.HolderIndex].ParticipantId.ToString("D"),
            HolderName = joined[c.HolderIndex].DisplayName
        }).ToList();
        round.Members = joined.Select((m, index) => new RoundMember
        {
            ParticipantId = m.ParticipantId,
            DisplayName = m.DisplayName,
            Type = m.Type == SceneMemberType.Agent ? "agent" : "human",
            ClueCount = puzzle.Clues.Count(c => c.HolderIndex == index)
        }).ToList();
        round.MemberTasks = round.Members.Where(m => m.Type == "human")
            .ToDictionary(m => m.ParticipantId, _ => Guid.NewGuid());
        state.RoundCounter = round.Id;
        state.Round = round;

        Publish(state, round, "playing");
        foreach (var member in round.Members)
        {
            if (member.Type == "human")
                EnqueueWeb(state, SceneMemberTask.Register(Guid.NewGuid(), state.Room, state.Generation,
                    member.ParticipantId, round.MemberTasks[member.ParticipantId]));
            if (member.Type == "agent" && context.Agents.TryGetValue(member.ParticipantId, out var epoch))
                Deliver(state, member.ParticipantId, epoch,
                    $"第 {round.Id} 局开始。用 state 读取只属于你的私密线索和当前调度板，在公屏讨论并调整调度板。是否分享线索、何时提交由你决定。", round);
        }

        var humans = round.Members.Where(m => m.Type == "human").Select(m => m.ParticipantId).ToList();
        if (humans.Count > 0)
            EnqueueWeb(state, SceneReminder.Create(Guid.NewGuid(), state.Room, state.Generation, humans, "moonharbor.round.started",
                JsonUtil.ToElement(new { roundId = round.Id })));

        var result = RoundSummary(context, round);
        // 新局开始：旧局请求只保留最小判别信息，清空旧私密结果快照。
        foreach (var old in state.Requests.Values) old.ResultJson = null;
        Remember(state, requestId, new RequestRecord
        {
            Actor = context.Actor, Action = action, Fingerprint = fingerprint, RoundId = round.Id,
            ResultJson = JsonUtil.ToJson(result), At = DateTimeOffset.UtcNow
        });
        return new SceneOutcome(result, true);
    }

    private SceneOutcome EditBoard(SceneContext context, RoomState state, JsonElement input, bool set)
    {
        var round = RequireCurrentRound(context, state, input);
        var requestId = JsonUtil.RequireGuid(input, "requestId").ToString("N");
        var expectedVersion = JsonUtil.RequireInt(input, "expectedVersion");
        var action = set ? "board_set" : "board_move";
        int[] setOrder = [];
        int shipId = 0;
        string? direction = null;
        int? toPosition = null;
        string fingerprint;
        if (set)
        {
            setOrder = JsonUtil.RequireIntArray(input, "order");
            fingerprint = $"{action}:{round.Id}:{expectedVersion}:" + string.Join(",", setOrder);
        }
        else
        {
            shipId = JsonUtil.RequireInt(input, "shipId");
            var hasDirection = input.ValueKind == JsonValueKind.Object && input.TryGetProperty("direction", out _);
            var hasToPosition = input.ValueKind == JsonValueKind.Object && input.TryGetProperty("toPosition", out _);
            if (hasDirection == hasToPosition)
                throw new ArgumentException("invalid_input: board_move 必须且只能传 direction 或 toPosition 之一。");
            if (hasDirection)
            {
                direction = JsonUtil.RequireString(input, "direction");
                if (direction is not ("up" or "down"))
                    throw new ArgumentException("invalid_input: direction 只能是 up 或 down。");
                fingerprint = $"{action}:{round.Id}:{expectedVersion}:{shipId}:{direction}";
            }
            else
            {
                toPosition = JsonUtil.RequireInt(input, "toPosition");
                fingerprint = $"{action}:{round.Id}:{expectedVersion}:{shipId}:to{toPosition}";
            }
        }
        if (state.Requests.TryGetValue(requestId, out var replay))
        {
            EnsureReuse(replay, context.Actor, action, fingerprint);
            if (replay.RoundId != round.Id)
                throw new ArgumentException($"stale_round: 第 {round.Id} 局与请求所属局号不一致，请重新读取 state。");
            if (string.IsNullOrEmpty(replay.ResultJson))
                throw new InvalidDataException("当前局调度板请求结果缺失。");
            return new SceneOutcome(JsonUtil.Parse(replay.ResultJson), false);
        }
        EnsureVersion(round, expectedVersion);
        EnsurePlaying(round);
        var order = set ? setOrder : Move(round, shipId, direction, toPosition);
        if (order.Length != round.Ships.Count || order.Distinct().Count() != order.Length || order.Any(id => !round.Ships.Any(s => s.Id == id)))
            throw new ArgumentException("invalid_order: 靠港序列必须包含每艘飞船且各出现一次。");

        var me = context.GetMembers().First(m => m.ParticipantId == context.Actor);
        round.Board.Order = [.. order];
        round.Board.Version++;
        round.Board.LastEditorId = context.Actor;
        round.Board.LastEditorName = me.DisplayName;
        round.Board.LastEditAt = DateTimeOffset.UtcNow;

        Publish(state, round, "playing");
        foreach (var (agent, epoch) in context.Agents)
        {
            if (agent == context.Actor) continue;
            var other = context.GetMembers().FirstOrDefault(m => m.ParticipantId == agent && m.MembershipState == SceneMembershipState.Joined);
            if (other is null) continue;
            Deliver(state, agent, epoch, $"调度板已由 {me.DisplayName} 更新到版本 {round.Board.Version}。用 state 读取最新靠港序列，是否调整由你决定。", round);
        }

        var result = JsonUtil.ToElement(new { roundId = round.Id, board = Projection.BoardView(round) });
        Remember(state, requestId, new RequestRecord
        {
            Actor = context.Actor, Action = action, Fingerprint = fingerprint, RoundId = round.Id,
            ResultJson = JsonUtil.ToJson(result), At = DateTimeOffset.UtcNow
        });
        return new SceneOutcome(result, true);
    }

    private int[] Move(RoundState round, int shipId, string? direction, int? toPosition)
    {
        var order = round.Board.Order.ToList();
        var from = order.IndexOf(shipId);
        if (from < 0) throw new ArgumentException("invalid_order: 调度板上没有这艘飞船。");
        int to;
        if (toPosition is int target)
        {
            to = target - 1;
            if (to < 0 || to >= order.Count) throw new ArgumentException($"invalid_input: toPosition 必须在 1 到 {order.Count} 之间。");
        }
        else
        {
            to = direction switch { "up" => from - 1, "down" => from + 1, _ => throw new ArgumentException("invalid_input: direction 只能是 up 或 down。") };
            if (to < 0 || to >= order.Count) throw new ArgumentException("invalid_input: 飞船已经在序列的边缘，无法再移动。");
        }
        order.RemoveAt(from);
        order.Insert(to, shipId);
        return [.. order];
    }

    private SceneOutcome Submit(SceneContext context, RoomState state, JsonElement input)
    {
        var requestId = JsonUtil.RequireGuid(input, "requestId").ToString("N");
        var round = RequireCurrentRound(context, state, input);
        var expectedVersion = JsonUtil.RequireInt(input, "expectedVersion");
        if (!round.Members.Any(m => m.ParticipantId == context.Actor))
            throw new ArgumentException("observer: 你是本局见习成员，没有本局线索，不能提交；下一局开始后可以提交。");
        var action = "submit";
        var fingerprint = $"{action}:{round.Id}:{expectedVersion}";
        if (state.Requests.TryGetValue(requestId, out var replay))
        {
            EnsureReuse(replay, context.Actor, action, fingerprint);
            if (replay.RoundId != round.Id)
                throw new ArgumentException($"stale_round: 第 {round.Id} 局与请求所属局号不一致，请重新读取 state。");
            if (string.IsNullOrEmpty(replay.ResultJson))
                throw new InvalidDataException("当前局提交请求结果缺失。");
            return new SceneOutcome(JsonUtil.Parse(replay.ResultJson), false);
        }
        EnsureVersion(round, expectedVersion);
        EnsurePlaying(round);

        var me = context.GetMembers().First(m => m.ParticipantId == context.Actor);
        var order = round.Board.Order.ToList();
        var truth = round.Truth.ToList();
        round.Phase = RoundState.Revealed;
        round.Submission = new SubmissionState
        {
            By = context.Actor,
            ByName = me.DisplayName,
            Order = order,
            Correct = order.SequenceEqual(truth),
            At = DateTimeOffset.UtcNow,
            Checks = round.Clues.Select(c => new CheckState
            {
                ClueId = c.Id,
                Text = c.Text,
                Kind = c.Kind,
                A = c.A,
                B = c.B,
                Holder = Guid.TryParseExact(c.Holder, "D", out var h) ? h : Guid.Empty,
                HolderName = c.HolderName,
                Satisfied = Solver.Satisfied(Projection.ParseKind(c.Kind), c.A - 1, c.B - 1, order.Select(id => id - 1).ToList())
            }).ToList()
        };

        Publish(state, round, RoundState.Revealed);
        foreach (var member in round.Members.Where(m => m.Type == "human"))
            EnqueueWeb(state, SceneMemberTask.Complete(Guid.NewGuid(), state.Room, state.Generation,
                member.ParticipantId, round.MemberTasks[member.ParticipantId]));
        var humans = context.GetMembers().Where(m => m.MembershipState == SceneMembershipState.Joined && m.Type == SceneMemberType.Human).Select(m => m.ParticipantId).ToList();
        if (humans.Count > 0)
            EnqueueWeb(state, SceneReminder.Create(Guid.NewGuid(), state.Room, state.Generation, humans, "moonharbor.round.revealed",
                JsonUtil.ToElement(new { roundId = round.Id, correct = round.Submission.Correct })));
        var resultText = round.Submission.Correct ? "完全正确" : "不正确";
        foreach (var (agent, epoch) in context.Agents)
        {
            var other = context.GetMembers().FirstOrDefault(m => m.ParticipantId == agent && m.MembershipState == SceneMembershipState.Joined);
            if (other is null) continue;
            Deliver(state, agent, epoch, $"第 {round.Id} 局已揭晓，结果：{resultText}。用 state 查看逐条复盘；房主可以开始下一局。", round);
        }

        var result = JsonUtil.ToElement(new { roundId = round.Id, review = Projection.Review(round) });
        Remember(state, requestId, new RequestRecord
        {
            Actor = context.Actor, Action = action, Fingerprint = fingerprint, RoundId = round.Id,
            ResultJson = JsonUtil.ToJson(result), At = DateTimeOffset.UtcNow
        });
        return new SceneOutcome(result, true);
    }

    /// <summary>校验局号与成员身份；阶段校验放在幂等重放之后，让响应丢失的重试能拿回原结果。</summary>
    private static RoundState RequireCurrentRound(SceneContext context, RoomState state, JsonElement input)
    {
        var roundId = JsonUtil.RequireInt(input, "roundId");
        if (state.Round is null) throw new ArgumentException("no_round: 还没有开始新局，请房主先开始新局。");
        if (state.Round.Id != roundId)
            throw new ArgumentException($"stale_round: 第 {roundId} 局已结束或不存在，当前是第 {state.Round.Id} 局，请重新读取 state。");
        var me = context.GetMembers().FirstOrDefault(m => m.ParticipantId == context.Actor);
        if (me is null || me.MembershipState != SceneMembershipState.Joined)
            throw new ArgumentException("not_member: 你已离会，重新加入后才能操作。");
        return state.Round;
    }

    private static void EnsurePlaying(RoundState round)
    {
        if (round.Phase != RoundState.Playing)
            throw new ArgumentException($"round_over: 第 {round.Id} 局已揭晓，等待房主开始下一局。");
    }

    private static void EnsureVersion(RoundState round, int expectedVersion)
    {
        if (expectedVersion == round.Board.Version) return;
        var who = round.Board.LastEditorName is null ? "其他成员" : round.Board.LastEditorName;
        throw new ArgumentException($"board_conflict: 调度板已被{who}更新到版本 {round.Board.Version}，请重新读取后再试。");
    }

    private static void EnsureReuse(RequestRecord record, Guid actor, string action, string fingerprint)
    {
        if (record.Actor != actor || record.Action != action || record.Fingerprint != fingerprint)
            throw new ArgumentException("request_reused: 该 requestId 已用于其他请求，请换新的 UUID。");
    }

    private static void Remember(RoomState state, string requestId, RequestRecord record)
    {
        if (state.Requests.TryAdd(requestId, record)) state.RequestOrder.Add(requestId);
    }

    private static JsonElement RoundSummary(SceneContext context, RoundState round)
    {
        var me = context.GetMembers().First(m => m.ParticipantId == context.Actor);
        return JsonUtil.ToElement(new
        {
            roundId = round.Id,
            phase = round.Phase,
            ships = round.Ships.Select(s => new { s.Id, s.Name }).ToList(),
            board = Projection.BoardView(round),
            members = round.Members.Select(m => new { participantId = m.ParticipantId, m.DisplayName, m.Type, m.ClueCount }).ToList(),
            clues = round.Clues.Where(c => c.Holder == context.Actor.ToString("D")).Select(c => Projection.ClueView(round, c)).ToList(),
            you = new { displayName = me.DisplayName, role = "formal" },
            next = Projection.NextText(RoundState.Playing, "formal", context.IsCreator)
        });
    }

    private static void Publish(RoomState state, RoundState round, string phase) =>
        EnqueueWeb(state, new SceneWebEvent(Guid.NewGuid(), state.Room, state.Generation, null, ChangedEvent,
            JsonUtil.ToElement(new { roundId = round.Id, version = round.Board.Version, phase })));

    private static void EnqueueWeb(RoomState state, SceneWebEvent evt)
    {
        state.Outbox.Add(new OutboxRecord { Id = evt.Id, Kind = "web", Payload = JsonUtil.ToJson(evt), CreatedAt = DateTimeOffset.UtcNow });
        state.PendingSinceNotify++;
    }

    private static void Deliver(RoomState state, Guid recipient, long epoch, string guide, RoundState? round = null)
    {
        var delivery = new SceneDelivery(Guid.NewGuid(), state.Room, state.Generation, recipient, epoch, SceneDeliveryPurpose.Notification, guide)
        {
            ActivityRecipients = null,
            SceneData = JsonUtil.ToElement(round is null ? new { phase = "lobby" } : new { roundId = round.Id, version = round.Board.Version, phase = round.Phase })
        };
        state.Outbox.Add(new OutboxRecord { Id = delivery.Id, Kind = "delivery", Payload = JsonUtil.ToJson(delivery), CreatedAt = DateTimeOffset.UtcNow });
        state.PendingSinceNotify++;
    }
}
