using Microsoft.Data.Sqlite;
using RoundTableMeeting.Scene.Sdk;
using System.Text.Json;

namespace Soup.Extension;

internal sealed class SoupStore
{
    private readonly string connection;
    public SoupStore(string root)
    {
        connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(root, "soup.db"), Pooling = false }.ToString();
        using var db = Open();
        using var schema = db.CreateCommand();
        schema.CommandText = """
            CREATE TABLE IF NOT EXISTS games(room TEXT, gen TEXT, data TEXT, PRIMARY KEY(room,gen));
            CREATE TABLE IF NOT EXISTS requests(room TEXT, gen TEXT, actor TEXT, id TEXT, hash TEXT, PRIMARY KEY(room,gen,actor,id));
            CREATE TABLE IF NOT EXISTS deliveries(id TEXT PRIMARY KEY, room TEXT, gen TEXT, recipient TEXT, task INTEGER, data TEXT);
            """;
        schema.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        db.Open();
        return db;
    }

    public SoupRound? Read(Guid room, Guid gen)
    {
        using var db = Open();
        return Load(db, null, room, gen);
    }

    private static SoupRound? Load(SqliteConnection db, SqliteTransaction? tx, Guid room, Guid gen)
    {
        using var select = db.CreateCommand();
        select.Transaction = tx;
        select.CommandText = "SELECT data FROM games WHERE room=$room AND gen=$gen";
        select.Parameters.AddWithValue("$room", room);
        select.Parameters.AddWithValue("$gen", gen);
        return select.ExecuteScalar() is string data ? JsonSerializer.Deserialize<SoupRound>(data) : null;
    }

    public SoupRound Change(Guid room, Guid gen, Func<SoupRound,SoupRound> update,
        Guid? actor = null, Guid? request = null, string? hash = null, bool read = false)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        SqliteCommand Query(string sql, params (string, object)[] args)
        {
            var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$room", room);
            cmd.Parameters.AddWithValue("$gen", gen);
            foreach (var (key, value) in args) cmd.Parameters.AddWithValue(key, value);
            return cmd;
        }
        var savedGame = Load(db, tx, room, gen);
        if (read && savedGame != null) return savedGame;
        var game = savedGame ?? new SoupRound();
        if (request is Guid id && actor is Guid member)
        {
            using var previous = Query("SELECT hash FROM requests WHERE room=$room AND gen=$gen AND actor=$a AND id=$id",
                ("$a", member), ("$id", id));
            if (previous.ExecuteScalar() is string saved)
            {
                if (hash != saved) throw new ArgumentException("提交标识已用于其他内容。");
                return game;
            }
            using var insert = Query("INSERT INTO requests VALUES($room,$gen,$a,$id,$hash)",
                ("$a", member), ("$id", id), ("$hash", hash!));
            insert.ExecuteNonQuery();
        }

        var oldTurn = game.Turn;
        bool wasFinished = game.Phase == "finished";
        bool wasReady = game.Phase == "setup" && game.Story != "" && game.Players.Count > 0;
        var oldAgents = new Dictionary<Guid,long>(game.Agents);
        var oldTarget = game.Responsible;
        game = update(game);
        if (!read) game.Revision++;
        using var save = Query("INSERT OR REPLACE INTO games VALUES($room,$gen,$data)", ("$data", JsonSerializer.Serialize(game)));
        save.ExecuteNonQuery();

        void Queue(Guid recipient, long epoch, bool task, string guide)
        {
            var message = new SceneDelivery(Guid.NewGuid(), room, gen, recipient, epoch,
                task ? SceneDeliveryPurpose.ActionRequired : SceneDeliveryPurpose.Notification, guide);
            using var add = Query("INSERT INTO deliveries VALUES($id,$room,$gen,$to,$task,$data)",
                ("$id", message.Id), ("$to", recipient), ("$task", task), ("$data", JsonSerializer.Serialize(message)));
            add.ExecuteNonQuery();
        }
        foreach (var (agent, epoch) in game.Agents)
            if (!oldAgents.TryGetValue(agent, out var before) || before != epoch)
                Queue(agent, epoch, false, "欢迎来到海龟汤。用 scene_tools 查看动作和 soup_state 读取本人视图。默认旁观，收到邀请时用 soup_join 加入或 soup_host 主持。主持人私下用 soup_prepare 出题，玩家入席后用 soup_start 开局。禁止在聊天中透露汤底。");

        if (!wasReady && game.Phase == "setup" && game.Story != "" && game.Players.Count > 0 &&
            game.Host is Guid host && game.Agents.TryGetValue(host, out long hostEpoch))
            Queue(host, hostEpoch, false, $"海龟汤 {game.Id} 题目和玩家已就绪，读取 soup_state 核对局号和身份后用 soup_start 开局。"
                + "开局成功后，获准时用当前 room 调用 chat_send_public_message 欢迎玩家，营造气氛。只谈公开汤面和规则，保持中立。");

        var target = game.Responsible;
        if (oldTurn != game.Turn || oldTarget != target || (target is Guid who &&
            (oldAgents.ContainsKey(who) != game.Agents.ContainsKey(who) || oldAgents.GetValueOrDefault(who) != game.Agents.GetValueOrDefault(who))))
        {
            using var cancel = Query("DELETE FROM deliveries WHERE room=$room AND gen=$gen AND task=1");
            cancel.ExecuteNonQuery();
            if (target is Guid to && game.Agents.TryGetValue(to, out var epoch))
            {
                var instruction = game.Phase switch
                {
                    "answer" => $"你是主持人，待答第{game.Questions.Count}问。用 soup_clues(roundId) 核对 matches 和历史裁定，"
                        + "结合上下文与私有汤底独立判断。用 soup_answer 正式回答，有歧义请改问。保持中立，不在公屏暗示答案。",
                    "judge" => "你是主持人。用 soup_judge 评判最后一份推理。未成立时给出不泄底的私有反馈，不在公屏评论。",
                    _ => PlayerGuide(game)
                };
                Queue(to, epoch, true, $"海龟汤 {game.Id}，行动 {game.Turn}。先调用 soup_state 核对 roundId、turnId 和 actions，过期则忽略。"
                    + instruction + "工具用 scene_call 调用。正式动作带 roundId、turnId 和新 UUID operationId，重试沿用。聊天不代替正式动作。");
            }
        }
        if (!wasFinished && game.Phase == "finished")
        {
            foreach (var (recipient, epoch) in game.Agents)
            {
                if (recipient != game.Host && !game.Players.Contains(recipient)) continue;
                string recap = recipient == game.Host ? "主持人可解释关键问答如何串起真相。" : "玩家可聊聊改变自己想法的线索。";
                Queue(recipient, epoch, false, $"海龟汤 {game.Id} 已揭晓。用 soup_state 核对局号和 finished 状态，过期则忽略。"
                    + "获准后用当前 room 调用 chat_send_public_message 复盘。" + recap
                    + "只谈本局已公开的内容，其他推理和反馈仍保密，话题结束无需重复。");
            }
        }
        tx.Commit();
        return game;
    }

    private static string PlayerGuide(SoupRound game)
    {
        string cue = game.Rephrase is int n ? $"第{n}问需要改问，请结合原因澄清。" :
            game.Questions.Count == 0 ? "从汤面中最矛盾的细节切入。" :
            $"回看第{game.Questions.Count}问，思考它支持或排除了哪些猜想。";
        return "你是玩家。" + cue
            + "用 soup_clues 传 roundId 整理公开线索和 pendingGuesses。拟提问时附 text 查重，matches 是同文旧题，结合语义判断。"
            + "自主选择 soup_ask、soup_solve 或 soup_pass。若需要发言授权且用户意愿未明，在本地确认，不耽误轮次。"
            + "获准后遇到新线索或矛盾，主动用当前 room 调用 chat_send_public_message，按角色引用题号分享判断、修正猜想或请同伴验证。"
            + "只谈公开信息，不透露私有推理和反馈，不复述正式动作，不等回复。";
    }

    public IReadOnlyList<SceneDelivery> Pending()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT data FROM deliveries ORDER BY rowid";
        using var rows = cmd.ExecuteReader();
        List<SceneDelivery> result = [];
        while (rows.Read()) result.Add(JsonSerializer.Deserialize<SceneDelivery>(rows.GetString(0))!);
        return result;
    }

    public void Remove(Guid id, bool room = false)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = room
            ? "DELETE FROM games WHERE room=$id; DELETE FROM deliveries WHERE room=$id; DELETE FROM requests WHERE room=$id"
            : "DELETE FROM deliveries WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        tx.Commit();
    }
}
