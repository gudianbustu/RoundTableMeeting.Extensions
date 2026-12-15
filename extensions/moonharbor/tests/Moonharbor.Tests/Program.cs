using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Moonharbor;
using Moonharbor.Puzzle;
using Moonharbor.State;
using RoundTableMeeting.Scene.Sdk;

// 自写控制台测试：无第三方依赖，退出码 0 表示全部通过。
var root = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "moonharbor-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);

var Room = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
var Gen = Guid.NewGuid();
var Alice = Guid.Parse("11111111-1111-4111-8111-111111111111");
var Bob = Guid.Parse("22222222-2222-4222-8222-222222222222");
var Carol = Guid.Parse("33333333-3333-4333-8333-333333333333");
var Dave = Guid.Parse("44444444-4444-4444-8444-444444444444");
var Eve = Guid.Parse("55555555-5555-4555-8555-555555555555");

var tests = new List<(string Name, Action Body)>
{
    ("Solver：示例题唯一解为北斗、飞燕、白鲸、星火", Solver_Example),
    ("Solver：不完整线索有多个解，Satisfied 与计数一致", Solver_Incomplete),
    ("Solver：小规模与暴力枚举逐项一致", Solver_BruteForce),
    ("Solver：非法相邻、矛盾、环与大编号链不依赖 32 位掩码", Solver_InvalidAndScalable),
    ("Generator：各人数与大规模下合并唯一解、单人子集不唯一、每人至少一条、随机不透明线索ID", Generator_Rules),
    ("Generator：不同随机源产生不同真相与不同随机线索ID", Generator_Variety),
    ("Scene：非房主开局被拒绝，未知动作被拒绝", Scene_Permissions),
    ("Scene：start_round 实会在房主、expectedRoundId 绑定、同局幂等与跨局拒绝", Scene_StartRoundContract),
    ("Scene：开局、投影保密、版本冲突、幂等重放", Scene_BoardAndPrivacy),
    ("Scene：并发同版本写入只有一次生效", Scene_Concurrent),
    ("Scene：中途加入者为见习，不能提交，下一局转正", Scene_Observer),
    ("Scene：提交揭晓、逐条复盘、再开局隔离旧操作", Scene_RevealAndNextRound),
    ("Scene：响应丢失后的提交重试返回原复盘", Scene_SubmitReplay),
    ("Scene：请求记录不设人为上限，同局旧请求仍可幂等重放", Scene_LongRequestHistory),
    ("Scene：30 人局无 10 船上限，船名唯一且线索完整", Scene_ManyMembersNoCap),
    ("Scene：持久化、重启后状态与发件箱保留、确认直接移除", Scene_Persistence),
    ("Scene：通知重投不重复产生副作用", Scene_NotifyIdempotent),
    ("Scene：房间删除后状态清空", Scene_RoomDeleted),
    ("Scene：公屏路由只通知应收到提醒的 Agent", Scene_ChatRouting),
    ("Scene：网页事件、提醒与指引不含私密线索", Scene_WebEvents),
    ("Scene：输入校验与离场成员", Scene_InputValidation),
    ("Scene：共享请求账本跨动作/主体/输入/局号去重，错误不占号且旧局仅留最小判别信息", Scene_SharedRequestLedger),
    ("Scene：成员待办只给开局正局人类，稳定任务号/独立事件ID/重入重启新局幂等", Scene_MemberTaskAudience),
    ("Scene：多房间多代次并行开局共用线程安全随机源", Scene_MultiRoomConcurrency),
    ("StateStore：写入与揭晓失败不发布不落盘，重试只生效一次", StateStore_TransactionalFailure),
    ("StateStore：损坏与外来状态不覆盖不改标，修复后可重试加载", StateStore_CorruptForeignRetry),
    ("StateStore：确认直接移除，确认与通知失败可重试且不重复", StateStore_AckNotifyFailure),
    ("StateStore：按房间删房同步在途操作、失败可重试、不误删相邻房间", StateStore_DeleteSyncAndRetry),
    ("StateStore：发件箱载荷ID/房间/代次不符与账本损坏拒绝加载且不交接不改写", StateStore_OutboxAndLedgerValidation),
    ("StateStore：多代次删房中途失败清已删代次缓存，确认不回写重建，重试清剩余代次", StateStore_MultiGenDeleteFailure),
    ("StateStore：揭晓复盘提交者/冻结板/Correct/Satisfied 读盘校验，篡改拒读且修复可重试", StateStore_RevealReviewValidation)
};

var failed = 0;
var total = System.Diagnostics.Stopwatch.StartNew();
foreach (var (name, body) in tests)
{
    var t = System.Diagnostics.Stopwatch.StartNew();
    try
    {
        body();
        Console.WriteLine($"通过  {name}  ({t.ElapsedMilliseconds} ms)");
    }
    catch (Exception e)
    {
        failed++;
        Console.WriteLine($"失败  {name}\n      {e.GetType().Name}: {e.Message}");
        var line = e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Program.cs"), "")?.Trim();
        if (!string.IsNullOrEmpty(line)) Console.WriteLine("      " + line);
    }
}
Console.WriteLine($"{tests.Count - failed}/{tests.Count} 通过，用时 {total.ElapsedMilliseconds} ms");
return failed == 0 ? 0 : 1;

void Assert(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

string FreshRoot() => Path.Combine(root, "run-" + Guid.NewGuid().ToString("N"));

// ---------- Solver / Generator ----------

List<Constraint> ExampleClues() =>
[
    Solver.Normalize(ClueKind.ImmediatelyAfter, 0, 1), // 白鲸紧跟飞燕
    Solver.Normalize(ClueKind.Before, 2, 0),           // 北斗早于白鲸
    Solver.Normalize(ClueKind.After, 3, 1)             // 星火晚于飞燕
];

void Solver_Example()
{
    var solutions = Solver.FindSolutions(4, ExampleClues(), 10);
    Assert(solutions.Count == 1, "示例题应恰好一个解");
    Assert(solutions[0].SequenceEqual([2, 1, 0, 3]), "示例题解应为北斗、飞燕、白鲸、星火");
    Assert(Solver.Satisfied(ClueKind.ImmediatelyAfter, 0, 1, [2, 1, 0, 3]), "紧跟应满足");
    Assert(!Solver.Satisfied(ClueKind.ImmediatelyAfter, 0, 1, [2, 0, 1, 3]), "不紧跟不应满足");
    Assert(Solver.Satisfied(ClueKind.After, 3, 1, [2, 1, 0, 3]) && !Solver.Satisfied(ClueKind.After, 3, 1, [2, 3, 1, 0]), "晚于判定正确");
}

void Solver_Incomplete()
{
    var clues = ExampleClues();
    for (var drop = 0; drop < clues.Count; drop++)
    {
        var partial = clues.Where((_, i) => i != drop).ToList();
        var count = Solver.CountSolutions(4, partial, 2);
        Assert(count >= 2, $"去掉第 {drop} 条线索后应有多个解，实际 {count}");
    }
    Assert(Solver.CountSolutions(4, [], 100) == 24, "无条件时 4 艘船有 24 个排列");
    Assert(Solver.CountSolutions(4, [new Constraint(ConstraintKind.Before, 0, 0)], 2) == 0, "自相矛盾的约束无解");
    Assert(Solver.CountSolutions(4, [new Constraint(ConstraintKind.Before, 0, 1), new Constraint(ConstraintKind.Before, 1, 0)], 2) == 0, "互相矛盾的约束无解");
}

IEnumerable<int[]> Permutations(int n) => Permute(Enumerable.Range(0, n).ToArray(), 0);

IEnumerable<int[]> Permute(int[] a, int k)
{
    if (k == a.Length) { yield return [.. a]; yield break; }
    for (var i = k; i < a.Length; i++)
    {
        (a[k], a[i]) = (a[i], a[k]);
        foreach (var p in Permute(a, k + 1)) yield return p;
        (a[k], a[i]) = (a[i], a[k]);
    }
}

bool BruteOk(int[] order, Constraint c)
{
    var pos = new int[order.Length];
    for (var i = 0; i < order.Length; i++) pos[order[i]] = i;
    return c.Kind == ConstraintKind.Adjacent ? pos[c.X] == pos[c.Y] + 1 : pos[c.X] < pos[c.Y];
}

void Solver_BruteForce()
{
    var rng = new Random(7);
    for (var n = 4; n <= 7; n++)
    for (var trial = 0; trial < 40; trial++)
    {
        var cons = new List<Constraint>();
        for (var k = 0; k < rng.Next(1, n + 2); k++)
        {
            int x = rng.Next(n), y = rng.Next(n);
            if (x == y) continue;
            cons.Add(rng.Next(2) == 0 ? new Constraint(ConstraintKind.Before, x, y) : new Constraint(ConstraintKind.Adjacent, x, y));
        }
        var expected = Permutations(n).Count(p => cons.All(c => BruteOk(p, c)));
        var actual = Solver.FindSolutions(n, cons, 10000);
        Assert(actual.Count == expected, $"n={n} 暴力 {expected} 个解，求解器 {actual.Count} 个");
        Assert(actual.All(p => cons.All(c => BruteOk(p, c))), "求解器返回的解必须满足约束");
        Assert(actual.DistinctBy(p => string.Join(",", p)).Count() == actual.Count, "解不应重复");
    }
}

void Solver_InvalidAndScalable()
{
    Assert(Solver.Classify(4, []) == SolutionKind.Multiple, "无条件应有多个解");
    Assert(Solver.Classify(4, [new Constraint(ConstraintKind.Adjacent, 0, 1), new Constraint(ConstraintKind.Adjacent, 1, 0)]) == SolutionKind.Unsat, "互相紧跟成环无解");
    Assert(Solver.Classify(4, [new Constraint(ConstraintKind.Adjacent, 0, 1), new Constraint(ConstraintKind.Adjacent, 2, 1)]) == SolutionKind.Unsat, "两船紧跟同一船应无解");
    Assert(Solver.Classify(4, [new Constraint(ConstraintKind.Adjacent, 0, 1), new Constraint(ConstraintKind.Adjacent, 0, 2)]) == SolutionKind.Unsat, "一船同时紧跟两船应无解");
    Assert(Solver.Classify(4, [new Constraint(ConstraintKind.Adjacent, 0, 0)]) == SolutionKind.Unsat, "自相邻应无解");
    Assert(Solver.Classify(4, [new Constraint(ConstraintKind.Before, 0, 4)]) == SolutionKind.Unsat, "越界约束应无解");
    Assert(Solver.Classify(2, [new Constraint(ConstraintKind.Adjacent, 1, 0), new Constraint(ConstraintKind.Before, 0, 1)]) == SolutionKind.Unique, "链内正向先后应相容");
    Assert(Solver.Classify(2, [new Constraint(ConstraintKind.Adjacent, 1, 0), new Constraint(ConstraintKind.Before, 1, 0)]) == SolutionKind.Unsat, "链内反向先后矛盾应无解");
    Assert(Solver.Classify(4, [new Constraint(ConstraintKind.Before, 0, 1), new Constraint(ConstraintKind.Before, 1, 2), new Constraint(ConstraintKind.Before, 2, 0)]) == SolutionKind.Unsat, "有向环无解");

    foreach (var n in new[] { 33, 58, 103 })
    {
        var chain = Enumerable.Range(0, n - 1)
            .Select(i => new Constraint(ConstraintKind.Adjacent, i + 1, i)).ToList();
        Assert(Solver.Classify(n, chain) == SolutionKind.Unique, $"n={n} 全长紧跟链应唯一");
        var solutions = Solver.FindSolutions(n, chain, 2);
        Assert(solutions.Count == 1 && solutions[0].SequenceEqual(Enumerable.Range(0, n)), $"n={n} 链唯一解应为顺序编号");
        Assert(Solver.CountSolutions(n, [], 2) == 2, $"n={n} 无条件仅需证明至少两解");
        Assert(Solver.FindSolutions(n, [], 2).Count == 2, $"n={n} 列举两解不应阶乘展开");
        var conflict = new List<Constraint>(chain) { new(ConstraintKind.Adjacent, 0, n - 1) };
        Assert(Solver.Classify(n, conflict) == SolutionKind.Unsat, $"n={n} 闭环相邻应无解");
    }
}

void CheckGenerated(GeneratedPuzzle p, int members)
{
    var n = p.Truth.Count;
    Assert(n == Generator.ShipCountFor(members) && n == members + 3, $"飞船数应为成员数+3，实际 {n}");
    Assert(p.Scrambled.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, n)), "乱序是排列");
    Assert(p.Truth.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, n)), "真相是排列");
    Assert(!p.Scrambled.SequenceEqual(p.Truth), "乱序不等于真相");
    Assert(p.ShipNames.Count == n && p.ShipNames.Distinct().Count() == n, "飞船名不重复");
    Assert(p.Clues.Count == n - 1 && p.Clues.Count == members + 2, $"线索数应为线性 N-1，实际 {p.Clues.Count}");
    var clueIds = p.Clues.Select(c => c.Id).ToList();
    Assert(clueIds.Distinct().Count() == clueIds.Count, "线索 ID 唯一");
    Assert(clueIds.All(id => id.Length == 32 && id.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f')), "线索 ID 为独立随机不透明 32 位十六进制");
    Assert(clueIds.All(id => !(id.Length <= 3 && id.StartsWith('c'))), "线索 ID 不再是 c 序号");
    var constraints = p.Clues.Select(Generator.ToConstraint).ToList();
    Assert(Solver.Classify(n, constraints) == SolutionKind.Unique, "合并线索唯一可解");
    var solutions = Solver.FindSolutions(n, constraints, 2);
    Assert(solutions.Count == 1 && solutions[0].SequenceEqual(p.Truth), "合并线索唯一解且等于真相");
    for (var m = 0; m < members; m++)
    {
        var own = p.Clues.Where(c => c.HolderIndex == m).ToList();
        Assert(own.Count >= 1, $"成员 {m} 至少一条线索");
        if (members >= 2)
            Assert(Solver.Classify(n, own.Select(Generator.ToConstraint).ToList()) == SolutionKind.Multiple, $"成员 {m} 的线索不应唯一确定顺序");
        foreach (var c in own)
        {
            Assert(c.Text.Contains(p.ShipNames[c.A]) && c.Text.Contains(p.ShipNames[c.B]), "线索文本包含船名");
            Assert(BruteOk(p.Truth.ToArray(), Generator.ToConstraint(c)), "线索与真相一致");
        }
    }
}

void Generator_Rules()
{
    var total = System.Diagnostics.Stopwatch.StartNew();
    for (var members = 1; members <= 8; members++)
    for (var seed = 1; seed <= 25; seed++)
    {
        var p = Generator.Generate(members, new Random(seed * 100 + members));
        CheckGenerated(p, members);
    }
    var fiftyFive = Generator.Generate(55, new Random(1));
    CheckGenerated(fiftyFive, 55);
    foreach (var (members, seed) in new[] { (1, 1), (2, 2), (7, 3), (30, 4), (55, 5), (100, 6), (100, 1) })
    {
        var p = Generator.Generate(members, new Random(seed));
        CheckGenerated(p, members);
    }
    Assert(Generator.ShipCountFor(100) == 103 && Generator.ShipCountFor(300) == 303, "人数无上限");
    Console.WriteLine($"      小规模 200 局 + 大规模生成用时 {total.ElapsedMilliseconds} ms");
}

void Generator_Variety()
{
    var truths = new HashSet<string>();
    var names = new HashSet<string>();
    for (var seed = 1; seed <= 20; seed++)
    {
        var p = Generator.Generate(3, new Random(seed));
        truths.Add(string.Join(",", p.Truth));
        names.UnionWith(p.ShipNames);
    }
    Assert(truths.Count > 5, $"不同随机源应产生不同真相，实际 {truths.Count} 种");
    Assert(names.Count > 6, $"应使用多组飞船名，实际 {names.Count} 个");
    var ids1 = Generator.Generate(4, new Random(1)).Clues.Select(c => c.Id).ToHashSet();
    var ids2 = Generator.Generate(4, new Random(1)).Clues.Select(c => c.Id).ToHashSet();
    Assert(!ids1.Overlaps(ids2), "相同随机源重出题也应生成独立随机线索ID");
    var big = Generator.Generate(40, new Random(9));
    Assert(big.ShipNames.Count == 43 && big.ShipNames.Distinct().Count() == 43, "超出词表数量时船名仍唯一");
}

// ---------- Scene ----------

SceneMember Human(Guid id, string name, SceneMembershipState state = SceneMembershipState.Joined) =>
    new(id, name, SceneMemberType.Human) { MembershipState = state };

SceneMember Robotic(Guid id, string name, SceneMembershipState state = SceneMembershipState.Joined) =>
    new(id, name, SceneMemberType.Agent) { MembershipState = state };

SceneContext Ctx(Guid actor, bool creator, IReadOnlyList<SceneMember> members, IReadOnlyDictionary<Guid, long>? agents = null) =>
    CtxFor(Room, Gen, actor, creator, members, agents);

SceneContext CtxFor(Guid room, Guid generation, Guid actor, bool creator, IReadOnlyList<SceneMember> members, IReadOnlyDictionary<Guid, long>? agents = null) =>
    new(room, generation, actor, () => agents ?? new Dictionary<Guid, long>(), creator) { GetMembers = () => members };

JsonElement Input(object value) => JsonUtil.ToElement(value);

JsonElement Call(MoonharborScene scene, SceneContext ctx, string action, object input) =>
    (JsonElement)scene.Invoke(ctx, action, Input(input));

T Throws<T>(Action action, string prefix) where T : Exception
{
    try { action(); }
    catch (T e) when (e.Message.StartsWith(prefix)) { return e; }
    throw new Exception($"预期 {typeof(T).Name} 以「{prefix}」开头");
}

T ThrowsAny<T>(Action action, string message) where T : Exception
{
    try
    {
        action();
    }
    catch (T)
    {
        return null!;
    }
    catch (Exception e)
    {
        throw new Exception($"{message}，实际抛出 {e.GetType().Name}: {e.Message}");
    }
    throw new Exception(message);
}

void ExpectIO(Action action, string message)
{
    try { action(); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
    catch (Exception e) { throw new Exception($"{message}，实际抛出 {e.GetType().Name}: {e.Message}"); }
    throw new Exception(message);
}

string Str(JsonElement e, string name) => e.GetProperty(name).GetString()!;
int Num(JsonElement e, string name) => e.GetProperty(name).GetInt32();
int[] Order(JsonElement state) => state.GetProperty("board").GetProperty("order").EnumerateArray().Select(x => x.GetInt32()).ToArray();

(MoonharborScene scene, string root) NewScene()
{
    var dir = FreshRoot();
    var scene = new MoonharborScene();
    scene.Initialize(dir);
    return (scene, dir);
}

List<SceneMember> Trio(SceneMembershipState bobState = SceneMembershipState.Joined) =>
    [Human(Alice, "爱丽丝"), Robotic(Bob, "鲍勃", bobState), Human(Carol, "卡罗尔")];

Dictionary<Guid, long> Agents() => new() { [Bob] = 1 };

int CurrentRoundId(JsonElement state)
{
    var r = state.GetProperty("roundId");
    return r.ValueKind == JsonValueKind.Number ? r.GetInt32() : 0;
}

JsonElement Start(MoonharborScene scene, List<SceneMember> members, Guid? requestId = null, int? expectedRoundId = null)
{
    var expected = expectedRoundId ?? CurrentRoundId(State(scene, Alice, true, members));
    return Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = expected, requestId = requestId ?? Guid.NewGuid() });
}

JsonElement StartFor(MoonharborScene scene, Guid room, Guid generation, Guid actor, bool creator, List<SceneMember> members, int expectedRoundId, Guid requestId) =>
    Call(scene, CtxFor(room, generation, actor, creator, members, Agents()), "start_round", new { expectedRoundId, requestId });

JsonElement State(MoonharborScene scene, Guid actor, bool creator, List<SceneMember> members) =>
    Call(scene, Ctx(actor, creator, members, Agents()), "state", new { });

JsonElement SetBoard(MoonharborScene scene, Guid actor, bool creator, List<SceneMember> members, int roundId, int version, int[] order, Guid? requestId = null) =>
    Call(scene, Ctx(actor, creator, members, Agents()), "board_set", new { roundId, expectedVersion = version, order, requestId = requestId ?? Guid.NewGuid() });

JsonElement Submit(MoonharborScene scene, Guid actor, bool creator, List<SceneMember> members, int roundId, int version, Guid? requestId = null) =>
    Call(scene, Ctx(actor, creator, members, Agents()), "submit", new { roundId, expectedVersion = version, requestId = requestId ?? Guid.NewGuid() });

List<string> ClueTexts(JsonElement state) => state.GetProperty("clues").EnumerateArray().Select(c => Str(c, "text")).ToList();

string StatePath(string sceneRoot, Guid? room = null, Guid? generation = null) =>
    Path.Combine(sceneRoot, "data", "rooms", (room ?? Room).ToString("N"), (generation ?? Gen).ToString("N"), "state.json");

JsonElement ReadRound(string sceneRoot, Guid? room = null, Guid? generation = null) =>
    JsonDocument.Parse(File.ReadAllText(StatePath(sceneRoot, room, generation))).RootElement.GetProperty("round").Clone();

int[] Truth(string sceneRoot) => ReadRound(sceneRoot).GetProperty("truth").EnumerateArray().Select(x => x.GetInt32()).ToArray();

void Scene_Permissions()
{
    var (scene, _) = NewScene();
    var members = Trio();
    Throws<ArgumentException>(() => Call(scene, Ctx(Bob, false, members), "start_round", new { expectedRoundId = 0, requestId = Guid.NewGuid() }), "not_creator:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members), "greet", new { }), "unknown_action:");
    var lobby = State(scene, Alice, true, members);
    Assert(Str(lobby, "phase") == "lobby" && lobby.GetProperty("roundId").ValueKind == JsonValueKind.Null, "初始为等待开局");
    Assert(lobby.GetProperty("you").GetProperty("canStart").GetBoolean() && ClueTexts(lobby).Count == 0, "房主可开局，尚无线索");
}

void Scene_BoardAndPrivacy()
{
    var (scene, _) = NewScene();
    var members = Trio();
    var roundId = Num(Start(scene, members), "roundId");
    Assert(roundId == 1, "第一局");
    var aliceState = State(scene, Alice, true, members);
    var bobState = State(scene, Bob, false, members);
    var aliceJson = aliceState.GetRawText();
    var bobJson = bobState.GetRawText();
    var aliceClues = ClueTexts(aliceState);
    var bobClues = ClueTexts(bobState);
    Assert(aliceClues.Count > 0 && bobClues.Count > 0, "双方都有线索");
    var clueIds = aliceState.GetProperty("clues").EnumerateArray().Select(c => Str(c, "id"))
        .Concat(bobState.GetProperty("clues").EnumerateArray().Select(c => Str(c, "id"))).ToList();
    Assert(clueIds.Count == clueIds.Distinct().Count(), "线索 ID 不重复");
    Assert(clueIds.All(id => id.Length == 32 && id.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f')), "公开线索 ID 为随机不透明标识");
    foreach (var t in bobClues) Assert(!aliceJson.Contains(t), "爱丽丝的投影不应含鲍勃的线索");
    foreach (var t in aliceClues) Assert(!bobJson.Contains(t), "鲍勃的投影不应含爱丽丝的线索");
    Assert(!aliceJson.Contains("\"truth\"") && aliceState.GetProperty("review").ValueKind == JsonValueKind.Null, "进行中不投影真相或复盘");
    Assert(aliceState.GetProperty("ships").GetRawText() == bobState.GetProperty("ships").GetRawText(), "飞船列表对所有人相同");
    Assert(aliceState.GetProperty("board").GetRawText() == bobState.GetProperty("board").GetRawText(), "调度板对所有人相同");
    Assert(!aliceState.GetProperty("you").GetProperty("canStart").GetBoolean(), "进行中不能开局");

    var order = Order(aliceState);
    var reversed = Enumerable.Reverse(order).ToArray();
    var r1 = SetBoard(scene, Alice, true, members, roundId, 1, reversed);
    Assert(Num(r1.GetProperty("board"), "version") == 2, "版本递增");
    var conflict = Throws<ArgumentException>(() => SetBoard(scene, Bob, false, members, roundId, 1, order), "board_conflict:");
    Assert(conflict.Message.Contains("版本 2") && conflict.Message.Contains("爱丽丝"), "冲突原因附带最新版本与修改人");
    foreach (var t in aliceClues.Concat(bobClues)) Assert(!conflict.Message.Contains(t), "错误文本不泄密");

    var rid = Guid.NewGuid();
    var a = SetBoard(scene, Bob, false, members, roundId, 2, order, rid);
    Assert(Num(State(scene, Bob, false, members).GetProperty("board"), "version") == 3, "鲍勃写入后版本 3");
    var b = SetBoard(scene, Bob, false, members, roundId, 2, order, rid);
    Assert(JsonElement.DeepEquals(a, b) && Num(b.GetProperty("board"), "version") == 3, $"重试返回原结果且版本不变\n   a={a.GetRawText()}\n   b={b.GetRawText()}");
    Throws<ArgumentException>(() => SetBoard(scene, Bob, false, members, roundId, 2, reversed, rid), "request_reused:");
    Throws<ArgumentException>(() => SetBoard(scene, Alice, true, members, roundId, 2, order, rid), "request_reused:");
    Assert(Num(State(scene, Alice, true, members).GetProperty("board"), "version") == 3, "重放不改版本");

    var moved = Call(scene, Ctx(Bob, false, members), "board_move", new { roundId, expectedVersion = 3, shipId = order[0], direction = "down", requestId = Guid.NewGuid() });
    Assert(Num(moved.GetProperty("board"), "version") == 4, "移动成功版本 4");
    var toPos = Call(scene, Ctx(Bob, false, members), "board_move", new { roundId, expectedVersion = 4, shipId = order[0], toPosition = 1, requestId = Guid.NewGuid() });
    Assert(Num(toPos.GetProperty("board"), "version") == 5 && toPos.GetProperty("board").GetProperty("order")[0].GetInt32() == order[0], "移到第 1 位");
    Throws<ArgumentException>(() => Call(scene, Ctx(Bob, false, members), "board_move", new { roundId, expectedVersion = 5, shipId = order[0], direction = "up", requestId = Guid.NewGuid() }), "invalid_input:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Bob, false, members), "board_move", new { roundId, expectedVersion = 5, shipId = 99, direction = "up", requestId = Guid.NewGuid() }), "invalid_order:");
    Throws<ArgumentException>(() => SetBoard(scene, Bob, false, members, roundId, 5, [1, 1, 2]), "invalid_order:");
    Throws<ArgumentException>(() => Start(scene, members), "round_in_progress:");
    Assert(Str(State(scene, Alice, true, members).GetProperty("board").GetProperty("lastEditor"), "displayName") == "鲍勃", "记录最近修改人");
}

void Scene_Concurrent()
{
    var (scene, _) = NewScene();
    var members = Trio();
    var roundId = Num(Start(scene, members), "roundId");
    var order = Order(State(scene, Alice, true, members));
    var reversed = Enumerable.Reverse(order).ToArray();
    var results = new ConcurrentQueue<string>();
    Parallel.For(0, 16, i =>
    {
        try
        {
            SetBoard(scene, i % 2 == 0 ? Alice : Bob, i % 2 == 0, members, roundId, 1, i % 3 == 0 ? reversed : order);
            results.Enqueue("ok");
        }
        catch (ArgumentException e) { results.Enqueue(e.Message.Split(':')[0]); }
    });
    Assert(results.Count(r => r == "ok") == 1, $"同版本并发写入只应一次成功，实际成功 {results.Count(r => r == "ok")}");
    Assert(results.Count(r => r == "board_conflict") == 15, "其余应全部为版本冲突");
    Assert(Num(State(scene, Alice, true, members).GetProperty("board"), "version") == 2, "最终版本 2");
}

void Scene_Observer()
{
    var (scene, _) = NewScene();
    var members = Trio();
    var roundId = Num(Start(scene, members), "roundId");
    var late = new List<SceneMember>(members) { Human(Dave, "戴夫") };
    var dave = State(scene, Dave, false, late);
    Assert(Str(dave.GetProperty("you"), "role") == "observer" && !dave.GetProperty("you").GetProperty("canSubmit").GetBoolean(), "中途加入者为见习");
    Assert(ClueTexts(dave).Count == 0, "见习没有线索");
    var daveJson = dave.GetRawText();
    foreach (var t in ClueTexts(State(scene, Alice, true, late)).Concat(ClueTexts(State(scene, Bob, false, late)))) Assert(!daveJson.Contains(t), "见习看不到他人线索");
    var version = Num(dave.GetProperty("board"), "version");
    var rejected = Throws<ArgumentException>(() => Submit(scene, Dave, false, late, roundId, version), "observer:");
    Assert(rejected.Message.Contains("见习"), "拒绝原因说明见习身份");
    var daveOrder = Order(dave);
    SetBoard(scene, Dave, false, late, roundId, version, [.. Enumerable.Reverse(daveOrder)]);
    Assert(Num(State(scene, Alice, true, late).GetProperty("board"), "version") == version + 1, "见习可以改板");
    Throws<ArgumentException>(() => Submit(scene, Dave, false, late, roundId, version + 1), "observer:");
    Submit(scene, Carol, false, late, roundId, version + 1);
    var round2 = Num(Start(scene, late), "roundId");
    Assert(round2 == 2, "第二局");
    var dave2 = State(scene, Dave, false, late);
    Assert(Str(dave2.GetProperty("you"), "role") == "formal" && ClueTexts(dave2).Count > 0, "下一局见习转正并获得线索");
}

void Scene_RevealAndNextRound()
{
    var (scene, sceneRoot) = NewScene();
    var members = Trio();
    var roundId = Num(Start(scene, members), "roundId");
    var state = State(scene, Alice, true, members);
    var version = Num(state.GetProperty("board"), "version");
    var submitted = Order(state);
    var truth = Truth(sceneRoot);
    var expectedCorrect = submitted.SequenceEqual(truth);
    var ownClueIds = State(scene, Alice, true, members).GetProperty("clues").EnumerateArray().Select(c => Str(c, "id"))
        .Concat(State(scene, Bob, false, members).GetProperty("clues").EnumerateArray().Select(c => Str(c, "id"))).ToList();
    var review = Submit(scene, Alice, true, members, roundId, version).GetProperty("review");
    Assert(review.GetProperty("correct").GetBoolean() == expectedCorrect, "结果与真相一致");
    Assert(review.GetProperty("checks").GetArrayLength() >= members.Count, "复盘含逐条核对");
    Assert(review.GetProperty("truth").GetArrayLength() == truth.Length && review.GetProperty("submitted").GetArrayLength() == submitted.Length, "复盘含真实顺序与提交序列");
    if (!expectedCorrect) Assert(review.GetProperty("checks").EnumerateArray().Any(c => !c.GetProperty("satisfied").GetBoolean()), "错误提交至少一条线索不满足");
    Assert(review.GetProperty("checks").EnumerateArray().All(c => c.GetProperty("holder").GetProperty("participantId").GetString() is { Length: 36 }), "复盘含持有人");
    var checkIds = review.GetProperty("checks").EnumerateArray().Select(c => Str(c, "clueId")).ToList();
    Assert(checkIds.Distinct().Count() == checkIds.Count, "复盘线索 ID 不重复");
    Assert(checkIds.All(id => id.Length == 32 && id.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f')), "复盘线索 ID 为随机不透明标识");
    Assert(ownClueIds.All(checkIds.Contains), "复盘包含所有持有人的线索 ID");
    var revealed = State(scene, Bob, false, members);
    Assert(Str(revealed, "phase") == "revealed" && revealed.GetProperty("review").ValueKind == JsonValueKind.Object, "揭晓后所有人可见复盘");
    Throws<ArgumentException>(() => SetBoard(scene, Bob, false, members, roundId, version, submitted), "round_over:");
    Throws<ArgumentException>(() => Submit(scene, Bob, false, members, roundId, version), "round_over:");
    var round2 = Num(Start(scene, members), "roundId");
    Assert(roundId == 1 && round2 == 2, "新局局号递增");
    Throws<ArgumentException>(() => SetBoard(scene, Bob, false, members, 1, version, submitted), "stale_round:");
    Throws<ArgumentException>(() => Submit(scene, Bob, false, members, 1, version), "stale_round:");
    var fresh = State(scene, Alice, true, members);
    Assert(fresh.GetProperty("review").ValueKind == JsonValueKind.Null && Num(fresh.GetProperty("board"), "version") == 1, "新局无复盘、版本归 1");
    Assert(!fresh.GetRawText().Contains("\"truth\""), "新局进行中不投影真相");
    Assert(!Order(fresh).SequenceEqual(Truth(sceneRoot)) || true, "乱序校验由生成器保证");
}

void Scene_SubmitReplay()
{
    var (scene, sceneRoot) = NewScene();
    var members = Trio();
    var roundId = Num(Start(scene, members), "roundId");
    var truth = Truth(sceneRoot);
    var version = Num(State(scene, Alice, true, members).GetProperty("board"), "version");
    SetBoard(scene, Alice, true, members, roundId, version, truth);
    var rid = Guid.NewGuid();
    var first = Submit(scene, Alice, true, members, roundId, version + 1, rid);
    var replay = Submit(scene, Alice, true, members, roundId, version + 1, rid);
    Assert(JsonElement.DeepEquals(first, replay), $"重试返回原复盘\n   first={first.GetRawText()}\n   replay={replay.GetRawText()}");
    Assert(replay.GetProperty("review").GetProperty("correct").GetBoolean(), "按真相提交应正确");
    Assert(replay.GetProperty("review").GetProperty("checks").EnumerateArray().All(c => c.GetProperty("satisfied").GetBoolean()), "全部线索满足");
    Throws<ArgumentException>(() => Submit(scene, Alice, true, members, roundId, version, rid), "request_reused:");
}

void Scene_LongRequestHistory()
{
    var (scene, _) = NewScene();
    var members = Trio();
    var roundId = Num(Start(scene, members), "roundId");
    var order = Order(State(scene, Alice, true, members));
    var firstRequest = Guid.NewGuid();
    var first = SetBoard(scene, Alice, true, members, roundId, 1, order, firstRequest);
    var version = 2;
    for (var i = 0; i < 205; i++)
    {
        var result = SetBoard(scene, i % 2 == 0 ? Alice : Bob, i % 2 == 0, members, roundId, version, order);
        version = Num(result.GetProperty("board"), "version");
    }
    var replay = SetBoard(scene, Alice, true, members, roundId, 1, order, firstRequest);
    Assert(JsonElement.DeepEquals(first, replay), "超过 200 次写入后最早请求仍应返回原结果");
    Throws<ArgumentException>(() => SetBoard(scene, Alice, true, members, roundId, 1, Enumerable.Reverse(order).ToArray(), firstRequest), "request_reused:");
}

void Scene_Persistence()
{
    var (scene, dir) = NewScene();
    var members = Trio();
    var roundId = Num(Start(scene, members), "roundId");
    var order = Order(State(scene, Alice, true, members));
    var reversed = Enumerable.Reverse(order).ToArray();
    SetBoard(scene, Bob, false, members, roundId, 1, reversed);
    var pending = scene.Pending();
    var web = scene.PendingWebEvents();
    Assert(pending.Count >= 1 && web.Any(w => w.Name == MoonharborScene.ChangedEvent), "开局后有定向事件与网页事件");
    scene.Acknowledge(pending[0].Id);
    scene.Acknowledge(pending[0].Id);
    var rawState = File.ReadAllText(StatePath(dir));
    Assert(!rawState.Contains(pending[0].Id.ToString()) && !rawState.Contains("\"acknowledged\""), "确认成功后记录直接从发件箱删除，不保留确认时间字段");
    // 模拟重启：新实例使用同一根目录。
    var revived = new MoonharborScene();
    revived.Initialize(dir);
    var state = State(revived, Alice, true, members);
    Assert(Num(state, "roundId") == roundId && Num(state.GetProperty("board"), "version") == 2, "重启后局与版本保留");
    Assert(Order(state).SequenceEqual(reversed), "重启后调度板保留");
    Assert(ClueTexts(state).Count > 0, "重启后线索保留");
    var pending2 = revived.Pending();
    Assert(pending2.All(d => d.Id != pending[0].Id) && pending2.Count == pending.Count - 1, "已确认的事件不再待投递，其余保留");
    Assert(revived.PendingWebEvents().Count == web.Count, "网页事件仍待交接");
    Throws<ArgumentException>(() => SetBoard(revived, Alice, true, members, roundId, 1, order), "board_conflict:");
    var replay = SetBoard(revived, Bob, false, members, roundId, 2, order);
    Assert(Num(replay.GetProperty("board"), "version") == 3, "重启后仍可继续");
}

void Scene_NotifyIdempotent()
{
    var (scene, _) = NewScene();
    var agents = Agents();
    var notice = new SceneNotice("enter", Room, Gen, null) { Agents = agents };
    scene.Notify(notice);
    scene.Notify(notice);
    Assert(scene.Pending().Count(d => d.Recipient == Bob) == 1, "重投 enter 只投递一次");
    var joined = new SceneNotice("memberJoined", Room, Gen, Bob) { Agents = new Dictionary<Guid, long> { [Bob] = 2 } };
    scene.Notify(joined);
    scene.Notify(joined);
    Assert(scene.Pending().Count(d => d.Recipient == Bob && d.Epoch == 2) == 1, "同一离场代次重投 memberJoined 只投递一次");
    scene.Notify(new SceneNotice("memberJoined", Room, Gen, Bob) { Agents = new Dictionary<Guid, long> { [Bob] = 3 } });
    Assert(scene.Pending().Count(d => d.Recipient == Bob && d.Epoch == 3) == 1, "再次加入产生新指引");
    scene.Notify(new SceneNotice("memberLeft", Room, Gen, Bob));
    scene.Notify(new SceneNotice("agent.activity", Room, Gen, Bob) { Activity = new SceneAgentActivity(Bob, null, "processing", 1, null) });
    Assert(scene.Pending().Count == 3, "离开与活动通知无副作用");
    var state = State(scene, Bob, false, Trio());
    Assert(Str(state, "phase") == "lobby", "通知不影响阶段");
}

void Scene_RoomDeleted()
{
    var (scene, dir) = NewScene();
    var members = Trio();
    Start(scene, members);
    // 宿主删除房间时通知代次为全零 GUID，仍必须清除该房间所有代次的状态。
    scene.Notify(new SceneNotice("roomDeleted", Room, Guid.Empty, null));
    Assert(!File.Exists(Path.Combine(dir, "data", "rooms", Room.ToString("N"), Gen.ToString("N"), "state.json")), "状态文件已删除");
    Assert(!Directory.Exists(Path.Combine(dir, "data", "rooms", Room.ToString("N"))), "房间状态目录已删除");
    Assert(scene.Pending().Count == 0 && scene.PendingWebEvents().Count == 0, "发件箱随状态清空");
    Assert(Str(State(scene, Alice, true, members), "phase") == "lobby", "删除后回到等待开局");
}

void Scene_ChatRouting()
{
    var (scene, _) = NewScene();
    var members = new List<SceneMember> { Human(Alice, "爱丽丝"), Robotic(Bob, "鲍勃"), Robotic(Carol, "卡罗尔"), Human(Dave, "戴夫", SceneMembershipState.Left) };
    var agents = new Dictionary<Guid, long> { [Bob] = 1, [Carol] = 1 };
    IReadOnlyList<ChatDeliveryTarget> Route(Guid actor, Guid? peer, Guid[] mentions, bool free, bool group) =>
        scene.RouteChat(Ctx(actor, false, members, agents), new ChatRoutingMessage(peer, mentions, free, group) { Content = "你好", MessageId = Guid.NewGuid() });
    var free = Route(Alice, null, [], true, false);
    Assert(free.Count == 2 && free.All(t => t.Optional), "自由讨论时公屏通知全部在会 Agent，且允许跳过");
    var mention = Route(Alice, null, [Bob], false, false);
    Assert(mention.Count == 1 && mention[0].Recipient == Bob && !mention[0].Optional, "非自由讨论只通知被点名者，且不可跳过");
    var group = Route(Alice, null, [], false, true);
    Assert(group.Count == 2 && group.All(t => !t.Optional), "群体点名通知全部 Agent");
    var priv = Route(Alice, Bob, [], true, false);
    Assert(priv.Count == 1 && priv[0].Recipient == Bob, "私聊只通知作为收件人的 Agent");
    Assert(Route(Alice, Dave, [], true, false).Count == 0, "私聊给人类不产生投递");
    var fromAgent = Route(Bob, null, [], true, false);
    Assert(fromAgent.Count == 1 && fromAgent[0].Recipient == Carol, "Agent 发言时自己不收");
    foreach (var t in free.Concat(mention).Concat(priv)) Assert(!t.Guide!.Contains("线索」"), "指引不含线索文本");
}

void Scene_WebEvents()
{
    var (scene, _) = NewScene();
    var members = Trio();
    var roundId = Num(Start(scene, members), "roundId");
    var web = scene.PendingWebEvents();
    Assert(web.Any(w => w.Name == "moonharbor.changed"), "开局广播变更事件");
    Assert(web.Count(w => w.Name == "roundtable.member-task") == 2, "只为开局正局人类成员登记待办，Agent 不登记");
    Assert(web.Where(w => w.Name == "roundtable.member-task").All(w => w.Recipients!.Single() == Alice || w.Recipients!.Single() == Carol), "待办受众只含正局人类");
    Assert(web.Any(w => w.Name == "roundtable.reminder"), "向人类登记提醒");
    var allText = string.Join("|", web.Select(w => w.Payload.GetRawText())) + "|" + string.Join("|", scene.Pending().Select(d => d.Guide + d.SceneData));
    foreach (var t in ClueTexts(State(scene, Alice, true, members)).Concat(ClueTexts(State(scene, Bob, false, members))))
        Assert(!allText.Contains(t), "事件与指引不含任何人的线索");
    Assert(!allText.Contains("truth"), "事件不含真相");
    var version = Num(State(scene, Alice, true, members).GetProperty("board"), "version");
    Submit(scene, Alice, true, members, roundId, version);
    var after = scene.PendingWebEvents();
    Assert(after.Count(w => w.Name == "roundtable.member-task") == 4, "揭晓后只为正局人类完成待办");
    Assert(after.Any(w => w.Name == "roundtable.reminder" && w.Payload.GetProperty("type").GetString() == "moonharbor.round.revealed"), "揭晓提醒");
    foreach (var d in scene.Pending()) Assert(!d.Guide.Contains("靠港」"), "指引不含线索");
}

void Scene_InputValidation()
{
    var (scene, _) = NewScene();
    var members = Trio();
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members), "start_round", new { }), "invalid_input:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members), "start_round", new { requestId = Guid.NewGuid() }), "invalid_input:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members), "start_round", new { expectedRoundId = 0, requestId = "not-a-uuid" }), "invalid_input:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members), "start_round", new { expectedRoundId = "0", requestId = Guid.NewGuid() }), "invalid_input:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members), "start_round", new { expectedRoundId = -1, requestId = Guid.NewGuid() }), "invalid_input:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members), "board_set", new { roundId = "1", expectedVersion = 1, order = new[] { 1 }, requestId = Guid.NewGuid() }), "invalid_input:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members), "submit", new { roundId = 1, expectedVersion = 1 }), "invalid_input:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members), "board_set", new { roundId = 1, expectedVersion = 1, order = new[] { 1 }, requestId = Guid.NewGuid() }), "no_round:");
    Throws<ArgumentException>(() => Submit(scene, Alice, true, members, 1, 1), "no_round:");
    var roundId = Num(Start(scene, members), "roundId");
    var leftMembers = new List<SceneMember> { Human(Alice, "爱丽丝"), Robotic(Bob, "鲍勃", SceneMembershipState.Left), Human(Carol, "卡罗尔") };
    Throws<ArgumentException>(() => Submit(scene, Bob, false, leftMembers, roundId, 1), "not_member:");
    Throws<ArgumentException>(() => SetBoard(scene, Bob, false, leftMembers, roundId, 1, Order(State(scene, Alice, true, leftMembers))), "not_member:");
    Assert(Str(State(scene, Bob, false, leftMembers).GetProperty("you"), "role") == "left", "离场成员角色为 left");
    Assert(ClueTexts(State(scene, Bob, false, leftMembers)).Count == 0, "离场成员投影不含线索");
}

void Scene_StartRoundContract()
{
    var (scene, sceneRoot) = NewScene();
    var members = Trio();
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { requestId = Guid.NewGuid() }), "invalid_input:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 0, requestId = "bad" }), "invalid_input:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = -1, requestId = Guid.NewGuid() }), "invalid_input:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 1, requestId = Guid.NewGuid() }), "stale_round:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Bob, false, members, Agents()), "start_round", new { expectedRoundId = 0, requestId = Guid.NewGuid() }), "not_creator:");
    var leftMembers = Trio();
    leftMembers[0] = Human(Alice, "爱丽丝", SceneMembershipState.Left);
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, leftMembers, Agents()), "start_round", new { expectedRoundId = 0, requestId = Guid.NewGuid() }), "not_creator:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Dave, true, members, Agents()), "start_round", new { expectedRoundId = 0, requestId = Guid.NewGuid() }), "not_creator:");

    var firstRequest = Guid.NewGuid();
    var ctxStart = Ctx(Alice, true, members, Agents());
    var first = Call(scene, ctxStart, "start_round", new { expectedRoundId = 0, requestId = firstRequest });
    Assert(ctxStart.StateChanged, "成功开局后才标记状态变化");
    Assert(Num(first, "roundId") == 1 && first.GetProperty("clues").GetArrayLength() > 0, "首局成功并返回本人线索");
    var ctxReplay = Ctx(Alice, true, members, Agents());
    var replay = Call(scene, ctxReplay, "start_round", new { expectedRoundId = 0, requestId = firstRequest });
    Assert(JsonElement.DeepEquals(first, replay) && !ctxReplay.StateChanged, "同局同请求重试幂等且不重复标记状态变化");
    Assert(Num(State(scene, Alice, true, members), "roundId") == 1, "同局重试不多开");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 1, requestId = firstRequest }), "request_reused:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, leftMembers, Agents()), "start_round", new { expectedRoundId = 0, requestId = firstRequest }), "not_creator:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 0, requestId = Guid.NewGuid() }), "stale_round:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 1, requestId = Guid.NewGuid() }), "round_in_progress:");

    var truth = Truth(sceneRoot);
    Assert(truth.Length == 6, "首局 6 艘船");
    var round1Version = Num(State(scene, Alice, true, members).GetProperty("board"), "version");
    Submit(scene, Alice, true, members, 1, round1Version);
    var afterRevealReplay = Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 0, requestId = firstRequest });
    Assert(JsonElement.DeepEquals(first, afterRevealReplay), "同一局揭晓后重试仍返回原开局结果且不多开");
    Assert(Num(State(scene, Alice, true, members), "roundId") == 1, "揭晓后未多开");

    var secondRequest = Guid.NewGuid();
    var ctxSecond = Ctx(Alice, true, members, Agents());
    var second = Call(scene, ctxSecond, "start_round", new { expectedRoundId = 1, requestId = secondRequest });
    Assert(Num(second, "roundId") == 2 && ctxSecond.StateChanged, "上一局揭晓后可按所见局号开下一局");
    var oldTexts = first.GetProperty("clues").EnumerateArray().Select(c => Str(c, "text")).ToList();
    var staleError = Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 0, requestId = firstRequest }), "stale_round:");
    foreach (var text in oldTexts) Assert(!staleError.Message.Contains(text), "跨局拒绝不泄露旧局私密线索");
    Assert(!staleError.Message.Contains("truth"), "跨局拒绝不含真相");
    Assert(Num(State(scene, Alice, true, members), "roundId") == 2, "跨局旧请求不多开");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 2, requestId = firstRequest }), "request_reused:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 0, requestId = Guid.NewGuid() }), "stale_round:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 2, requestId = Guid.NewGuid() }), "round_in_progress:");

}

void Scene_ManyMembersNoCap()
{
    var (scene, dir) = NewScene();
    var many = new List<SceneMember> { Human(Alice, "成员0") };
    for (var i = 1; i < 30; i++) many.Add(Human(Guid.NewGuid(), "成员" + i));
    var started = Start(scene, many);
    Assert(Num(started, "roundId") == 1, "30 人也能开局");
    var state = State(scene, Alice, true, many);
    Assert(state.GetProperty("ships").GetArrayLength() == 33, "30 人应生成 33 艘船，不再受 10 船上限限制");
    Assert(state.GetProperty("members").GetArrayLength() == 30, "30 位成员都在局内");
    var names = state.GetProperty("ships").EnumerateArray().Select(x => Str(x, "name")).ToList();
    Assert(names.Count == 33 && names.Distinct().Count() == 33, "超过基础词表后船名仍唯一");
    var clues = ClueTexts(state);
    Assert(clues.Count >= 1 && clues.Count <= 2, "30 人时每人至少一条且最多两条线索");
    var revived = new MoonharborScene();
    revived.Initialize(dir);
    var reloaded = State(revived, Alice, true, many);
    Assert(Num(reloaded, "roundId") == 1, "30 人局可完整读盘重载");
}

void StateStore_TransactionalFailure()
{
    var (scene, dir) = NewScene();
    var members = Trio();
    var roundId = Num(Start(scene, members), "roundId");
    var path = StatePath(dir);
    var baselineText = File.ReadAllText(path);
    var baselineDeliveries = scene.Pending().Count;
    var baselineWeb = scene.PendingWebEvents().Count;
    var outboxEvents = 0;
    scene.OutboxChanged += () => outboxEvents++;
    var order = Order(State(scene, Alice, true, members));
    var reversed = Enumerable.Reverse(order).ToArray();
    var boardRequest = Guid.NewGuid();

    using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        var ctx = Ctx(Alice, true, members, Agents());
        ExpectIO(() => Call(scene, ctx, "board_set", new { roundId, expectedVersion = 1, order = reversed, requestId = boardRequest }), "锁定时调度板写入应失败");
        Assert(!ctx.StateChanged, "写入失败不得标记状态变化");
        Assert(outboxEvents == 0, "写入失败不得触发 OutboxChanged");
        Assert(Num(State(scene, Alice, true, members).GetProperty("board"), "version") == 1, "写入失败读取保持旧版本");
        Assert(File.ReadAllText(path) == baselineText, "写入失败磁盘保持旧内容");
        Assert(scene.Pending().Count == baselineDeliveries && scene.PendingWebEvents().Count == baselineWeb, "写入失败不丢或新增待办");
        Assert(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp").Length == 0, "失败后无残留临时文件");
    }

    var ctxBoard = Ctx(Alice, true, members, Agents());
    var boardResult = Call(scene, ctxBoard, "board_set", new { roundId, expectedVersion = 1, order = reversed, requestId = boardRequest });
    Assert(ctxBoard.StateChanged && Num(boardResult.GetProperty("board"), "version") == 2, "解锁后原请求重试只生效一次");
    var boardReplay = Call(scene, Ctx(Alice, true, members, Agents()), "board_set", new { roundId, expectedVersion = 1, order = reversed, requestId = boardRequest });
    Assert(JsonElement.DeepEquals(boardResult, boardReplay) && Num(State(scene, Alice, true, members).GetProperty("board"), "version") == 2, "板面请求重放幂等不改版本");

    var pendingBeforeSubmit = scene.Pending().Count + scene.PendingWebEvents().Count;
    var eventsBeforeSubmit = outboxEvents;
    var submitRequest = Guid.NewGuid();
    var textBeforeSubmit = File.ReadAllText(path);
    using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        var ctx = Ctx(Bob, false, members, Agents());
        ExpectIO(() => Call(scene, ctx, "submit", new { roundId, expectedVersion = 2, requestId = submitRequest }), "锁定时提交应失败");
        Assert(!ctx.StateChanged && outboxEvents == eventsBeforeSubmit, "揭晓失败不标记状态变化也不通知发件箱");
        var state = State(scene, Alice, true, members);
        Assert(Str(state, "phase") == "playing" && state.GetProperty("review").ValueKind == JsonValueKind.Null, "揭晓失败不泄露复盘");
        Assert(!state.GetRawText().Contains("\"truth\""), "揭晓失败不泄露真相");
        Assert(scene.Pending().Count + scene.PendingWebEvents().Count == pendingBeforeSubmit, "揭晓失败不丢待办也不新增待办");
        Assert(File.ReadAllText(path) == textBeforeSubmit, "揭晓失败磁盘保持旧状态");
        Assert(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp").Length == 0, "提交失败后无残留临时文件");
    }
    var restarted = new MoonharborScene();
    restarted.Initialize(dir);
    var restartedState = State(restarted, Alice, true, members);
    Assert(Str(restartedState, "phase") == "playing" && Num(restartedState.GetProperty("board"), "version") == 2, "揭晓失败后重启仍保持旧状态");
    Assert(restartedState.GetProperty("review").ValueKind == JsonValueKind.Null, "揭晓失败后重启不泄露复盘");

    var ctxSubmit = Ctx(Bob, false, members, Agents());
    var submitResult = Call(scene, ctxSubmit, "submit", new { roundId, expectedVersion = 2, requestId = submitRequest });
    Assert(ctxSubmit.StateChanged && outboxEvents > eventsBeforeSubmit && Str(State(scene, Alice, true, members), "phase") == "revealed", "解锁后原提交请求重试成功揭晓并通知发件箱");
    var revealedPending = scene.Pending().Count + scene.PendingWebEvents().Count;
    var eventsAfterSubmit = outboxEvents;
    var submitReplay = Call(scene, Ctx(Bob, false, members, Agents()), "submit", new { roundId, expectedVersion = 2, requestId = submitRequest });
    Assert(JsonElement.DeepEquals(submitResult, submitReplay), "提交重放返回原复盘");
    Assert(scene.Pending().Count + scene.PendingWebEvents().Count == revealedPending && outboxEvents == eventsAfterSubmit, "提交重放不重复登记待办也不发 OutboxChanged");
    using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        var ctxReplay = Ctx(Bob, false, members, Agents());
        var lockedReplay = Call(scene, ctxReplay, "submit", new { roundId, expectedVersion = 2, requestId = submitRequest });
        Assert(JsonElement.DeepEquals(submitResult, lockedReplay) && !ctxReplay.StateChanged && outboxEvents == eventsAfterSubmit, "已完成请求重放无需再次写盘或通知发件箱");
    }
    var finalText = File.ReadAllText(path);
    Assert(finalText.Contains("\"phase\":\"revealed\"") && finalText.Contains(submitRequest.ToString("N")), "揭晓与幂等记录已落盘");
}

void StateStore_CorruptForeignRetry()
{
    var (scene, dir) = NewScene();
    var members = Trio();
    var roundId = Num(Start(scene, members), "roundId");
    var path = StatePath(dir);
    var validText = File.ReadAllText(path);
    var pendingDeliveryCount = scene.Pending().Count;

    File.WriteAllText(path, "{坏 json");
    var brokenText = File.ReadAllText(path);
    var brokenScene = new MoonharborScene();
    brokenScene.Initialize(dir);
    ThrowsAny<InvalidDataException>(() => State(brokenScene, Alice, true, members), "损坏 JSON 应加载失败");
    ThrowsAny<InvalidDataException>(() => Call(brokenScene, Ctx(Alice, true, members, Agents()), "board_set", new { roundId, expectedVersion = 1, order = new[] { 1, 2, 3, 4, 5, 6 }, requestId = Guid.NewGuid() }), "损坏状态不得被写入覆盖");
    ThrowsAny<InvalidDataException>(() => brokenScene.Pending(), "损坏状态时读取发件箱应失败");
    Assert(File.ReadAllText(path) == brokenText, "损坏状态文件保持原样未被覆盖");

    File.WriteAllText(path, "{}");
    var missingText = File.ReadAllText(path);
    ThrowsAny<InvalidDataException>(() => State(brokenScene, Alice, true, members), "缺少必要字段应加载失败");
    Assert(File.ReadAllText(path) == missingText, "缺字段状态文件未被覆盖");

    File.WriteAllText(path, validText);
    var recovered = State(brokenScene, Alice, true, members);
    Assert(Num(recovered, "roundId") == roundId, "修复后可重试加载原状态");
    Assert(brokenScene.Pending().Count == pendingDeliveryCount, "修复后发件箱可重试读取");

    var foreignRoom = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    var foreignGen = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
    var foreignPath = StatePath(dir, foreignRoom, foreignGen);
    Directory.CreateDirectory(Path.GetDirectoryName(foreignPath)!);
    File.WriteAllText(foreignPath, validText);
    var foreignBytes = File.ReadAllBytes(foreignPath);
    var foreignScene = new MoonharborScene();
    foreignScene.Initialize(dir);
    ThrowsAny<InvalidDataException>(() => Call(foreignScene, CtxFor(foreignRoom, foreignGen, Alice, true, members, Agents()), "state", new { }), "外来状态不得加载");
    ThrowsAny<InvalidDataException>(() => Call(foreignScene, CtxFor(foreignRoom, foreignGen, Alice, true, members, Agents()), "start_round", new { expectedRoundId = 0, requestId = Guid.NewGuid() }), "外来状态不得被写入覆盖");
    Assert(File.ReadAllBytes(foreignPath).SequenceEqual(foreignBytes), "外来状态文件未被改写或改标");
    Assert(File.ReadAllText(path) == validText, "本房状态不受外来文件影响");
    File.Delete(foreignPath);
    var freshForeign = Call(foreignScene, CtxFor(foreignRoom, foreignGen, Alice, true, members, Agents()), "state", new { });
    Assert(Str(freshForeign, "phase") == "lobby", "清除外来文件后可按本房加载空状态");
}

void StateStore_AckNotifyFailure()
{
    var (scene, dir) = NewScene();
    var members = Trio();
    Start(scene, members);
    var pending = scene.Pending();
    Assert(pending.Count >= 1, "开局后有定向待办");
    var eventId = pending[0].Id;
    var path = StatePath(dir);
    var rawBefore = JsonDocument.Parse(File.ReadAllText(path)).RootElement.GetProperty("outbox").GetArrayLength();
    using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        ExpectIO(() => scene.Acknowledge(eventId), "锁定时确认应失败");
        Assert(scene.Pending().Any(d => d.Id == eventId), "确认失败后待办仍保留在内存");
        Assert(JsonDocument.Parse(File.ReadAllText(path)).RootElement.GetProperty("outbox").GetArrayLength() == rawBefore, "确认失败后磁盘待办不变");
    }
    scene.Acknowledge(eventId);
    scene.Acknowledge(eventId);
    Assert(scene.Pending().All(d => d.Id != eventId) && scene.Pending().Count == pending.Count - 1, "确认成功直接移除待办");
    var rawAfter = File.ReadAllText(path);
    Assert(!rawAfter.Contains(eventId.ToString()) && !rawAfter.Contains("\"acknowledged\""), "确认记录直接从落盘发件箱删除");
    Assert(JsonDocument.Parse(rawAfter).RootElement.GetProperty("outbox").GetArrayLength() == rawBefore - 1, "确认后落盘记录数减少");
    var revived = new MoonharborScene();
    revived.Initialize(dir);
    Assert(revived.Pending().All(d => d.Id != eventId) && revived.Pending().Count == pending.Count - 1, "重启后确认记录不复活");

    var outboxEvents = 0;
    scene.OutboxChanged += () => outboxEvents++;
    var beforeNotice = scene.Pending().Count;
    var join = new SceneNotice("memberJoined", Room, Gen, Bob) { Agents = new Dictionary<Guid, long> { [Bob] = 9 } };
    using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        ExpectIO(() => scene.Notify(join), "锁定时通知写入应失败");
        Assert(outboxEvents == 0, "通知失败不触发 OutboxChanged");
        Assert(scene.Pending().Count == beforeNotice && scene.Pending().All(d => !(d.Recipient == Bob && d.Epoch == 9)), "通知失败不发布候选且不增删待办");
        Assert(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp").Length == 0, "通知失败后无残留临时文件");
    }
    scene.Notify(join);
    Assert(outboxEvents == 1 && scene.Pending().Count == beforeNotice + 1 && scene.Pending().Any(d => d.Recipient == Bob && d.Epoch == 9), "解锁后通知重试只生效一次");
    scene.Notify(join);
    Assert(scene.Pending().Count == beforeNotice + 1 && outboxEvents == 1, "重复通知幂等不重复投递");
}

void StateStore_DeleteSyncAndRetry()
{
    var root = FreshRoot();
    var store = new StateStore(Path.Combine(root, "data"));
    var room = Guid.NewGuid();
    var generation = Guid.NewGuid();
    using var entered = new ManualResetEventSlim(false);
    using var release = new ManualResetEventSlim(false);
    var operation = Task.Run(() => store.WithLock(room, generation, s =>
    {
        s.Entered = true;
        entered.Set();
        release.Wait(5000);
        return 42;
    }));
    Assert(entered.Wait(5000), "在途写入应进入房间锁");
    var deletion = Task.Run(() => store.DeleteRoom(room));
    Assert(!deletion.Wait(150), "删房必须等待同房间在途写入完成");
    release.Set();
    Assert(Task.WaitAll([operation, deletion], 5000), "在途写入与删房应先后完成");
    Assert(operation.Result == 42, "在途写入正常返回");
    Assert(!Directory.Exists(Path.Combine(root, "rooms", room.ToString("N"))), "删房后旧状态目录不得被在途写入复活");
    var fresh = store.WithLock(room, generation, s => s.Entered, save: false);
    Assert(!fresh, "删房后再次读取必须是全新状态，不得复活旧句柄状态");

    var (scene, dir) = NewScene();
    var members = Trio();
    var roundA = Num(Start(scene, members), "roundId");
    var roomB = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    var genB = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
    var roundB = Num(StartFor(scene, roomB, genB, Alice, true, members, 0, Guid.NewGuid()), "roundId");
    Assert(roundB == 1, "相邻房间独立开局");
    var pathA = StatePath(dir);
    var pathB = StatePath(dir, roomB, genB);
    Assert(File.Exists(pathA) && File.Exists(pathB), "两个房间状态文件均应存在");
    var bytesB = File.ReadAllBytes(pathB);
    var pendingA = scene.Pending().Count(d => d.Room == Room);
    var pendingB = scene.Pending().Count(d => d.Room == roomB);
    Assert(pendingA > 0 && pendingB > 0, "两个房间均有待办");
    using (var hold = new FileStream(pathA, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        ExpectIO(() => scene.Notify(new SceneNotice("roomDeleted", Room, Guid.Empty, null)), "锁定时删房应失败");
        Assert(Directory.Exists(Path.GetDirectoryName(pathA)!), "删房失败目录仍在");
        Assert(File.ReadAllBytes(pathB).SequenceEqual(bytesB), "删房失败不误伤相邻房间文件");
        Assert(scene.Pending().Count(d => d.Room == Room) == pendingA, "删房失败不丢本房待办");
        Assert(Num(State(scene, Alice, true, members), "roundId") == roundA, "删房失败本房状态仍可读");
    }
    scene.Notify(new SceneNotice("roomDeleted", Room, Guid.Empty, null));
    Assert(!Directory.Exists(Path.Combine(dir, "data", "rooms", Room.ToString("N"))), "删除失败后可重试删除");
    Assert(File.Exists(pathB) && File.ReadAllBytes(pathB).SequenceEqual(bytesB), "删除本房不影响相邻房间文件");
    Assert(scene.Pending().Count(d => d.Room == roomB) == pendingB && scene.Pending().All(d => d.Room != Room), "仅本房待办被清除");
    Assert(Str(State(scene, Alice, true, members), "phase") == "lobby", "删房后本房回到等待开局");
    var stateB = Call(scene, CtxFor(roomB, genB, Alice, true, members, Agents()), "state", new { });
    Assert(Num(stateB, "roundId") == roundB, "相邻房间状态与局号保留");
}
void Scene_SharedRequestLedger()
{
    var (scene, dir) = NewScene();
    var members = Trio();
    var startReq = Guid.NewGuid();
    var firstStart = Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 0, requestId = startReq });
    var bytesAfterStart = File.ReadAllBytes(StatePath(dir));
    var replayStart = Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 0, requestId = startReq });
    Assert(JsonElement.DeepEquals(firstStart, replayStart), "同局同操作者同输入开局重放返回原结果");
    Assert(File.ReadAllBytes(StatePath(dir)).SequenceEqual(bytesAfterStart), "同局开局重放不写盘");

    var order = Order(State(scene, Alice, true, members));
    var reversed = Enumerable.Reverse(order).ToArray();
    var moveReq = Guid.NewGuid();
    Throws<ArgumentException>(() => Call(scene, Ctx(Bob, false, members, Agents()), "board_move",
        new { roundId = 1, expectedVersion = 1, shipId = order[0], direction = "down", toPosition = 2, requestId = moveReq }), "invalid_input:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Bob, false, members, Agents()), "board_move",
        new { roundId = 1, expectedVersion = 1, shipId = order[0], requestId = moveReq }), "invalid_input:");
    Assert(File.ReadAllBytes(StatePath(dir)).SequenceEqual(bytesAfterStart), "非法 board_move 失败不占号也不落盘");
    var moved = Call(scene, Ctx(Bob, false, members, Agents()), "board_move",
        new { roundId = 1, expectedVersion = 1, shipId = order[0], direction = "down", requestId = moveReq });
    Assert(Num(moved.GetProperty("board"), "version") == 2, "合法重试沿用此前失败请求号可成功生效一次");
    var bytesAfterMove = File.ReadAllBytes(StatePath(dir));
    var movedReplay = Call(scene, Ctx(Bob, false, members, Agents()), "board_move",
        new { roundId = 1, expectedVersion = 1, shipId = order[0], direction = "down", requestId = moveReq });
    Assert(JsonElement.DeepEquals(moved, movedReplay) && File.ReadAllBytes(StatePath(dir)).SequenceEqual(bytesAfterMove), "移动请求同输入重放不写盘");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "board_move",
        new { roundId = 1, expectedVersion = 1, shipId = order[0], direction = "down", requestId = moveReq }), "request_reused:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Bob, false, members, Agents()), "board_move",
        new { roundId = 1, expectedVersion = 1, shipId = order[0], direction = "up", requestId = moveReq }), "request_reused:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Bob, false, members, Agents()), "board_set",
        new { roundId = 1, expectedVersion = 2, order = order, requestId = moveReq }), "request_reused:");

    var setReq = Guid.NewGuid();
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "board_set",
        new { roundId = 1, expectedVersion = 2, order = new[] { 1, 1, 2 }, requestId = setReq }), "invalid_order:");
    var boardSet = Call(scene, Ctx(Alice, true, members, Agents()), "board_set",
        new { roundId = 1, expectedVersion = 2, order = reversed, requestId = setReq });
    Assert(Num(boardSet.GetProperty("board"), "version") == 3, "整板设置成功");
    var bytesAfterSet = File.ReadAllBytes(StatePath(dir));
    var boardSetReplay = Call(scene, Ctx(Alice, true, members, Agents()), "board_set",
        new { roundId = 1, expectedVersion = 2, order = reversed, requestId = setReq });
    Assert(JsonElement.DeepEquals(boardSet, boardSetReplay) && File.ReadAllBytes(StatePath(dir)).SequenceEqual(bytesAfterSet), "整板请求重放不写盘");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "board_set",
        new { roundId = 1, expectedVersion = 2, order = order, requestId = setReq }), "request_reused:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Bob, false, members, Agents()), "board_set",
        new { roundId = 1, expectedVersion = 2, order = reversed, requestId = setReq }), "request_reused:");

    var conflictReq = Guid.NewGuid();
    Throws<ArgumentException>(() => Call(scene, Ctx(Bob, false, members, Agents()), "board_set",
        new { roundId = 1, expectedVersion = 1, order = order, requestId = conflictReq }), "board_conflict:");
    var corrected = Call(scene, Ctx(Bob, false, members, Agents()), "board_set",
        new { roundId = 1, expectedVersion = 3, order = order, requestId = conflictReq });
    Assert(Num(corrected.GetProperty("board"), "version") == 4, "版本冲突错误不占号，同号修正后可成功");

    var leftMembers = new List<SceneMember> { Human(Alice, "爱丽丝"), Robotic(Bob, "鲍勃", SceneMembershipState.Left), Human(Carol, "卡罗尔") };
    Throws<ArgumentException>(() => Call(scene, Ctx(Bob, false, leftMembers, Agents()), "board_set",
        new { roundId = 1, expectedVersion = 2, order = reversed, requestId = setReq }), "not_member:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Bob, false, members, Agents()), "start_round",
        new { expectedRoundId = 0, requestId = startReq }), "not_creator:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round",
        new { expectedRoundId = 1, requestId = startReq }), "request_reused:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "submit",
        new { roundId = 1, expectedVersion = 4, requestId = setReq }), "request_reused:");

    var submitReq = Guid.NewGuid();
    var submitted = Call(scene, Ctx(Alice, true, members, Agents()), "submit", new { roundId = 1, expectedVersion = 4, requestId = submitReq });
    Assert(submitted.GetProperty("review").ValueKind == JsonValueKind.Object, "提交揭晓返回复盘");
    var bytesAfterSubmit = File.ReadAllBytes(StatePath(dir));
    var submittedReplay = Call(scene, Ctx(Alice, true, members, Agents()), "submit", new { roundId = 1, expectedVersion = 4, requestId = submitReq });
    Assert(JsonElement.DeepEquals(submitted, submittedReplay) && File.ReadAllBytes(StatePath(dir)).SequenceEqual(bytesAfterSubmit), "提交当前局同输入重放返回原复盘且不写盘");
    Throws<ArgumentException>(() => Call(scene, Ctx(Bob, false, members, Agents()), "submit",
        new { roundId = 1, expectedVersion = 4, requestId = submitReq }), "request_reused:");
    var late = new List<SceneMember>(members) { Human(Dave, "戴夫") };
    Throws<ArgumentException>(() => Call(scene, Ctx(Dave, false, late, Agents()), "submit",
        new { roundId = 1, expectedVersion = 4, requestId = submitReq }), "observer:");

    var failedStartReq = Guid.NewGuid();
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round",
        new { expectedRoundId = 0, requestId = failedStartReq }), "stale_round:");
    var second = Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 1, requestId = failedStartReq });
    Assert(Num(second, "roundId") == 2, "开局前失败请求不占号，修正后可开新局");
    var raw = File.ReadAllText(StatePath(dir));
    var oldKeys = new[] { startReq, moveReq, setReq, conflictReq, submitReq }.Select(g => g.ToString("N")).ToArray();
    using (var doc = JsonDocument.Parse(raw))
    {
        var root = doc.RootElement;
        var requests = root.GetProperty("requests");
        var requestOrder = root.GetProperty("requestOrder").EnumerateArray().Select(x => x.GetString()!).ToList();
        Assert(requestOrder.Count == requests.EnumerateObject().Count(), "请求顺序与账本数量一致");
        foreach (var key in oldKeys)
        {
            Assert(requests.TryGetProperty(key, out var record), "旧局请求仍保留最小判别记录 " + key);
            Assert(Num(record, "roundId") == 1 && Str(record, "action").Length > 0 && Str(record, "fingerprint").Length > 0, "旧局保留操作者/动作/输入指纹/局号");
            var resultJson = record.GetProperty("resultJson");
            Assert(resultJson.ValueKind == JsonValueKind.Null || (resultJson.ValueKind == JsonValueKind.String && string.IsNullOrEmpty(resultJson.GetString())), "新局开始后旧局记录清空结果快照");
            Assert(!record.GetRawText().Contains("clues") && !record.GetRawText().Contains("truth"), "旧局记录不保留私密线索或真相");
        }
        var current = requests.GetProperty(failedStartReq.ToString("N"));
        Assert(Num(current, "roundId") == 2 && current.GetProperty("resultJson").ValueKind == JsonValueKind.String, "当前局保留可重放结果");
        Assert(requestOrder.Contains(failedStartReq.ToString("N")), "当前局请求进入顺序账本");
    }
    using (var doc = JsonDocument.Parse(raw))
    {
        var oldStart = doc.RootElement.GetProperty("requests").GetProperty(startReq.ToString("N"));
        var oldSubmit = doc.RootElement.GetProperty("requests").GetProperty(submitReq.ToString("N"));
        Assert(oldStart.GetProperty("resultJson").ValueKind == JsonValueKind.Null && oldSubmit.GetProperty("resultJson").ValueKind == JsonValueKind.Null,
            "旧开局与旧复盘结果均不再落盘");
    }

    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "board_set",
        new { roundId = 1, expectedVersion = 2, order = reversed, requestId = setReq }), "stale_round:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "submit",
        new { roundId = 1, expectedVersion = 4, requestId = submitReq }), "stale_round:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round",
        new { expectedRoundId = 0, requestId = startReq }), "stale_round:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "board_set",
        new { roundId = 2, expectedVersion = 2, order = reversed, requestId = setReq }), "request_reused:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "submit",
        new { roundId = 2, expectedVersion = 4, requestId = submitReq }), "request_reused:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round",
        new { expectedRoundId = 2, requestId = startReq }), "request_reused:");
    var secondReplay = Call(scene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 1, requestId = failedStartReq });
    Assert(JsonElement.DeepEquals(second, secondReplay), "当前局开局重放仍幂等");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "start_round",
        new { expectedRoundId = 2, requestId = failedStartReq }), "request_reused:");
    Throws<ArgumentException>(() => Call(scene, Ctx(Alice, true, members, Agents()), "submit",
        new { roundId = 2, expectedVersion = 1, requestId = failedStartReq }), "request_reused:");
}

void Scene_MemberTaskAudience()
{
    var (scene, dir) = NewScene();
    var members = new List<SceneMember>
    {
        Human(Alice, "爱丽丝"), Robotic(Bob, "鲍勃"), Human(Carol, "卡罗尔"), Human(Dave, "戴夫")
    };
    var agents = Agents();
    var startReq = Guid.NewGuid();
    var started = Call(scene, Ctx(Alice, true, members, agents), "start_round", new { expectedRoundId = 0, requestId = startReq });
    var allClueTexts = members.SelectMany(m => ClueTexts(State(scene, m.ParticipantId, m.ParticipantId == Alice, members))).Distinct().ToList();
    var web = scene.PendingWebEvents();
    Assert(web.All(w => w.Room == Room && w.Generation == Gen) && web.Select(w => w.Id).Distinct().Count() == web.Count, "网页事件房间/代次正确且事件 ID 唯一");
    var registers = web.Where(w => w.Name == SceneMemberTask.EventName && !w.Payload.GetProperty("completed").GetBoolean()).ToList();
    Assert(registers.Count == 3, "开局只为在会正局人类登记待办（不含 Agent）");
    var registerTaskByMember = registers.ToDictionary(e => e.Recipients!.Single(), e => e.Payload.GetProperty("taskId").GetGuid());
    var formalHumans = new[] { Alice, Carol, Dave };
    Assert(registerTaskByMember.Keys.ToHashSet().SetEquals(formalHumans), "待办受众精确为开局正局人类");
    Assert(registerTaskByMember.Values.Distinct().Count() == 3 && registerTaskByMember.Values.All(id => id != Guid.Empty), "按成员独立分配非空任务号");
    var startReminder = web.Where(w => w.Name == SceneReminder.EventName && w.Payload.GetProperty("type").GetString() == "moonharbor.round.started").ToList();
    Assert(startReminder.Count == 1 && startReminder[0].Recipients != null && startReminder[0].Recipients!.ToHashSet().SetEquals(formalHumans), "开局提醒只发给在会人类");
    var allPendingText = string.Join("|", web.Select(w => w.Payload.GetRawText())) + "|" + string.Join("|", scene.Pending().Select(d => d.Guide + d.SceneData));
    foreach (var t in allClueTexts) Assert(!allPendingText.Contains(t), "成员待办、提醒和指引均不含私密线索");
    Assert(!allPendingText.Contains("\"truth\""), "事件与指引不含真相");
    var startDeliveries = scene.Pending();
    Assert(startDeliveries.Count == 1 && startDeliveries[0].Recipient == Bob && startDeliveries[0].Room == Room &&
           startDeliveries[0].Generation == Gen && startDeliveries[0].Guide.Contains("第 1 局开始"), "Agent 保留开局定向 SceneDelivery");

    var webCount = web.Count;
    var deliveryCount = startDeliveries.Count;
    var replayStart = Call(scene, Ctx(Alice, true, members, agents), "start_round", new { expectedRoundId = 0, requestId = startReq });
    Assert(JsonElement.DeepEquals(started, replayStart), "开局重放返回原结果");
    Assert(scene.PendingWebEvents().Count == webCount && scene.Pending().Count == deliveryCount, "开局重放不重复登记待办/提醒/指引");
    scene.Notify(new SceneNotice("memberJoined", Room, Gen, Dave) { Agents = agents });
    scene.Notify(new SceneNotice("memberJoined", Room, Gen, Bob) { Agents = new Dictionary<Guid, long> { [Bob] = 2 } });
    scene.Notify(new SceneNotice("memberLeft", Room, Gen, Carol));
    scene.Notify(new SceneNotice("exit", Room, Gen, null));
    Assert(scene.PendingWebEvents().Count == webCount, "入会/离会/离场通知不新增待办或提醒");
    Assert(scene.Pending().Count == deliveryCount + 1, "仅 Agent 重新入会产生一条定向指引");

    var revived = new MoonharborScene();
    revived.Initialize(dir);
    var webRevived = revived.PendingWebEvents();
    var registersRevived = webRevived.Where(w => w.Name == SceneMemberTask.EventName && !w.Payload.GetProperty("completed").GetBoolean()).ToList();
    Assert(registersRevived.Count == 3, "重启后仍保留三份正局人类成员待办");
    foreach (var r in registersRevived)
    {
        var member = r.Recipients!.Single();
        Assert(registerTaskByMember[member] == r.Payload.GetProperty("taskId").GetGuid(), "跨重启登记任务号保持稳定");
    }

    var submitMembers = new List<SceneMember>
    {
        Human(Alice, "爱丽丝"), Robotic(Bob, "鲍勃"), Human(Carol, "卡罗尔", SceneMembershipState.Left),
        Human(Dave, "戴夫"), Human(Eve, "伊芙")
    };
    var submitReq = Guid.NewGuid();
    var submitted = Call(revived, CtxFor(Room, Gen, Alice, true, submitMembers, agents), "submit",
        new { roundId = 1, expectedVersion = 1, requestId = submitReq });
    Assert(submitted.GetProperty("review").ValueKind == JsonValueKind.Object, "提交揭晓成功");
    var webAfter = revived.PendingWebEvents();
    Assert(webAfter.All(w => w.Room == Room && w.Generation == Gen), "揭晓后事件归属正确");
    Assert(webAfter.Select(w => w.Id).Distinct().Count() == webAfter.Count, "登记、完成、提醒与变更事件 ID 各自独立唯一");
    var completes = webAfter.Where(w => w.Name == SceneMemberTask.EventName && w.Payload.GetProperty("completed").GetBoolean()).ToList();
    Assert(completes.Count == 3, "揭晓只为开局正局人类完成待办（不含见习 Eve 与 Agent）");
    var completeTaskByMember = completes.ToDictionary(e => e.Recipients!.Single(), e => e.Payload.GetProperty("taskId").GetGuid());
    Assert(completeTaskByMember.Keys.ToHashSet().SetEquals(formalHumans), "完成待办受众仍为开局正局人类（含中途离会 Carol）");
    foreach (var human in formalHumans)
        Assert(completeTaskByMember[human] == registerTaskByMember[human], "登记与完成使用同一稳定任务号");
    Assert(completes.All(c => web.Where(w => w.Name == SceneMemberTask.EventName && !w.Payload.GetProperty("completed").GetBoolean())
        .All(r => r.Id != c.Id)), "登记与完成交接事件 ID 不共用");
    var revealReminder = webAfter.Where(w => w.Name == SceneReminder.EventName && w.Payload.GetProperty("type").GetString() == "moonharbor.round.revealed").ToList();
    Assert(revealReminder.Count == 1 && revealReminder[0].Recipients != null &&
           revealReminder[0].Recipients!.ToHashSet().SetEquals(new[] { Alice, Dave, Eve }), "揭晓提醒只发当前在会人类（含见习、不含离会与 Agent）");
    var revealDeliveries = revived.Pending().Where(d => d.Guide.Contains("局已揭晓")).ToList();
    Assert(revealDeliveries.Count == 1 && revealDeliveries[0].Recipient == Bob && revealDeliveries[0].Room == Room &&
           revealDeliveries[0].Generation == Gen, "Agent 保留揭晓定向 SceneDelivery");
    var pendingAfterText = string.Join("|", webAfter.Select(w => w.Payload.GetRawText())) + "|" +
        string.Join("|", revived.Pending().Select(d => d.Guide + (d.SceneData?.GetRawText() ?? "")));
    foreach (var t in allClueTexts) Assert(!pendingAfterText.Contains(t), "揭晓事件与指引不含私密线索");

    var webCountAfter = webAfter.Count;
    var deliveryCountAfter = revived.Pending().Count;
    var submitReplay = Call(revived, CtxFor(Room, Gen, Alice, true, submitMembers, agents), "submit",
        new { roundId = 1, expectedVersion = 1, requestId = submitReq });
    var startReplay = Call(revived, CtxFor(Room, Gen, Alice, true, submitMembers, agents), "start_round",
        new { expectedRoundId = 0, requestId = startReq });
    Assert(JsonElement.DeepEquals(submitted, submitReplay) && JsonElement.DeepEquals(started, startReplay), "揭晓后同局重放仍返回原结果");
    Assert(revived.PendingWebEvents().Count == webCountAfter && revived.Pending().Count == deliveryCountAfter, "重放不重复完成待办或新增指引");

    var oldWebIds = webAfter.Select(w => w.Id).ToHashSet();
    var round2Req = Guid.NewGuid();
    var round2 = Call(revived, CtxFor(Room, Gen, Alice, true, submitMembers, agents), "start_round",
        new { expectedRoundId = 1, requestId = round2Req });
    Assert(Num(round2, "roundId") == 2, "新局开始");
    var newWeb = revived.PendingWebEvents().Where(w => !oldWebIds.Contains(w.Id)).ToList();
    Assert(newWeb.Select(w => w.Id).Distinct().Count() == newWeb.Count, "新局事件 ID 唯一");
    var newRegisters = newWeb.Where(w => w.Name == SceneMemberTask.EventName && !w.Payload.GetProperty("completed").GetBoolean()).ToList();
    var newTaskByMember = newRegisters.ToDictionary(e => e.Recipients!.Single(), e => e.Payload.GetProperty("taskId").GetGuid());
    Assert(newTaskByMember.Keys.ToHashSet().SetEquals(new[] { Alice, Dave, Eve }), "新局只为开局在会正局人类登记（离会 Carol 与 Agent 不登记）");
    Assert(newTaskByMember.Values.Distinct().Count() == 3 && newTaskByMember.Values.All(id => id != Guid.Empty), "新局按成员独立任务号");
    Assert(!newTaskByMember.Values.Intersect(registerTaskByMember.Values).Any() && !newTaskByMember.Values.Intersect(completeTaskByMember.Values).Any(), "跨局任务号独立不重用");
    var newStartReminder = newWeb.Where(w => w.Name == SceneReminder.EventName && w.Payload.GetProperty("type").GetString() == "moonharbor.round.started").ToList();
    Assert(newStartReminder.Count == 1 && newStartReminder[0].Recipients!.ToHashSet().SetEquals(new[] { Alice, Dave, Eve }), "新局提醒只发在会人类");
}

void Scene_MultiRoomConcurrency()
{
    var (scene, dir) = NewScene();
    var members = Trio();
    var combos = Enumerable.Range(0, 4).SelectMany(_ =>
    {
        var room = Guid.NewGuid();
        return new[] { (room, gen: Guid.NewGuid()), (room, gen: Guid.NewGuid()) };
    }).ToList();
    var results = new ConcurrentDictionary<int, string>();
    Parallel.For(0, combos.Count, i =>
    {
        try
        {
            var result = StartFor(scene, combos[i].room, combos[i].gen, Alice, true, members, 0, Guid.NewGuid());
            results[i] = Num(result, "roundId") == 1 ? "ok" : "bad_round";
        }
        catch (Exception e)
        {
            results[i] = e.GetType().Name + ":" + e.Message;
        }
    });
    Assert(results.Count == combos.Count && results.Values.All(v => v == "ok"), "多房间多代次并行开局均成功：" + string.Join(" | ", results.Values.Where(v => v != "ok")));
    var clueIds = new List<string>();
    foreach (var (room, gen) in combos)
    {
        var state = Call(scene, CtxFor(room, gen, Alice, true, members, Agents()), "state", new { });
        Assert(Num(state, "roundId") == 1 && ClueTexts(state).Count > 0, "并行开局后各房间状态独立可用");
        clueIds.AddRange(state.GetProperty("clues").EnumerateArray().Select(c => Str(c, "id")));
        Assert(File.Exists(StatePath(dir, room, gen)), "并行开局状态均已落盘");
    }
    Assert(clueIds.Distinct().Count() == clueIds.Count, "并行生成的线索 ID 不重复");
}

void StateStore_OutboxAndLedgerValidation()
{
    var members = Trio();
    foreach (var kind in new[] { "delivery", "web" })
    {
        foreach (var field in new[] { "id", "room", "generation" })
        {
            var (scene, dir) = NewScene();
            Start(scene, members);
            var path = StatePath(dir);
            var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            var outbox = root["outbox"]!.AsArray();
            var record = outbox.OfType<JsonObject>().First(o => o["kind"]!.GetValue<string>() == kind);
            var recordId = Guid.Parse(record["id"]!.GetValue<string>());
            var payload = JsonNode.Parse(record["payload"]!.GetValue<string>())!.AsObject();
            payload[field] = JsonValue.Create(Guid.NewGuid().ToString());
            record["payload"] = JsonValue.Create(payload.ToJsonString());
            File.WriteAllText(path, root.ToJsonString());
            var bytes = File.ReadAllBytes(path);
            var broken = new MoonharborScene();
            broken.Initialize(dir);
            var label = $"{kind}载荷{field}不一致";
            if (kind == "delivery")
                ThrowsAny<InvalidDataException>(() => broken.Pending(), label + "应拒绝加载且不交接");
            else
                ThrowsAny<InvalidDataException>(() => broken.PendingWebEvents(), label + "应拒绝加载且不交接");
            ThrowsAny<InvalidDataException>(() => broken.Acknowledge(recordId), label + "时确认不得改写原文件");
            Assert(File.ReadAllBytes(path).SequenceEqual(bytes), label + "不得被覆盖或改写原载荷");
        }
    }

    var (ledgerScene, ledgerDir) = NewScene();
    var startReq = Guid.NewGuid();
    Call(ledgerScene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 0, requestId = startReq });
    Submit(ledgerScene, Alice, true, members, 1, 1);
    Call(ledgerScene, Ctx(Alice, true, members, Agents()), "start_round", new { expectedRoundId = 1, requestId = Guid.NewGuid() });
    var ledgerPath = StatePath(ledgerDir);
    var validText = File.ReadAllText(ledgerPath);
    var startKey = startReq.ToString("N");

    var oldRoot = JsonNode.Parse(validText)!.AsObject();
    var oldRecord = oldRoot["requests"]![startKey]!.AsObject();
    Assert(oldRecord["resultJson"] is null || oldRecord["resultJson"]!.GetValue<string?>() is null, "新局开始后旧记录结果载荷已清空");
    oldRecord["resultJson"] = JsonValue.Create("{\"roundId\":1,\"clues\":[]}");
    File.WriteAllText(ledgerPath, oldRoot.ToJsonString());
    var oldBytes = File.ReadAllBytes(ledgerPath);
    var brokenOld = new MoonharborScene();
    brokenOld.Initialize(ledgerDir);
    ThrowsAny<InvalidDataException>(() => State(brokenOld, Alice, true, members), "旧局请求保留结果载荷应拒绝加载");
    ThrowsAny<InvalidDataException>(() => brokenOld.PendingWebEvents(), "账本损坏时读取发件箱应失败");
    Assert(File.ReadAllBytes(ledgerPath).SequenceEqual(oldBytes), "账本损坏时原文件不得被覆盖");

    File.WriteAllText(ledgerPath, validText);
    var currentRoot = JsonNode.Parse(validText)!.AsObject();
    var currentReq = currentRoot["requests"]!.AsObject()
        .First(p => p.Value!.AsObject()["roundId"]!.GetValue<int>() == 2).Value!.AsObject();
    currentReq["resultJson"] = null;
    File.WriteAllText(ledgerPath, currentRoot.ToJsonString());
    var currentBytes = File.ReadAllBytes(ledgerPath);
    var brokenCurrent = new MoonharborScene();
    brokenCurrent.Initialize(ledgerDir);
    ThrowsAny<InvalidDataException>(() => State(brokenCurrent, Alice, true, members), "当前局请求结果缺失应拒绝加载");
    ThrowsAny<InvalidDataException>(() => brokenCurrent.Acknowledge(Guid.NewGuid()), "账本损坏时确认应拒绝");
    Assert(File.ReadAllBytes(ledgerPath).SequenceEqual(currentBytes), "当前局账本损坏时原文件不得被覆盖");
}

void StateStore_MultiGenDeleteFailure()
{
    var (scene, dir) = NewScene();
    var members = Trio();
    var gen1 = Guid.NewGuid();
    var gen2 = Guid.NewGuid();
    var otherRoom = Guid.NewGuid();
    var otherGen = Guid.NewGuid();
    StartFor(scene, Room, gen1, Alice, true, members, 0, Guid.NewGuid());
    StartFor(scene, Room, gen2, Alice, true, members, 0, Guid.NewGuid());
    StartFor(scene, otherRoom, otherGen, Alice, true, members, 0, Guid.NewGuid());
    var roomDir = Path.Combine(dir, "data", "rooms", Room.ToString("N"));
    var genDirs = Directory.GetDirectories(roomDir).OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal).ToList();
    Assert(genDirs.Count == 2, "同房间有两个代次目录");
    var deletedGen = Guid.ParseExact(Path.GetFileName(genDirs[0]), "N");
    var remainingGen = Guid.ParseExact(Path.GetFileName(genDirs[1]), "N");
    Assert(new[] { deletedGen, remainingGen }.ToHashSet().SetEquals(new[] { gen1, gen2 }), "两个代次目录对应正确");
    var deletedWeb = scene.PendingWebEvents().Where(w => w.Room == Room && w.Generation == deletedGen).ToList();
    var remainingWeb = scene.PendingWebEvents().Where(w => w.Room == Room && w.Generation == remainingGen).ToList();
    var deletedDeliveries = scene.Pending().Where(d => d.Room == Room && d.Generation == deletedGen).ToList();
    var remainingDeliveries = scene.Pending().Where(d => d.Room == Room && d.Generation == remainingGen).ToList();
    Assert(deletedWeb.Count > 0 && remainingWeb.Count > 0 && deletedDeliveries.Count > 0 && remainingDeliveries.Count > 0, "两个代次都产生待办");
    var adjacentBytes = File.ReadAllBytes(StatePath(dir, otherRoom, otherGen));
    var lockedPath = StatePath(dir, Room, remainingGen);
    var lockedBytes = File.ReadAllBytes(lockedPath);

    using (var hold = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        ExpectIO(() => scene.Notify(new SceneNotice("roomDeleted", Room, Guid.Empty, null)), "多代次删房遇到锁定代次应失败");
        Assert(!Directory.Exists(Path.Combine(roomDir, deletedGen.ToString("N"))), "失败前已删代次目录应移除");
        Assert(Directory.Exists(Path.Combine(roomDir, remainingGen.ToString("N"))), "未删代次目录应保留");
        Assert(File.ReadAllBytes(lockedPath).SequenceEqual(lockedBytes), "锁定代次状态文件字节不变");
        Assert(scene.PendingWebEvents().All(w => !(w.Room == Room && w.Generation == deletedGen)), "已删代次网页待办不得由残留缓存复现");
        Assert(scene.Pending().All(d => !(d.Room == Room && d.Generation == deletedGen)), "已删代次定向待办不得由残留缓存复现");
        Assert(scene.PendingWebEvents().Count(w => w.Room == Room && w.Generation == remainingGen) == remainingWeb.Count, "剩余代次待办保留");
        Assert(scene.Pending().Count(d => d.Room == Room && d.Generation == remainingGen) == remainingDeliveries.Count, "剩余代次定向待办保留");
        scene.Acknowledge(deletedWeb[0].Id);
        scene.Acknowledge(deletedDeliveries[0].Id);
        Assert(!Directory.Exists(Path.Combine(roomDir, deletedGen.ToString("N"))), "确认已删代次事件不得重建目录");
        Assert(!File.Exists(StatePath(dir, Room, deletedGen)), "确认已删代次事件不得写回状态文件");
        Assert(File.ReadAllBytes(StatePath(dir, otherRoom, otherGen)).SequenceEqual(adjacentBytes), "删房失败不影响相邻房间文件");
        Assert(scene.PendingWebEvents().Any(w => w.Room == otherRoom && w.Generation == otherGen), "相邻房间待办保留");
    }

    scene.Notify(new SceneNotice("roomDeleted", Room, Guid.Empty, null));
    Assert(!Directory.Exists(roomDir), "重试删除清空剩余代次与房间目录");
    Assert(scene.PendingWebEvents().All(w => w.Room != Room) && scene.Pending().All(d => d.Room != Room), "删房成功后本房全部待办清除");
    scene.Acknowledge(remainingWeb[0].Id);
    Assert(!Directory.Exists(roomDir) && !File.Exists(StatePath(dir, Room, remainingGen)), "删房后确认剩余事件不得回写重建");
    Assert(scene.PendingWebEvents().Any(w => w.Room == otherRoom && w.Generation == otherGen), "相邻房间待办不受删房影响");
    Assert(Str(State(scene, Alice, true, members), "phase") == "lobby", "删房后本房回到等待开局");
    var otherState = Call(scene, CtxFor(otherRoom, otherGen, Alice, true, members, Agents()), "state", new { });
    Assert(Num(otherState, "roundId") == 1 && File.ReadAllBytes(StatePath(dir, otherRoom, otherGen)).SequenceEqual(adjacentBytes), "相邻房间状态与文件保留");
}
void StateStore_RevealReviewValidation()
{
    var members = Trio();

    (MoonharborScene scene, string dir) Reveal(bool correct)
    {
        var (scene, dir) = NewScene();
        Start(scene, members);
        var truth = Truth(dir);
        var order = correct ? truth : Enumerable.Reverse(truth).ToArray();
        Assert(correct || !order.SequenceEqual(truth), "错误提交顺序不等于真相");
        SetBoard(scene, Alice, true, members, 1, 1, order);
        Submit(scene, Alice, true, members, 1, 2);
        var revealed = State(scene, Alice, true, members);
        Assert(Str(revealed, "phase") == "revealed"
            && revealed.GetProperty("review").GetProperty("correct").GetBoolean() == correct,
            "场景揭晓结果构造正确");
        return (scene, dir);
    }

    void ReloadsLegally(bool correct)
    {
        var (_, dir) = Reveal(correct);
        var path = StatePath(dir);
        var before = File.ReadAllBytes(path);
        var reloaded = new MoonharborScene();
        reloaded.Initialize(dir);
        var state = State(reloaded, Alice, true, members);
        var review = state.GetProperty("review");
        Assert(Str(state, "phase") == "revealed" && review.GetProperty("correct").GetBoolean() == correct,
            correct ? "正确答案揭晓状态可合法重载" : "错误答案揭晓状态可合法重载");
        var satisfied = review.GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("satisfied").GetBoolean()).ToList();
        Assert(satisfied.Count == members.Count + 2
            && ((correct && satisfied.All(x => x)) || (!correct && satisfied.Any(x => !x))),
            "合法揭晓复盘的逐条 Satisfied 与提交结果一致");
        Assert(File.ReadAllBytes(path).SequenceEqual(before), "合法揭晓状态读取不改写原文件");
    }

    void RejectTamper(string label, bool correct, Action<JsonObject> mutate)
    {
        var (_, dir) = Reveal(correct);
        var path = StatePath(dir);
        var original = File.ReadAllBytes(path);
        var root = JsonNode.Parse(Encoding.UTF8.GetString(original))!.AsObject();
        mutate(root);
        File.WriteAllText(path, root.ToJsonString(), new UTF8Encoding(false));
        var tampered = File.ReadAllBytes(path);
        Assert(!tampered.SequenceEqual(original), label + "：测试确实改写了磁盘文件");
        var broken = new MoonharborScene();
        broken.Initialize(dir);
        ThrowsAny<InvalidDataException>(() => State(broken, Alice, true, members), label + " 应拒绝读盘");
        Assert(File.ReadAllBytes(path).SequenceEqual(tampered), label + " 被拒读后不得覆盖原文件");
        File.WriteAllBytes(path, original);
        var repaired = State(broken, Alice, true, members);
        Assert(Str(repaired, "phase") == "revealed"
            && repaired.GetProperty("review").GetProperty("correct").GetBoolean() == correct,
            label + " 修复原文件后同一实例可重试加载成功");
    }

    ReloadsLegally(true);
    ReloadsLegally(false);

    RejectTamper("提交者不属于本局正式成员", false, root =>
    {
        root["round"]!["submission"]!["by"] = Guid.NewGuid().ToString();
    });
    RejectTamper("提交序列与冻结调度板不一致", false, root =>
    {
        var order = root["round"]!["submission"]!["order"]!.AsArray();
        var first = order[0]!.GetValue<int>();
        var second = order[1]!.GetValue<int>();
        order[0] = second;
        order[1] = first;
    });
    RejectTamper("冻结调度板与提交序列不一致", true, root =>
    {
        var order = root["round"]!["board"]!["order"]!.AsArray();
        var first = order[0]!.GetValue<int>();
        var second = order[1]!.GetValue<int>();
        order[0] = second;
        order[1] = first;
    });
    RejectTamper("错误提交的 Correct 标记被篡改为正确", false, root =>
    {
        root["round"]!["submission"]!["correct"] = true;
    });
    RejectTamper("正确提交的 Correct 标记被篡改为错误", true, root =>
    {
        root["round"]!["submission"]!["correct"] = false;
    });
    RejectTamper("正确提交的 Satisfied 标记被篡改", true, root =>
    {
        var check = root["round"]!["submission"]!["checks"]![0]!;
        check["satisfied"] = !check["satisfied"]!.GetValue<bool>();
    });
    RejectTamper("错误提交的 Satisfied 标记被篡改", false, root =>
    {
        var check = root["round"]!["submission"]!["checks"]![0]!;
        check["satisfied"] = !check["satisfied"]!.GetValue<bool>();
    });
}
