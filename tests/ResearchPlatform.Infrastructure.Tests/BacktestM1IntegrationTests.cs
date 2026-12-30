using System.Text.Json;
using Microsoft.Data.Sqlite;
using ResearchPlatform.Application.Services;
using ResearchPlatform.Domain.Contracts;
using ResearchPlatform.Domain.Entities;
using ResearchPlatform.Infrastructure.Python;

namespace ResearchPlatform.Infrastructure.Tests;

/// <summary>
/// M1 integration tests using clearly labelled SYNTHETIC TEST DATA ONLY (source = "synthetic_test_only").
/// Zero real market claims are drawn from these tests.
/// </summary>
public sealed class BacktestM1IntegrationTests
{
    [Fact]
    public async Task BacktestEngine_RunsA0Spy_A0EqualWeight_A1Momentum_AndPersists5And15BpsMetrics()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();

        var bars = GenerateSyntheticUniverseBars(tradingDays: 220);
        await db.DataRepository.IngestMarketBarsAsync(bars);

        var dates = bars.Select(b => b.Date).Distinct().OrderBy(d => d).ToArray();
        var fromDate = dates[130];
        var toDate = dates[^1];

        var engine = new BacktestEngine(
            db.DataRepository,
            db.DecisionLogService,
            db.OutcomeRepository,
            db.ExperimentRepository);

        var a0Spy = await engine.RunAsync(ExperimentArm.A0Spy, fromDate, toDate);
        var a0Ew = await engine.RunAsync(ExperimentArm.A0EqualWeight, fromDate, toDate);
        var a1 = await engine.RunAsync(ExperimentArm.A1Momentum, fromDate, toDate);

        Assert.True(a0Spy.IsSyntheticData);
        Assert.Equal("synthetic_test_only", a0Spy.DataSourceLabel);
        Assert.Equal(5m, a0Spy.Primary5Bps.CostBpsPerSide);
        Assert.Equal(15m, a0Spy.Sensitivity15Bps.CostBpsPerSide);
        Assert.True(a0Spy.Sensitivity15Bps.TotalTradingCostUsd >= a0Spy.Primary5Bps.TotalTradingCostUsd);
        Assert.True(a0Ew.Sensitivity15Bps.TotalTradingCostUsd >= a0Ew.Primary5Bps.TotalTradingCostUsd);
        Assert.True(a1.Sensitivity15Bps.TotalTradingCostUsd >= a1.Primary5Bps.TotalTradingCostUsd);
        Assert.NotEmpty(a1.DecisionRunIds);

        var outcomes = await db.OutcomeRepository.GetAllOutcomesAsync();
        Assert.NotEmpty(outcomes);
        var experiments = await db.ExperimentRepository.GetExperimentRunsAsync();
        Assert.Equal(3, experiments.Count);
        Assert.All(experiments, e => Assert.True(e.IsSyntheticData));
    }

    [Fact]
    public async Task BacktestEngine_A2XgBoost_RunsRealPythonServiceAndPassesLookAheadTest()
    {
        var xgb = new PythonXgBoostSignalGenerator();
        var bars = GenerateSyntheticUniverseBars(tradingDays: 250);
        var allDates = bars.Select(b => b.Date).Distinct().OrderBy(d => d).ToArray();
        var cutoffDate = allDates[225];
        var fromDate = allDates[205];
        var toDate = allDates[^1];

        using var dbOrig = new TempSqliteDatabase();
        using var dbMutated = new TempSqliteDatabase();
        await dbOrig.InitializeAsync();
        await dbMutated.InitializeAsync();

        // Perturb ALL bars strictly after cutoffDate AND inject future-available RESTATEMENTS
        // of earlier bars (date <= cutoffDate, available_at > cutoffDate).
        var mutatedBars = bars.Select(b =>
            b.Date > cutoffDate
                ? new MarketBar(b.Symbol, b.Date, b.Open * 5m, b.High * 5m, b.Low * 5m, b.Close * 5m, b.Volume * 10, b.AdjustedClose * 5m, b.AvailableAtUtc, b.Source)
                : b).ToList();

        var restatedLateBars = bars
            .Where(b => b.Date <= cutoffDate)
            .TakeLast(10)
            .Select(b => new MarketBar(
                b.Symbol,
                b.Date,
                b.Open * 2m,
                b.High * 2m,
                b.Low * 2m,
                b.Close * 2m,
                b.Volume * 3,
                b.AdjustedClose * 2m,
                new DateTimeOffset(cutoffDate.AddDays(2).ToDateTime(new TimeOnly(22, 0)), TimeSpan.Zero),
                b.Source))
            .ToArray();
        mutatedBars.AddRange(restatedLateBars);

        await dbOrig.DataRepository.IngestMarketBarsAsync(bars);
        await dbMutated.DataRepository.IngestMarketBarsAsync(mutatedBars);

        var engineOrig = new BacktestEngine(dbOrig.DataRepository, dbOrig.DecisionLogService, dbOrig.OutcomeRepository, dbOrig.ExperimentRepository, xgb);
        var engineMutated = new BacktestEngine(dbMutated.DataRepository, dbMutated.DecisionLogService, dbMutated.OutcomeRepository, dbMutated.ExperimentRepository, xgb);

        // Run A2 strictly up to cutoffDate on both full DB and mutated-future DB.
        var resOrig = await engineOrig.RunAsync(ExperimentArm.A2XgBoost, fromDate, cutoffDate);
        var resMutated = await engineMutated.RunAsync(ExperimentArm.A2XgBoost, fromDate, cutoffDate);

        Assert.Equal(resOrig.Primary5Bps.NetReturn, resMutated.Primary5Bps.NetReturn);
        Assert.Equal(resOrig.DecisionRunIds.Count, resMutated.DecisionRunIds.Count);
        Assert.NotEmpty(resOrig.DecisionRunIds);

        // Verify every DecisionRun snapshot hash & QuantSignal matches bit-identically.
        for (var i = 0; i < resOrig.DecisionRunIds.Count; i++)
        {
            var r1 = await dbOrig.DecisionLogRepository.GetDecisionRunAsync(resOrig.DecisionRunIds[i]);
            var r2 = await dbMutated.DecisionLogRepository.GetDecisionRunAsync(resMutated.DecisionRunIds[i]);
            Assert.NotNull(r1);
            Assert.NotNull(r2);
            Assert.Equal(r1.InputSnapshotHash, r2.InputSnapshotHash);

            var s1 = await dbOrig.DecisionLogRepository.GetSignalsForRunAsync(r1.RunId);
            var s2 = await dbMutated.DecisionLogRepository.GetSignalsForRunAsync(r2.RunId);
            Assert.Equal(s1.Count, s2.Count);
            for (var j = 0; j < s1.Count; j++)
            {
                var q1 = JsonSerializer.Deserialize<QuantSignal>(s1[j].PayloadJson)!;
                var q2 = JsonSerializer.Deserialize<QuantSignal>(s2[j].PayloadJson)!;
                Assert.Equal(q1.Symbol, q2.Symbol);
                Assert.Equal(q1.Action, q2.Action);
                Assert.Equal(q1.Score, q2.Score);
            }
        }

        // Verify A2 also completes cleanly across full window including post-cutoff dates.
        var fullA2 = await engineOrig.RunAsync(ExperimentArm.A2XgBoost, fromDate, toDate);
        Assert.True(fullA2.IsSyntheticData);
        Assert.Equal("a2-xgboost-h5-v1", fullA2.StrategyVersion);
    }

    [Fact]
    public async Task BacktestEngine_A1Momentum_LookAheadTruncationIsBitIdentical()
    {
        var bars = GenerateSyntheticUniverseBars(tradingDays: 200);
        var dates = bars.Select(b => b.Date).Distinct().OrderBy(d => d).ToArray();
        var cutoff = dates[175];

        using var dbFull = new TempSqliteDatabase();
        using var dbTrunc = new TempSqliteDatabase();
        await dbFull.InitializeAsync();
        await dbTrunc.InitializeAsync();

        await dbFull.DataRepository.IngestMarketBarsAsync(bars);
        await dbTrunc.DataRepository.IngestMarketBarsAsync(bars.Where(b => b.Date <= cutoff).ToArray());

        var eFull = new BacktestEngine(dbFull.DataRepository, dbFull.DecisionLogService, dbFull.OutcomeRepository, dbFull.ExperimentRepository);
        var eTrunc = new BacktestEngine(dbTrunc.DataRepository, dbTrunc.DecisionLogService, dbTrunc.OutcomeRepository, dbTrunc.ExperimentRepository);

        var rFull = await eFull.RunAsync(ExperimentArm.A1Momentum, dates[130], cutoff);
        var rTrunc = await eTrunc.RunAsync(ExperimentArm.A1Momentum, dates[130], cutoff);

        Assert.Equal(rFull.Primary5Bps.NetReturn, rTrunc.Primary5Bps.NetReturn);
        Assert.Equal(rFull.Primary5Bps.Turnover, rTrunc.Primary5Bps.Turnover);
        Assert.Equal(rFull.DecisionRunIds.Count, rTrunc.DecisionRunIds.Count);
    }

    [Fact]
    public async Task BacktestEngine_M1TablesAreAppendOnly()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();

        var bars = GenerateSyntheticUniverseBars(tradingDays: 145);
        await db.DataRepository.IngestMarketBarsAsync(bars);
        var dates = bars.Select(b => b.Date).Distinct().OrderBy(d => d).ToArray();

        var engine = new BacktestEngine(db.DataRepository, db.DecisionLogService, db.OutcomeRepository, db.ExperimentRepository);
        await engine.RunAsync(ExperimentArm.A0Spy, dates[100], dates[^1]);

        await using var conn = await db.ConnectionFactory.CreateOpenConnectionAsync();
        foreach (var sql in new[]
        {
            "UPDATE outcomes SET return_5d = '9.9';",
            "DELETE FROM outcomes;",
            "UPDATE experiment_runs SET net_return = '9.9';",
            "DELETE FROM experiment_runs;"
        })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            var ex = await Assert.ThrowsAsync<SqliteException>(() => cmd.ExecuteNonQueryAsync());
            Assert.Contains("append-only", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static List<MarketBar> GenerateSyntheticUniverseBars(int tradingDays)
    {
        var result = new List<MarketBar>(tradingDays * TradingUniverse.Symbols.Count);
        var configs = new (string Symbol, double Start, double Drift, double Phase)[]
        {
            ("SPY", 500.0, 0.0005, 0.0),
            ("TLT", 95.0, -0.0001, 1.3),
            ("GLD", 210.0, 0.0004, 2.4),
            ("EFA", 80.0, 0.0002, 3.7)
        };

        foreach (var (symbol, start, drift, phase) in configs)
        {
            var price = start;
            var date = new DateOnly(2024, 1, 2);
            var added = 0;
            while (added < tradingDays)
            {
                if (date.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday)
                {
                    var shock = 0.006 * Math.Sin((added * 0.23) + phase) + 0.003 * Math.Cos((added * 0.41) + phase);
                    var open = (decimal)Math.Round(price * (1.0 + 0.0006 * Math.Cos(added + phase)), 4);
                    var close = (decimal)Math.Round((double)open * (1.0 + drift + shock), 4);
                    var high = Math.Max(open, close) * 1.006m;
                    var low = Math.Min(open, close) * 0.994m;
                    var available = new DateTimeOffset(date.ToDateTime(new TimeOnly(22, 0)), TimeSpan.Zero);

                    result.Add(new MarketBar(
                        symbol,
                        date,
                        Math.Round(open, 4),
                        Math.Round(high, 4),
                        Math.Round(low, 4),
                        Math.Round(close, 4),
                        1_000_000L + (added * 1_500L),
                        Math.Round(close, 4),
                        available,
                        "synthetic_test_only"));

                    price = (double)close;
                    added++;
                }

                date = date.AddDays(1);
            }
        }

        return result;
    }
}
