using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Domain.Evaluation;

public enum LlmVerdict
{
    Keep = 0,
    Remove = 1,
    Inconclusive = 2
}

public sealed record LlmVerdictResult(
    LlmVerdict Verdict,
    string Reason,
    int EvaluationCalendarDays,
    int LlmScaledEntryCount,
    decimal QuantNetReturn,
    decimal A4NetReturn,
    decimal QuantSharpe,
    decimal A4Sharpe,
    decimal QuantMaxDrawdown,
    decimal A4MaxDrawdown,
    decimal? Mean5dReturnApproved,
    decimal? Mean5dReturnRejected);

/// <summary>
/// Locked LLM Verdict Gate per TDD §10 and Group B decisions:
/// Requires &gt;= 180 calendar days (6 months) AND &gt;= 30 LLM-scaled entries:
/// - KEEP: net Sharpe &gt;= quant Sharpe + 0.2, MaxDrawdown not worse, and rejected 5d mean &lt; approved 5d mean.
/// - REMOVE: net return AND net Sharpe both lower than standalone quant arm.
/// - INCONCLUSIVE: otherwise, or when sample thresholds are not met (extend paper trading).
/// </summary>
public static class LlmVerdictEvaluator
{
    public const int MinimumCalendarDays = 180;
    public const int MinimumScaledEntries = 30;
    public const decimal MinimumSharpeImprovement = 0.2m;

    public static LlmVerdictResult Evaluate(
        BacktestMetrics quantMetrics,
        BacktestMetrics a4Metrics)
    {
        ArgumentNullException.ThrowIfNull(quantMetrics);
        ArgumentNullException.ThrowIfNull(a4Metrics);

        var days = a4Metrics.EvaluationCalendarDays;
        var scaled = a4Metrics.LlmScaledEntryCount;
        var meanApp = a4Metrics.Mean5dReturnApproved;
        var meanRej = a4Metrics.Mean5dReturnRejected;

        if (days < MinimumCalendarDays || scaled < MinimumScaledEntries)
        {
            return new LlmVerdictResult(
                LlmVerdict.Inconclusive,
                $"Insufficient forward sample: {days}/{MinimumCalendarDays} calendar days, {scaled}/{MinimumScaledEntries} LLM-scaled entries. Extend paper trading.",
                days, scaled,
                quantMetrics.NetReturn, a4Metrics.NetReturn,
                quantMetrics.AnnualizedSharpe, a4Metrics.AnnualizedSharpe,
                quantMetrics.MaxDrawdown, a4Metrics.MaxDrawdown,
                meanApp, meanRej);
        }

        if (a4Metrics.AnnualizedSharpe >= quantMetrics.AnnualizedSharpe + MinimumSharpeImprovement
            && a4Metrics.MaxDrawdown <= quantMetrics.MaxDrawdown
            && meanRej.HasValue && meanApp.HasValue && meanRej.Value < meanApp.Value)
        {
            return new LlmVerdictResult(
                LlmVerdict.Keep,
                $"KEEP: A4 Sharpe ({a4Metrics.AnnualizedSharpe:F3}) >= Quant ({quantMetrics.AnnualizedSharpe:F3}) + {MinimumSharpeImprovement:F1}, MaxDD not worse, and rejected 5d mean ({meanRej:P3}) < approved ({meanApp:P3}).",
                days, scaled,
                quantMetrics.NetReturn, a4Metrics.NetReturn,
                quantMetrics.AnnualizedSharpe, a4Metrics.AnnualizedSharpe,
                quantMetrics.MaxDrawdown, a4Metrics.MaxDrawdown,
                meanApp, meanRej);
        }

        if (a4Metrics.NetReturn < quantMetrics.NetReturn
            && a4Metrics.AnnualizedSharpe < quantMetrics.AnnualizedSharpe)
        {
            return new LlmVerdictResult(
                LlmVerdict.Remove,
                $"REMOVE: A4 net return ({a4Metrics.NetReturn:P3}) and Sharpe ({a4Metrics.AnnualizedSharpe:F3}) are both lower than Quant ({quantMetrics.NetReturn:P3}, {quantMetrics.AnnualizedSharpe:F3}).",
                days, scaled,
                quantMetrics.NetReturn, a4Metrics.NetReturn,
                quantMetrics.AnnualizedSharpe, a4Metrics.AnnualizedSharpe,
                quantMetrics.MaxDrawdown, a4Metrics.MaxDrawdown,
                meanApp, meanRej);
        }

        return new LlmVerdictResult(
            LlmVerdict.Inconclusive,
            "INCONCLUSIVE: Results are mixed / do not meet KEEP or REMOVE criteria. Extend paper trading.",
            days, scaled,
            quantMetrics.NetReturn, a4Metrics.NetReturn,
            quantMetrics.AnnualizedSharpe, a4Metrics.AnnualizedSharpe,
            quantMetrics.MaxDrawdown, a4Metrics.MaxDrawdown,
            meanApp, meanRej);
    }
}
