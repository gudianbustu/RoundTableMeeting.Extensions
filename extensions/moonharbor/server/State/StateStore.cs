using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Moonharbor;
using Moonharbor.Puzzle;
using RoundTableMeeting.Scene.Sdk;

namespace Moonharbor.State;

/// <summary>
/// 按房间同步的 JSON 状态存储：写入在隔离候选上完成，原子替换成功后才发布内存；
/// 读盘核验归属与必要状态；确认直接从发件箱移除；删房与在途读写、确认互斥。
/// </summary>
public sealed class StateStore
{
    private readonly string? _roomsDir;
    private readonly ConcurrentDictionary<string, RoomBucket> _rooms = new();
    private readonly object _scanGate = new();
    private int _allLoaded;

    private sealed class RoomBucket
    {
        public readonly object Sync = new();
        public readonly Dictionary<string, RoomState> States = new();
    }

    /// <summary>尚未 Initialize 时的空存储，任何访问都是编程错误。</summary>
    public static StateStore Empty { get; } = new(null);

    public StateStore(string? root)
    {
        _roomsDir = root is null ? null : Path.Combine(root, "rooms");
    }

    private RoomBucket Bucket(Guid room) =>
        _rooms.GetOrAdd(room.ToString("N"), _ => new RoomBucket());

    private static string Key(Guid generation) => generation.ToString("N");

    public T WithLock<T>(Guid room, Guid generation, Func<RoomState, T> body, bool save = true, Func<T, bool>? commitWhen = null)
    {
        if (_roomsDir is null) throw new InvalidOperationException("场景尚未初始化数据目录。");
        var bucket = Bucket(room);
        lock (bucket.Sync)
        {
            var state = GetOrLoadLocked(bucket, room, generation);
            if (!save) return body(state);
            var candidate = Clone(state);
            var result = body(candidate);
            if (commitWhen is null || commitWhen(result))
            {
                Save(candidate);
                bucket.States[Key(generation)] = candidate;
            }
            return result;
        }
    }

    /// <summary>提交后通知宿主读取待投递记录；只消费已发布状态的内存标志，不会复活已删除状态。</summary>
    public bool TakePendingNotify(Guid room, Guid generation)
    {
        if (_roomsDir is null) return false;
        if (!_rooms.TryGetValue(room.ToString("N"), out var bucket)) return false;
        lock (bucket.Sync)
        {
            if (!bucket.States.TryGetValue(Key(generation), out var state)) return false;
            return state.TakePendingNotify();
        }
    }

    private RoomState GetOrLoadLocked(RoomBucket bucket, Guid room, Guid generation)
    {
        var key = Key(generation);
        if (bucket.States.TryGetValue(key, out var cached)) return cached;
        var loaded = Load(room, generation);
        var state = loaded ?? new RoomState { Room = room, Generation = generation };
        bucket.States[key] = state;
        return state;
    }

    private static RoomState Clone(RoomState source)
    {
        var clone = JsonSerializer.Deserialize<RoomState>(JsonSerializer.Serialize(source, JsonUtil.Options), JsonUtil.Options)
                    ?? throw new InvalidDataException("状态副本序列化失败。");
        clone.PendingSinceNotify = Volatile.Read(ref source.PendingSinceNotify);
        return clone;
    }

    private RoomState? Load(Guid room, Guid generation)
    {
        var path = PathFor(room, generation);
        if (!File.Exists(path)) return null;
        var text = File.ReadAllText(path, Encoding.UTF8);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException("状态文件不是合法 JSON。", e);
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("状态文件顶层必须是对象。");
            foreach (var required in new[]
                     {
                         "room", "generation", "entered", "roundCounter", "round",
                         "requests", "requestOrder", "guidedJoins", "outbox"
                     })
            {
                if (!root.TryGetProperty(required, out _))
                    throw new InvalidDataException($"状态文件缺少必要字段 {required}。");
            }
            RoomState? state;
            try
            {
                state = JsonSerializer.Deserialize<RoomState>(root, JsonUtil.Options);
            }
            catch (JsonException e)
            {
                throw new InvalidDataException("状态文件字段格式不正确。", e);
            }
            if (state is null) throw new InvalidDataException("状态文件为空。");
            ValidateState(room, generation, state);
            return state;
        }
    }

    private static void ValidateState(Guid room, Guid generation, RoomState state)
    {
        if (state.Room != room || state.Generation != generation)
            throw new InvalidDataException("状态文件归属与目录不匹配，未改装为本房间状态。");
        if (state.RoundCounter < 0) throw new InvalidDataException("状态文件的局号无效。");
        if (state.Requests is null || state.RequestOrder is null || state.GuidedJoins is null || state.Outbox is null)
            throw new InvalidDataException("状态文件必要集合为空。");
        if (state.GuidedJoins.Any(x => string.IsNullOrEmpty(x)))
            throw new InvalidDataException("引导记录损坏。");

        var outboxIds = new HashSet<Guid>();
        foreach (var record in state.Outbox)
        {
            if (record is null || record.Id == Guid.Empty || !outboxIds.Add(record.Id))
                throw new InvalidDataException("发件箱记录标识损坏或重复。");
            if (record.Kind is not ("delivery" or "web") || string.IsNullOrEmpty(record.Payload))
                throw new InvalidDataException("发件箱记录类型或内容损坏。");
            try
            {
                using var payload = JsonDocument.Parse(record.Payload);
                if (payload.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("发件箱事件内容必须是 JSON 对象。");
                if (record.Kind == "delivery")
                {
                    var delivery = payload.RootElement.Deserialize<SceneDelivery>(JsonUtil.Options);
                    if (delivery is null || delivery.Id != record.Id || delivery.Room != state.Room || delivery.Generation != state.Generation)
                        throw new InvalidDataException("定向事件内容、标识、房间或代次不符。");
                }
                else
                {
                    var web = payload.RootElement.Deserialize<SceneWebEvent>(JsonUtil.Options);
                    if (web is null || web.Id != record.Id || web.Room != state.Room || web.Generation != state.Generation)
                        throw new InvalidDataException("网页事件内容、标识、房间或代次不符。");
                }
            }
            catch (JsonException e)
            {
                throw new InvalidDataException("发件箱事件内容不是合法 JSON。", e);
            }
        }

        ValidateRequestLedger(state);

        if (state.Round is null) return;
        var round = state.Round;
        if (round.Id < 1 || state.RoundCounter < round.Id) throw new InvalidDataException("回合编号无效。");
        if (round.Phase is not (RoundState.Playing or RoundState.Revealed)) throw new InvalidDataException("回合阶段无效。");
        if (round.Ships is null || round.Scrambled is null || round.Truth is null || round.Clues is null ||
            round.Members is null || round.Board is null || round.MemberTasks is null)
            throw new InvalidDataException("回合必要字段为空。");
        if (round.Ships.Count < 1) throw new InvalidDataException("飞船列表为空。");
        var shipIds = new HashSet<int>();
        var shipNames = new HashSet<string>();
        foreach (var ship in round.Ships)
        {
            if (ship is null || ship.Id < 1 || !shipIds.Add(ship.Id) || string.IsNullOrWhiteSpace(ship.Name) || !shipNames.Add(ship.Name))
                throw new InvalidDataException("飞船列表损坏。");
        }
        if (round.Members.Count < 1 || round.Ships.Count != round.Members.Count + 3)
            throw new InvalidDataException("回合人数与飞船数不匹配。");
        var memberIds = new HashSet<Guid>();
        foreach (var member in round.Members)
        {
            if (member is null || member.ParticipantId == Guid.Empty || !memberIds.Add(member.ParticipantId) ||
                member.Type is not ("human" or "agent") || member.ClueCount < 0)
                throw new InvalidDataException("回合成员列表损坏。");
        }
        var humanMemberIds = round.Members.Where(m => m.Type == "human").Select(m => m.ParticipantId).ToHashSet();
        if (round.MemberTasks.Count != humanMemberIds.Count ||
            round.MemberTasks.Keys.Any(id => !humanMemberIds.Contains(id)) ||
            round.MemberTasks.Values.Any(id => id == Guid.Empty) ||
            round.MemberTasks.Values.Distinct().Count() != round.MemberTasks.Count)
            throw new InvalidDataException("成员任务映射损坏。");
        ValidatePermutation(round.Scrambled, shipIds, "乱序");
        ValidatePermutation(round.Truth, shipIds, "真相");
        if (round.Board.Version < 1) throw new InvalidDataException("调度板版本无效。");
        ValidatePermutation(round.Board.Order, shipIds, "调度板");
        if (round.Clues.Count != round.Members.Count + 2) throw new InvalidDataException("线索数量与人数不匹配。");
        var clueIds = new HashSet<string>();
        var clueKinds = new HashSet<string> { "immediately_after", "before", "after" };
        var clueHolders = new Dictionary<Guid, int>();
        foreach (var clue in round.Clues)
        {
            if (clue is null || string.IsNullOrEmpty(clue.Id) || !clueIds.Add(clue.Id) ||
                !clueKinds.Contains(clue.Kind) || !shipIds.Contains(clue.A) || !shipIds.Contains(clue.B) ||
                clue.A == clue.B || string.IsNullOrWhiteSpace(clue.Text) ||
                !Guid.TryParseExact(clue.Holder, "D", out var holder) || !memberIds.Contains(holder))
                throw new InvalidDataException("线索记录损坏。");
            clueHolders[holder] = clueHolders.GetValueOrDefault(holder) + 1;
        }
        foreach (var member in round.Members)
        {
            if (member.ClueCount != clueHolders.GetValueOrDefault(member.ParticipantId))
                throw new InvalidDataException("成员线索数量与线索记录不一致。");
        }
        if (round.Phase == RoundState.Playing)
        {
            if (round.Submission is not null) throw new InvalidDataException("进行中回合不应存在提交记录。");
        }
        else
        {
            var submission = round.Submission ?? throw new InvalidDataException("已揭晓回合缺少提交记录。");
            if (submission.By == Guid.Empty || submission.Order is null || submission.Checks is null)
                throw new InvalidDataException("提交记录损坏。");
            ValidatePermutation(submission.Order, shipIds, "提交序列");
            if (!round.Members.Any(m => m.ParticipantId == submission.By))
                throw new InvalidDataException("提交者不是本局正式成员。");
            if (!submission.Order.SequenceEqual(round.Board.Order))
                throw new InvalidDataException("提交序列与冻结的调度板不一致。");
            if (submission.Correct != submission.Order.SequenceEqual(round.Truth))
                throw new InvalidDataException("揭晓结果与真相不一致。");
            if (submission.Checks.Count != round.Clues.Count) throw new InvalidDataException("复盘核对数量与线索不匹配。");
            var submittedOrder = submission.Order.Select(id => id - 1).ToList();
            for (var i = 0; i < round.Clues.Count; i++)
            {
                var check = submission.Checks[i];
                var clue = round.Clues[i];
                if (check is null || check.ClueId != clue.Id || check.Kind != clue.Kind || check.A != clue.A ||
                    check.B != clue.B || check.Text != clue.Text || check.Holder.ToString("D") != clue.Holder)
                    throw new InvalidDataException("复盘核对记录与线索不一致。");
                var satisfied = Solver.Satisfied(Projection.ParseKind(clue.Kind), clue.A - 1, clue.B - 1, submittedOrder);
                if (check.Satisfied != satisfied)
                    throw new InvalidDataException("复盘 Satisfied 标记与实际提交结果不一致。");
            }
        }
    }

    private static void ValidatePermutation(IReadOnlyList<int> list, HashSet<int> shipIds, string name)
    {
        if (list is null || list.Count != shipIds.Count || list.Distinct().Count() != list.Count || list.Any(id => !shipIds.Contains(id)))
            throw new InvalidDataException($"{name}不是全部飞船的排列。");
    }

    private static void ValidateRequestLedger(RoomState state)
    {
        var requests = state.Requests;
        var order = state.RequestOrder;
        var currentRoundId = state.Round?.Id ?? 0;
        var actions = new HashSet<string> { "start_round", "board_set", "board_move", "submit" };
        foreach (var pair in requests)
        {
            if (!Guid.TryParseExact(pair.Key, "N", out _) || pair.Value is null)
                throw new InvalidDataException("状态请求记录标识损坏。");
            var record = pair.Value;
            if (record.Actor == Guid.Empty || !actions.Contains(record.Action) ||
                string.IsNullOrEmpty(record.Fingerprint) ||
                !record.Fingerprint.StartsWith(record.Action + ":", StringComparison.Ordinal) ||
                record.RoundId < 1 || record.RoundId > state.RoundCounter)
                throw new InvalidDataException("状态请求记录损坏。");
            if (currentRoundId > 0 && record.RoundId == currentRoundId)
            {
                if (string.IsNullOrEmpty(record.ResultJson))
                    throw new InvalidDataException("当前局请求结果缺失。");
                try
                {
                    using var doc = JsonDocument.Parse(record.ResultJson);
                    if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                        !doc.RootElement.TryGetProperty("roundId", out var roundId) ||
                        !roundId.TryGetInt32(out var resultRoundId) || resultRoundId != record.RoundId)
                        throw new InvalidDataException("当前局请求结果与局号不符。");
                }
                catch (JsonException e)
                {
                    throw new InvalidDataException("请求结果不是合法 JSON。", e);
                }
            }
            else if (!string.IsNullOrEmpty(record.ResultJson))
            {
                throw new InvalidDataException("旧局请求记录不应保留结果载荷。");
            }
        }
        if (order.Count != requests.Count || order.Distinct().Count() != order.Count ||
            order.Any(id => string.IsNullOrEmpty(id) || !requests.ContainsKey(id)))
            throw new InvalidDataException("请求顺序与请求记录不一致。");
    }

    private string PathFor(Guid room, Guid generation) =>
        Path.Combine(_roomsDir!, room.ToString("N"), generation.ToString("N"), "state.json");

    private void Save(RoomState state)
    {
        var path = PathFor(state.Room, state.Generation);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(state, JsonUtil.Options), new UTF8Encoding(false));
            ReplaceWithRetry(temp, path);
        }
        finally
        {
            DeleteTempBestEffort(temp);
        }
    }

    /// <summary>同目录临时文件原子替换；对杀毒/索引短时占用导致的瞬时拒绝做有限重试，持续失败则保留旧文件并抛出。</summary>
    private static void ReplaceWithRetry(string temp, string destination)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(temp, destination, true);
                return;
            }
            catch (Exception e) when (attempt < 8 && e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(20 * (attempt + 1));
            }
        }
    }

    private static void DeleteTempBestEffort(string temp)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                if (!File.Exists(temp)) return;
                File.Delete(temp);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(20);
            }
            catch
            {
                return;
            }
        }
    }

    private void EnsureAllLoaded()
    {
        if (_roomsDir is null) throw new InvalidOperationException("场景尚未初始化数据目录。");
        if (Volatile.Read(ref _allLoaded) != 0) return;
        lock (_scanGate)
        {
            if (Volatile.Read(ref _allLoaded) != 0) return;
            if (Directory.Exists(_roomsDir))
            {
                foreach (var file in Directory.EnumerateFiles(_roomsDir, "state.json", SearchOption.AllDirectories).ToList())
                {
                    var generationDir = Path.GetDirectoryName(file)!;
                    var roomDir = Path.GetDirectoryName(generationDir)!;
                    if (!Guid.TryParseExact(Path.GetFileName(roomDir), "N", out var room) ||
                        !Guid.TryParseExact(Path.GetFileName(generationDir), "N", out var generation))
                        continue;
                    var bucket = Bucket(room);
                    lock (bucket.Sync)
                        GetOrLoadLocked(bucket, room, generation);
                }
            }
            Volatile.Write(ref _allLoaded, 1);
        }
    }

    public IReadOnlyList<SceneDelivery> PendingDeliveries() => Pending<SceneDelivery>("delivery");

    public IReadOnlyList<SceneWebEvent> PendingWebEvents() => Pending<SceneWebEvent>("web");

    private IReadOnlyList<T> Pending<T>(string kind)
    {
        if (_roomsDir is null) throw new InvalidOperationException("场景尚未初始化数据目录。");
        EnsureAllLoaded();
        var result = new List<T>();
        foreach (var bucket in _rooms.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value))
        {
            lock (bucket.Sync)
            {
                foreach (var state in bucket.States.Values)
                {
                    foreach (var record in state.Outbox.Where(r => r.Kind == kind))
                    {
                        var item = JsonSerializer.Deserialize<T>(record.Payload, JsonUtil.Options)
                                   ?? throw new InvalidDataException("发件箱事件内容为空。");
                        var matches = item switch
                        {
                            SceneDelivery delivery => delivery.Id == record.Id && delivery.Room == state.Room && delivery.Generation == state.Generation,
                            SceneWebEvent web => web.Id == record.Id && web.Room == state.Room && web.Generation == state.Generation,
                            _ => false
                        };
                        if (!matches) throw new InvalidDataException("发件箱事件内容、标识、房间或代次不符。");
                        result.Add(item);
                    }
                }
            }
        }
        return result;
    }

    public void Acknowledge(Guid eventId)
    {
        if (_roomsDir is null) throw new InvalidOperationException("场景尚未初始化数据目录。");
        EnsureAllLoaded();
        foreach (var bucket in _rooms.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value).ToList())
        {
            lock (bucket.Sync)
            {
                foreach (var pair in bucket.States.ToList())
                {
                    if (!pair.Value.Outbox.Any(r => r.Id == eventId)) continue;
                    var candidate = Clone(pair.Value);
                    candidate.Outbox.RemoveAll(r => r.Id == eventId);
                    Save(candidate);
                    bucket.States[pair.Key] = candidate;
                    return;
                }
            }
        }
    }

    /// <summary>房间删除通知只带房间与全零代次；按房间互斥清除所有代次并删除该房间目录。</summary>
    public void DeleteRoom(Guid room)
    {
        var bucket = Bucket(room);
        lock (bucket.Sync)
        {
            if (_roomsDir is not null)
            {
                var dir = Path.Combine(_roomsDir, room.ToString("N"));
                if (Directory.Exists(dir))
                {
                    try
                    {
                        // 按代次目录顺序删除并立即移除已删代次的缓存；不引入昂贵的目录事务，也不承诺整房原子回滚。
                        foreach (var genDir in Directory.EnumerateDirectories(dir)
                                     .OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal).ToList())
                        {
                            Directory.Delete(genDir, true);
                            if (Guid.TryParseExact(Path.GetFileName(genDir), "N", out var generation))
                                bucket.States.Remove(Key(generation));
                        }
                        Directory.Delete(dir, true);
                    }
                    catch
                    {
                        // 失败时只保留磁盘仍存在的代次缓存；已消失的代次不得被残留缓存或确认写回重建。
                        foreach (var key in bucket.States.Keys.ToList())
                        {
                            if (!Guid.TryParseExact(key, "N", out var generation) || !File.Exists(PathFor(room, generation)))
                                bucket.States.Remove(key);
                        }
                        throw;
                    }
                }
            }
            bucket.States.Clear();
        }
    }
}
