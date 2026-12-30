using ResearchPlatform.Domain.Contracts;
using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Application.Ports;

/// <summary>
/// Generates strictly causal <see cref="QuantSignal"/> outputs from point-in-time market bar history.
/// </summary>
public interface IQuantSignalGenerator
{
    string StrategyVersion { get; }

    Task<QuantSignal> GenerateSignalAsync(
        Guid runId,
        string symbol,
        DateTimeOffset asOfUtc,
        IReadOnlyList<MarketBar> sortedBarsAsOf,
        CancellationToken ct = default);

    Task<IReadOnlyDictionary<DateOnly, QuantSignal>> GenerateBatchSignalsAsync(
        string symbol,
        IReadOnlyList<MarketBar> allSortedBars,
        IReadOnlyList<(DateOnly Date, Guid RunId, DateTimeOffset AsOfUtc)> requests,
        CancellationToken ct = default);
}

/// <summary>
/// Isolated append-only store for offline forward-return outcomes.
/// Strictly separate from <see cref="IPointInTimeDataRepository"/> so strategies cannot read future returns.
/// </summary>
public interface IOutcomeRepository
{
    Task AppendOutcomesAsync(IReadOnlyList<OutcomeRecord> outcomes, CancellationToken ct = default);
    Task<IReadOnlyList<OutcomeRecord>> GetOutcomesForRunAsync(Guid runId, CancellationToken ct = default);
    Task<IReadOnlyList<OutcomeRecord>> GetAllOutcomesAsync(CancellationToken ct = default);
}

/// <summary>
/// Append-only store for experiment backtest summaries.
/// </summary>
public interface IExperimentRepository
{
    Task AppendExperimentRunAsync(ExperimentRunRecord record, CancellationToken ct = default);
    Task<IReadOnlyList<ExperimentRunRecord>> GetExperimentRunsAsync(
        ExperimentArm? arm = null,
        CancellationToken ct = default);
}
