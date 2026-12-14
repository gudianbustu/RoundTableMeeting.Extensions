using System.Text.Json;
using Microsoft.Data.Sqlite;
using RoundTableMeeting.Scene.Sdk;

namespace Xiangqi.Extension;

internal sealed class XiangqiStore
{
    private readonly string connectionString;

    internal XiangqiStore(string root)
    {
        connectionString = new SqliteConnectionStringBuilder { DataSource = Path.Combine(root, "xiangqi.db") }.ToString();
        using var db = Open();
        using var schema = db.CreateCommand();
        schema.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS games (
                room TEXT, generation TEXT, state TEXT NOT NULL, PRIMARY KEY(room,generation));
            CREATE TABLE IF NOT EXISTS operations (
                room TEXT, generation TEXT, actor TEXT, operation TEXT, command TEXT NOT NULL,
                PRIMARY KEY(room,generation,actor,operation));
            CREATE TABLE IF NOT EXISTS outbox (
                id TEXT PRIMARY KEY, room TEXT NOT NULL, payload TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS web_changes (
                id TEXT PRIMARY KEY, room TEXT NOT NULL, generation TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS welcomes (
                room TEXT, generation TEXT, recipient TEXT, epoch INTEGER,
                PRIMARY KEY(room,generation,recipient,epoch));
            CREATE TABLE IF NOT EXISTS departures (
                room TEXT, generation TEXT, participant TEXT, PRIMARY KEY(room,generation,participant));
            """;
        schema.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        return db;
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql,
        params (string Key, object Value)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (key, value) in args) cmd.Parameters.AddWithValue(key, value);
        return cmd;
    }

    private static XiangqiMatch Load(SqliteConnection db, SqliteTransaction? tx, Guid room, Guid generation)
    {
        using var cmd = Command(db, tx, "SELECT state FROM games WHERE room=$r AND generation=$g",
            ("$r", room), ("$g", generation));
        return cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<XiangqiMatch>(json)! : new();
    }

    internal XiangqiMatch Read(SceneContext context)
    {
        using var db = Open();
        return Load(db, null, context.Room, context.Generation);
    }

    internal XiangqiSnapshot Execute(SceneContext context, XiangqiCommand command, out bool changed)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        var game = Load(db, tx, context.Room, context.Generation);
        (string, object)[] keys = [("$r", context.Room), ("$g", context.Generation),
            ("$a", context.Actor), ("$id", command.OperationId)];
        string signature = JsonSerializer.Serialize(command);
        using var find = Command(db, tx, """
            SELECT command FROM operations WHERE room=$r AND generation=$g AND actor=$a AND operation=$id
            """, keys);
        if (find.ExecuteScalar() is string saved)
        {
            if (signature != saved) throw new ArgumentException("同一操作标识不能用于不同操作。");
            changed = false;
            return game.Snapshot(context.Generation);
        }

        game.Apply(context, command);
        using var record = Command(db, tx, "INSERT INTO operations VALUES($r,$g,$a,$id,$cmd)",
            [.. keys, ("$cmd", signature)]);
        record.ExecuteNonQuery();
        var snapshot = Save(db, tx, context.Room, context.Generation, game, command.Name);
        tx.Commit();
        changed = true;
        return snapshot;
    }

    private static void Enqueue(SqliteConnection db, SqliteTransaction tx, SceneDelivery delivery)
    {
        using var cmd = Command(db, tx, "INSERT INTO outbox VALUES($id,$r,$payload)",
            ("$id", delivery.Id), ("$r", delivery.Room), ("$payload", JsonSerializer.Serialize(delivery)));
        cmd.ExecuteNonQuery();
    }

    private static XiangqiSnapshot Save(SqliteConnection db, SqliteTransaction tx, Guid room, Guid generation,
        XiangqiMatch game, string action)
    {
        game.Revision++;
        var snapshot = game.Snapshot(generation);
        // 宿主可能已读走原待办但尚未回执。撤回仍要按顺序交接，避免旧待办晚于撤回生效。
        if (game.Pending is { } previous)
        {
            using var remove = Command(db, tx, "DELETE FROM outbox WHERE id=$id", ("$id", previous.Id));
            remove.ExecuteNonQuery();
            Enqueue(db, tx, new SceneDelivery(Guid.NewGuid(), room, generation, previous.Recipient, previous.Epoch,
                SceneDeliveryPurpose.Notification, "") { WithdrawActionId = previous.Id });
            game.Pending = null;
        }
        foreach (var message in XiangqiGuide.Updates(room, game, snapshot, action))
        {
            if (message.Purpose == SceneDeliveryPurpose.ActionRequired)
                game.Pending = new(message.Id, message.Recipient, message.Epoch);
            Enqueue(db, tx, message);
        }
        using var save = Command(db, tx, "INSERT OR REPLACE INTO games VALUES($r,$g,$state)",
            ("$r", room), ("$g", generation), ("$state", JsonSerializer.Serialize(game)));
        save.ExecuteNonQuery();
        return snapshot;
    }

    internal void Notify(SceneNotice notice)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        if (notice.Kind == "roomDeleted")
        {
            using var delete = Command(db, tx, """
                DELETE FROM outbox WHERE room=$r;
                DELETE FROM web_changes WHERE room=$r;
                DELETE FROM operations WHERE room=$r;
                DELETE FROM games WHERE room=$r;
                DELETE FROM welcomes WHERE room=$r;
                DELETE FROM departures WHERE room=$r;
                """, ("$r", notice.Room));
            delete.ExecuteNonQuery();
        }
        else if (notice.Kind == "memberLeft" && notice.Member is Guid id)
        {
            // 同一房间按顺序交接。旧离场重投不能清掉后续棋位，下一次入房才重新允许处理离场。
            using var mark = Command(db, tx, "INSERT OR IGNORE INTO departures VALUES($r,$g,$p)",
                ("$r", notice.Room), ("$g", notice.Generation), ("$p", id));
            if (mark.ExecuteNonQuery() == 1)
            {
                var game = Load(db, tx, notice.Room, notice.Generation);
                if (game.Leave(id))
                {
                    Save(db, tx, notice.Room, notice.Generation, game, "leave");
                    // 生命周期重试也要让页面重新读取已提交的棋局。
                    using var change = Command(db, tx, "INSERT INTO web_changes VALUES($id,$r,$g)",
                        ("$id", Guid.NewGuid()), ("$r", notice.Room), ("$g", notice.Generation));
                    change.ExecuteNonQuery();
                }
            }
        }
        else if (notice.Kind is "enter" or "memberJoined")
        {
            if (notice.Kind == "memberJoined" && notice.Member is Guid member)
            {
                using var rejoin = Command(db, tx,
                    "DELETE FROM departures WHERE room=$r AND generation=$g AND participant=$p",
                    ("$r", notice.Room), ("$g", notice.Generation), ("$p", member));
                rejoin.ExecuteNonQuery();
            }
            var game = Load(db, tx, notice.Room, notice.Generation);
            foreach (var (recipient, epoch) in notice.Agents)
            {
                using var welcome = Command(db, tx, "INSERT OR IGNORE INTO welcomes VALUES($r,$g,$p,$e)",
                    ("$r", notice.Room), ("$g", notice.Generation), ("$p", recipient), ("$e", epoch));
                if (welcome.ExecuteNonQuery() == 1)
                    Enqueue(db, tx, XiangqiGuide.Welcome(notice, game, recipient, epoch));
            }
        }
        tx.Commit();
    }

    internal IReadOnlyList<SceneDelivery> Pending()
    {
        using var db = Open();
        using var cmd = Command(db, null, "SELECT payload FROM outbox ORDER BY rowid");
        using var reader = cmd.ExecuteReader();
        var result = new List<SceneDelivery>();
        while (reader.Read()) result.Add(JsonSerializer.Deserialize<SceneDelivery>(reader.GetString(0))!);
        return result;
    }

    internal IReadOnlyList<SceneWebEvent> PendingWebEvents()
    {
        using var db = Open();
        using var cmd = Command(db, null, "SELECT id,room,generation FROM web_changes ORDER BY rowid");
        using var reader = cmd.ExecuteReader();
        var changes = new List<SceneWebEvent>();
        while (reader.Read())
            changes.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), null,
                "state.changed", JsonSerializer.SerializeToElement(new { })));
        return changes;
    }

    internal void Acknowledge(Guid eventId)
    {
        using var db = Open();
        using var cmd = Command(db, null, "DELETE FROM outbox WHERE id=$id; DELETE FROM web_changes WHERE id=$id", ("$id", eventId));
        cmd.ExecuteNonQuery();
    }
}
