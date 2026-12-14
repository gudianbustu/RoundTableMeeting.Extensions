using System.Text.Json;
using Doudizhu.Extension;
using Microsoft.Data.Sqlite;
using RoundTableMeeting.Scene.Sdk;
using Xunit;

namespace Doudizhu.Tests;

public class SceneTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("doudizhu-test-").FullName;
    private readonly Guid room = Guid.NewGuid(), generation = Guid.NewGuid();
    private readonly SceneMember[] members = Enumerable.Range(0,4)
        .Select(i => new SceneMember(Guid.NewGuid(), i.ToString(), i == 3 ? SceneMemberType.Human : SceneMemberType.Agent)).ToArray();
    private DoudizhuScene scene = new();
    public SceneTests() => scene.Initialize(root);
    private SceneContext Context(int seat) => new(room, generation, members[seat].ParticipantId,
        () => members.Take(3).ToDictionary(m => m.ParticipantId, _ => 0L), false) { GetMembers = () => members };
    private JsonElement Invoke(int actor, string action, object input) => JsonSerializer.SerializeToElement(
        scene.Invoke(Context(actor),"doudizhu_" + action,JsonSerializer.SerializeToElement(input)),JsonSerializerOptions.Web);
    private JsonElement Read(int i) => Invoke(i,"read",new {});
    private static int Revision(JsonElement s) => s.GetProperty("revision").GetInt32();
    private static int[] Cards(JsonElement s,string prop) => s.GetProperty(prop).Deserialize<int[]>()!;
    private void SeatAll()
    {
        for (int i=0; i<3; i++) Invoke(3,"assign_ai",new { seat=i,participantId=members[i].ParticipantId,expectedRevision=i,operationId=Guid.NewGuid() });
    }
    [Fact]
    public void HumanSpectatorCanAssignOnlyJoinedAgentsToEmptySeats()
    {
        var operation = Guid.NewGuid();
        object Input(Guid id,int seat,int revision,Guid token) =>
            new { participantId=id,seat,expectedRevision=revision,operationId=token };
        var first = Input(members[0].ParticipantId,2,0,operation);
        Assert.Throws<ArgumentException>(()=>Invoke(0,"seat",new { seat=2,expectedRevision=0,operationId=operation }));
        Assert.Equal(-1,Read(0).GetProperty("mySeat").GetInt32());
        Assert.Throws<ArgumentException>(()=>Invoke(1,"assign_ai",first));
        Assert.Throws<ArgumentException>(()=>Invoke(3,"assign_ai",Input(members[3].ParticipantId,2,0,operation)));
        Assert.Throws<ArgumentException>(()=>Invoke(3,"assign_ai",Input(Guid.NewGuid(),2,0,operation)));
        var result = Invoke(3,"assign_ai",first);
        Assert.Equal(members[0].ParticipantId,result.GetProperty("seats")[2].GetProperty("id").GetGuid());
        Assert.Equal(-1,result.GetProperty("mySeat").GetInt32());
        Assert.Equal(result.GetRawText(),Invoke(3,"assign_ai",first).GetRawText());
        Assert.Throws<ArgumentException>(()=>Invoke(3,"assign_ai",Input(members[1].ParticipantId,2,0,operation)));
        Assert.Throws<ArgumentException>(()=>Invoke(3,"assign_ai",Input(members[0].ParticipantId,1,1,Guid.NewGuid())));
        Assert.Throws<ArgumentException>(()=>Invoke(3,"assign_ai",Input(members[1].ParticipantId,2,1,Guid.NewGuid())));
        Assert.Equal(1,Revision(Read(3)));
    }
    [Fact]
    public async Task RequiresHumanStartAndDealsOnlyOnce()
    {
        Assert.Throws<ArgumentException>(()=>Invoke(3,"start",new { expectedRevision=0,operationId=Guid.NewGuid() }));
        SeatAll();
        Assert.Empty(scene.Pending());
        Assert.Empty(Cards(Read(0),"hand"));
        Assert.Throws<ArgumentException>(()=>Invoke(0,"start",new { expectedRevision=3,operationId=Guid.NewGuid() }));
        var attempts = await Task.WhenAll(Enumerable.Range(0,3).Select(_=>Task.Run(()=>Record.Exception(()=>
            Invoke(3,"start",new { expectedRevision=3,operationId=Guid.NewGuid() })))));
        Assert.Single(attempts,e=>e==null);
        Assert.Equal(4,Revision(Read(0)));
        Assert.Empty(Cards(Read(3),"hand"));
        Assert.Empty(Cards(Read(3),"kitty"));
        var hands = Enumerable.Range(0,3).SelectMany(i=>Cards(Read(i),"hand")).ToArray();
        Assert.Equal(51,hands.Distinct().Count());
        var deliveries = scene.Pending();
        Assert.Equal(3,deliveries.Count);
        for (int i=0; i<3; i++)
        {
            var opening = Assert.Single(deliveries,e=>e.Recipient==members[i].ParticipantId);
            Assert.Contains("已开局",opening.Guide);
            var view = opening.SceneData!.Value.GetProperty("table");
            Assert.Equal(i,view.GetProperty("mySeat").GetInt32());
            Assert.Equal(Cards(Read(i),"hand"),Cards(view,"hand"));
            Assert.Empty(Cards(view,"kitty"));
        }
        var required = Assert.Single(deliveries,e=>e.Purpose==SceneDeliveryPurpose.ActionRequired);
        var turn = Read(0).GetProperty("turn").GetInt32();
        Assert.Equal(members[turn].ParticipantId,required.Recipient);
        Assert.Equal(Cards(Read(turn),"hand"),Cards(required.SceneData!.Value.GetProperty("table"),"hand"));
        var remaining = required.SceneData.Value.GetProperty("table").GetProperty("remainingByRank");
        Assert.Equal(15,remaining.EnumerateObject().Count());
        Assert.Equal(54,remaining.EnumerateObject().Sum(p=>p.Value.GetInt32()));
        Assert.Equal(1,remaining.GetProperty("大王").GetInt32());
        for (int i=0;i<3;i++)
        {
            var s = Read(3);
            Invoke(s.GetProperty("turn").GetInt32(),"bid",new { expectedRevision=Revision(s),operationId=Guid.NewGuid(),points=0 });
        }
        Assert.All(Cards(Read(3),"bids"),b=>Assert.Equal(-1,b));
        var read = Read(3);
        turn = read.GetProperty("turn").GetInt32();
        var bid = new { expectedRevision=Revision(read),operationId=Guid.NewGuid(),points=3 };
        var original = Invoke(turn,"bid",bid);
        Assert.Equal(20,Cards(original,"hand").Length);
        Assert.Equal(3,Cards(Read(3),"kitty").Length);
        var play = new { expectedRevision=Revision(original),operationId=Guid.NewGuid(),cards=Cards(original,"hand").Take(1) };
        var played = Invoke(turn,"play_cards",play);
        Assert.Equal(played.GetRawText(),Invoke(turn,"play_cards",play).GetRawText());
        Assert.Equal(53,played.GetProperty("remainingByRank").EnumerateObject().Sum(p=>p.Value.GetInt32()));
        scene.Dispose();
        scene = new();
        scene.Initialize(root);
        Assert.Equal(original.GetRawText(),Invoke(turn,"bid",bid).GetRawText());
        Assert.Equal(19,Cards(Read(turn),"hand").Length);
        Assert.Empty(Cards(Read(3),"hand"));
        Assert.Equal(played.GetProperty("remainingByRank").GetRawText(),Read(3).GetProperty("remainingByRank").GetRawText());
    }
    [Fact]
    public void SimulatingIsPrivateAndIndependentOfHowUnseenCardsAreDealt()
    {
        SeatAll();
        Invoke(3,"start",new { expectedRevision=3, operationId=Guid.NewGuid() });
        int actor = Read(0).GetProperty("turn").GetInt32(), next = (actor+1)%3, other = (actor+2)%3;
        Assert.All(scene.Pending(),e => Assert.Equal(JsonValueKind.Null,e.SceneData!.Value.GetProperty("analysis").ValueKind));
        Invoke(actor,"bid",new { expectedRevision=4,operationId=Guid.NewGuid(),points=3 });
        var pending = scene.Pending();
        var turn = Assert.Single(pending,e=>e.SceneData!.Value.GetProperty("analysis").ValueKind == JsonValueKind.Object);
        Assert.Equal(members[actor].ParticipantId,turn.Recipient);
        Assert.Contains("勿透露手牌",turn.Guide);
        var data = turn.SceneData!.Value;
        Assert.Contains("成为地主",string.Join(" ",data.GetProperty("events").Deserialize<string[]>()!));
        var analysis = data.GetProperty("analysis");
        Assert.False(analysis.GetProperty("canPass").GetBoolean());
        Assert.Equal(34,analysis.GetProperty("outside").GetProperty("byRank").EnumerateObject().Sum(p=>p.Value.GetInt32()));
        var first = analysis.GetProperty("legal").EnumerateArray().First(p=>p.GetProperty("cards").GetArrayLength()==1);
        var cards = Cards(first,"cards");
        var input = new { expectedRevision=5,cards };
        var before = Read(actor);
        var trial = Invoke(actor,"simulate",input);
        Assert.Equal(first.GetProperty("minimumPlays").GetInt32(),trial.GetProperty("minimumPlays").GetInt32());
        Assert.Equal(next,trial.GetProperty("turn").GetInt32());
        Assert.Equal(19,Cards(trial,"remainingHand").Length);
        Assert.Throws<ArgumentException>(()=>Invoke(actor,"simulate",new { expectedRevision=4,cards }));
        Assert.Throws<ArgumentException>(()=>Invoke(actor,"simulate",new { expectedRevision=5,cards=Array.Empty<int>() }));
        Assert.Throws<ArgumentException>(()=>Invoke(actor,"simulate",new { expectedRevision=5,cards=new[]{ Cards(Read(next),"hand")[0] } }));
        Assert.Throws<ArgumentException>(()=>Invoke(next,"simulate",input));
        Assert.Throws<ArgumentException>(()=>Invoke(3,"simulate",input));
        Assert.Equal(before.GetRawText(),Read(actor).GetRawText());
        Assert.Equal(pending.Select(e=>e.Id),scene.Pending().Select(e=>e.Id));

        // 只更换临时数据库里两位农民的暗牌，地主看到的试出结果必须完全一致。
        using (var db = new SqliteConnection($"Data Source={Path.Combine(root,"doudizhu.db")}"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT state FROM tables";
            var table = JsonSerializer.Deserialize<Table>((string)cmd.ExecuteScalar()!)!;
            (table.Hands[next],table.Hands[other]) = (table.Hands[other],table.Hands[next]);
            cmd.CommandText = "UPDATE tables SET state=$state";
            cmd.Parameters.AddWithValue("$state",JsonSerializer.Serialize(table));
            Assert.Equal(1,cmd.ExecuteNonQuery());
        }
        Assert.Equal(trial.GetRawText(),Invoke(actor,"simulate",input).GetRawText());
        var played = Invoke(actor,"play_cards",new { expectedRevision=5,operationId=data.GetProperty("operationId").GetGuid(),cards });
        Assert.Equal(Cards(played,"hand").Order(),Cards(trial,"remainingHand").Order());
        var pass = Invoke(next,"simulate",new { expectedRevision=6,cards=Array.Empty<int>() });
        Assert.True(pass.GetProperty("passed").GetBoolean());
        Assert.Equal(other,pass.GetProperty("turn").GetInt32());
        Assert.Equal(next,Read(3).GetProperty("turn").GetInt32());
        Assert.Equal(6,Revision(Read(3)));
    }
    [Fact]
    public void ChatMentionsAreDeduplicatedAndLeaveGameUntouched()
    {
        SeatAll();
        var mentioned = members[1].ParticipantId;
        var message = new ChatRoutingMessage(null,[mentioned],false,false);
        Assert.Equal(2,scene.RouteChat(Context(0),message).Count);
        Assert.Equal(mentioned,Assert.Single(scene.RouteChat(Context(3),message)).Recipient);
        Assert.Equal(3,Revision(Read(0)));
    }
    public void Dispose()
    {
        scene.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(root,true);
    }
}
