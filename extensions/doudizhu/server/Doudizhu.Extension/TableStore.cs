using Microsoft.Data.Sqlite;
using RoundTableMeeting.Scene.Sdk;
using System.Text.Json;

namespace Doudizhu.Extension;

internal sealed class TableStore
{
    private readonly string connection;
    public TableStore(string root)
    {
        connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(root, "doudizhu.db") }.ToString();
        using var db = Open();
        using var resource = typeof(TableStore).Assembly.GetManifestResourceStream("Doudizhu.Extension.Schema.sql")!;
        using var reader = new StreamReader(resource);
        using var schema = Command(db, null, reader.ReadToEnd());
        schema.ExecuteNonQuery();
    }
    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        db.Open();
        return db;
    }
    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql,
        params (string Key, object Value)[] values)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (key, value) in values) cmd.Parameters.AddWithValue(key, value);
        return cmd;
    }
    private static Table Load(SqliteConnection db, SqliteTransaction? tx, Guid room, Guid generation)
    {
        using var cmd = Command(db, tx, "SELECT state FROM tables WHERE room=$r AND generation=$g", ("$r", room), ("$g", generation));
        return cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<Table>(json)! : new();
    }
    private static void Save(SqliteConnection db, SqliteTransaction tx, Guid room, Guid generation, Table table)
    {
        table.Revision++;
        using var cmd = Command(db, tx, "INSERT OR REPLACE INTO tables VALUES($r,$g,$s)",
            ("$r", room), ("$g", generation), ("$s", JsonSerializer.Serialize(table)));
        cmd.ExecuteNonQuery();
    }
    public Table Read(Guid room, Guid generation)
    {
        using var db = Open();
        return Load(db, null, room, generation);
    }
    public JsonElement Change(SceneContext ctx, Guid operation, string request, int revision, Func<Table,Table> apply)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        (string,object)[] keys = [("$r",ctx.Room), ("$g",ctx.Generation), ("$a",ctx.Actor), ("$o",operation)];
        using var lookup = Command(db, tx, "SELECT request,result FROM receipts WHERE room=$r AND generation=$g AND actor=$a AND operation=$o", keys);
        using (var rows = lookup.ExecuteReader())
        {
            if (rows.Read())
            {
                if (rows.GetString(0) != request) throw new ArgumentException("同一操作标识的参数不一致。");
                return JsonSerializer.Deserialize<JsonElement>(rows.GetString(1));
            }
        }
        var table = Load(db, tx, ctx.Room, ctx.Generation);
        if (revision != table.Revision) throw new ArgumentException("桌面已变化，请读取最新状态再行动。");
        var previousPhase = table.Phase;
        int previousTurn = table.Turn;
        var previousTrick = table.Last;
        table = apply(table);
        bool started = previousPhase == "setup" && table.Phase == "bidding";
        Save(db, tx, ctx.Room, ctx.Generation, table);
        var result = JsonSerializer.SerializeToElement(table.View(ctx.Actor), JsonSerializerOptions.Web);
        using var insert = Command(db, tx, "INSERT INTO receipts VALUES($r,$g,$a,$o,$q,$s)",
            [..keys, ("$q", request), ("$s", result.GetRawText())]);
        insert.ExecuteNonQuery();
        var events = PublicEvents(table, previousPhase, previousTurn, previousTrick);
        foreach (var (id, epoch) in ctx.Agents)
        {
            bool active = table.Turn >= 0 && table.Seats[table.Turn]?.Id == id;
            if (active || table.Phase == "finished" || (started && table.Position(id) >= 0))
                Enqueue(db, tx, ctx.Room, ctx.Generation, id, epoch, table, false, active, started, events);
        }
        tx.Commit();
        ctx.MarkStateChanged();
        return result;
    }
    private static string[] PublicEvents(Table table, string previousPhase, int seat, Trick? previous)
    {
        if (table.Phase == "setup") return [];
        if (previousPhase == "setup") return ["三席已开局，等待首叫"];
        string Name(int i) => table.Seats[i]!.Name;
        var events = new List<string>();
        if (previousPhase == "bidding")
        {
            int bid = table.Bids[seat];
            if (bid < 0) return ["全员不叫，已重新发牌"];
            events.Add(Name(seat) + (bid == 0 ? "不叫" : $"叫了{bid}分"));
            if (table.Landlord >= 0) events.Add($"{Name(table.Landlord)}成为地主，底牌已公开");
        }
        else if (table.Last == null) events.Add($"两家都不出，{Name(table.Turn)}重新领出");
        else if (table.Passes != 0) events.Add($"{Name(seat)}不出，仍需压过{Name(table.Last.Seat)}");
        else
        {
            var play = table.Last;
            events.Add($"{Name(seat)}打出{play.Shape.Name}（{HandAnalysis.Ranks(play.Cards)}）");
            if (previous != null && previous.Seat != table.Landlord && seat != table.Landlord)
                events.Add($"农民{Name(seat)}压过了队友{Name(previous.Seat)}");
            else if (previous != null)
                events.Add($"{Name(seat)}压过了{Name(previous.Seat)}的{previous.Shape.Name}");
            int left = table.Hands[seat].Count;
            if (left is 1 or 2) events.Add($"{Name(seat)}只剩{left}张牌");
            if (left == 0) events.Add($"{Name(seat)}已出完，{(seat == table.Landlord ? "地主" : "农民")}获胜");
        }
        return [.. events];
    }

    private static void Enqueue(SqliteConnection db, SqliteTransaction tx, Guid room, Guid generation, Guid id,
        long epoch, Table table, bool welcome, bool active, bool started = false, string[]? events = null)
    {
        var eventId = Guid.NewGuid();
        string guide;
        if (active)
        {
            guide = table.Situation() + " remainingByRank 含本席手牌及未亮底牌。用事件标识作为 operationId，revision 作为 expectedRevision。";
            if (table.Phase == "bidding")
                guide += "叫分成功后，遇到抢地主或三分叫满，结合公开叫分接话。";
            else
            {
                guide += "从 analysis.legal 自选 cards 提交 doudizhu_play_cards，canPass 时也可 doudizhu_pass。"
                    + "每种出法的 minimumPlays 是出完这手后、假设后续连续领出且无人压制的最少剩余手数。结合拆牌 breaks、阵营、余牌数和出牌权判断。"
                    + "outside 是其他两席合计，canBeBeaten 仅代表理论可能。可用 doudizhu_simulate 传 expectedRevision 和 cards 私下试出，跟牌时传 [] 可模拟不出。"
                    + (table.Turn == table.Landlord
                        ? "你是地主。被两家夹击时可以喊难，也可以虚张声势，夺回领出时可以回敬对方的调侃。"
                        : "你是农民，留意队友接牌。可以夸队友配合得妙，被队友压住时也可以打趣，别用聊天指挥出牌。")
                    + "行动成功后，遇到亮底牌、炸弹、火箭、连续被压或有人快走完时，结合公开事件 events 和刚才的动作主动搭话，平淡时留白。";
            }
        }
        else if (started)
            guide = $"由第{table.Turn + 1}席{table.Seats[table.Turn]!.Name}首叫。轮到你时再叫分。";
        else if (table.Phase == "finished")
        {
            guide = (table.Winners.Contains(table.Landlord) ? "地主胜：" : "农民胜：")
                + string.Join("、", table.Winners.Select(i => table.Seats[i]!.Name)) + "。";
            if (table.Position(id) >= 0)
                guide += " 向桌友致意，聊聊这局公开牌面上的转折或漂亮配合，已道别就不必重复。";
        }
        else if (table.Phase == "setup")
            guide = table.Position(id) < 0
                ? "当前是斗地主候场，你在观战。人类成员可以在牌桌上选择你入座。"
                : "当前是斗地主候场，你已入座。三席坐满后等待人类点击开局。";
        else
            guide = "当前是斗地主。你" + (table.Position(id) < 0 ? "正在观战" : "已入座")
                + "，可读取桌面；轮到行动席时单独投递待办。";
        if (started)
            guide = $"斗地主已开局，你在第{table.Position(id) + 1}席。若需用户授权且意愿未明，在本地确认本局能否公屏聊牌。获准后主动用自己的语气问好，已有开场就顺势接话。{guide}";
        if (table.Position(id) >= 0 && (started || active || table.Phase == "finished"))
            guide += "获准发言时沿用自己的角色和口吻，用当前 room 调用 chat_send_public_message，只谈公开信息，勿透露手牌、试出结果、战术计划或约定暗号。"
                + "静默时照常行动，不等回复，发言失败不要重做已成功的操作。";
        if (welcome)
            guide += " 使用 scene_tools(room) 查工具，经 scene_call 办理。seat 和 turn 从 0 编号；牌号 0–51 每四张依次为 3 至 A、2，52 小王、53 大王。公屏可用 chat_send_public_message 接话。";
        var data = JsonSerializer.Serialize(new { sceneGeneration = generation, operationId = eventId,
            table = table.View(id), events = events ?? [],
            analysis = active && table.Phase == "playing" ? table.Analyze(id).ForTurn(table.Last) : null
        }, JsonSerializerOptions.Web);
        using var add = Command(db, tx, """
            INSERT INTO events(id,room,generation,recipient,epoch,purpose,guide,data,welcome)
            VALUES($i,$r,$g,$p,$e,$t,$h,$d,$w) ON CONFLICT DO NOTHING
            """, ("$i",eventId), ("$r",room), ("$g",generation), ("$p",id), ("$e",epoch),
            ("$t",(int)(active ? SceneDeliveryPurpose.ActionRequired : SceneDeliveryPurpose.Notification)),
            ("$h",guide), ("$d",data), ("$w",welcome));
        add.ExecuteNonQuery();
    }
    public void Notify(SceneNotice notice)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        if (notice.Kind == "roomDeleted")
        {
            using var del = Command(db, tx, "DELETE FROM tables WHERE room=$r; DELETE FROM receipts WHERE room=$r; DELETE FROM events WHERE room=$r", ("$r",notice.Room));
            del.ExecuteNonQuery();
        }
        else
        {
            var table = Load(db, tx, notice.Room, notice.Generation);
            if (notice.Kind == "memberLeft" && notice.Member is Guid member && table.Phase == "setup" && table.Position(member) >= 0)
            {
                table.Stand(member);
                Save(db, tx, notice.Room, notice.Generation, table);
            }
            if (notice.Kind is "enter" or "memberJoined")
                foreach (var (id, epoch) in notice.Agents)
                    Enqueue(db, tx, notice.Room, notice.Generation, id, epoch, table, true, false);
        }
        tx.Commit();
    }
    public IReadOnlyList<SceneDelivery> Pending()
    {
        using var db = Open();
        using var cmd = Command(db, null, "SELECT id,room,generation,recipient,epoch,purpose,guide,data FROM events WHERE acknowledged=0 ORDER BY rowid");
        using var rows = cmd.ExecuteReader();
        var result = new List<SceneDelivery>();
        while (rows.Read())
            result.Add(new(rows.GetGuid(0), rows.GetGuid(1), rows.GetGuid(2), rows.GetGuid(3),
                rows.GetInt64(4), (SceneDeliveryPurpose)rows.GetInt32(5), rows.GetString(6))
                { SceneData = JsonSerializer.Deserialize<JsonElement>(rows.GetString(7)) });
        return result;
    }
    public void Acknowledge(Guid id)
    {
        using var db = Open();
        using var cmd = Command(db, null, "DELETE FROM events WHERE id=$id AND welcome=0; UPDATE events SET acknowledged=1 WHERE id=$id", ("$id", id));
        cmd.ExecuteNonQuery();
    }
}
