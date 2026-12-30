using ResearchPlatform.Domain.Entities;
using ResearchPlatform.Domain.Evaluation;
using ResearchPlatform.Domain.Strategies;

namespace ResearchPlatform.Domain.Tests;

public sealed class M1StrategiesAndMetricsTests
{
    private static readonly DateTimeOffset BaseAvailable = new(2025, 1, 2, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TechnicalIndicators_Computes126DayAdjustedReturnAndAtr20()
    {
        var bars = new List<MarketBar>();
        var d = new DateOnly(2025, 1, 2);
        for (var i = 0; i < 127; i++)
        {
            // Adjusted close rises linearly from 100 to 126 (+26% over 126 days)
            var adj = 100m + (i * 0.206349206m);
            var close = 100m + i * 0.1m;
            bars.Add(new MarketBar("SPY", d.AddDays(i), close, close + 2m, close - 2m, close, 1000, adj, BaseAvailable.AddDays(i), "synthetic_test_only"));
        }

        Assert.Null(TechnicalIndicators.ComputeAdjustedReturn(bars.Take(126).ToArray(), 126));
        var ret126 = TechnicalIndicators.ComputeAdjustedReturn(bars, 126);
        Assert.NotNull(ret126);
        Assert.True(ret126.Value > 0.25m && ret126.Value < 0.27m);

        Assert.Null(TechnicalIndicators.ComputeAtr(bars.Take(20).ToArray(), 20));
        var atr20 = TechnicalIndicators.ComputeAtr(bars, 20);
        Assert.NotNull(atr20);
        Assert.Equal(4.0m, atr20.Value); // high - low = 4.0 every bar, step 0.1 inside range
    }

    [Fact]
    public void PositionSizingPolicy_AppliesMinOf25PctAndOnePctDividedByStopDistance()
    {
        // Tight stop: ATR=1, close=100 -> stop=2%, 1%/2%=50% -> capped at 25%
        var tight = PositionSizingPolicy.Compute(100m, 1m);
        Assert.Equal(0.25m, tight.TargetWeight);
        Assert.Equal(0.02m, tight.StopDistancePct);
        Assert.Equal(98m, tight.StopPrice);

        // Wide stop: ATR=5, close=100 -> stop=10%, 1%/10%=10% (< 25%)
        var wide = PositionSizingPolicy.Compute(100m, 5m);
        Assert.Equal(0.10m, wide.TargetWeight);
        Assert.Equal(0.10m, wide.StopDistancePct);
        Assert.Equal(90m, wide.StopPrice);
    }

    [Fact]
    public void MomentumStrategy_EmitsLongOnlyWhen126DayReturnPositive()
    {
        var rising = BuildBars(127, step: 0.2m);
        var flat = BuildBars(127, step: 0m);
        var falling = BuildBars(127, step: -0.2m);
        var runId = Guid.NewGuid();

        var sigRising = MomentumStrategy.Evaluate(runId, "SPY", BaseAvailable.AddDays(200), rising);
        var sigFlat = MomentumStrategy.Evaluate(runId, "SPY", BaseAvailable.AddDays(200), flat);
        var sigFalling = MomentumStrategy.Evaluate(runId, "SPY", BaseAvailable.AddDays(200), falling);

        Assert.Equal("LONG", sigRising.Action);
        Assert.True(sigRising.Score > 0);
        Assert.Equal(MomentumStrategy.StrategyVersion, sigRising.StrategyVersion);

        Assert.Equal("FLAT", sigFlat.Action);
        Assert.Equal("FLAT", sigFalling.Action);
        Assert.True(sigFalling.Score < 0);
    }

    [Fact]
    public void PerformanceMetricsCalculator_ComputesNetReturnDrawdownSharpeAndAccuracy()
    {
        var equity = new decimal[] { 100m, 110m, 99m, 121m };
        var outcomes = new (string Action, OutcomeRecord Outcome)[]
        {
            ("LONG", new OutcomeRecord(Guid.NewGuid(), Guid.NewGuid(), "SPY", BaseAvailable, new DateOnly(2025, 1, 2), 0.01m, 0.02m, 0.05m, wasRejected: false, BaseAvailable)),
            ("FLAT", new OutcomeRecord(Guid.NewGuid(), Guid.NewGuid(), "TLT", BaseAvailable, new DateOnly(2025, 1, 2), -0.01m, -0.03m, -0.02m, wasRejected: true, BaseAvailable))
        };

        var metrics = PerformanceMetricsCalculator.Compute(5m, equity, 0.5m, 12.5m, 0.01m, outcomes, evaluationCalendarDays: 3, llmScaledEntryCount: 1);

        Assert.Equal(5m, metrics.CostBpsPerSide);
        Assert.Equal(0.21m, metrics.NetReturn);
        Assert.Equal(0.10m, metrics.MaxDrawdown); // 110 -> 99 = 10%
        Assert.Equal(1.0m, metrics.Accuracy1d);
        Assert.Equal(1.0m, metrics.Accuracy5d);
        Assert.Equal(1.0m, metrics.Accuracy20d);
        Assert.Equal(0.02m, metrics.Mean5dReturnApproved);
        Assert.Equal(-0.03m, metrics.Mean5dReturnRejected);
        Assert.Equal(1, metrics.LlmScaledEntryCount);
    }

    [Fact]
    public void TradingUniverse_ContainsLockedSymbolsAndParsesAllArmCodes()
    {
        Assert.Equal(["SPY", "TLT", "GLD", "EFA"], TradingUniverse.Symbols);
        foreach (var arm in Enum.GetValues<ExperimentArm>())
        {
            Assert.Equal(arm, TradingUniverse.ParseArmCode(TradingUniverse.ToArmCode(arm)));
        }
    }

    private static List<MarketBar> BuildBars(int count, decimal step)
    {
        var list = new List<MarketBar>(count);
        var d = new DateOnly(2025, 1, 2);
        for (var i = 0; i < count; i++)
        {
            var price = 100m + (i * step);
            list.Add(new MarketBar("SPY", d.AddDays(i), price, price + 1m, price - 1m, price, 1000, price, BaseAvailable.AddDays(i), "synthetic_test_only"));
        }

        return list;
    }
}
