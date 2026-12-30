using ResearchPlatform.Domain.Entities;
using ResearchPlatform.Domain.Risk;

namespace ResearchPlatform.Domain.Tests;

public sealed class RiskRulesTests
{
    private static readonly DateTimeOffset NowUtc = new(2026, 1, 6, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Evaluate_ApprovesValidLongEntryWithinAllRiskLimits()
    {
        var intent = CreateIntent(current: 0m, target: 0.20m, stopDistPct: 0.04m); // 20% * 4% = 0.8% <= 1%
        var res = RiskRules.Evaluate(intent, currentDrawdown: 0.03m, projectedTotalExposure: 0.60m, isSymbolDataStale: false, killSwitchActive: false, NowUtc);

        Assert.True(res.Decision.Approved);
        Assert.Equal(0.20m, res.Decision.ApprovedWeight);
        Assert.Empty(res.Decision.ViolatedRules);
        Assert.False(res.ShouldActivateKillSwitch);
    }

    [Fact]
    public void Evaluate_RejectsShortSellingAndMaxEtfWeightAndMaxTotalExposure()
    {
        var shortIntent = CreateIntent(0m, -0.05m, 0.05m);
        var shortRes = RiskRules.Evaluate(shortIntent, 0m, 0m, false, false, NowUtc);
        Assert.False(shortRes.Decision.Approved);
        Assert.Contains(RiskRules.RuleShortSellingProhibited, shortRes.Decision.ViolatedRules);

        var overEtf = CreateIntent(0m, 0.31m, 0.02m);
        var overEtfRes = RiskRules.Evaluate(overEtf, 0m, 0.31m, false, false, NowUtc);
        Assert.False(overEtfRes.Decision.Approved);
        Assert.Contains(RiskRules.RuleMaxEtfWeight, overEtfRes.Decision.ViolatedRules);

        var overTotal = CreateIntent(0m, 0.25m, 0.04m);
        var overTotalRes = RiskRules.Evaluate(overTotal, 0m, 1.05m, false, false, NowUtc);
        Assert.False(overTotalRes.Decision.Approved);
        Assert.Contains(RiskRules.RuleMaxTotalExposure, overTotalRes.Decision.ViolatedRules);
    }

    [Fact]
    public void Evaluate_EnforcesOnePercentTradeRiskLimitAndRequiresStopDistance()
    {
        var noStop = CreateIntent(0m, 0.15m, null);
        Assert.Contains(RiskRules.RuleMaxTradeRisk, RiskRules.Evaluate(noStop, 0m, 0.15m, false, false, NowUtc).Decision.ViolatedRules);

        var tooRisky = CreateIntent(0m, 0.25m, 0.05m); // 1.25% > 1%
        var res = RiskRules.Evaluate(tooRisky, 0m, 0.25m, false, false, NowUtc);
        Assert.False(res.Decision.Approved);
        Assert.Contains(RiskRules.RuleMaxTradeRisk, res.Decision.ViolatedRules);
    }

    [Fact]
    public void Evaluate_Drawdown10PctBlocksEntriesButAllowsExitsAndReductions()
    {
        var entry = CreateIntent(0.10m, 0.20m, 0.04m);
        var entryRes = RiskRules.Evaluate(entry, currentDrawdown: 0.10m, 0.20m, false, false, NowUtc);
        Assert.False(entryRes.Decision.Approved);
        Assert.Equal(0.10m, entryRes.Decision.ApprovedWeight);
        Assert.Contains(RiskRules.RuleDrawdownEntryHalt, entryRes.Decision.ViolatedRules);

        var exit = CreateIntent(0.20m, 0m, null);
        var exitRes = RiskRules.Evaluate(exit, currentDrawdown: 0.12m, 0m, false, false, NowUtc);
        Assert.True(exitRes.Decision.Approved);
        Assert.Equal(0m, exitRes.Decision.ApprovedWeight);
    }

    [Fact]
    public void Evaluate_Drawdown15PctTriggersKillSwitchAndFreezesPositions()
    {
        var exit = CreateIntent(0.20m, 0m, null);
        var res = RiskRules.Evaluate(exit, currentDrawdown: 0.15m, 0m, false, false, NowUtc);
        Assert.False(res.Decision.Approved);
        Assert.Equal(0.20m, res.Decision.ApprovedWeight); // frozen!
        Assert.True(res.ShouldActivateKillSwitch);
        Assert.Contains(RiskRules.RuleDrawdownKillSwitch, res.Decision.ViolatedRules);
    }

    [Fact]
    public void Evaluate_ActiveKillSwitchFreezesAllPositionsEvenExits()
    {
        var exit = CreateIntent(0.20m, 0m, null);
        var res = RiskRules.Evaluate(exit, currentDrawdown: 0m, 0m, false, killSwitchActive: true, NowUtc);
        Assert.False(res.Decision.Approved);
        Assert.Equal(0.20m, res.Decision.ApprovedWeight);
        Assert.Contains(RiskRules.RuleKillSwitchActive, res.Decision.ViolatedRules);
    }

    [Fact]
    public void Evaluate_StaleDataBlocksEntriesButPermitsExits()
    {
        var entry = CreateIntent(0m, 0.15m, 0.04m);
        var entryRes = RiskRules.Evaluate(entry, 0m, 0.15m, isSymbolDataStale: true, false, NowUtc);
        Assert.False(entryRes.Decision.Approved);
        Assert.Contains(RiskRules.RuleStaleData, entryRes.Decision.ViolatedRules);

        var exit = CreateIntent(0.15m, 0m, null);
        var exitRes = RiskRules.Evaluate(exit, 0m, 0m, isSymbolDataStale: true, false, NowUtc);
        Assert.True(exitRes.Decision.Approved);
        Assert.Equal(0m, exitRes.Decision.ApprovedWeight);
    }

    [Fact]
    public void Evaluate_EnforcesExactBoundaries()
    {
        // Exactly 0.30m weight, 1.00m total, and 0.25m * 0.04m = 0.01m risk are allowed.
        var maxRisk = CreateIntent(0m, 0.25m, 0.04m);
        Assert.True(RiskRules.Evaluate(maxRisk, 0m, 1.00m, false, false, NowUtc).Decision.Approved);

        var maxWeight = CreateIntent(0m, 0.30m, 0.03m); // 0.9% <= 1%
        Assert.True(RiskRules.Evaluate(maxWeight, 0m, 1.00m, false, false, NowUtc).Decision.Approved);

        // Micro-increase during DD10 halt must be blocked (no loose tolerance bypass).
        var micro = CreateIntent(0.10m, 0.1000005m, 0.04m);
        Assert.False(RiskRules.Evaluate(micro, 0.10m, 0.1000005m, false, false, NowUtc).Decision.Approved);

        // Slightly over 0.30m ETF limit rejected.
        var tinyOverEtf = CreateIntent(0m, 0.3000005m, 0.02m);
        Assert.False(RiskRules.Evaluate(tinyOverEtf, 0m, 0.3000005m, false, false, NowUtc).Decision.Approved);
    }

    private static TradeIntent CreateIntent(decimal current, decimal target, decimal? stopDistPct) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "SPY", current, target, stopDistPct, null, "test", NowUtc);
}
