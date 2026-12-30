using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Domain.Evaluation;

/// <summary>
/// Pure deterministic performance evaluation metrics per TDD §9.
/// </summary>
public static class PerformanceMetricsCalculator
{
    private const double TradingDaysPerYear = 252.0;

    public static BacktestMetrics Compute(
        decimal costBpsPerSide,
        IReadOnlyList<decimal> equityCurve,
        decimal totalTurnover,
        decimal totalTradingCostUsd,
        decimal totalLlmCostUsd,
        IReadOnlyList<(string Action, OutcomeRecord Outcome)> signalOutcomes,
        int evaluationCalendarDays,
        int llmScaledEntryCount = 0)
    {
        ArgumentNullException.ThrowIfNull(equityCurve);
        ArgumentNullException.ThrowIfNull(signalOutcomes);

        if (equityCurve.Count < 2 || equityCurve[0] <= 0m)
        {
            return new BacktestMetrics(
                costBpsPerSide,
                NetReturn: 0m,
                AnnualizedSharpe: 0m,
                MaxDrawdown: 0m,
                Turnover: totalTurnover,
                TotalTradingCostUsd: totalTradingCostUsd,
                TotalLlmCostUsd: totalLlmCostUsd,
                Accuracy1d: null,
                Accuracy5d: null,
                Accuracy20d: null,
                Mean5dReturnApproved: null,
                Mean5dReturnRejected: null,
                LlmScaledEntryCount: llmScaledEntryCount,
                EvaluationCalendarDays: evaluationCalendarDays,
                TradingDays: Math.Max(0, equityCurve.Count - 1));
        }

        var netReturn = (equityCurve[^1] / equityCurve[0]) - 1m;

        var dailyReturns = new double[equityCurve.Count - 1];
        var peak = equityCurve[0];
        var maxDrawdown = 0m;
        for (var i = 1; i < equityCurve.Count; i++)
        {
            var prev = equityCurve[i - 1];
            var curr = equityCurve[i];
            dailyReturns[i - 1] = prev > 0m ? (double)((curr / prev) - 1m) : 0.0;

            if (curr > peak)
            {
                peak = curr;
            }

            if (peak > 0m)
            {
                var dd = (peak - curr) / peak;
                if (dd > maxDrawdown)
                {
                    maxDrawdown = dd;
                }
            }
        }

        var sharpe = ComputeAnnualizedSharpe(dailyReturns);
        var acc1 = ComputeDirectionalAccuracy(signalOutcomes, static o => o.Return1d);
        var acc5 = ComputeDirectionalAccuracy(signalOutcomes, static o => o.Return5d);
        var acc20 = ComputeDirectionalAccuracy(signalOutcomes, static o => o.Return20d);

        var approved5d = signalOutcomes
            .Where(x => !x.Outcome.WasRejected && x.Outcome.Return5d.HasValue)
            .Select(x => x.Outcome.Return5d!.Value)
            .ToArray();
        var rejected5d = signalOutcomes
            .Where(x => x.Outcome.WasRejected && x.Outcome.Return5d.HasValue)
            .Select(x => x.Outcome.Return5d!.Value)
            .ToArray();

        return new BacktestMetrics(
            CostBpsPerSide: costBpsPerSide,
            NetReturn: Round6(netReturn),
            AnnualizedSharpe: Round6(sharpe),
            MaxDrawdown: Round6(maxDrawdown),
            Turnover: Round6(totalTurnover),
            TotalTradingCostUsd: Math.Round(totalTradingCostUsd, 4, MidpointRounding.AwayFromZero),
            TotalLlmCostUsd: Math.Round(totalLlmCostUsd, 6, MidpointRounding.AwayFromZero),
            Accuracy1d: acc1.HasValue ? Round6(acc1.Value) : null,
            Accuracy5d: acc5.HasValue ? Round6(acc5.Value) : null,
            Accuracy20d: acc20.HasValue ? Round6(acc20.Value) : null,
            Mean5dReturnApproved: approved5d.Length > 0 ? Round6(approved5d.Average()) : null,
            Mean5dReturnRejected: rejected5d.Length > 0 ? Round6(rejected5d.Average()) : null,
            LlmScaledEntryCount: llmScaledEntryCount,
            EvaluationCalendarDays: evaluationCalendarDays,
            TradingDays: dailyReturns.Length);
    }

    private static decimal ComputeAnnualizedSharpe(double[] returns)
    {
        if (returns.Length < 2)
        {
            return 0m;
        }

        var mean = returns.Average();
        var sumSq = 0.0;
        foreach (var r in returns)
        {
            var diff = r - mean;
            sumSq += diff * diff;
        }

        var variance = sumSq / (returns.Length - 1);
        var std = Math.Sqrt(variance);
        if (std <= 1e-12)
        {
            return 0m;
        }

        var sharpe = (mean / std) * Math.Sqrt(TradingDaysPerYear);
        if (double.IsNaN(sharpe) || double.IsInfinity(sharpe))
        {
            return 0m;
        }

        return (decimal)sharpe;
    }

    private static decimal? ComputeDirectionalAccuracy(
        IReadOnlyList<(string Action, OutcomeRecord Outcome)> items,
        Func<OutcomeRecord, decimal?> returnSelector)
    {
        var hits = 0;
        var total = 0;
        foreach (var (action, outcome) in items)
        {
            var ret = returnSelector(outcome);
            if (!ret.HasValue)
            {
                continue;
            }

            if (string.Equals(action, "LONG", StringComparison.OrdinalIgnoreCase))
            {
                total++;
                if (ret.Value > 0m)
                {
                    hits++;
                }
            }
            else if (string.Equals(action, "FLAT", StringComparison.OrdinalIgnoreCase))
            {
                total++;
                if (ret.Value <= 0m)
                {
                    hits++;
                }
            }
        }

        return total == 0 ? null : (decimal)hits / total;
    }

    private static decimal Round6(decimal value) => Math.Round(value, 6, MidpointRounding.AwayFromZero);
}
