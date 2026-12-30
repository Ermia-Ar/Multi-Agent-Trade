using ResearchPlatform.Application.Ports;
using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Contracts;
using ResearchPlatform.Domain.Entities;
using ResearchPlatform.Domain.Evaluation;
using ResearchPlatform.Domain.Strategies;

namespace ResearchPlatform.Application.Services;

/// <summary>
/// Hard non-overridable USD cost caps enforced before every LLM call (1.00 USD/day, 20.00 USD/month).
/// </summary>
public sealed class LlmBudgetGuard
{
    public const decimal HardDailyCapUsd = 1.00m;
    public const decimal HardMonthlyCapUsd = 20.00m;

    private readonly ILlmCostRepository _costRepository;
    private readonly TimeProvider _timeProvider;

    public LlmBudgetGuard(ILlmCostRepository costRepository, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(costRepository);
        _costRepository = costRepository;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<(bool Allowed, decimal DailySpend, decimal MonthlySpend, string? BlockReason)> CheckBudgetAsync(
        CancellationToken ct = default)
    {
        var nowUtc = UtcTimestamp.NormalizeUtc(_timeProvider.GetUtcNow());
        var today = DateOnly.FromDateTime(nowUtc.UtcDateTime);
        var dailySpend = await _costRepository.GetUtcDaySpendAsync(today, ct).ConfigureAwait(false);
        var monthlySpend = await _costRepository.GetUtcMonthSpendAsync(today.Year, today.Month, ct).ConfigureAwait(false);

        if (dailySpend >= HardDailyCapUsd)
        {
            return (false, dailySpend, monthlySpend, $"LLM_BUDGET_CAP_EXCEEDED: daily spend {dailySpend:F4} USD >= hard cap {HardDailyCapUsd:F2} USD.");
        }

        if (monthlySpend >= HardMonthlyCapUsd)
        {
            return (false, dailySpend, monthlySpend, $"LLM_BUDGET_CAP_EXCEEDED: monthly spend {monthlySpend:F4} USD >= hard cap {HardMonthlyCapUsd:F2} USD.");
        }

        return (true, dailySpend, monthlySpend, null);
    }
}

/// <summary>
/// Executes TradingAgents assessments strictly through <see cref="LlmBudgetGuard"/> and records every call
/// (including stub and budget-blocked calls) in the append-only <c>llm_cost_ledger</c>.
/// </summary>
public sealed class LlmAssessmentService : IBacktestLlmHook
{
    private readonly ILlmAssessmentProvider _provider;
    private readonly ILlmCostRepository _costRepository;
    private readonly LlmBudgetGuard _budgetGuard;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _budgetLock = new(1, 1);

    public LlmAssessmentService(
        ILlmAssessmentProvider provider,
        ILlmCostRepository costRepository,
        LlmBudgetGuard budgetGuard,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(costRepository);
        ArgumentNullException.ThrowIfNull(budgetGuard);

        _provider = provider;
        _costRepository = costRepository;
        _budgetGuard = budgetGuard;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<LlmAssessmentResult> RunAssessmentAsync(
        Guid runId,
        string symbol,
        DateTimeOffset asOfUtc,
        IReadOnlyList<NewsItem> newsItemsAsOf,
        CancellationToken ct = default)
    {
        await _budgetLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var normalizedAsOf = UtcTimestamp.NormalizeUtc(asOfUtc);
            var normalizedSymbol = symbol.Trim().ToUpperInvariant();
            var (allowed, _, _, blockReason) = await _budgetGuard.CheckBudgetAsync(ct).ConfigureAwait(false);
            var nowUtc = UtcTimestamp.NormalizeUtc(_timeProvider.GetUtcNow());

            if (!allowed)
            {
                var blocked = new LlmAssessment(
                    runId,
                    normalizedSymbol,
                    UtcTimestamp.FormatCanonicalUtc(normalizedAsOf),
                    Stance: "OPPOSE",
                    Reasons: [blockReason!],
                    SourceIds: Array.Empty<string>(),
                    Model: "budget-guard",
                    PromptVersion: "budget-cap-v1",
                    CostUsd: 0m,
                    Status: "INVALID",
                    EndpointHost: "budget-guard",
                    InputUsdPer1M: 0m,
                    OutputUsdPer1M: 0m);

                await _costRepository.AppendCostEntryAsync(
                    new LlmCostLedgerEntry(
                        Guid.NewGuid(),
                        runId == Guid.Empty ? null : runId,
                        normalizedSymbol,
                        normalizedAsOf,
                        "budget-guard",
                        blocked.Model,
                        blocked.PromptVersion,
                        blocked.Status,
                        0m,
                        IsStub: false,
                        nowUtc,
                        blocked.EndpointHost,
                        blocked.InputUsdPer1M,
                        blocked.OutputUsdPer1M),
                    ct).ConfigureAwait(false);

                return new LlmAssessmentResult(blocked, IsStub: false, "budget-guard", blockReason);
            }

            var result = await _provider.AssessAsync(runId, normalizedSymbol, normalizedAsOf, newsItemsAsOf, ct).ConfigureAwait(false);

            await _costRepository.AppendCostEntryAsync(
                new LlmCostLedgerEntry(
                    Guid.NewGuid(),
                    runId == Guid.Empty ? null : runId,
                    normalizedSymbol,
                    normalizedAsOf,
                    result.Provider,
                    result.Assessment.Model,
                    result.Assessment.PromptVersion,
                    result.Assessment.Status,
                    result.Assessment.CostUsd,
                    result.IsStub,
                    UtcTimestamp.NormalizeUtc(_timeProvider.GetUtcNow()),
                    result.Assessment.EndpointHost,
                    result.Assessment.InputUsdPer1M,
                    result.Assessment.OutputUsdPer1M),
                ct).ConfigureAwait(false);

            return result;
        }
        finally
        {
            _budgetLock.Release();
        }
    }

    public async Task<BacktestLlmDecision> EvaluateAsync(
        Guid runId,
        string symbol,
        DateTimeOffset asOfUtc,
        IReadOnlyList<NewsItem> newsAsOf,
        ExperimentArm arm,
        decimal currentWeight,
        decimal quantTargetWeight,
        decimal fullSizedWeight,
        CancellationToken ct = default)
    {
        var result = await RunAssessmentAsync(runId, symbol, asOfUtc, newsAsOf, ct).ConfigureAwait(false);
        var agg = arm == ExperimentArm.A3TradingAgentsOnly
            ? SignalAggregator.AggregateA3(currentWeight, fullSizedWeight, result.Assessment)
            : SignalAggregator.AggregateA4(currentWeight, quantTargetWeight, result.Assessment);

        return new BacktestLlmDecision(
            result.Assessment,
            agg.AdjustedTargetWeight,
            agg.WasScaledDownOrRejected,
            result.RawOutput);
    }
}

public sealed record ExperimentComparisonReport(
    DateOnly FromDate,
    DateOnly ToDate,
    bool IsSyntheticData,
    IReadOnlyList<BacktestResult> Arms,
    LlmVerdictResult LlmVerdict,
    DateTimeOffset GeneratedAtUtc);

public sealed class ExperimentComparisonService
{
    private readonly BacktestEngine _backtestEngine;
    private readonly TimeProvider _timeProvider;

    public ExperimentComparisonService(BacktestEngine backtestEngine, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(backtestEngine);
        _backtestEngine = backtestEngine;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<ExperimentComparisonReport> CompareAllArmsAsync(
        DateOnly fromDate,
        DateOnly toDate,
        bool includeA2XgBoost = false,
        ExperimentArm a4QuantArm = ExperimentArm.A1Momentum,
        CancellationToken ct = default)
    {
        var results = new List<BacktestResult>
        {
            await _backtestEngine.RunAsync(ExperimentArm.A0Spy, fromDate, toDate, persistDecisionLog: false, ct: ct).ConfigureAwait(false),
            await _backtestEngine.RunAsync(ExperimentArm.A0EqualWeight, fromDate, toDate, persistDecisionLog: false, ct: ct).ConfigureAwait(false),
            await _backtestEngine.RunAsync(ExperimentArm.A1Momentum, fromDate, toDate, persistDecisionLog: false, ct: ct).ConfigureAwait(false)
        };

        if (includeA2XgBoost)
        {
            results.Add(await _backtestEngine.RunAsync(ExperimentArm.A2XgBoost, fromDate, toDate, persistDecisionLog: false, ct: ct).ConfigureAwait(false));
        }

        results.Add(await _backtestEngine.RunAsync(ExperimentArm.A3TradingAgentsOnly, fromDate, toDate, persistDecisionLog: false, ct: ct).ConfigureAwait(false));
        var a4 = await _backtestEngine.RunAsync(ExperimentArm.A4QuantPlusLlm, fromDate, toDate, persistDecisionLog: false, a4QuantArm: a4QuantArm, ct: ct).ConfigureAwait(false);
        results.Add(a4);

        var quantResult = results.First(r => r.Arm == a4QuantArm);
        var verdict = LlmVerdictEvaluator.Evaluate(quantResult.Primary5Bps, a4.Primary5Bps);
        var isSynthetic = results.Any(r => r.IsSyntheticData);

        return new ExperimentComparisonReport(
            fromDate,
            toDate,
            isSynthetic,
            Array.AsReadOnly(results.ToArray()),
            verdict,
            UtcTimestamp.NormalizeUtc(_timeProvider.GetUtcNow()));
    }
}
