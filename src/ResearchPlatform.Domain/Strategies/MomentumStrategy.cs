using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Contracts;
using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Domain.Strategies;

/// <summary>
/// Arm A1: Simple momentum baseline — LONG if 126-day adjusted close return &gt; 0, else FLAT.
/// </summary>
public static class MomentumStrategy
{
    public const string StrategyVersion = "a1-momentum-126d-v1";
    public const int LookbackDays = 126;
    public const int HorizonDays = 5;

    public static QuantSignal Evaluate(
        Guid runId,
        string symbol,
        DateTimeOffset asOfUtc,
        IReadOnlyList<MarketBar> sortedBars)
    {
        ArgumentNullException.ThrowIfNull(sortedBars);
        var ret126 = TechnicalIndicators.ComputeAdjustedReturn(sortedBars, LookbackDays);
        var action = ret126.HasValue && ret126.Value > 0m ? "LONG" : "FLAT";
        var score = ret126.HasValue ? (double)ret126.Value : 0.0;

        return new QuantSignal(
            RunId: runId,
            Symbol: symbol.Trim().ToUpperInvariant(),
            AsOf: UtcTimestamp.FormatCanonicalUtc(UtcTimestamp.NormalizeUtc(asOfUtc)),
            Action: action,
            Score: score,
            HorizonDays: HorizonDays,
            StrategyVersion: StrategyVersion);
    }
}
