using System.Text.Json.Serialization;

namespace Moonharbor.State;

/// <summary>一个（房间，场景代次）的全部业务状态，与发件箱同一文件落盘。</summary>
public sealed class RoomState
{
    public Guid Room { get; set; }
    public Guid Generation { get; set; }
    public bool Entered { get; set; }
    public int RoundCounter { get; set; }
    public RoundState? Round { get; set; }
    /// <summary>本房间本代次所有写入动作共用的请求账本；当前局保留结果，旧局只留最小判别信息。</summary>
    public Dictionary<string, RequestRecord> Requests { get; set; } = [];
    public List<string> RequestOrder { get; set; } = [];
    public HashSet<string> GuidedJoins { get; set; } = [];
    public List<OutboxRecord> Outbox { get; set; } = [];

    /// <summary>自上次通知宿主以来新增的待交接记录数，只在内存中。</summary>
    [JsonIgnore] public int PendingSinceNotify;

    public bool TakePendingNotify() => Interlocked.Exchange(ref PendingSinceNotify, 0) > 0;
}

public sealed class RoundState
{
    public const string Playing = "playing";
    public const string Revealed = "revealed";

    public int Id { get; set; }
    public string Phase { get; set; } = Playing;
    public DateTimeOffset StartedAt { get; set; }
    /// <summary>开局时在会的正局人类成员到本局稳定成员任务编号的映射。</summary>
    public Dictionary<Guid, Guid> MemberTasks { get; set; } = [];
    /// <summary>按损坏日志顺序排列的飞船，Id 从 1 起。</summary>
    public List<ShipState> Ships { get; set; } = [];
    public List<int> Scrambled { get; set; } = [];
    /// <summary>真实靠港顺序，只在本局揭晓后的复盘里公布。</summary>
    public List<int> Truth { get; set; } = [];
    public List<ClueState> Clues { get; set; } = [];
    public BoardState Board { get; set; } = new();
    /// <summary>开局时的在会成员，即本局正局成员。</summary>
    public List<RoundMember> Members { get; set; } = [];
    public SubmissionState? Submission { get; set; }

    public string Name(int shipId) => Ships.FirstOrDefault(s => s.Id == shipId)?.Name ?? $"#{shipId}";
}

public sealed class ShipState
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class ClueState
{
    public string Id { get; set; } = "";
    /// <summary>immediately_after、before 或 after。</summary>
    public string Kind { get; set; } = "";
    public int A { get; set; }
    public int B { get; set; }
    public string Text { get; set; } = "";
    public string Holder { get; set; } = "";
    public string HolderName { get; set; } = "";
}

public sealed class BoardState
{
    public List<int> Order { get; set; } = [];
    public int Version { get; set; } = 1;
    public Guid? LastEditorId { get; set; }
    public string? LastEditorName { get; set; }
    public DateTimeOffset? LastEditAt { get; set; }
}

public sealed class RoundMember
{
    public Guid ParticipantId { get; set; }
    public string DisplayName { get; set; } = "";
    public string Type { get; set; } = "human";
    public int ClueCount { get; set; }
}

public sealed class SubmissionState
{
    public Guid By { get; set; }
    public string ByName { get; set; } = "";
    public List<int> Order { get; set; } = [];
    public bool Correct { get; set; }
    public List<CheckState> Checks { get; set; } = [];
    public DateTimeOffset At { get; set; }
}

public sealed class CheckState
{
    public string ClueId { get; set; } = "";
    public string Text { get; set; } = "";
    public string Kind { get; set; } = "";
    public int A { get; set; }
    public int B { get; set; }
    public Guid Holder { get; set; }
    public string HolderName { get; set; } = "";
    public bool Satisfied { get; set; }
}

/// <summary>幂等记录：当前局同操作者、同动作、同输入重试返回原结果；旧局仅保留最小判别信息。</summary>
public sealed class RequestRecord
{
    public Guid Actor { get; set; }
    public string Action { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public int RoundId { get; set; }
    /// <summary>仅当前局保留完整原结果；开始新局后旧局记录置空，不持久化旧局私密快照。</summary>
    public string? ResultJson { get; set; }
    public DateTimeOffset At { get; set; }
}

public sealed class OutboxRecord
{
    public Guid Id { get; set; }
    /// <summary>delivery（定向事件）或 web（网页事件）。</summary>
    public string Kind { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
