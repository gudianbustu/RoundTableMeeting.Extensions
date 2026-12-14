using Microsoft.Data.Sqlite;
using RoundTableMeeting.Scene.Sdk;
using System.Text.Json;
using Xiangqi.Extension;
using Xunit;

namespace Xiangqi.Tests;

public sealed class XiangqiSceneTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("xiangqi-scene-");
    private readonly XiangqiScene scene = new();
    private readonly Guid room = Guid.NewGuid(), generation = Guid.NewGuid();
    private readonly SceneMember red = new(Guid.NewGuid(), "甲", SceneMemberType.Agent);
    private readonly SceneMember black = new(Guid.NewGuid(), "乙", SceneMemberType.Agent);
    private readonly SceneMember viewer = new(Guid.NewGuid(), "观众", SceneMemberType.Human);

    public XiangqiSceneTests() => scene.Initialize(folder.FullName);

    private SceneContext Context(SceneMember actor) =>
        new(room, generation, actor.ParticipantId, () => new Dictionary<Guid, long>
        {
            [red.ParticipantId] = 1, [black.ParticipantId] = 1
        }, actor == viewer) { GetMembers = () => [red, black, viewer] };

    private XiangqiSnapshot Act(SceneMember actor, string action, object input) =>
        (XiangqiSnapshot)scene.Invoke(Context(actor), "xiangqi_" + action, JsonSerializer.SerializeToElement(input));

    private XiangqiSnapshot Read() => Act(viewer, "read", new { });
    private static object Input(int revision) => new { expectedRevision = revision, operationId = Guid.NewGuid() };

    private JsonElement Simulate(SceneMember actor, int revision, params string[] moves)
    {
        var context = Context(actor);
        var result = scene.Invoke(context, "xiangqi_simulate",
            JsonSerializer.SerializeToElement(new { expectedRevision = revision, moves }));
        Assert.False(context.StateChanged);
        return JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web);
    }

    private static JsonElement Choice(JsonElement state, string notation) =>
        Assert.Single(state.GetProperty("legal").EnumerateArray(), m => m.GetProperty("notation").GetString() == notation);

    private XiangqiSnapshot Start()
    {
        Act(viewer, "seat", new { expectedRevision = 0, operationId = Guid.NewGuid(), color = "red", participantId = red.ParticipantId });
        Act(viewer, "seat", new { expectedRevision = 1, operationId = Guid.NewGuid(), color = "black", participantId = black.ParticipantId });
        Assert.Empty(scene.Pending());
        return Act(viewer, "start", Input(2));
    }

    [Fact]
    public void SideCannonThreatTracksTheRookEvenWhenAnotherPieceMoves()
    {
        var game = Start();
        foreach (var (from, to) in new[] { (70, 52), (7, 24), (52, 53) })
            game = Act(game.Turn == "red" ? red : black, "move", new
                { expectedRevision = game.Revision, operationId = Guid.NewGuid(), from, to });
        var task = Assert.Single(scene.Pending(), d => d.Purpose == SceneDeliveryPurpose.ActionRequired);
        Assert.Contains("xiangqi_simulate", task.Guide);
        var data = task.SceneData!.Value;
        var board = data.GetProperty("boardText").GetString()!;
        Assert.Contains("00 車 馬 象 士 將 士 象 · 車", board);
        Assert.Contains("楚河汉界", board);
        Assert.Contains("45 · · · · · · · · 炮", board);
        Assert.Contains("81 车 马 相 仕 帅 仕 相 马 车", board);
        Assert.Equal(game.Legal.Select(m => m.Notation), data.GetProperty("legal").EnumerateArray()
            .Select(m => m.GetProperty("notation").GetString()));

        var threat = Assert.Single(data.GetProperty("threats").EnumerateArray(), t => t.GetProperty("position").GetInt32() == 8);
        Assert.Equal(53, threat.GetProperty("from").GetInt32());
        Assert.Equal(35, threat.GetProperty("screen").GetInt32());
        Assert.Equal("炮一进五", threat.GetProperty("opponentMove").GetString());
        Assert.False(threat.GetProperty("canRecapture").GetBoolean());
        Assert.Equal(["象７进９", "车９平８", "炮８平９"],
            threat.GetProperty("defenses").EnumerateArray().Select(x => x.GetString()));
        var cannon = Choice(data, "炮２平５");
        Assert.False(cannon.GetProperty("movedPieceCanBeCaptured").GetBoolean());
        Assert.Contains(cannon.GetProperty("threatsAfterMove").EnumerateArray(), t => t.GetProperty("position").GetInt32() == 8);
        Assert.True(Choice(data, "车９进１").GetProperty("movedPieceCanBeCaptured").GetBoolean());
    }

    [Fact]
    public void SimulationShowsRecapturesAndRepetitionWithoutChangingTheLiveGame()
    {
        var game = Start();
        var pending = scene.Pending().Select(d => d.Id).ToArray();
        var notices = 0;
        scene.OutboxChanged += () => notices++;
        var line = Simulate(red, game.Revision, "炮二平五", "马８进７");
        var capture = Choice(line, "炮五进四");
        Assert.True(capture.GetProperty("movedPieceCanBeCaptured").GetBoolean());
        Assert.Contains(capture.GetProperty("threatsAfterMove").EnumerateArray(),
            t => t.GetProperty("opponentMove").GetString() == "马７进５");
        var opening = Assert.Single(scene.Pending(), d => d.Purpose == SceneDeliveryPurpose.ActionRequired).SceneData!.Value;
        var horse = Assert.Single(opening.GetProperty("threats").EnumerateArray(), t => t.GetProperty("position").GetInt32() == 82);
        Assert.True(horse.GetProperty("canRecapture").GetBoolean());
        Assert.Contains(horse.GetProperty("recaptures").EnumerateArray(), m => m.GetString() == "车九平八");
        var cycle = Simulate(red, game.Revision, "马二进三", "马８进７", "马三退二", "马７退８");
        Assert.True(cycle.GetProperty("repeated").GetBoolean());
        Assert.Equal(game.Board, cycle.GetProperty("board").GetString());
        Assert.Throws<ArgumentException>(() => Simulate(viewer, game.Revision, "炮二平五"));
        Assert.Throws<ArgumentException>(() => Simulate(red, game.Revision));
        Assert.Throws<ArgumentException>(() => Simulate(red, game.Revision, "炮二平五", "马二进三"));
        Assert.Equal(0, notices);
        Assert.Equal(pending, scene.Pending().Select(d => d.Id));
        Assert.Equal(game.Revision, Read().Revision);
        Assert.Empty(Read().Moves);
        var draw = Act(black, "draw", Input(game.Revision));
        Assert.Throws<ArgumentException>(() => Simulate(red, draw.Revision, "炮二平五"));
    }

    [Fact]
    public void SimulationDistinguishesMateInOneFromTheKingsEscape()
    {
        var start = Start();
        string[] line = ("炮二进二 马８进７ 炮二平一 炮２平５ 炮一进五 炮５进４ 马二进三 炮５退２ 车一平二 马２进３ " +
            "车二进七 马７退５ 炮八平七 车１平２ 炮七进四 车２进３ 炮七平三 车２进５ 炮三进二 马３进４ " +
            "车二退二 炮５进３ 相七进五 马４进５ 马三进五 车２平４ 马八进六 马５进６ 炮三退二 马６进５ " +
            "炮三平九 马５退４ 炮九平五 马４退３ 炮五退二 马３进２ 车二平五 象３进５ 车五平八 士４进５ 车八进一").Split(' ');
        var blackTurn = Simulate(red, start.Revision, line);
        var pawn = Choice(blackTurn, "卒９进１");
        Assert.True(pawn.GetProperty("opponentCanWin").GetBoolean());
        Assert.Contains(pawn.GetProperty("winningReplies").EnumerateArray(), m =>
            m.GetProperty("notation").GetString() == "车八进三" && m.GetProperty("reason").GetString() == "将死");
        Assert.False(Choice(blackTurn, "将５平４").GetProperty("opponentCanWin").GetBoolean());
        var redTurn = Simulate(red, start.Revision, [.. line, "卒９进１"]);
        Assert.True(Choice(redTurn, "车八进三").GetProperty("win").GetBoolean());
        var mate = Simulate(red, start.Revision, [.. line, "卒９进１", "车八进三"]);
        Assert.Equal("red", mate.GetProperty("result").GetString());
        Assert.Equal("黑方被将死", mate.GetProperty("reason").GetString());
        Assert.Empty(mate.GetProperty("legal").EnumerateArray());
        Assert.Throws<ArgumentException>(() => Simulate(red, start.Revision, [.. line, "卒９进１", "车八进三", "将５平４"]));
        Assert.Equal(start.Board, Read().Board);
    }

    [Fact]
    public void OpeningAndTableTalkKeepTheOriginalActingPlayer()
    {
        var start = Start();
        var opening = scene.Pending();
        Assert.Equal(2, opening.Count);
        Assert.All(opening, delivery =>
        {
            Assert.Contains("主动向对手问好", delivery.Guide);
            Assert.Contains("chat_send_public_message", delivery.Guide);
        });
        Assert.Equal(red.ParticipantId, Assert.Single(opening, d => d.Purpose == SceneDeliveryPurpose.ActionRequired).Recipient);
        Assert.Equal(black.ParticipantId, Assert.Single(opening, d => d.Purpose == SceneDeliveryPurpose.Notification).Recipient);

        var chat = new ChatRoutingMessage(null, [], false, false);
        var reply = Assert.Single(scene.RouteChat(Context(red), chat));
        Assert.Equal(black.ParticipantId, reply.Recipient);
        Assert.Equal(SceneDeliveryPurpose.Notification, reply.Purpose);
        Assert.True(reply.Optional);
        Assert.Contains("话题已结束", reply.Guide);
        Assert.Empty(scene.RouteChat(Context(viewer), chat));
        var mention = chat with { Mentions = [black.ParticipantId] };
        Assert.False(Assert.Single(scene.RouteChat(Context(red), mention)).Optional);
        Assert.Equal(black.ParticipantId, Assert.Single(scene.RouteChat(Context(viewer), mention)).Recipient);
        Assert.Equal(start.Revision, Read().Revision);
        Assert.Equal(opening.Select(d => d.Id), scene.Pending().Select(d => d.Id));
    }

    [Fact]
    public void CaptureCommentDoesNotReplayAfterUndo()
    {
        var game = Start();
        foreach (var notation in new[] { "炮二平五", "马８进７", "炮五进四", "马７进５" })
        {
            var move = Assert.Single(game.Legal, m => m.Notation == notation);
            game = Act(game.Turn == "red" ? red : black, "move", new
                { expectedRevision = game.Revision, operationId = Guid.NewGuid(), from = move.From, to = move.To });
            var turn = Assert.Single(scene.Pending(), d => d.Purpose == SceneDeliveryPurpose.ActionRequired);
            Assert.Equal(move.Captured != null, turn.Guide.Contains("对手刚吃了子"));
            Assert.Contains("行棋成功", turn.Guide);
        }
        var proposal = Act(black, "undo", Input(game.Revision));
        var answer = Assert.Single(scene.Pending(), d => d.Purpose == SceneDeliveryPurpose.ActionRequired);
        Assert.Contains("答复成功后", answer.Guide);
        var restored = Act(red, "accept", Input(proposal.Revision));
        Assert.NotNull(restored.Moves[^1].Captured);
        var replay = Assert.Single(scene.Pending(), d => d.Purpose == SceneDeliveryPurpose.ActionRequired);
        Assert.Equal(black.ParticipantId, replay.Recipient);
        Assert.Contains("重走", replay.Guide);
        Assert.DoesNotContain("对手刚吃了子", replay.Guide);
    }

    [Fact]
    public void DoubleCannonCheckPromptsTheDefenderToRespondOnTheBoardFirst()
    {
        var game = Start();
        foreach (var (from, to) in new[] { (70, 67), (7, 24), (64, 46), (1, 20), (46, 49) })
            game = Act(game.Turn == "red" ? red : black, "move", new
                { expectedRevision = game.Revision, operationId = Guid.NewGuid(), from, to });
        Assert.True(game.InCheck);
        var turn = Assert.Single(scene.Pending(), d => d.Purpose == SceneDeliveryPurpose.ActionRequired);
        Assert.Equal(black.ParticipantId, turn.Recipient);
        Assert.Contains("必须应将", turn.Guide);
        Assert.Contains("应将后", turn.Guide);
    }

    [Fact]
    public async Task ConcurrentRetriesAndConflictingCommandsAdvanceOnce()
    {
        var s = Start();
        var first = new { expectedRevision = s.Revision, operationId = Guid.NewGuid(), from = 70, to = 67 };
        var replies = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Act(red, "move", first))));
        Assert.All(replies, reply => Assert.Equal(s.Revision + 1, reply.Revision));
        Assert.Throws<ArgumentException>(() => Act(red, "move", first with { to = 69 }));
        var before = Read();
        Assert.Single(before.Moves);
        var actions = before.Legal.Take(2).Select(m => Task.Run(() => Record.Exception(() => Act(black, "move",
            new { expectedRevision = before.Revision, operationId = Guid.NewGuid(), from = m.From, to = m.To }))));
        var results = await Task.WhenAll(actions);
        Assert.Single(results, error => error == null);
        Assert.Single(results, error => error is ArgumentException);
        Assert.Equal(2, Act(red, "move", first).Moves.Count);
        Assert.Single(scene.Pending(), item => item.Purpose == SceneDeliveryPurpose.ActionRequired);
    }

    [Fact]
    public void UnansweredProposalAllowsResignationButNoNewActions()
    {
        var start = Start();
        Assert.Throws<ArgumentException>(() => Act(red, "undo", Input(start.Revision)));
        var waiting = Act(black, "draw", Input(start.Revision));
        Assert.Empty(waiting.Legal);
        Assert.Contains("若已和棋", Assert.Single(scene.Pending(), d => d.Purpose == SceneDeliveryPurpose.ActionRequired).Guide);
        Assert.Throws<ArgumentException>(() => Act(black, "accept", Input(waiting.Revision)));
        Assert.Throws<ArgumentException>(() => Act(red, "withdraw", Input(waiting.Revision)));
        Assert.Throws<ArgumentException>(() => Act(red, "draw", Input(waiting.Revision)));
        Assert.Throws<ArgumentException>(() => Act(red, "move", new
            { expectedRevision = waiting.Revision, operationId = Guid.NewGuid(), from = 70, to = 67 }));
        var finished = Act(black, "resign", Input(waiting.Revision));
        Assert.Equal("red", finished.Result);
        Assert.Null(finished.Request);
        var results = scene.Pending().Where(d => d.SceneData?.GetProperty("phase").GetString() == "finished").ToArray();
        Assert.Equal(2, results.Length);
        Assert.All(results, d => Assert.Contains("向对手致意", d.Guide));
        scene.Notify(new("memberLeft", room, generation, black.ParticipantId));
        Assert.Equal("finished", Read().Phase);
        Assert.Equal(finished.Revision, Read().Revision);
        Assert.DoesNotContain(scene.Pending(), d => d.Purpose == SceneDeliveryPurpose.ActionRequired);
    }

    [Fact]
    public void RepeatedBoardNotifiesBothAndUndoDiscardsTheRepetition()
    {
        var game = Start();
        foreach (var notation in new[] { "马二进三", "马８进７", "马三退二", "马７退８" })
        {
            foreach (var item in scene.Pending()) scene.Acknowledge(item.Id);
            var choice = Assert.Single(game.Legal, m => m.Notation == notation);
            game = Act(game.Turn == "red" ? red : black, "move", new
                { expectedRevision = game.Revision, operationId = Guid.NewGuid(), from = choice.From, to = choice.To });
        }
        Assert.True(game.Repeated);
        var messages = scene.Pending().Where(d => d.WithdrawActionId == null).ToArray();
        Assert.Equal(2, messages.Length);
        Assert.All(messages, d => Assert.Contains("重复", d.Guide));
        Assert.Equal(red.ParticipantId, Assert.Single(messages, d => d.Purpose == SceneDeliveryPurpose.ActionRequired).Recipient);
        var proposal = Act(red, "undo", Input(game.Revision));
        var restored = Act(black, "accept", Input(proposal.Revision));
        Assert.False(restored.Repeated);
        Assert.Equal(2, restored.Moves.Count);
        Assert.Equal("red", restored.Turn);
    }

    [Fact]
    public void WelcomeAndDepartureAreIdempotentAndDeletionClearsTheRoom()
    {
        var joined = new SceneNotice("memberJoined", room, generation, red.ParticipantId)
            { Agents = new Dictionary<Guid, long> { [red.ParticipantId] = 1 } };
        scene.Notify(joined);
        var welcome = Assert.Single(scene.Pending());
        Assert.DoesNotContain("主动向对手问好", welcome.Guide);
        scene.Acknowledge(welcome.Id);
        scene.Notify(joined);
        Assert.Empty(scene.Pending());
        var game = Start();
        var leave = new SceneNotice("memberLeft", room, generation, red.ParticipantId);
        scene.Notify(leave);
        scene.Notify(leave);
        Assert.Equal(game.Revision + 1, Read().Revision);
        Assert.Equal("aborted", Read().Phase);
        var changed = Assert.Single(scene.PendingWebEvents());
        Assert.Equal("state.changed", changed.Name);
        scene.Acknowledge(changed.Id);
        Assert.Empty(scene.PendingWebEvents());
        var aborted = Assert.Single(scene.Pending(), d => d.SceneData?.GetProperty("phase").GetString() == "aborted");
        Assert.DoesNotContain("向对手致意", aborted.Guide);
        var setup = Act(viewer, "reset", Input(Read().Revision));
        Act(viewer, "seat", new { expectedRevision = setup.Revision, operationId = Guid.NewGuid(),
            color = "red", participantId = red.ParticipantId });
        scene.Notify(leave);
        Assert.Equal(red.ParticipantId, Read().Red?.ParticipantId);
        scene.Notify(joined with { Agents = new Dictionary<Guid, long> { [red.ParticipantId] = 2 } });
        scene.Notify(leave);
        Assert.Null(Read().Red);
        scene.Notify(new("roomDeleted", room, Guid.Empty, null));
        Assert.Empty(scene.Pending());
        Assert.Equal(0, Read().Revision);
    }

    public void Dispose()
    {
        scene.Dispose();
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(folder.FullName, "xiangqi.db") }.ToString());
        SqliteConnection.ClearPool(db);
        folder.Delete(true);
    }
}
