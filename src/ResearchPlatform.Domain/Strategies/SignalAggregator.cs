using ResearchPlatform.Domain.Contracts;

namespace ResearchPlatform.Domain.Strategies;

/// <summary>
/// Locked TDD §5 and Group B signal aggregation rules for arms A3 and A4.
/// - A4 (Best Quant + TradingAgents): LLM multiplier applies ONLY to the positive increase
///   in weight: <c>w_curr + mult * (w_quant - w_curr)</c>. Never initiates trades and never blocks exits/reductions.
/// - A3 (TradingAgents-only): SUPPORT = full, CAUTION = half, OPPOSE = 0, TIMEOUT/INVALID = keep current.
/// </summary>
public static class SignalAggregator
{
    public static AggregationResult AggregateA4(
        decimal currentWeight,
        decimal quantTargetWeight,
        LlmAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(assessment);

        // Exits, holds, and risk reductions are NEVER blocked by the LLM.
        // When quantTargetWeight == 0, LLM never initiates a new trade.
        if (quantTargetWeight <= currentWeight)
        {
            return new AggregationResult(quantTargetWeight, WasScaledDownOrRejected: false);
        }

        var mult = GetA4EntryMultiplier(assessment);
        var adjusted = currentWeight + (mult * (quantTargetWeight - currentWeight));
        var wasScaled = mult < 1.0m;
        return new AggregationResult(adjusted, wasScaled);
    }

    public static AggregationResult AggregateA3(
        decimal currentWeight,
        decimal fullTargetWeight,
        LlmAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(assessment);

        if (!string.Equals(assessment.Status, "OK", StringComparison.OrdinalIgnoreCase))
        {
            // TIMEOUT or INVALID -> keep current weight in A3.
            return new AggregationResult(currentWeight, WasScaledDownOrRejected: true);
        }

        return assessment.Stance.Trim().ToUpperInvariant() switch
        {
            "SUPPORT" => new AggregationResult(fullTargetWeight, WasScaledDownOrRejected: false),
            "CAUTION" => new AggregationResult(0.5m * fullTargetWeight, WasScaledDownOrRejected: true),
            "OPPOSE" => new AggregationResult(0m, WasScaledDownOrRejected: true),
            _ => new AggregationResult(currentWeight, WasScaledDownOrRejected: true)
        };
    }

    public static decimal GetA4EntryMultiplier(LlmAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(assessment);

        if (!string.Equals(assessment.Status, "OK", StringComparison.OrdinalIgnoreCase))
        {
            return 0.0m;
        }

        return assessment.Stance.Trim().ToUpperInvariant() switch
        {
            "SUPPORT" => 1.0m,
            "CAUTION" => 0.5m,
            "OPPOSE" => 0.0m,
            _ => 0.0m
        };
    }
}

public sealed record AggregationResult(decimal AdjustedTargetWeight, bool WasScaledDownOrRejected);
