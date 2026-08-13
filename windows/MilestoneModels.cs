namespace QuotaBlocks;

public enum ConversationSignal
{
    Active,
    Recent,
    Stalled,
    Completed,
    Failed,
    Unknown,
}

public sealed record MilestoneEntry(string Text, DateTimeOffset At, bool Completed);

public sealed record ConversationMilestone(
    string Id,
    string Title,
    DateTimeOffset StartedAt,
    DateTimeOffset UpdatedAt,
    ConversationSignal Signal,
    string SignalText,
    string SignalBasis,
    double Progress,
    IReadOnlyList<MilestoneEntry> Milestones,
    string? RolloutPath)
{
    public TimeSpan Elapsed => (Signal == ConversationSignal.Completed ? UpdatedAt : DateTimeOffset.Now) - StartedAt;
    public string CurrentMilestone => Milestones.LastOrDefault()?.Text ?? "尚未捕捉到阶段说明";
}

public sealed record MilestoneSnapshot(
    IReadOnlyList<ConversationMilestone> Conversations,
    DateTimeOffset SampledAt,
    string? Warning = null)
{
    public static MilestoneSnapshot Loading { get; } = new([], DateTimeOffset.MinValue, "正在读取会话…");
}
