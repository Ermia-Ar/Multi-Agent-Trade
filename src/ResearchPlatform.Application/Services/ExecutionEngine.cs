using ResearchPlatform.Application.Ports;
using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Entities;
using ResearchPlatform.Domain.Risk;

namespace ResearchPlatform.Application.Services;

/// <summary>
/// Wraps pure <see cref="RiskRules"/> for use in <see cref="BacktestEngine"/>.
/// </summary>
public sealed class BacktestRiskRuleAdapter : IBacktestRiskHook
{
    public BacktestRiskCheckResult EvaluateWeight(
        Guid runId,
        string symbol,
        decimal currentWeight,
        decimal proposedWeight,
        decimal? stopDistancePct,
        decimal? stopPrice,
        decimal currentDrawdown,
        bool isSymbolDataStale,
        bool killSwitchActive,
        decimal projectedTotalExposure,
        DateTimeOffset decidedAtUtc)
    {
        var intent = new TradeIntent(
            Guid.NewGuid(),
            runId,
            symbol,
            currentWeight,
            proposedWeight,
            stopDistancePct,
            stopPrice,
            reason: $"backtest:{symbol}",
            decidedAtUtc);

        var res = RiskRules.Evaluate(intent, currentDrawdown, projectedTotalExposure, isSymbolDataStale, killSwitchActive, decidedAtUtc);
        return new BacktestRiskCheckResult(
            res.Decision.Approved,
            res.Decision.ApprovedWeight,
            res.ShouldActivateKillSwitch,
            res.KillSwitchReason,
            res.Decision.ViolatedRules);
    }
}

/// <summary>
/// Non-bypassable execution engine for simulated paper trading ONLY.
/// Guarantees:
/// 1. Every order requires a persisted, approved <see cref="RiskDecision"/> matching the <see cref="TradeIntent"/>,
///    and executes strictly the persisted symbol, run_id, and approved direction (Buy vs Sell).
/// 2. Pre-execution reconciliation compares internal positions vs <see cref="ISimulatedBroker"/>;
///    any mismatch immediately activates the Kill Switch and aborts execution.
/// 3. Order submission uses idempotency keys (and single-side-per-intent enforcement) so retries never double-fill.
/// 4. Buy orders cannot create negative cash (no implicit leverage/margin).
/// 5. Three consecutive execution errors activate the Kill Switch (freezing positions; manual reset only).
/// </summary>
public sealed class ExecutionEngine
{
    public const string DefaultAccountId = "paper-default";
    private const decimal QuantityTolerance = 1e-6m;

    private readonly IKillSwitchStore _killSwitchStore;
    private readonly IRiskLogRepository _riskLogRepository;
    private readonly IOrderRepository _orderRepository;
    private readonly IPortfolioRepository _portfolioRepository;
    private readonly ISimulatedBroker _simulatedBroker;
    private readonly TimeProvider _timeProvider;

    public ExecutionEngine(
        IKillSwitchStore killSwitchStore,
        IRiskLogRepository riskLogRepository,
        IOrderRepository orderRepository,
        IPortfolioRepository portfolioRepository,
        ISimulatedBroker simulatedBroker,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(killSwitchStore);
        ArgumentNullException.ThrowIfNull(riskLogRepository);
        ArgumentNullException.ThrowIfNull(orderRepository);
        ArgumentNullException.ThrowIfNull(portfolioRepository);
        ArgumentNullException.ThrowIfNull(simulatedBroker);

        _killSwitchStore = killSwitchStore;
        _riskLogRepository = riskLogRepository;
        _orderRepository = orderRepository;
        _portfolioRepository = portfolioRepository;
        _simulatedBroker = simulatedBroker;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<ReconciliationResult> ReconcilePositionsAsync(CancellationToken ct = default)
    {
        var internalPositions = (await _portfolioRepository.GetPositionsAsync(ct).ConfigureAwait(false))
            .ToDictionary(p => p.Symbol, StringComparer.Ordinal);
        var brokerPositions = (await _simulatedBroker.GetBrokerPositionsAsync(ct).ConfigureAwait(false))
            .ToDictionary(p => p.Symbol, StringComparer.Ordinal);

        var allSymbols = internalPositions.Keys
            .Union(brokerPositions.Keys, StringComparer.Ordinal)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();

        var mismatches = new List<string>();
        foreach (var sym in allSymbols)
        {
            var internalQty = internalPositions.TryGetValue(sym, out var ip) ? ip.Quantity : 0m;
            var brokerQty = brokerPositions.TryGetValue(sym, out var bp) ? bp.Quantity : 0m;
            if (Math.Abs(internalQty - brokerQty) > QuantityTolerance)
            {
                mismatches.Add($"Position mismatch for {sym}: internal={internalQty}, broker={brokerQty}.");
            }
        }

        return new ReconciliationResult(mismatches.Count == 0, Array.AsReadOnly(mismatches.ToArray()));
    }

    public async Task<OrderRecord> ExecuteApprovedIntentAsync(
        TradeIntent intent,
        decimal executionPrice,
        decimal orderQuantity,
        OrderSide side,
        decimal costBpsPerSide = BacktestEngine.PrimaryCostBps,
        string accountId = DefaultAccountId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (executionPrice <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(executionPrice), executionPrice, "Execution price must be positive.");
        }

        if (orderQuantity <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(orderQuantity), orderQuantity, "Order quantity must be positive.");
        }

        // 1. Non-bypassable Risk Engine gate: load persisted intent & APPROVED decision and cross-check!
        var persistedIntent = await _riskLogRepository.GetTradeIntentAsync(intent.IntentId, ct).ConfigureAwait(false);
        if (persistedIntent is null)
        {
            throw new InvalidOperationException(
                $"Cannot execute TradeIntent '{intent.IntentId}': intent has not been persisted through the Risk Engine.");
        }

        if (!string.Equals(persistedIntent.Symbol, intent.Symbol, StringComparison.Ordinal)
            || persistedIntent.RunId != intent.RunId)
        {
            throw new InvalidOperationException(
                $"TradeIntent '{intent.IntentId}' parameters do not match persisted Risk Engine intent.");
        }

        var persistedDecision = await _riskLogRepository.GetRiskDecisionAsync(persistedIntent.IntentId, ct).ConfigureAwait(false);
        if (persistedDecision is null || !persistedDecision.Approved)
        {
            throw new InvalidOperationException(
                $"Cannot execute TradeIntent '{persistedIntent.IntentId}': no approved RiskDecision exists in the decision log.");
        }

        // Verify order direction strictly matches approved direction (cannot turn an approved Sell into a Buy!).
        var expectedSide = persistedDecision.ApprovedWeight > persistedIntent.CurrentWeight
            ? OrderSide.Buy
            : (persistedDecision.ApprovedWeight < persistedIntent.CurrentWeight ? OrderSide.Sell : (OrderSide?)null);

        if (!expectedSide.HasValue || expectedSide.Value != side)
        {
            throw new InvalidOperationException(
                $"Order side '{side}' does not match approved RiskDecision direction '{expectedSide?.ToString() ?? "HOLD"}' for intent '{persistedIntent.IntentId}'.");
        }

        // 2. Idempotency check — return existing order without double-filling (and block different-side reuse of same intent).
        var idempotencyKey = OrderRecord.BuildIdempotencyKey(persistedIntent.RunId, persistedIntent.IntentId, persistedIntent.Symbol, side);
        var existingOrder = await _orderRepository.GetOrderByIdempotencyKeyAsync(idempotencyKey, ct).ConfigureAwait(false);
        if (existingOrder is not null)
        {
            return existingOrder;
        }

        var existingForIntent = await _orderRepository.GetOrdersForIntentAsync(persistedIntent.IntentId, ct).ConfigureAwait(false);
        if (existingForIntent.Count > 0)
        {
            throw new InvalidOperationException(
                $"TradeIntent '{persistedIntent.IntentId}' already has an order recorded with different parameters.");
        }

        // 3. Kill Switch gate — refuse immediately if active.
        var ksState = await _killSwitchStore.GetKillSwitchStateAsync(ct).ConfigureAwait(false);
        if (ksState.IsActive)
        {
            throw new InvalidOperationException(
                $"Cannot execute TradeIntent '{persistedIntent.IntentId}': Kill Switch is ACTIVE ({ksState.Reason}). Positions are frozen.");
        }

        // 4. Pre-execution reconciliation — mismatch trips Kill Switch and aborts!
        var reconciliation = await ReconcilePositionsAsync(ct).ConfigureAwait(false);
        if (!reconciliation.IsMatched)
        {
            var reason = string.Join(" | ", reconciliation.Mismatches);
            await _killSwitchStore
                .ActivateKillSwitchAsync("RECONCILIATION_MISMATCH", reason, operatorName: null, ct)
                .ConfigureAwait(false);
            throw new InvalidOperationException($"Reconciliation mismatch triggered Kill Switch: {reason}");
        }

        var nowUtc = UtcTimestamp.NormalizeUtc(_timeProvider.GetUtcNow());
        var account = await _portfolioRepository.GetOrCreateAccountAsync(accountId, BacktestEngine.InitialCapitalUsd, ct).ConfigureAwait(false);

        // 5. No implicit margin/leverage: Buy orders require sufficient available cash including fees.
        if (side == OrderSide.Buy)
        {
            var estimatedFee = Math.Round(orderQuantity * executionPrice * (costBpsPerSide / 10_000m), 6, MidpointRounding.AwayFromZero);
            var requiredCash = (orderQuantity * executionPrice) + estimatedFee;
            if (requiredCash > account.CashUsd)
            {
                throw new InvalidOperationException(
                    $"Insufficient cash for Buy order on {persistedIntent.Symbol}: required={requiredCash:F2}, available={account.CashUsd:F2}.");
            }
        }

        // 6. Submit to simulated broker ONLY.
        SimulatedFillResult fill;
        try
        {
            fill = await _simulatedBroker
                .SubmitSimulatedOrderAsync(idempotencyKey, persistedIntent.Symbol, side, orderQuantity, executionPrice, costBpsPerSide, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            fill = new SimulatedFillResult(false, null, 0m, $"{ex.GetType().Name}: {ex.Message}");
        }

        if (!fill.Succeeded || !fill.FillPrice.HasValue)
        {
            var failedOrder = new OrderRecord(
                Guid.NewGuid(),
                idempotencyKey,
                persistedIntent.IntentId,
                persistedIntent.Symbol,
                side,
                orderQuantity,
                executionPrice,
                null,
                0m,
                OrderStatus.Failed,
                fill.ErrorMessage ?? "Simulated execution failed.",
                nowUtc);
            await _orderRepository.AppendOrderAsync(failedOrder, ct).ConfigureAwait(false);

            var newErrorCount = account.ConsecutiveExecutionErrors + 1;
            await _portfolioRepository.UpdateAccountAsync(
                account with { ConsecutiveExecutionErrors = newErrorCount, UpdatedAtUtc = nowUtc },
                ct).ConfigureAwait(false);

            if (newErrorCount >= RiskRules.ConsecutiveExecutionErrorLimit)
            {
                await _killSwitchStore
                    .ActivateKillSwitchAsync(
                        "CONSECUTIVE_EXECUTION_ERRORS",
                        $"Reached {newErrorCount} consecutive execution errors (limit {RiskRules.ConsecutiveExecutionErrorLimit}). Last error: {failedOrder.ErrorMessage}",
                        operatorName: null,
                        ct)
                    .ConfigureAwait(false);
            }

            return failedOrder;
        }

        // 7. Persist filled order, update internal position & cash, and reset consecutive error counter.
        var fillPrice = fill.FillPrice.Value;
        var order = new OrderRecord(
            Guid.NewGuid(),
            idempotencyKey,
            persistedIntent.IntentId,
            persistedIntent.Symbol,
            side,
            orderQuantity,
            executionPrice,
            fillPrice,
            fill.FeeUsd,
            OrderStatus.Filled,
            null,
            nowUtc);
        await _orderRepository.AppendOrderAsync(order, ct).ConfigureAwait(false);

        var positions = await _portfolioRepository.GetPositionsAsync(ct).ConfigureAwait(false);
        var currentPos = positions.FirstOrDefault(p => string.Equals(p.Symbol, persistedIntent.Symbol, StringComparison.Ordinal));
        var oldQty = currentPos?.Quantity ?? 0m;
        var oldAvg = currentPos?.AveragePrice ?? 0m;

        decimal newQty;
        decimal newAvg;
        decimal cashDelta;
        decimal? newStop;
        if (side == OrderSide.Buy)
        {
            newQty = oldQty + orderQuantity;
            newAvg = newQty > 0m ? ((oldQty * oldAvg) + (orderQuantity * fillPrice)) / newQty : 0m;
            cashDelta = -((orderQuantity * fillPrice) + fill.FeeUsd);
            newStop = persistedIntent.StopPrice ?? currentPos?.StopPrice;
        }
        else
        {
            newQty = Math.Max(0m, oldQty - orderQuantity);
            newAvg = newQty > 0m ? oldAvg : 0m;
            cashDelta = (orderQuantity * fillPrice) - fill.FeeUsd;
            newStop = newQty > 0m ? (persistedIntent.StopPrice ?? currentPos?.StopPrice) : null;
        }

        await _portfolioRepository.UpsertPositionAsync(new PositionRecord(persistedIntent.Symbol, newQty, newAvg, newStop, nowUtc), ct).ConfigureAwait(false);
        await _portfolioRepository.UpdateAccountAsync(
            account with
            {
                CashUsd = account.CashUsd + cashDelta,
                ConsecutiveExecutionErrors = 0,
                UpdatedAtUtc = nowUtc
            },
            ct).ConfigureAwait(false);

        return order;
    }

    public async Task<RiskEvaluationResult> EvaluateAndPersistRiskAsync(
        TradeIntent intent,
        decimal currentDrawdown,
        decimal projectedTotalExposure,
        bool isSymbolDataStale,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(intent);

        await _riskLogRepository.AppendTradeIntentAsync(intent, ct).ConfigureAwait(false);
        var ksState = await _killSwitchStore.GetKillSwitchStateAsync(ct).ConfigureAwait(false);
        var evaluation = RiskRules.Evaluate(
            intent,
            currentDrawdown,
            projectedTotalExposure,
            isSymbolDataStale,
            ksState.IsActive,
            UtcTimestamp.NormalizeUtc(_timeProvider.GetUtcNow()));

        await _riskLogRepository.AppendRiskDecisionAsync(evaluation.Decision, ct).ConfigureAwait(false);

        if (evaluation.ShouldActivateKillSwitch)
        {
            await _killSwitchStore
                .ActivateKillSwitchAsync("DRAWDOWN_15_KILL_SWITCH", evaluation.KillSwitchReason ?? "Drawdown >= 15%.", operatorName: null, ct)
                .ConfigureAwait(false);
        }

        return evaluation;
    }
}
