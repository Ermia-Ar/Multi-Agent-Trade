using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Domain.Entities;

/// <summary>
/// Offline forward-return outcome record (strictly isolated from point-in-time decision reads).
/// </summary>
public sealed class OutcomeRecord
{
    public Guid OutcomeId { get; }
    public Guid RunId { get; }
    public string Symbol { get; }
    public DateTimeOffset AsOfUtc { get; }
    public DateOnly ReferenceDate { get; }
    public decimal? Return1d { get; }
    public decimal? Return5d { get; }
    public decimal? Return20d { get; }
    public bool WasRejected { get; }
    public DateTimeOffset CreatedAtUtc { get; }

    public OutcomeRecord(
        Guid outcomeId,
        Guid runId,
        string symbol,
        DateTimeOffset asOfUtc,
        DateOnly referenceDate,
        decimal? return1d,
        decimal? return5d,
        decimal? return20d,
        bool wasRejected,
        DateTimeOffset createdAtUtc)
    {
        if (outcomeId == Guid.Empty)
        {
            throw new ArgumentException("OutcomeId cannot be empty.", nameof(outcomeId));
        }

        if (runId == Guid.Empty)
        {
            throw new ArgumentException("RunId cannot be empty.", nameof(runId));
        }

        if (string.IsNullOrWhiteSpace(symbol))
        {
            throw new ArgumentException("Symbol cannot be null, empty, or whitespace.", nameof(symbol));
        }

        OutcomeId = outcomeId;
        RunId = runId;
        Symbol = symbol.Trim().ToUpperInvariant();
        AsOfUtc = UtcTimestamp.NormalizeUtc(asOfUtc);
        ReferenceDate = referenceDate;
        Return1d = return1d;
        Return5d = return5d;
        Return20d = return20d;
        WasRejected = wasRejected;
        CreatedAtUtc = UtcTimestamp.NormalizeUtc(createdAtUtc);
    }
}

public sealed record BacktestMetrics(
    decimal CostBpsPerSide,
    decimal NetReturn,
    decimal AnnualizedSharpe,
    decimal MaxDrawdown,
    decimal Turnover,
    decimal TotalTradingCostUsd,
    decimal TotalLlmCostUsd,
    decimal? Accuracy1d,
    decimal? Accuracy5d,
    decimal? Accuracy20d,
    decimal? Mean5dReturnApproved,
    decimal? Mean5dReturnRejected,
    int LlmScaledEntryCount,
    int EvaluationCalendarDays,
    int TradingDays);

public sealed record BacktestResult(
    Guid ExperimentId,
    ExperimentArm Arm,
    string StrategyVersion,
    DateOnly FromDate,
    DateOnly ToDate,
    BacktestMetrics Primary5Bps,
    BacktestMetrics Sensitivity15Bps,
    IReadOnlyList<Guid> DecisionRunIds,
    bool IsSyntheticData,
    string DataSourceLabel,
    DateTimeOffset CreatedAtUtc);

public sealed record ExperimentRunRecord(
    Guid ExperimentId,
    ExperimentArm Arm,
    string StrategyVersion,
    DateOnly FromDate,
    DateOnly ToDate,
    decimal CostBps,
    decimal NetReturn,
    decimal SharpeRatio,
    decimal MaxDrawdown,
    decimal Turnover,
    decimal TradingCostUsd,
    decimal LlmCostUsd,
    string MetricsJson,
    bool IsSyntheticData,
    DateTimeOffset CreatedAtUtc);
