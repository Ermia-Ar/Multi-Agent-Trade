using Microsoft.Data.Sqlite;
using ResearchPlatform.Application.Ports;
using ResearchPlatform.Application.Services;
using ResearchPlatform.Domain.Contracts;
using ResearchPlatform.Domain.Entities;
using ResearchPlatform.Infrastructure.Persistence;
using ResearchPlatform.Infrastructure.Python;

namespace ResearchPlatform.Infrastructure.Tests;

public sealed class LlmBudgetM3IntegrationTests
{
    private static readonly DateTimeOffset NowUtc = new(2026, 1, 22, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task LlmBudgetGuard_Enforces1UsdDailyAnd20UsdMonthlyHardCaps()
    {
        var clock = new FixedClock(NowUtc);
        using var db = new TempSqliteDatabase(clock);
        await db.InitializeAsync();

        var costRepo = new SqliteLlmCostRepository(db.ConnectionFactory);
        var guard = new LlmBudgetGuard(costRepo, clock);
        var stubProvider = new CountingStubProvider();
        var service = new LlmAssessmentService(stubProvider, costRepo, guard, clock);

        // Record 0.99 USD today -> still allowed.
        var existingEntryId = Guid.NewGuid();
        await costRepo.AppendCostEntryAsync(new LlmCostLedgerEntry(existingEntryId, null, "SPY", NowUtc, "openai", "m", "p", "OK", 0.99m, false, NowUtc));
        var res1 = await service.RunAssessmentAsync(Guid.NewGuid(), "SPY", NowUtc, []);
        Assert.Equal("OK", res1.Assessment.Status);
        Assert.Equal(1, stubProvider.Calls);

        // Push today to 1.00 USD -> next call MUST be blocked by daily cap!
        await costRepo.AppendCostEntryAsync(new LlmCostLedgerEntry(Guid.NewGuid(), null, "SPY", NowUtc, "openai", "m", "p", "OK", 0.01m, false, NowUtc));
        var res2 = await service.RunAssessmentAsync(Guid.NewGuid(), "SPY", NowUtc, []);
        Assert.Equal("INVALID", res2.Assessment.Status);
        Assert.Contains(res2.Assessment.Reasons, r => r.Contains("LLM_BUDGET_CAP_EXCEEDED", StringComparison.Ordinal));
        Assert.Contains(res2.Assessment.Reasons, r => r.Contains("daily spend", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, stubProvider.Calls); // provider was NOT called!

        // Move to Jan 23 (daily spend = 0.00 USD) and distribute 19.00 USD across Jan 1..Jan 19 (monthly total = 20.00 USD) -> blocked by monthly cap!
        clock.UtcNow = new DateTimeOffset(2026, 1, 23, 22, 0, 0, TimeSpan.Zero);
        for (var day = 1; day <= 19; day++)
        {
            var entryTime = new DateTimeOffset(2026, 1, day, 22, 0, 0, TimeSpan.Zero);
            await costRepo.AppendCostEntryAsync(new LlmCostLedgerEntry(Guid.NewGuid(), null, "TLT", entryTime, "openai", "m", "p", "OK", 1.00m, false, entryTime));
        }

        var res3 = await service.RunAssessmentAsync(Guid.NewGuid(), "TLT", clock.UtcNow, []);
        Assert.Equal("INVALID", res3.Assessment.Status);
        Assert.Contains(res3.Assessment.Reasons, r => r.Contains("monthly spend", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, stubProvider.Calls);

        // Verify llm_cost_ledger is append-only (UPDATE/DELETE/INSERT OR REPLACE blocked).
        await using var conn = await db.ConnectionFactory.CreateOpenConnectionAsync();
        var replaceSql = $"""
            INSERT OR REPLACE INTO llm_cost_ledger (
                entry_id, run_id, symbol, as_of, provider, model, prompt_version,
                status, cost_usd, is_stub, recorded_at
            )
            VALUES (
                '{existingEntryId:D}', NULL, 'SPY', '2026-01-22T22:00:00.0000000Z',
                'openai', 'm', 'p', 'OK', '0', 0, '2026-01-22T22:00:00.0000000Z'
            );
            """;
        foreach (var sql in new[] { "UPDATE llm_cost_ledger SET cost_usd = '0';", "DELETE FROM llm_cost_ledger;", replaceSql })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            var ex = await Assert.ThrowsAsync<SqliteException>(() => cmd.ExecuteNonQueryAsync());
            Assert.Contains("append-only", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task PythonTradingAgentsAdapter_RunsRealPythonStubAndA3A4BacktestAndComparison()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();
        var bars = BacktestM1IntegrationTests.GenerateSyntheticUniverseBars(165);
        await db.DataRepository.IngestMarketBarsAsync(bars);
        var dates = bars.Select(b => b.Date).Distinct().OrderBy(d => d).ToArray();

        var news = new NewsItem(
            "n-m3-1",
            new DateTimeOffset(dates[140].ToDateTime(new TimeOnly(15, 0)), TimeSpan.Zero),
            new DateTimeOffset(dates[140].ToDateTime(new TimeOnly(15, 5)), TimeSpan.Zero),
            "synthetic_test_only",
            ["SPY"],
            "Balanced flows",
            "ETF liquidity normal.");
        await db.DataRepository.IngestNewsItemsAsync([news]);

        var costRepo = new SqliteLlmCostRepository(db.ConnectionFactory);
        var guard = new LlmBudgetGuard(costRepo);
        var adapter = new PythonTradingAgentsAdapter(forceStub: true);
        var llmService = new LlmAssessmentService(adapter, costRepo, guard);

        var single = await llmService.RunAssessmentAsync(Guid.NewGuid(), "SPY", new DateTimeOffset(dates[145].ToDateTime(new TimeOnly(22, 0)), TimeSpan.Zero), [news]);
        Assert.True(single.IsStub);
        Assert.Equal("stub", single.Provider);
        Assert.Equal("OK", single.Assessment.Status);
        Assert.Equal(0m, single.Assessment.CostUsd);

        var engine = new BacktestEngine(
            db.DataRepository,
            db.DecisionLogService,
            db.OutcomeRepository,
            db.ExperimentRepository,
            llmHook: llmService,
            riskHook: new BacktestRiskRuleAdapter());

        var comparison = await new ExperimentComparisonService(engine).CompareAllArmsAsync(dates[135], dates[^1], includeA2XgBoost: false);
        Assert.True(comparison.IsSyntheticData);
        Assert.Equal(5, comparison.Arms.Count); // A0_SPY, A0_EW, A1, A3, A4
        Assert.Equal(Domain.Evaluation.LlmVerdict.Inconclusive, comparison.LlmVerdict.Verdict);
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class CountingStubProvider : ILlmAssessmentProvider
    {
        public int Calls { get; private set; }

        public Task<LlmAssessmentResult> AssessAsync(Guid runId, string symbol, DateTimeOffset asOfUtc, IReadOnlyList<NewsItem> newsItemsAsOf, CancellationToken ct = default)
        {
            Calls++;
            var a = new LlmAssessment(runId, symbol, asOfUtc.ToString("O"), "SUPPORT", ["[STUB]"], [], "stub", "stub-v1", 0m, "OK");
            return Task.FromResult(new LlmAssessmentResult(a, true, "stub", "[STUB]"));
        }
    }
}
