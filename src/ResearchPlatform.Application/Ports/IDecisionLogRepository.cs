using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Application.Ports;

/// <summary>
/// Port for append-only persistence and retrieval of decision runs and signals.
/// </summary>
public interface IDecisionLogRepository
{
    Task AppendDecisionRunAsync(DecisionRun run, CancellationToken ct = default);

    Task AppendSignalAsync(SignalRecord signal, CancellationToken ct = default);

    Task<DecisionRun?> GetDecisionRunAsync(Guid runId, CancellationToken ct = default);

    Task<IReadOnlyList<DecisionRun>> GetDecisionRunsAsOfRangeAsync(
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        CancellationToken ct = default);

    Task<IReadOnlyList<SignalRecord>> GetSignalsForRunAsync(Guid runId, CancellationToken ct = default);
}
