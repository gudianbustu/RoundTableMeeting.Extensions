using Microsoft.Data.Sqlite;
using RoundTableMeeting.Scene.Sdk;
using System.Text.Json;

namespace Gomoku.Extension;

internal sealed class GameStore
{
    private readonly string connectionString;
    public GameStore(string root)
    {
        connectionString = new SqliteConnectionStringBuilder { DataSource = Path.Combine(root, "gomoku.db") }.ToString();
        using var db = Open();
        using var schema = typeof(GameStore).Assembly.GetManifestResourceStream("Gomoku.Extension.Schema.sql")!;
        using var reader = new StreamReader(schema);
        using var command = Command(db, null, reader.ReadToEnd());
        command.ExecuteNonQuery();
        using var tx = db.BeginTransaction(deferred: false);
        using var column = Command(db, tx, "SELECT COUNT(*) FROM pragma_table_info('game_events') WHERE name='scene_data'");
        if ((long)column.ExecuteScalar()! == 0)
        {
            using var add = Command(db, tx, "ALTER TABLE game_events ADD COLUMN scene_data TEXT");
            add.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        return db;
    }

    internal static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql,
        params (string Key, object Value)[] parameters)
    {
        var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (key, value) in parameters) cmd.Parameters.AddWithValue(key, value);
        return cmd;
    }

    public Game Read(Guid room, Guid generation)
    {
        using var db = Open();
        return Load(db, null, room, generation);
    }

    private static Game Load(SqliteConnection db, SqliteTransaction? tx, Guid room, Guid generation)
    {
        using var cmd = Command(db, tx, "SELECT state FROM games WHERE room=$r AND generation=$g",
            ("$r", room), ("$g", generation));
        return cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<Game>(json)! : new Game();
    }

    public Game Change(Guid room, Guid generation, Func<Game, SqliteConnection, SqliteTransaction, bool> change,
        IReadOnlyDictionary<Guid,long>? agents = null)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        var game = Load(db, tx, room, generation);
        if (change(game, db, tx))
        {
            game.Revision++;
            using var save = Command(db, tx, """
                INSERT INTO games(room,generation,state) VALUES($r,$g,$state)
                ON CONFLICT(room,generation) DO UPDATE SET state=excluded.state
                """, ("$r", room), ("$g", generation), ("$state", JsonSerializer.Serialize(game)));
            save.ExecuteNonQuery();
            if (agents != null)
            {
                var snapshot = GameSnapshot.From(game,generation);
                foreach (var (side,seat) in new[] { ("black",game.Black!), ("white",game.White!) })
                {
                    if (!agents.TryGetValue(seat.ParticipantId,out var epoch)) continue;
                    bool act = game.Turn == side;
                    if (!act && game.Moves.Count > 0 && game.Phase != "finished") continue;
                    var purpose = act ? SceneDeliveryPurpose.ActionRequired : SceneDeliveryPurpose.Notification;
                    var eventId = Guid.NewGuid();
                    var payload = act ? snapshot with
                    {
                        Action = new(generation, "gomoku_move", new(eventId,game.Revision)),
                        Analysis = GomokuAnalysis.From(game)
                    } : snapshot;
                    using var insert = Command(db, tx, """
                        INSERT INTO game_events(id,room,generation,recipient,epoch,revision,actionable,guide,scene_data)
                        VALUES($id,$r,$g,$p,$epoch,$revision,$act,$guide,$data)
                        """, ("$id", eventId), ("$r", room), ("$g", generation), ("$p", seat.ParticipantId),
                        ("$epoch", epoch), ("$revision", game.Revision), ("$act",act), ("$data",JsonSerializer.Serialize(payload,JsonSerializerOptions.Web)), ("$guide",AgentGuide.Describe(game,side,purpose)));
                    insert.ExecuteNonQuery();
                }
            }
        }
        tx.Commit();
        return game;
    }

    public Game Move(SceneContext context, Guid operation, int revision, int x, int y) =>
        Change(context.Room, context.Generation, (game, db, tx) =>
        {
            (string,object)[] keys = [("$r",context.Room), ("$g",context.Generation), ("$actor",context.Actor), ("$id",operation)];
            using var lookup = Command(db, tx, "SELECT revision,x,y FROM moves WHERE room=$r AND generation=$g AND actor=$actor AND operation=$id", keys);
            using (var prior = lookup.ExecuteReader())
            {
                if (prior.Read())
                {
                    if (prior.GetInt32(0) != revision || prior.GetInt32(1) != x || prior.GetInt32(2) != y)
                        throw new ArgumentException("同一操作标识的参数不一致。");
                    return false;
                }
            }
            game.Place(context.Actor, revision, x, y);
            using var insert = Command(db, tx, "INSERT INTO moves VALUES($r,$g,$ply,$actor,$id,$revision,$x,$y)",
                [.. keys, ("$ply",game.Moves.Count), ("$revision",revision), ("$x",x), ("$y",y)]);
            insert.ExecuteNonQuery();
            return true;
        }, context.Agents);

    public void Welcome(SceneNotice notice)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        foreach (var (recipient, epoch) in notice.Agents)
        {
            using var cmd = Command(db, tx, """
                INSERT INTO rule_notices(id,room,generation,recipient,epoch) VALUES($id,$r,$g,$p,$epoch)
                ON CONFLICT(room,generation,recipient,epoch) DO NOTHING
                """, ("$id",Guid.NewGuid()), ("$r",notice.Room), ("$g",notice.Generation), ("$p",recipient), ("$epoch",epoch));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public IReadOnlyList<SceneDelivery> Pending()
    {
        using var db = Open();
        var deliveries = new List<SceneDelivery>();
        using (var welcome = Command(db,null,"SELECT id,room,generation,recipient,epoch FROM rule_notices WHERE acknowledged=0 ORDER BY rowid"))
        using (var notices = welcome.ExecuteReader())
            while (notices.Read())
                deliveries.Add(new(notices.GetGuid(0),notices.GetGuid(1),notices.GetGuid(2),notices.GetGuid(3),
                    notices.GetInt64(4),SceneDeliveryPurpose.Notification,AgentGuide.Welcome));
        using var cmd = Command(db, null, "SELECT id,room,generation,recipient,epoch,actionable,guide,scene_data FROM game_events ORDER BY rowid");
        using var rows = cmd.ExecuteReader();
        while (rows.Read())
        {
            deliveries.Add(new(rows.GetGuid(0), rows.GetGuid(1), rows.GetGuid(2), rows.GetGuid(3), rows.GetInt64(4),
                rows.GetBoolean(5) ? SceneDeliveryPurpose.ActionRequired : SceneDeliveryPurpose.Notification, rows.GetString(6))
                { SceneData = rows.IsDBNull(7) ? null : JsonSerializer.Deserialize<JsonElement>(rows.GetString(7)) });
        }
        return deliveries;
    }

    public void Acknowledge(Guid id)
    {
        using var db = Open();
        using var cmd = Command(db, null, "UPDATE rule_notices SET acknowledged=1 WHERE id=$id; DELETE FROM game_events WHERE id=$id", ("$id",id));
        cmd.ExecuteNonQuery();
    }

    public void DeleteRoom(Guid room)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = Command(db, tx, "DELETE FROM moves WHERE room=$r; DELETE FROM game_events WHERE room=$r; DELETE FROM games WHERE room=$r; DELETE FROM rule_notices WHERE room=$r", ("$r",room));
        cmd.ExecuteNonQuery();
        tx.Commit();
    }
}
