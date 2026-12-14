using System.Text.Json;
using RoundTableMeeting.Scene.Sdk;

namespace Soup.Extension;

internal record Question(Guid Author, string Text, string? Answer = null, string? Reason = null, int? Previous = null);
internal record Attempt(Guid Author, string Text, string? Feedback = null);
internal record Guess(Guid Author, string Text, int? Source = null);

internal sealed class SoupRound
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid Turn { get; set; } = Guid.NewGuid();
    public long Revision { get; set; }
    public Guid? Host { get; set; }
    public bool Absent { get; set; }
    public List<Guid> Players { get; set; } = [];
    public HashSet<Guid> Returning { get; set; } = [];
    public Guid? Current { get; set; }
    public string Phase { get; set; } = "setup";
    public string Title { get; set; } = "";
    public string Story { get; set; } = "";
    public string Truth { get; set; } = "";
    public List<Question> Questions { get; set; } = [];
    public List<Attempt> Attempts { get; set; } = [];
    public List<Guess> Guesses { get; set; } = [];
    public List<int> Pins { get; set; } = [];
    public int? Rephrase { get; set; }
    public Guid? Winner { get; set; }
    public Dictionary<Guid, long> Agents { get; set; } = [];
    public HashSet<Guid> Informed { get; set; } = [];

    private bool Playing => Phase is "ask" or "answer" or "judge";
    private bool Paused => Playing && (Absent || Players.Count == 0);
    public Guid? Responsible => Paused ? null : Phase switch
    {
        "ask" => Current,
        "answer" or "judge" => Host,
        _ => null
    };

    public string[] Actions(Guid actor)
    {
        bool host = actor == Host && !Absent, player = Players.Contains(actor);
        List<string> actions = [];
        if (Phase == "setup")
        {
            if (host)
            {
                actions.Add("prepare");
                if (Story != "" && Players.Count > 0) actions.Add("start");
            }
            if (host || player) actions.Add("leave");
            else
            {
                if (Host == null) actions.Add("host");
                if (!Informed.Contains(actor)) actions.Add("join");
            }
        }
        if (Playing && host)
        {
            actions.Add("reveal");
            if (Questions.Any(q => q.Answer is "是" or "否")) actions.Add("pin");
        }
        if (Playing && player) actions.Add("guess");
        if (actor == Responsible)
        {
            if (Phase == "ask") actions.AddRange(["ask", "pass", "solve"]);
            else actions.Add(Phase);
        }
        if (Phase == "finished" && (host || Absent)) actions.Add("reset");
        return actions.ToArray();
    }

    public object View(Guid actor)
    {
        bool host = actor == Host && !Absent, done = Phase == "finished";
        bool visible = host || Phase != "setup";
        return new
        {
            roundId = Id, turnId = Turn, revision = Revision, phase = Phase,
            host = Host, absent = Absent, players = Players, current = Current,
            paused = Paused, responsible = Responsible, actions = Actions(actor),
            title = visible ? Title : "", story = visible ? Story : "",
            secret = host || done ? new { truth = Truth } : null,
            questions = Questions, pins = Pins, guesses = Guesses, winner = Winner,
            solution = Winner.HasValue ? Attempts[^1].Text : null,
            attempts = Attempts.Where(a => host || a.Author == actor).ToArray()
        };
    }

    private void Advance()
    {
        Phase = "ask";
        Rephrase = null;
        if (Players.Count > 0)
            Current = Players[(Players.IndexOf(Current ?? Guid.Empty) + 1) % Players.Count];
    }

    public void Return(Guid actor)
    {
        if (Host == actor) Absent = false;
        if (Playing && Returning.Remove(actor))
        {
            Players.Add(actor);
            Current ??= actor;
        }
    }

    public void Depart(Guid actor)
    {
        if (Host == actor)
        {
            if (Phase == "setup")
            {
                Host = null;
                Title = Story = Truth = "";
            }
            else Absent = true;
        }
        int seat = Players.IndexOf(actor);
        if (seat < 0) return;
        if (Playing) Returning.Add(actor);
        Players.RemoveAt(seat);
        if (Current != actor) return;
        Rephrase = null;
        // Keep the predecessor while a ruling is pending so Advance picks the successor.
        Current = Players.Count == 0 ? null :
            Players[(seat + (Phase == "ask" ? 0 : Players.Count - 1)) % Players.Count];
    }

    public SoupRound Apply(Guid actor, string action, JsonElement input)
    {
        if (!Actions(actor).Contains(action)) throw new ArgumentException("当前角色或阶段不能执行此操作。");
        if (action is "ask" or "pass" or "solve" or "answer" or "judge" or "start" or "reveal"
            && Fields.Id(input, "turnId") != Turn) throw new ArgumentException("行动已更新，请刷新。");
        string Text(string key = "text") => Fields.Text(input, key);
        switch (action)
        {
            case "host": Host = actor; break;
            case "join": Players.Add(actor); break;
            case "leave": Depart(actor); break;
            case "prepare":
                Title = Text("title");
                Story = Text("story");
                Truth = Text("truth");
                Informed.Add(actor);
                break;
            case "start": case "pass": Advance(); break;
            case "ask":
                Questions.Add(new(actor, Text(), Previous: Rephrase));
                Phase = "answer";
                break;
            case "answer":
                var answer = Text("answer");
                if (answer is not ("是" or "否" or "无关" or "改问")) throw new ArgumentException("请选择有效回答。");
                Questions[^1] = Questions[^1] with { Answer = answer, Reason = answer == "改问" ? Text("reason") : null };
                if (answer == "改问" && Players.Contains(Questions[^1].Author))
                {
                    Rephrase = Questions.Count;
                    Phase = "ask";
                }
                else Advance();
                break;
            case "solve":
                Attempts.Add(new(actor, Text()));
                Phase = "judge";
                break;
            case "judge":
                if (Text("verdict") == "继续推理")
                {
                    Attempts[^1] = Attempts[^1] with { Feedback = Text("feedback") };
                    Advance();
                    break;
                }
                if (Text("verdict") != "成立") throw new ArgumentException("请选择有效判定。");
                Winner = Attempts[^1].Author;
                goto case "reveal";
            case "reveal": Phase = "finished"; Current = null; break;
            case "guess": Guesses.Add(new(actor, Text())); break;
            case "pin":
                int n = Fields.Number(input, "question");
                if (n < 1 || n > Questions.Count || Questions[n - 1].Answer is not ("是" or "否"))
                    throw new ArgumentException("请选已回答是或否的问题。");
                if (!Pins.Contains(n)) Pins.Add(n);
                if (input.TryGetProperty("guess", out _))
                {
                    int index = Fields.Number(input, "guess") - 1;
                    if (index < 0 || index >= Guesses.Count || Guesses[index].Source != null)
                        throw new ArgumentException("请选择待验证的猜想。");
                    Guesses[index] = Guesses[index] with { Source = n };
                }
                break;
            case "reset": return new SoupRound { Agents = Agents, Revision = Revision };
        }
        if (action is not ("guess" or "pin")) Turn = Guid.NewGuid();
        return this;
    }
}

internal static class Fields
{
    public static string Text(JsonElement input, string key) =>
        input.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
        value.GetString()!.Trim() is { Length: > 0 } text ? text : throw new ArgumentException($"请填写 {key}。");

    public static Guid Id(JsonElement input, string key) =>
        Guid.TryParse(Text(input, key), out var id) && id != Guid.Empty ? id : throw new ArgumentException($"无效的 {key}。");

    public static int Number(JsonElement input, string key) =>
        input.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number : throw new ArgumentException($"需要整数 {key}。");
}
