namespace ResearchPlatform.Domain.Entities;

/// <summary>
/// Result of reconstructing a historical decision run against point-in-time data.
/// </summary>
public sealed record ReconstructedDecision(
    DecisionRun Run,
    PointInTimeSnapshot Snapshot,
    IReadOnlyList<SignalRecord> Signals,
    bool IsHashMatch);
