using System.Text.Json;
using Gomoku.Extension;
using Microsoft.Data.Sqlite;
using RoundTableMeeting.Scene.Sdk;
using Xunit;

namespace Gomoku.Tests;

public sealed class SceneTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("gomoku-").FullName;
    private GomokuScene scene = new();
    private readonly Guid human = Guid.NewGuid(), bot = Guid.NewGuid(), viewer = Guid.NewGuid();
    private readonly Guid room = Guid.NewGuid(), generation = Guid.NewGuid();
    public SceneTests() => scene.Initialize(root);
    private SceneContext Context(Guid actor) => new(room,generation,actor,() => new Dictionary<Guid,long>{{bot,4}},false)
    { GetMembers = () => [new(human,"black",SceneMemberType.Human),new(viewer,"viewer",SceneMemberType.Human),new(bot,"agent",SceneMemberType.Agent)] };
    private GameSnapshot Act(Guid who, string name, object? input=null) =>
        (GameSnapshot)scene.Invoke(Context(who),name,JsonSerializer.SerializeToElement(input ?? new {}));
    private GameSnapshot Seat(string color, Guid player) => Act(human,"gomoku_seat",new{color,participantId=player});
    private GameSnapshot Read() => Act(viewer,"gomoku_read");
    private GameSnapshot Start()
    {
        Seat("black",human);
        Seat("white",bot);
        var state = Act(viewer,"gomoku_start");
        var opening = Assert.Single(scene.Pending(), e => e.Guide.StartsWith("五子棋开局"));
        Assert.Equal(SceneDeliveryPurpose.Notification,opening.Purpose);
        Assert.Contains("你执白",opening.Guide);
        scene.Acknowledge(opening.Id);
        return state;
    }
    private static object Move(int rev,int x,int y,Guid? id=null) => new{operationId=id??Guid.NewGuid(),expectedRevision=rev,x,y};

    [Fact]
    public void SimulationReusesLiveTurnsAndNeverConsumesTheAction()
    {
        var state = Start();
        var move = Act(human, "gomoku_move", Move(state.Revision, 5, 8));
        var turn = Assert.Single(scene.Pending());
        Assert.Contains("gomoku_simulate", turn.Guide);
        Assert.True(turn.SceneData!.Value.TryGetProperty("analysis", out _));
        Assert.Null(move.Analysis);
        var context = Context(bot);
        var changes = 0;
        scene.OutboxChanged += () => changes++;
        GameSnapshot Simulate(params string[] moves) => (GameSnapshot)scene.Invoke(context, "gomoku_simulate",
            JsonSerializer.SerializeToElement(new { expectedRevision = move.Revision, moves }));
        var line = Simulate("E6", "F8", "F6", "G8", "H6", "A1", "I6");
        Assert.True(line.Simulation);
        Assert.Null(line.Action);
        Assert.Equal("black", line.Turn);
        Assert.Equal(["G6"], line.Analysis!.MustBlock);
        Assert.Contains(line.Analysis.Events, text => text.Contains("跳四"));
        var end = Simulate("A1", "F8", "A2", "G8", "A3", "H8", "A4", "I8");
        Assert.Equal("black", end.Result);
        Assert.Single(end.Lines);
        Assert.Null(end.Analysis);
        Assert.Throws<ArgumentException>(() => Simulate("A1", "F8", "A2", "G8", "A3", "H8", "A4", "I8", "A5"));
        Assert.Throws<ArgumentException>(() => Simulate("A1", "A1"));
        Assert.Throws<ArgumentException>(() => Simulate("E8"));
        Assert.Throws<ArgumentException>(() => Simulate());
        foreach (var point in new[] { "P15", "A0", "B16", "A01", "H" })
            Assert.Throws<ArgumentException>(() => Simulate(point));
        foreach (var actor in new[] { viewer, human })
            Assert.Throws<ArgumentException>(() => Act(actor, "gomoku_simulate", new { expectedRevision = move.Revision, moves = new[] { "H8" } }));
        Assert.False(context.StateChanged);
        Assert.Equal(0, changes);
        Assert.Equal(turn.Id, Assert.Single(scene.Pending()).Id);
        Assert.Equal(move.Revision, Read().Revision);
        Assert.Single(Read().Moves);
        Act(bot, "gomoku_move", Move(move.Revision, 5, 6, turn.Id));
        Assert.Throws<ArgumentException>(() => Simulate("B1"));
    }

    [Fact]
    public void PublicTableTalkReachesTheOpponentOnceAndPrivateChatIsUnavailable()
    {
        Start();
        var message = new ChatRoutingMessage(null, [], false, false);
        var opponent = Assert.Single(scene.RouteChat(Context(human), message));
        Assert.Equal(bot, opponent.Recipient);
        Assert.Equal(SceneDeliveryPurpose.Notification, opponent.Purpose);
        Assert.Contains("chat_send_public_message", opponent.Guide);
        Assert.Single(scene.RouteChat(Context(human), message with { Mentions = [bot] }));
        Assert.Empty(scene.RouteChat(Context(viewer), message));
        Assert.Empty(scene.RouteChat(Context(bot), message));
        Assert.Empty(scene.RouteChat(Context(human), message with { PrivateRecipient = viewer }));
        Assert.Throws<ArgumentException>(() => scene.ValidateChatSend(Context(human), viewer));
        scene.ValidateChatSend(Context(human), null);
    }

    [Fact]
    public void RulesReachExistingAndNewAgentsOncePerMembership()
    {
        var entry = new SceneNotice("enter",room,generation,null) { Agents = Context(bot).Agents };
        scene.Notify(entry);
        scene.Notify(entry with { Kind="memberJoined", Member=bot });
        var rules = Assert.Single(scene.Pending());
        Assert.Equal(SceneDeliveryPurpose.Notification,rules.Purpose);
        Assert.Equal(bot,rules.Recipient);
        Assert.Contains("无禁手",rules.Guide);
        Assert.DoesNotContain("gomoku_",rules.Guide);
        scene.Acknowledge(rules.Id);
        scene.Notify(entry);
        Assert.Empty(scene.Pending());
        scene.Notify(entry with { Kind="memberJoined", Member=bot, Agents=new Dictionary<Guid,long>{{bot,5}} });
        Assert.Equal(5,Assert.Single(scene.Pending()).Epoch);
    }

    [Fact]
    public void ResetClearsPreviousRoundAndRejectsStaleActions()
    {
        var state = Start();
        GameSnapshot Reset(Guid actor, int expectedRevision) => Act(actor,"gomoku_reset",new{expectedRevision});
        var firstMove = Move(state.Revision,1,1);
        Assert.Throws<ArgumentException>(()=>Reset(viewer,state.Revision));
        for (int x=1;x<=5;x++)
        {
            state = Act(human,"gomoku_move",x==1 ? firstMove : Move(state.Revision,x,1));
            if (x<5) state = Act(bot,"gomoku_move",Move(state.Revision,x,2));
        }
        Assert.Equal("finished",state.Phase);
        Assert.Throws<ArgumentException>(()=>Reset(bot,state.Revision));
        var setup = Reset(viewer,state.Revision);
        Assert.Equal("setup",setup.Phase);
        Assert.Null(setup.Players.Black);
        Assert.Null(setup.Players.White);
        Assert.Null(setup.Result);
        Assert.Empty(setup.Lines);
        Assert.Empty(setup.Moves);
        var result = Assert.Single(scene.Pending());
        Assert.Equal(SceneDeliveryPurpose.Notification,result.Purpose);
        Assert.Contains("终局：黑方胜，你落败",result.Guide);
        scene.Acknowledge(result.Id);
        Assert.Throws<ArgumentException>(()=>Reset(viewer,state.Revision));
        var next = Start();
        Assert.Throws<ArgumentException>(()=>Act(human,"gomoku_move",firstMove));
        Assert.Single(Act(human,"gomoku_move",Move(next.Revision,1,1)).Moves);
    }

    [Fact]
    public void WhiteCanResignBeforeFirstMove()
    {
        var state = Start();
        var input = new { expectedRevision = state.Revision };
        Assert.Throws<ArgumentException>(() => Act(viewer,"gomoku_resign",input));
        Assert.Throws<ArgumentException>(() => Act(bot,"gomoku_resign",new {expectedRevision = state.Revision-1}));
        var end = Act(bot,"gomoku_resign",input);
        Assert.Equal("finished",end.Phase);
        Assert.Equal("black",end.Result);
        Assert.Equal("white",Read().Resigned);
        Assert.Null(end.Turn);
        Assert.Empty(end.Moves);
        Assert.Empty(end.Lines);
        Assert.Contains("白方投降",Assert.Single(scene.Pending()).Guide);
        Assert.Throws<ArgumentException>(() => Act(human,"gomoku_resign",input));
        Act(viewer,"gomoku_reset",new { expectedRevision = end.Revision });
        Assert.Null(Read().Resigned);
    }

    [Fact]
    public void FullBoardDrawDeliversOnlyResultOnFinalMove()
    {
        var state = Start();
        var black = new Queue<(int X,int Y)>();
        var white = new Queue<(int X,int Y)>();
        for (int y=1; y<=15; y++)
            for (int x=1; x<=15; x++)
                (((x-1)+2*(y-1))%4 < 2 ? black : white).Enqueue((x,y));
        for (int n=0; n<225; n++)
        {
            bool blackTurn = n%2 == 0;
            var (x,y) = (blackTurn ? black : white).Dequeue();
            state = Act(blackTurn ? human : bot,"gomoku_move",Move(state.Revision,x,y));
            if (blackTurn && n<224) scene.Acknowledge(Assert.Single(scene.Pending()).Id);
        }
        var notification = Assert.Single(scene.Pending());
        Assert.Equal(SceneDeliveryPurpose.Notification,notification.Purpose);
        Assert.Contains("终局：和棋",notification.Guide);
        Assert.Contains("第 225 手",notification.Guide);
        Assert.DoesNotContain("gomoku_move",notification.Guide);
    }

    [Fact]
    public void LeaveSeatChecksActorVersionAndPhase()
    {
        Seat("black",human);
        Seat("white",bot);
        GameSnapshot Leave(Guid actor, Guid participantId, int expectedRevision) =>
            Act(actor,"gomoku_unseat",new{participantId,expectedRevision});
        Assert.Throws<ArgumentException>(()=>Leave(viewer,human,2));
        Assert.Throws<ArgumentException>(()=>Leave(bot,bot,2));
        Assert.Null(Leave(human,human,2).Players.Black);
        Assert.Throws<ArgumentException>(()=>Act(viewer,"gomoku_start"));
        Assert.Null(Leave(viewer,bot,3).Players.White);
        Seat("white",human);
        Assert.Throws<ArgumentException>(()=>Leave(human,human,2));
        Seat("black",bot);
        var started = Act(viewer,"gomoku_start");
        Assert.Throws<ArgumentException>(()=>Leave(human,human,started.Revision));
        Assert.Equal(started.Revision,Read().Revision);
    }

    [Fact]
    public async Task ConcurrentSeatsAndStarts()
    {
        Assert.Throws<ArgumentException>(()=>Act(viewer,"gomoku_start"));
        Assert.Throws<ArgumentException>(()=>Seat("black",viewer));
        Assert.Throws<ArgumentException>(()=>Seat("white",Guid.NewGuid()));
        Assert.Throws<ArgumentException>(()=>Act(bot,"gomoku_seat",new{color="black",participantId=bot}));
        var seats = await Task.WhenAll(new[]{"black","white"}.Select(c=>Task.Run(()=>Record.Exception(()=>Seat(c,bot)))));
        Assert.Single(seats,e=>e==null);
        Assert.Equal(1,Read().Revision);
        scene.Notify(new("memberLeft",room,generation,bot));
        Assert.Equal(2,Read().Revision);
        var sameSeat = await Task.WhenAll(new[]{bot,human}.Select(p=>Task.Run(()=>Record.Exception(()=>Seat("black",p)))));
        Assert.Single(sameSeat,e=>e==null);
        Seat("white",Read().Players.Black!.ParticipantId==human ? bot : human);
        var states = await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Task.Run(()=>Act(viewer,"gomoku_start"))));
        Assert.All(states,g=>Assert.Equal(5,g.Revision));
        scene.Notify(new("memberLeft",room,generation,human));
        Assert.Equal(5,Read().Revision);
        Assert.Throws<ArgumentException>(()=>Seat("white",human));
    }

    [Fact]
    public async Task ConcurrentMovesReplayAndRecovery()
    {
        var first = Start();
        var cases = new[]{Move(first.Revision,1,1),Move(first.Revision,1,2)};
        var attempts = await Task.WhenAll(cases.Select(input=>Task.Run(()=>Record.Exception(()=>Act(human,"gomoku_move",input)))));
        var success = Array.FindIndex(attempts,e=>e==null);
        Assert.Single(attempts,e=>e==null);
        var original = cases[success];
        var delivery = Assert.Single(scene.Pending());
        Assert.Equal(bot,delivery.Recipient);
        Assert.Equal(4,delivery.Epoch);
        Assert.Equal(4,delivery.SceneData!.Value.GetProperty("revision").GetInt32());
        scene.Dispose();
        scene = new();
        scene.Initialize(root);
        Assert.Equal(delivery.Id,Assert.Single(scene.Pending()).Id);
        Assert.Equal(4,Act(human,"gomoku_move",original).Revision);
        Act(bot,"gomoku_move",Move(4,8,8));
        Assert.Equal(5,Act(human,"gomoku_move",original).Revision);
        var token = JsonSerializer.SerializeToElement(original).GetProperty("operationId").GetGuid();
        Assert.Throws<ArgumentException>(()=>Act(human,"gomoku_move",Move(3,7,7,token)));
        Assert.Equal(2,Read().Moves.Count);
        scene.Acknowledge(delivery.Id);
        Assert.Empty(scene.Pending());
        foreach (var context in new[]{Context(viewer) with {Room=Guid.NewGuid()},Context(viewer) with {Generation=Guid.NewGuid()}})
            Assert.Equal(0,((GameSnapshot)scene.Invoke(context,"gomoku_read",JsonSerializer.SerializeToElement(new{}))).Revision);
    }

    [Fact]
    public void InvalidInputsAndFailedCommitLeaveStateUntouched()
    {
        Assert.Throws<ArgumentException>(()=>Act(human,"gomoku_move",Move(0,1,1)));
        Start();
        foreach(var bad in new object[]{ Move(3,0,1), Move(3,1,16), Move(2,1,1),new {},new {operationId=Guid.NewGuid(),expectedRevision=3,x=1.25,y=1} })
            Assert.Throws<ArgumentException>(()=>Act(human,"gomoku_move",bad));
        foreach(var actor in new[]{viewer,bot}) Assert.Throws<ArgumentException>(()=>Act(actor,"gomoku_move",Move(3,1,1)));
        using var db = new SqliteConnection("Data Source="+Path.Combine(root,"gomoku.db"));
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "CREATE TRIGGER fail_before_delivery BEFORE INSERT ON game_events BEGIN SELECT RAISE(ABORT,'fault'); END;";
        cmd.ExecuteNonQuery();
        var input = Move(3,15,15);
        Assert.Throws<SqliteException>(()=>Act(human,"gomoku_move",input));
        Assert.Empty(Read().Moves);
        Assert.Empty(scene.Pending());
        Assert.Equal(3,Read().Revision);
        cmd.CommandText = "DROP TRIGGER fail_before_delivery";
        cmd.ExecuteNonQuery();
        Assert.Equal(4,Act(human,"gomoku_move",input).Revision);
        Assert.Throws<ArgumentException>(()=>Act(bot,"gomoku_move",Move(4,15,15)));
        Assert.Equal(4,Read().Revision);
    }
    public void Dispose()
    {
        scene.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(root,true);
    }
}
