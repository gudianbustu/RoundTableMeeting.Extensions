using System.Text.Json;
using RoundTableMeeting.Scene.Sdk;
using Soup.Extension;
using Xunit;

namespace Soup.Tests;

public sealed class SceneTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("soup-");
    private readonly Guid room = Guid.NewGuid(), generation = Guid.NewGuid();
    private readonly Guid host = Guid.NewGuid(), player = Guid.NewGuid(), observer = Guid.NewGuid();
    private readonly SoupScene scene = new();

    public SceneTests() => scene.Initialize(root.FullName);
    public void Dispose() { scene.Dispose(); root.Delete(true); }

    private SceneContext Context(Guid actor) => new(room, generation, actor,
        () => new Dictionary<Guid,long> { [host] = 3, [player] = 4 }, actor == observer) { GetMembers = () => [] };

    private JsonElement Call(Guid actor, string name, object data) => JsonSerializer.SerializeToElement(
        scene.Invoke(Context(actor), "soup_" + name, JsonSerializer.SerializeToElement(data)), JsonSerializerOptions.Web);
    private JsonElement Read(Guid actor) => Call(actor, "state", new { });
    private Dictionary<string,object> Input(Guid actor, object? data = null)
    {
        var state = Read(actor);
        var input = new Dictionary<string,object>
        {
            ["operationId"] = Guid.NewGuid(), ["roundId"] = state.GetProperty("roundId"),
            ["turnId"] = state.GetProperty("turnId")
        };
        foreach (var field in JsonSerializer.SerializeToElement(data ?? new { }).EnumerateObject())
            input.Add(field.Name, field.Value);
        return input;
    }
    private JsonElement Do(Guid actor, string name, object? data = null) => Call(actor, name, Input(actor, data));
    private void Start(bool extra = false)
    {
        Do(host, "host");
        Do(player, "join");
        if (extra) Do(observer, "join");
        Do(host, "prepare", new { title = "night", story = "question", truth = "SECRET" });
        Do(host, "start");
    }
    private SceneDelivery TaskFor(Guid actor)
    {
        var pending = Assert.Single(scene.Pending(), e => e.Purpose == SceneDeliveryPurpose.ActionRequired);
        Assert.Equal(actor, pending.Recipient);
        Assert.DoesNotContain("SECRET", pending.Guide);
        return pending;
    }

    [Fact]
    public void CluesGroupPublicRulingsAndLinkGuessesWithoutReadingPrivateAttempts()
    {
        Start();
        Do(player, "guess", new { text = "灯在岸上" });
        Do(player, "guess", new { text = "有船" });
        Do(player, "ask", new { text = "灯在岸上吗？" });
        Do(host, "answer", new { answer = "是" });
        Do(host, "pin", new { question = 1, guess = 1 });
        Do(player, "ask", new { text = "有雾吗？" });
        Do(host, "answer", new { answer = "无关" });
        Do(player, "ask", new { text = "那个人走了吗？" });
        Do(host, "answer", new { answer = "改问", reason = "请说清是哪位" });
        Do(player, "ask", new { text = "看守走了吗？" });
        Do(host, "answer", new { answer = "否" });
        Do(player, "solve", new { text = "PRIVATE_ATTEMPT" });
        Do(host, "judge", new { verdict = "继续推理", feedback = "PRIVATE_FEEDBACK" });
        var before = Read(player);
        var task = TaskFor(player);
        var input = new { roundId = before.GetProperty("roundId"), text = " 灯在岸上吗? " };
        var clues = Call(player, "clues", input);
        Assert.Equal(clues.GetRawText(), Call(host, "clues", input).GetRawText());
        Assert.Equal(clues.GetRawText(), Call(observer, "clues", input).GetRawText());
        Assert.DoesNotContain("SECRET", clues.GetRawText());
        Assert.DoesNotContain("PRIVATE", clues.GetRawText());
        var matched = Assert.Single(clues.GetProperty("matches").EnumerateArray());
        Assert.Equal(1, matched.GetProperty("number").GetInt32());
        Assert.True(matched.GetProperty("pinned").GetBoolean());
        Assert.Equal(1, matched.GetProperty("guesses")[0].GetInt32());
        Assert.Equal(matched.GetRawText(), Assert.Single(clues.GetProperty("confirmed").EnumerateArray()).GetRawText());
        Assert.Equal(2, clues.GetProperty("unrelated")[0].GetProperty("number").GetInt32());
        Assert.Equal(3, clues.GetProperty("rephrase")[0].GetProperty("number").GetInt32());
        var no = Assert.Single(clues.GetProperty("excluded").EnumerateArray());
        Assert.Equal(3, no.GetProperty("previous").GetInt32());
        Assert.Equal(1, clues.GetProperty("linkedGuesses")[0].GetProperty("source").GetInt32());
        Assert.Equal(2, clues.GetProperty("pendingGuesses")[0].GetProperty("number").GetInt32());
        Assert.Equal(task.Id, TaskFor(player).Id);
        Assert.Equal(before.GetRawText(), Read(player).GetRawText());
        Assert.Empty(Call(player, "clues", input with { text = "灯不在岸上吗？" }).GetProperty("matches").EnumerateArray());
    }

    [Fact]
    public void HostCanCheckRepeatedQuestionsWithoutForcingAnAnswerOrChangingTheTurn()
    {
        Start();
        Do(player, "ask", new { text = "同一艘船吗？" });
        Do(host, "answer", new { answer = "是" });
        Do(player, "ask", new { text = "同一艘船吗?" });
        var answer = TaskFor(host);
        Assert.Contains("soup_clues", answer.Guide);
        var input = new { roundId = Read(host).GetProperty("roundId") };
        var review = Call(host, "clues", input);
        Assert.Equal(1, Assert.Single(review.GetProperty("matches").EnumerateArray()).GetProperty("number").GetInt32());
        Assert.Equal(2, Assert.Single(review.GetProperty("unanswered").EnumerateArray()).GetProperty("number").GetInt32());
        Assert.Equal(answer.Id, TaskFor(host).Id);
        Do(host, "answer", new { answer = "否" });
        var duplicate = Assert.Single(Call(host, "clues", input).GetProperty("duplicates").EnumerateArray());
        Assert.True(duplicate.GetProperty("differentAnswers").GetBoolean());
        Assert.Equal(2, duplicate.GetProperty("questions").GetArrayLength());
        Do(host, "reveal");
        Do(host, "reset");
        Assert.Throws<ArgumentException>(() => Call(player, "clues", input));
    }

    [Fact]
    public void DiscussionNotifiesPlayersOnceAndKeepsTheHostNeutralUntilReveal()
    {
        Start(true);
        var task = TaskFor(player);
        var spectator = Guid.NewGuid();
        var ctx = Context(observer) with { GetAgents = () => new Dictionary<Guid, long>
            { [host] = 3, [player] = 4, [observer] = 5, [spectator] = 6 } };
        var message = new ChatRoutingMessage(null, [], false, false);
        var peer = Assert.Single(scene.RouteChat(ctx, message));
        Assert.Equal(player, peer.Recipient);
        Assert.True(peer.Optional);
        Assert.Equal(SceneDeliveryPurpose.Notification, peer.Purpose);
        Assert.Contains("公开题号", peer.Guide);
        var mentioned = scene.RouteChat(ctx, message with { Mentions = [player, player, host, spectator] });
        Assert.Equal(3, mentioned.Count);
        Assert.All(mentioned, target => Assert.False(target.Optional));
        Assert.Contains("不暗示", Assert.Single(mentioned, t => t.Recipient == host).Guide);
        Assert.Contains("旁观", Assert.Single(mentioned, t => t.Recipient == spectator).Guide);
        Assert.Empty(scene.RouteChat(ctx with { Actor = spectator }, message));
        Assert.Empty(scene.RouteChat(ctx, message with { PrivateRecipient = player }));
        Assert.Equal(task.Id, TaskFor(player).Id);
        var end = Input(host);
        Call(host, "reveal", end);
        Call(host, "reveal", end);
        Assert.Contains(scene.RouteChat(ctx, message), t => t.Recipient == host);
        var recaps = scene.Pending().Where(t => t.Guide.Contains("已揭晓")).ToArray();
        Assert.Equal(2, recaps.Length);
        Assert.All(recaps, t =>
        {
            Assert.Equal(SceneDeliveryPurpose.Notification, t.Purpose);
            Assert.DoesNotContain("SECRET", t.Guide);
        });
        Assert.Single(recaps, t => t.Recipient == host);
        Assert.Single(recaps, t => t.Recipient == player);
    }

    [Fact]
    public void RolesAndPrivateVerdicts()
    {
        Start();
        Assert.DoesNotContain("SECRET", Read(observer).GetRawText());
        Assert.Throws<ArgumentException>(() => Do(observer, "ask", new {text="test"}));
        Do(player, "solve", new {text="PRIVATE"});
        Assert.DoesNotContain("PRIVATE", Read(observer).GetRawText());
        Assert.Contains("PRIVATE", Read(host).GetRawText());
        Do(host, "judge", new {verdict="继续推理", feedback="HINT"});
        Assert.DoesNotContain("HINT", Read(observer).GetRawText());
        Assert.Contains("HINT", Read(player).GetRawText());
        Do(player, "solve", new {text="WIN"});
        Do(host, "judge", new {verdict="成立"});
        var result = Read(observer).GetRawText();
        Assert.Contains("WIN", result);
        Assert.Contains("SECRET", result);
        Assert.DoesNotContain("PRIVATE", result);
        Do(host, "reset");
        Assert.DoesNotContain("SECRET", Read(host).GetRawText());
    }

    [Fact]
    public void DeliverySurvivesRestartWithoutCompletingTurn()
    {
        Start();
        var eventId = TaskFor(player).Id;
        using var restored = new SoupScene();
        restored.Initialize(root.FullName);
        Assert.Contains(restored.Pending(), e => e.Id == eventId);
        restored.Acknowledge(eventId);
        Assert.Equal(player, Read(player).GetProperty("responsible").GetGuid());
        var request = Input(player, new {text="Q"});
        Call(player, "ask", request);
        var pending = TaskFor(host);
        Call(player, "ask", request);
        Assert.Equal(pending.Id, TaskFor(host).Id);
        request["text"] = "other";
        Assert.Throws<ArgumentException>(() => Call(player, "ask", request));
        Assert.Single(Read(host).GetProperty("questions").EnumerateArray());
        Do(host, "answer", new {answer="改问", reason="ambiguous"});
        TaskFor(player);
        Do(player, "ask", new {text="Q2"});
        Do(host, "answer", new {answer="无关"});
        Assert.Throws<ArgumentException>(() => Do(host, "pin", new {question=2}));
    }

    [Fact]
    public void OneActionPerTurnAndStableGuessReferences()
    {
        Start(true);
        var prior = Input(player);
        Do(player, "guess", new {text="idea"});
        Do(player, "ask", new {text="Q"});
        Do(host, "answer", new {answer="否"});
        Do(host, "pin", new {question=1,guess=1});
        Do(observer, "pass");
        Assert.Throws<ArgumentException>(()=>Call(player, "pass", prior));
        Assert.Equal(1, Read(observer).GetProperty("guesses")[0].GetProperty("source").GetInt32());
        var old = Input(host);
        Do(host, "reveal");
        Do(host, "reset");
        Assert.Throws<ArgumentException>(()=>Call(host,"host",old));
    }

    [Fact]
    public void LeaveAndReturnRestoresProgress()
    {
        Start();
        scene.Notify(new("memberLeft",room,generation,host));
        Assert.True(Read(player).GetProperty("paused").GetBoolean());
        Assert.Throws<ArgumentException>(()=>Do(player,"pass"));
        scene.Notify(new("memberJoined",room,generation,host));
        TaskFor(player);
        scene.Notify(new("memberLeft",room,generation,player));
        Assert.True(Read(host).GetProperty("paused").GetBoolean());
        scene.Notify(new("memberJoined",room,generation,player) { Agents = new Dictionary<Guid,long>{{player,7}} });
        Assert.Equal(7, TaskFor(player).Epoch);
    }

    [Fact]
    public void RacingSubmissionsCommitOnce()
    {
        Start();
        var a = Input(player, new {text="A"});
        var b = Input(player, new {text="B"});
        int wins = 0;
        Parallel.ForEach(new[] {a,b}, input =>
        {
            try { Call(player, "ask",input); Interlocked.Increment(ref wins); }
            catch (ArgumentException) { }
        });
        Assert.Equal(1,wins);
        Assert.Single(Read(host).GetProperty("questions").EnumerateArray());
    }
}
