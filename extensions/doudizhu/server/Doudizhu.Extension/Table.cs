using System.Security.Cryptography;
using RoundTableMeeting.Scene.Sdk;

namespace Doudizhu.Extension;

public sealed record Player(Guid Id, string Name);
public sealed record Trick(int Seat, int[] Cards, Combination Shape);
public sealed class Table
{
    private static readonly string[] RankNames = ["3","4","5","6","7","8","9","10","J","Q","K","A","2","小王","大王"];
    internal static string RankName(int rank) => RankNames[rank];
    public int[] PlayedByRank { get; set; } = new int[RankNames.Length];
    public string Phase { get; set; } = "setup";
    public int Revision { get; set; }
    public Player?[] Seats { get; set; } = new Player?[3];
    public List<int>[] Hands { get; set; } = [[], [], []];
    public int[] Kitty { get; set; } = [];
    public int Turn { get; set; } = -1;
    public int Landlord { get; set; } = -1;
    public int[] Bids { get; set; } = [-1, -1, -1];
    public Trick? Last { get; set; }
    public int LastActionSeat { get; set; } = -1;
    public int Passes { get; set; }
    public int[] Winners { get; set; } = [];

    public int Position(Guid id) => Array.FindIndex(Seats, s => s?.Id == id);
    public void Sit(SceneMember member, int seat)
    {
        if (Phase != "setup" || seat is < 0 or >= 3 || Seats[seat] != null || Position(member.ParticipantId) >= 0)
            throw new ArgumentException("请在候场时选择一个空席，每人只占一席。");
        Seats[seat] = new(member.ParticipantId, member.DisplayName);
    }
    public void Stand(Guid actor)
    {
        int seat = Position(actor);
        if (Phase != "setup" || seat < 0) throw new ArgumentException("只能在候场时离开自己的席位。");
        Seats[seat] = null;
    }
    public void Start(SceneMember actor, IReadOnlyList<SceneMember> joined)
    {
        if (Phase != "setup" || actor.Type != SceneMemberType.Human)
            throw new ArgumentException("三席坐满后由本房间任一人类成员点击开局。");
        if (Seats.Any(s => s == null || !joined.Any(m => m.ParticipantId == s.Id)))
            throw new ArgumentException("请等待三位在会成员入座。");
        Deal();
    }
    private void Deal()
    {
        var deck = Enumerable.Range(0, 54).ToArray();
        RandomNumberGenerator.Shuffle(deck.AsSpan());
        Hands = [deck[..17].ToList(), deck[17..34].ToList(), deck[34..51].ToList()];
        Kitty = deck[51..];
        Bids = [-1, -1, -1];
        Turn = RandomNumberGenerator.GetInt32(3);
        Phase = "bidding";
    }
    private void RequireTurn(Guid actor, string phase)
    {
        if (Phase != phase || Turn < 0 || Seats[Turn]?.Id != actor)
            throw new ArgumentException("当前不是你的行动机会，请读取最新牌桌。");
    }
    internal HandAnalysis Analyze(Guid actor)
    {
        RequireTurn(actor, "playing");
        return new([.. Hands[Turn]], PlayedByRank, Hands.Where((_, seat) => seat != Turn).Max(h => h.Count));
    }

    // 桌面由只读查询单独加载；演练沿用 Play/Pass 的校验和轮次切换，不进入写入流程。
    internal object Simulate(Guid actor, int revision, int[] cards)
    {
        if (Revision != revision) throw new ArgumentException("桌面已变化，请读取最新状态再试出。");
        var analysis = Analyze(actor);
        int seat = Turn;
        PlayOption? choice = null;
        if (cards.Length == 0) Pass(actor);
        else
        {
            Play(actor, cards);
            choice = analysis.Option(cards, Last!.Shape);
        }
        var rest = Hands[seat];
        return new
        {
            simulation = true, Revision, Phase, Turn, Last, Passes, Winners, passed = choice == null,
            remainingHand = rest.OrderDescending(), remainingRanks = HandAnalysis.Ranks(rest),
            remainingGroups = rest.GroupBy(Combination.RankOf).OrderBy(g => g.Key)
                .ToDictionary(g => RankName(g.Key), g => g.Count()),
            minimumPlays = choice?.MinimumPlays ?? analysis.MinimumPlays,
            canFinish = choice?.CanFinish ?? false, breaks = choice?.Breaks ?? [],
            canBeBeaten = choice?.CanBeBeaten
        };
    }

    public void Bid(Guid actor, int points)
    {
        RequireTurn(actor, "bidding");
        if (points is < 0 or > 3 || (points != 0 && points <= Bids.Max()))
            throw new ArgumentException("请选择不叫（0）或高于当前叫分的 1 至 3 分。");
        Bids[Turn] = points;
        if (points == 3 || Bids.All(b => b >= 0))
        {
            if (Bids.Max() == 0) { Deal(); return; }
            Landlord = Array.IndexOf(Bids, Bids.Max());
            Turn = Landlord;
            Hands[Turn].AddRange(Kitty);
            Phase = "playing";
        }
        else Turn = (Turn + 1) % 3;
    }
    public void Play(Guid actor, int[] cards)
    {
        RequireTurn(actor, "playing");
        if (cards.Any(c => !Hands[Turn].Contains(c))) throw new ArgumentException("只能出自己手中的牌。");
        var shape = Combination.Parse(cards);
        if (Last != null && !shape.Beats(Last.Shape))
            throw new ArgumentException($"需要压过上一手{Last.Shape.Name}，或选择不出。");
        Last = new(Turn, cards.Order().ToArray(), shape);
        LastActionSeat = Turn;
        Passes = 0;
        foreach (var card in cards)
        {
            Hands[Turn].Remove(card);
            PlayedByRank[Combination.RankOf(card)]++;
        }
        if (Hands[Turn].Count == 0)
        {
            Winners = Turn == Landlord ? [Landlord] : Enumerable.Range(0,3).Where(i => i != Landlord).ToArray();
            Turn = -1;
            Phase = "finished";
        }
        else Turn = (Turn + 1) % 3;
    }
    public void Pass(Guid actor)
    {
        RequireTurn(actor, "playing");
        if (Last == null) throw new ArgumentException("你有领出权，请出一手合法牌。");
        LastActionSeat = Turn;
        Turn = (Turn + 1) % 3;
        if (++Passes == 2) { Last = null; Passes = 0; }
    }

    private static string Describe(Trick trick)
    {
        const string suits = "♣♦♥♠";
        var cards = trick.Cards.Select(card => card >= 52 ? RankNames[Combination.RankOf(card)]
            : RankNames[Combination.RankOf(card)] + suits[card % 4]);
        return trick.Shape.Name + "（" + string.Join(" ", cards) + "）";
    }
    public string Situation()
    {
        string Seat(int i) => $"第{i+1}席{Seats[i]!.Name}";
        string counts = string.Join("、", Enumerable.Range(0,3).Select(i =>
            $"{Seat(i)}{(Landlord < 0 ? "" : i == Landlord ? "（地主）" : "（农民）")}余{Hands[i].Count}张"));
        string action;
        if (Phase == "bidding")
        {
            int previous = (Turn + 2) % 3;
            action = Bids[previous] switch
            {
                -1 => "本轮首叫",
                0 => $"上家{Seat(previous)}不叫",
                var points => $"上家{Seat(previous)}叫{points}分"
            };
            action += $"，当前最高叫分{Math.Max(0,Bids.Max())}分，尚未出牌";
        }
        else if (LastActionSeat < 0) action = "尚无人出牌，地主首出";
        else if (Last == null) action = $"上家{Seat(LastActionSeat)}不出，两家已过，由你重新领出";
        else if (Passes == 0) action = $"上家{Seat(Last.Seat)}出了{Describe(Last)}，跟牌须压过此手";
        else action = $"上家{Seat(LastActionSeat)}不出，仍需压{Seat(Last.Seat)}的{Describe(Last)}";
        return $"轮到{Seat(Turn)}。{action}。{counts}。";
    }
    public object View(Guid actor)
    {
        int mySeat = Position(actor);
        return new
        {
            Phase, Revision, Turn, Landlord, Bids, Last, LastActionSeat, Passes, Winners, mySeat,
            seats = Seats.Select((s, i) => s == null ? null : new { s.Id, s.Name, count = Hands[i].Count }),
            kitty = Landlord >= 0 ? Kitty : [],
            hand = mySeat >= 0 ? Hands[mySeat].OrderDescending().ToArray() : [],
            remainingByRank = Phase == "setup" ? null : RankNames.Select((name, rank) =>
                (name, count: (rank >= 13 ? 1 : 4) - PlayedByRank[rank])).ToDictionary(r => r.name, r => r.count)
        };
    }
}
