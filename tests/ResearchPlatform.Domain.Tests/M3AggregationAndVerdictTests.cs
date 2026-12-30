using ResearchPlatform.Domain.Contracts;
using ResearchPlatform.Domain.Entities;
using ResearchPlatform.Domain.Evaluation;
using ResearchPlatform.Domain.Strategies;

namespace ResearchPlatform.Domain.Tests;

public sealed class M3AggregationAndVerdictTests
{
    private static readonly Guid RunId = Guid.NewGuid();

    [Fact]
    public void SignalAggregator_A4_AppliesMultiplierOnlyToPositiveWeightIncrease()
    {
        // Current 0.10 -> quant target 0.25 (increase = +0.15)
        Assert.Equal(0.25m, SignalAggregator.AggregateA4(0.10m, 0.25m, MakeLlm("SUPPORT", "OK")).AdjustedTargetWeight);
        Assert.Equal(0.175m, SignalAggregator.AggregateA4(0.10m, 0.25m, MakeLlm("CAUTION", "OK")).AdjustedTargetWeight);
        Assert.Equal(0.10m, SignalAggregator.AggregateA4(0.10m, 0.25m, MakeLlm("OPPOSE", "OK")).AdjustedTargetWeight);
        Assert.Equal(0.10m, SignalAggregator.AggregateA4(0.10m, 0.25m, MakeLlm("SUPPORT", "TIMEOUT")).AdjustedTargetWeight);
        Assert.Equal(0.10m, SignalAggregator.AggregateA4(0.10m, 0.25m, MakeLlm("SUPPORT", "INVALID")).AdjustedTargetWeight);
    }

    [Fact]
    public void SignalAggregator_A4_NeverBlocksExitsOrReductionsOrInitiatesTrades()
    {
        // Exit 0.20 -> 0.00 cannot be blocked even by SUPPORT/TIMEOUT/INVALID.
        Assert.Equal(0m, SignalAggregator.AggregateA4(0.20m, 0m, MakeLlm("SUPPORT", "OK")).AdjustedTargetWeight);
        Assert.Equal(0m, SignalAggregator.AggregateA4(0.20m, 0m, MakeLlm("OPPOSE", "TIMEOUT")).AdjustedTargetWeight);
        // Reduction 0.20 -> 0.10 proceeds unchanged.
        Assert.Equal(0.10m, SignalAggregator.AggregateA4(0.20m, 0.10m, MakeLlm("CAUTION", "OK")).AdjustedTargetWeight);
        // Flat 0.00 -> 0.00 never initiates a trade even on SUPPORT.
        Assert.Equal(0m, SignalAggregator.AggregateA4(0m, 0m, MakeLlm("SUPPORT", "OK")).AdjustedTargetWeight);
    }

    [Fact]
    public void SignalAggregator_A3_MapsStancesAndKeepsCurrentOnTimeoutOrInvalid()
    {
        Assert.Equal(0.20m, SignalAggregator.AggregateA3(0.08m, 0.20m, MakeLlm("SUPPORT", "OK")).AdjustedTargetWeight);
        Assert.Equal(0.10m, SignalAggregator.AggregateA3(0.08m, 0.20m, MakeLlm("CAUTION", "OK")).AdjustedTargetWeight);
        Assert.Equal(0m, SignalAggregator.AggregateA3(0.08m, 0.20m, MakeLlm("OPPOSE", "OK")).AdjustedTargetWeight);
        Assert.Equal(0.08m, SignalAggregator.AggregateA3(0.08m, 0.20m, MakeLlm("OPPOSE", "TIMEOUT")).AdjustedTargetWeight);
        Assert.Equal(0.08m, SignalAggregator.AggregateA3(0.08m, 0.20m, MakeLlm("SUPPORT", "INVALID")).AdjustedTargetWeight);
    }

    [Fact]
    public void LlmVerdictEvaluator_EnforcesAllLockedThresholds()
    {
        var q = MakeMetrics(netReturn: 0.10m, sharpe: 0.80m, dd: 0.10m, days: 200, scaled: 35, app5d: 0.01m, rej5d: -0.01m);

        // Insufficient days (< 180)
        Assert.Equal(LlmVerdict.Inconclusive, LlmVerdictEvaluator.Evaluate(q, MakeMetrics(0.15m, 1.20m, 0.08m, 179, 40, 0.02m, -0.01m)).Verdict);
        // Insufficient scaled entries (< 30)
        Assert.Equal(LlmVerdict.Inconclusive, LlmVerdictEvaluator.Evaluate(q, MakeMetrics(0.15m, 1.20m, 0.08m, 200, 29, 0.02m, -0.01m)).Verdict);

        // KEEP: Sharpe + 0.2, DD <= quant DD, rejected 5d < approved 5d
        Assert.Equal(LlmVerdict.Keep, LlmVerdictEvaluator.Evaluate(q, MakeMetrics(0.14m, 1.00m, 0.10m, 180, 30, 0.02m, 0.00m)).Verdict);

        // Fails KEEP (rejected 5d not lower) -> Inconclusive (not REMOVE since net return/Sharpe higher)
        Assert.Equal(LlmVerdict.Inconclusive, LlmVerdictEvaluator.Evaluate(q, MakeMetrics(0.14m, 1.00m, 0.10m, 180, 30, 0.01m, 0.02m)).Verdict);

        // REMOVE: net return AND Sharpe both lower
        Assert.Equal(LlmVerdict.Remove, LlmVerdictEvaluator.Evaluate(q, MakeMetrics(0.08m, 0.70m, 0.12m, 180, 30, 0.01m, 0.02m)).Verdict);

        // Mixed (lower return but higher Sharpe) -> Inconclusive
        Assert.Equal(LlmVerdict.Inconclusive, LlmVerdictEvaluator.Evaluate(q, MakeMetrics(0.09m, 0.85m, 0.09m, 180, 30, 0.01m, 0.01m)).Verdict);
    }

    private static LlmAssessment MakeLlm(string stance, string status) =>
        new(RunId, "SPY", "2026-01-06T22:00:00.0000000Z", stance, [], [], "m", "p", 0m, status);

    private static BacktestMetrics MakeMetrics(
        decimal netReturn, decimal sharpe, decimal dd, int days, int scaled, decimal? app5d, decimal? rej5d) =>
        new(5m, netReturn, sharpe, dd, 1m, 0m, 0m, null, null, null, app5d, rej5d, scaled, days, 120);
}
