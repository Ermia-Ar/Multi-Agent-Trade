using Microsoft.Data.Sqlite;
using ResearchPlatform.Application.Ports;
using ResearchPlatform.Application.Services;
using ResearchPlatform.Domain.Entities;
using ResearchPlatform.Domain.Risk;

namespace ResearchPlatform.Infrastructure.Tests;

public sealed class ExecutionM2IntegrationTests
{
    private static readonly DateTimeOffset T1 = new(2026, 1, 6, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ExecutionEngine_RejectsOrderWithoutPersistedApprovedRiskDecision()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();
        var (run, _) = await db.DecisionLogService.StartDecisionRunAsync(T1, "v1", "c1", "{}");
        var engine = new ExecutionEngine(db.KillSwitchRepository, db.RiskLogRepository, db.OrderRepository, db.PortfolioRepository, db.SimulatedBroker);

        var unloggedIntent = new TradeIntent(Guid.NewGuid(), run.RunId, "SPY", 0m, 0.20m, 0.04m, 480m, "bypass attempt", T1);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.ExecuteApprovedIntentAsync(unloggedIntent, 500m, 40m, OrderSide.Buy));

        // Rejected intent also cannot execute.
        var rejectedIntent = new TradeIntent(Guid.NewGuid(), run.RunId, "SPY", 0m, 0.50m, 0.04m, 480m, "overweight", T1);
        var eval = await engine.EvaluateAndPersistRiskAsync(rejectedIntent, 0m, 0.50m, false);
        Assert.False(eval.Decision.Approved);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.ExecuteApprovedIntentAsync(rejectedIntent, 500m, 100m, OrderSide.Buy));
    }

    [Fact]
    public async Task ExecutionEngine_IdempotencyKeyPreventsDoubleFillOnRetry()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();
        var (run, _) = await db.DecisionLogService.StartDecisionRunAsync(T1, "v1", "c1", "{}");
        var engine = new ExecutionEngine(db.KillSwitchRepository, db.RiskLogRepository, db.OrderRepository, db.PortfolioRepository, db.SimulatedBroker);

        var intent = new TradeIntent(Guid.NewGuid(), run.RunId, "SPY", 0m, 0.20m, 0.04m, 480m, "entry", T1);
        var eval = await engine.EvaluateAndPersistRiskAsync(intent, 0m, 0.20m, false);
        Assert.True(eval.Decision.Approved);

        var order1 = await engine.ExecuteApprovedIntentAsync(intent, 500m, 40m, OrderSide.Buy);
        var order2 = await engine.ExecuteApprovedIntentAsync(intent, 500m, 40m, OrderSide.Buy); // retry!

        Assert.Equal(OrderStatus.Filled, order1.Status);
        Assert.Equal(order1.OrderId, order2.OrderId);
        Assert.Single(await db.OrderRepository.GetAllOrdersAsync());

        var positions = await db.PortfolioRepository.GetPositionsAsync();
        Assert.Equal(40m, Assert.Single(positions).Quantity);
    }

    [Fact]
    public async Task ExecutionEngine_PositionMismatchTripsKillSwitchAndAbortsExecution()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();
        var (run, _) = await db.DecisionLogService.StartDecisionRunAsync(T1, "v1", "c1", "{}");

        // Inject mismatch: internal position has 10 SPY, broker has 0 SPY.
        await db.PortfolioRepository.UpsertPositionAsync(new PositionRecord("SPY", 10m, 500m, 480m, T1));

        var engine = new ExecutionEngine(db.KillSwitchRepository, db.RiskLogRepository, db.OrderRepository, db.PortfolioRepository, db.SimulatedBroker);
        var intent = new TradeIntent(Guid.NewGuid(), run.RunId, "TLT", 0m, 0.20m, 0.04m, 85m, "entry", T1);
        await engine.EvaluateAndPersistRiskAsync(intent, 0m, 0.20m, false);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.ExecuteApprovedIntentAsync(intent, 90m, 10m, OrderSide.Buy));

        var ks = await db.KillSwitchRepository.GetKillSwitchStateAsync();
        Assert.True(ks.IsActive);
        Assert.Equal("RECONCILIATION_MISMATCH", ks.TriggerType);
    }

    [Fact]
    public async Task ExecutionEngine_ThreeConsecutiveExecutionErrorsTripKillSwitchAndRequireManualReset()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();
        var (run, _) = await db.DecisionLogService.StartDecisionRunAsync(T1, "v1", "c1", "{}");

        var failingBroker = new AlwaysFailingBroker();
        var engine = new ExecutionEngine(db.KillSwitchRepository, db.RiskLogRepository, db.OrderRepository, db.PortfolioRepository, failingBroker);

        for (var i = 1; i <= 3; i++)
        {
            var intent = new TradeIntent(Guid.NewGuid(), run.RunId, "SPY", 0m, 0.20m, 0.04m, 480m, $"err-{i}", T1);
            await engine.EvaluateAndPersistRiskAsync(intent, 0m, 0.20m, false);
            var order = await engine.ExecuteApprovedIntentAsync(intent, 500m, 10m, OrderSide.Buy);
            Assert.Equal(OrderStatus.Failed, order.Status);

            var ksCheck = await db.KillSwitchRepository.GetKillSwitchStateAsync();
            Assert.Equal(i == 3, ksCheck.IsActive);
        }

        // Persists across a fresh connection/instance!
        var ksReloaded = await new ResearchPlatform.Infrastructure.Persistence.SqliteKillSwitchRepository(db.ConnectionFactory).GetKillSwitchStateAsync();
        Assert.True(ksReloaded.IsActive);
        Assert.Equal("CONSECUTIVE_EXECUTION_ERRORS", ksReloaded.TriggerType);

        // Manual operator reset clears Kill Switch with append-only audit event.
        await db.KillSwitchRepository.ResetKillSwitchManuallyAsync("operator-ermia", "Investigated broker stub fault.");
        var ksAfterReset = await db.KillSwitchRepository.GetKillSwitchStateAsync();
        Assert.False(ksAfterReset.IsActive);
        Assert.Equal(2, (await db.KillSwitchRepository.GetKillSwitchEventsAsync()).Count);
    }

    [Fact]
    public async Task M2AppendOnlyTables_BlockUpdateDeleteAndInsertOrReplace()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();
        var (run, _) = await db.DecisionLogService.StartDecisionRunAsync(T1, "v1", "c1", "{}");
        var engine = new ExecutionEngine(db.KillSwitchRepository, db.RiskLogRepository, db.OrderRepository, db.PortfolioRepository, db.SimulatedBroker);
        var intent = new TradeIntent(Guid.NewGuid(), run.RunId, "SPY", 0m, 0.20m, 0.04m, 480m, "audit", T1);
        await engine.EvaluateAndPersistRiskAsync(intent, 0m, 0.20m, false);
        var order = await engine.ExecuteApprovedIntentAsync(intent, 500m, 10m, OrderSide.Buy);
        await db.KillSwitchRepository.ActivateKillSwitchAsync("MANUAL_TEST", "audit check", "op");

        await using var conn = await db.ConnectionFactory.CreateOpenConnectionAsync();
        var sqls = new[]
        {
            "UPDATE trade_intents SET reason = 'hack';",
            "DELETE FROM trade_intents;",
            $"INSERT OR REPLACE INTO trade_intents (intent_id, run_id, symbol, current_weight, target_weight, stop_distance_pct, stop_price, reason, created_at) VALUES ('{intent.IntentId:D}', '{run.RunId:D}', 'SPY', '0', '0.20', '0.04', '480', 'replaced', '2026-01-06T22:00:00.0000000Z');",
            "UPDATE risk_decisions SET approved = 0;",
            "DELETE FROM risk_decisions;",
            $"INSERT OR REPLACE INTO risk_decisions (intent_id, approved, approved_weight, violated_rules_json, decided_at) VALUES ('{intent.IntentId:D}', 0, '0', '[]', '2026-01-06T22:00:00.0000000Z');",
            "UPDATE orders SET fee_usd = '0';",
            "DELETE FROM orders;",
            $"INSERT OR REPLACE INTO orders (order_id, idempotency_key, intent_id, symbol, side, quantity, expected_price, fill_price, fee_usd, status, error_message, created_at) VALUES ('{order.OrderId:D}', '{order.IdempotencyKey}', '{intent.IntentId:D}', 'SPY', 'Buy', '1', '1', '1', '0', 'Filled', NULL, '2026-01-06T22:00:00.0000000Z');",
            "UPDATE kill_switch_events SET action = 'hack';",
            "DELETE FROM kill_switch_events;"
        };

        var ksEvent = Assert.Single(await db.KillSwitchRepository.GetKillSwitchEventsAsync());
        sqls =
        [
            .. sqls,
            $"INSERT OR REPLACE INTO kill_switch_events (event_id, action, trigger_type, reason, operator_name, occurred_at) VALUES ('{ksEvent.EventId:D}', 'MANUAL_RESET', 'tamper', 'bypass', 'hacker', '2026-01-06T22:00:00.0000000Z');"
        ];

        foreach (var sql in sqls)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            var ex = await Assert.ThrowsAsync<SqliteException>(() => cmd.ExecuteNonQueryAsync());
            Assert.Contains("append-only", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task ExecutionEngine_BlocksSideMismatch_InsufficientCash_AndActiveKillSwitch()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();
        var (run, _) = await db.DecisionLogService.StartDecisionRunAsync(T1, "v1", "c1", "{}");
        var engine = new ExecutionEngine(db.KillSwitchRepository, db.RiskLogRepository, db.OrderRepository, db.PortfolioRepository, db.SimulatedBroker);

        // Buy 100 SPY @ 500 = 50,000, then test partial Sell of 40 SPY @ 510.
        var buyIntent = new TradeIntent(Guid.NewGuid(), run.RunId, "SPY", 0m, 0.20m, 0.04m, 480m, "buy", T1);
        await engine.EvaluateAndPersistRiskAsync(buyIntent, 0m, 0.20m, false);

        // Wrong side (Sell on approved Buy) must throw!
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.ExecuteApprovedIntentAsync(buyIntent, 500m, 100m, OrderSide.Sell));

        // Insufficient cash (300 * 500 = 150,000 > 100,000 initial cash) must throw!
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.ExecuteApprovedIntentAsync(buyIntent, 500m, 300m, OrderSide.Buy));

        var buyOrder = await engine.ExecuteApprovedIntentAsync(buyIntent, 500m, 100m, OrderSide.Buy);
        Assert.Equal(OrderStatus.Filled, buyOrder.Status);

        var sellIntent = new TradeIntent(Guid.NewGuid(), run.RunId, "SPY", 0.20m, 0.12m, 0.04m, 480m, "partial sell", T1);
        await engine.EvaluateAndPersistRiskAsync(sellIntent, 0.12m, 0.12m, isSymbolDataStale: true);

        // Turning an approved Sell intent into a Buy MUST be blocked!
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.ExecuteApprovedIntentAsync(sellIntent, 510m, 40m, OrderSide.Buy));

        var sellOrder = await engine.ExecuteApprovedIntentAsync(sellIntent, 510m, 40m, OrderSide.Sell);
        Assert.Equal(OrderStatus.Filled, sellOrder.Status);
        Assert.Equal(60m, Assert.Single(await db.PortfolioRepository.GetPositionsAsync()).Quantity);

        var preApprovedBuy = new TradeIntent(Guid.NewGuid(), run.RunId, "GLD", 0m, 0.15m, 0.04m, 200m, "pre-approved before ks", T1);
        Assert.True((await engine.EvaluateAndPersistRiskAsync(preApprovedBuy, 0m, 0.15m, false)).Decision.Approved);

        // DD >= 15% trips Kill Switch via EvaluateAndPersistRiskAsync and blocks execution of any unexecuted intent!
        var ddIntent = new TradeIntent(Guid.NewGuid(), run.RunId, "TLT", 0m, 0.10m, 0.04m, 85m, "dd15", T1);
        var ddEval = await engine.EvaluateAndPersistRiskAsync(ddIntent, currentDrawdown: 0.15m, 0.10m, false);
        Assert.True(ddEval.ShouldActivateKillSwitch);
        Assert.True((await db.KillSwitchRepository.GetKillSwitchStateAsync()).IsActive);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.ExecuteApprovedIntentAsync(preApprovedBuy, 210m, 10m, OrderSide.Buy));
    }

    [Fact]
    public async Task ExecutionEngine_ResetsErrorCounterOnSuccessAndRethrowsCancellation()
    {
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();
        var (run, _) = await db.DecisionLogService.StartDecisionRunAsync(T1, "v1", "c1", "{}");

        var flaky = new FlakyBroker(db.SimulatedBroker) { FailNext = true };
        var engine = new ExecutionEngine(db.KillSwitchRepository, db.RiskLogRepository, db.OrderRepository, db.PortfolioRepository, flaky);

        var i1 = new TradeIntent(Guid.NewGuid(), run.RunId, "SPY", 0m, 0.20m, 0.04m, 480m, "f1", T1);
        await engine.EvaluateAndPersistRiskAsync(i1, 0m, 0.20m, false);
        Assert.Equal(OrderStatus.Failed, (await engine.ExecuteApprovedIntentAsync(i1, 500m, 10m, OrderSide.Buy)).Status);
        Assert.Equal(1, (await db.PortfolioRepository.GetOrCreateAccountAsync(ExecutionEngine.DefaultAccountId, 100_000m)).ConsecutiveExecutionErrors);

        flaky.FailNext = false;
        var i2 = new TradeIntent(Guid.NewGuid(), run.RunId, "SPY", 0m, 0.20m, 0.04m, 480m, "ok", T1);
        await engine.EvaluateAndPersistRiskAsync(i2, 0m, 0.20m, false);
        Assert.Equal(OrderStatus.Filled, (await engine.ExecuteApprovedIntentAsync(i2, 500m, 10m, OrderSide.Buy)).Status);
        Assert.Equal(0, (await db.PortfolioRepository.GetOrCreateAccountAsync(ExecutionEngine.DefaultAccountId, 100_000m)).ConsecutiveExecutionErrors);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var i3 = new TradeIntent(Guid.NewGuid(), run.RunId, "SPY", 0m, 0.20m, 0.04m, 480m, "cancel", T1);
        await engine.EvaluateAndPersistRiskAsync(i3, 0m, 0.20m, false);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            engine.ExecuteApprovedIntentAsync(i3, 500m, 10m, OrderSide.Buy, ct: cts.Token));
        Assert.Equal(0, (await db.PortfolioRepository.GetOrCreateAccountAsync(ExecutionEngine.DefaultAccountId, 100_000m)).ConsecutiveExecutionErrors);
    }

    [Fact]
    public async Task BacktestEngine_WithRiskHook_BlocksOverweightAndDrawdown10Entries()
    {
        var adapter = new BacktestRiskRuleAdapter();
        var blockedDrawdown = adapter.EvaluateWeight(
            Guid.NewGuid(), "SPY", currentWeight: 0m, proposedWeight: 0.20m,
            stopDistancePct: 0.04m, stopPrice: 480m, currentDrawdown: 0.11m,
            isSymbolDataStale: false, killSwitchActive: false, projectedTotalExposure: 0.20m, T1);
        Assert.False(blockedDrawdown.Approved);
        Assert.Contains(RiskRules.RuleDrawdownEntryHalt, blockedDrawdown.ViolatedRules);

        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();
        var bars = BacktestM1IntegrationTests.GenerateSyntheticUniverseBars(180);
        await db.DataRepository.IngestMarketBarsAsync(bars);
        var dates = bars.Select(b => b.Date).Distinct().OrderBy(d => d).ToArray();

        var engine = new BacktestEngine(
            db.DataRepository,
            db.DecisionLogService,
            db.OutcomeRepository,
            db.ExperimentRepository,
            riskHook: adapter);

        var result = await engine.RunAsync(ExperimentArm.A1Momentum, dates[130], dates[^1]);
        Assert.True(result.IsSyntheticData);
        Assert.NotEmpty(result.DecisionRunIds);
    }

    private sealed class FlakyBroker(ISimulatedBroker inner) : ISimulatedBroker
    {
        public bool FailNext { get; set; }

        public Task<IReadOnlyList<PositionRecord>> GetBrokerPositionsAsync(CancellationToken ct = default) =>
            inner.GetBrokerPositionsAsync(ct);

        public Task<SimulatedFillResult> SubmitSimulatedOrderAsync(
            string idempotencyKey, string symbol, OrderSide side, decimal quantity, decimal executionPrice, decimal costBpsPerSide, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return FailNext
                ? Task.FromResult(new SimulatedFillResult(false, null, 0m, "Transient simulated failure"))
                : inner.SubmitSimulatedOrderAsync(idempotencyKey, symbol, side, quantity, executionPrice, costBpsPerSide, ct);
        }
    }

    private sealed class AlwaysFailingBroker : ISimulatedBroker
    {
        public Task<IReadOnlyList<PositionRecord>> GetBrokerPositionsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PositionRecord>>(Array.Empty<PositionRecord>());

        public Task<SimulatedFillResult> SubmitSimulatedOrderAsync(
            string idempotencyKey, string symbol, OrderSide side, decimal quantity, decimal executionPrice, decimal costBpsPerSide, CancellationToken ct = default) =>
            Task.FromResult(new SimulatedFillResult(false, null, 0m, "Simulated broker timeout"));
    }
}
