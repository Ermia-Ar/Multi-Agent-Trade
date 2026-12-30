using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Domain.Risk;

/// <summary>
/// Locked non-mutable risk rules per TDD §7 and Group B decisions.
/// Neither the LLM nor MCP tools can alter these thresholds.
/// </summary>
public static class RiskRules
{
    public const decimal MaxWeightPerEtf = 0.30m;
    public const decimal MaxTotalExposure = 1.00m;
    public const decimal MaxRiskPerTrade = 0.01m;
    public const decimal DrawdownEntryHalt = 0.10m;
    public const decimal DrawdownKillSwitch = 0.15m;
    public const int ConsecutiveExecutionErrorLimit = 3;
    private const decimal TradeRiskRoundingTolerance = 1e-9m;

    public const string RuleKillSwitchActive = "KILL_SWITCH_ACTIVE";
    public const string RuleDrawdownKillSwitch = "DRAWDOWN_15_KILL_SWITCH";
    public const string RuleShortSellingProhibited = "SHORT_SELLING_PROHIBITED";
    public const string RuleMaxEtfWeight = "MAX_ETF_WEIGHT_EXCEEDED";
    public const string RuleMaxTotalExposure = "MAX_TOTAL_EXPOSURE_EXCEEDED";
    public const string RuleMaxTradeRisk = "MAX_TRADE_RISK_EXCEEDED";
    public const string RuleDrawdownEntryHalt = "DRAWDOWN_10_ENTRY_HALT";
    public const string RuleStaleData = "STALE_OR_INCOMPLETE_DATA";

    public static RiskEvaluationResult Evaluate(
        TradeIntent intent,
        decimal currentDrawdown,
        decimal projectedTotalExposure,
        bool isSymbolDataStale,
        bool killSwitchActive,
        DateTimeOffset decidedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(intent);

        var normalizedNow = UtcTimestamp.NormalizeUtc(decidedAtUtc);
        var isIncreasing = intent.TargetWeight > intent.CurrentWeight;
        var violations = new List<string>();

        // 1. Kill Switch already active — freeze existing positions completely.
        if (killSwitchActive)
        {
            violations.Add(RuleKillSwitchActive);
            return new RiskEvaluationResult(
                new RiskDecision(intent.IntentId, approved: false, approvedWeight: intent.CurrentWeight, violations, normalizedNow),
                ShouldActivateKillSwitch: false,
                KillSwitchReason: null);
        }

        // 2. Drawdown >= 15% — activate Kill Switch and freeze existing positions.
        if (currentDrawdown >= DrawdownKillSwitch)
        {
            var reason = $"Drawdown {currentDrawdown:P2} reached Kill Switch threshold {DrawdownKillSwitch:P0}.";
            violations.Add(RuleDrawdownKillSwitch);
            return new RiskEvaluationResult(
                new RiskDecision(intent.IntentId, approved: false, approvedWeight: intent.CurrentWeight, violations, normalizedNow),
                ShouldActivateKillSwitch: true,
                KillSwitchReason: reason);
        }

        // 3. Long/Flat only — short selling prohibited.
        if (intent.TargetWeight < 0m)
        {
            violations.Add(RuleShortSellingProhibited);
        }

        // 4. Max weight per ETF (30%).
        if (intent.TargetWeight > MaxWeightPerEtf)
        {
            violations.Add(RuleMaxEtfWeight);
        }

        // 5. Max total portfolio exposure (100%).
        if (isIncreasing && projectedTotalExposure > MaxTotalExposure)
        {
            violations.Add(RuleMaxTotalExposure);
        }

        // 6. Max 1% capital risk per trade to stop distance (for entries/increases).
        if (isIncreasing)
        {
            if (!intent.StopDistancePct.HasValue || intent.StopDistancePct.Value <= 0m)
            {
                violations.Add(RuleMaxTradeRisk);
            }
            else if (intent.TargetWeight * intent.StopDistancePct.Value > MaxRiskPerTrade + TradeRiskRoundingTolerance)
            {
                violations.Add(RuleMaxTradeRisk);
            }
        }

        // 7. Drawdown >= 10% halts new entries/increases (exits/reductions permitted!).
        if (currentDrawdown >= DrawdownEntryHalt && isIncreasing)
        {
            violations.Add(RuleDrawdownEntryHalt);
        }

        // 8. Missing latest expected trading day bar halts new entries/increases (exits/reductions permitted!).
        if (isSymbolDataStale && isIncreasing)
        {
            violations.Add(RuleStaleData);
        }

        if (violations.Count > 0)
        {
            return new RiskEvaluationResult(
                new RiskDecision(intent.IntentId, approved: false, approvedWeight: intent.CurrentWeight, violations, normalizedNow),
                ShouldActivateKillSwitch: false,
                KillSwitchReason: null);
        }

        return new RiskEvaluationResult(
            new RiskDecision(intent.IntentId, approved: true, approvedWeight: intent.TargetWeight, violations, normalizedNow),
            ShouldActivateKillSwitch: false,
            KillSwitchReason: null);
    }
}

public sealed record RiskEvaluationResult(
    RiskDecision Decision,
    bool ShouldActivateKillSwitch,
    string? KillSwitchReason);
